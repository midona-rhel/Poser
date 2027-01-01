using Poser.Domain.Transforms;
using Poser.Domain.Identity;

namespace Poser.Application.Transforms;

/// <summary>
/// Undo and redo. Each press picks the newest step (or the newest step for the
/// selected entity), asks the code that recorded it to reverse it, and decides what
/// happens to the step when that fails. Runs on the game's main thread.
/// </summary>
public sealed class UndoJournal
{
    public const string AssetGone = "Cannot redo: the file is no longer there.";
    public const string RestoreFailed = "The pose could not be restored.";
    public const string Dropped = "The step was dropped: the history changed while restoring.";
    public const string TargetsPending = "Waiting for the actor's skeleton to become available.";

    private readonly EditHistory _history;
    private readonly TransformGestureService _gestures;
    private readonly Func<string, bool> _assetExists;
    private readonly Presentation.IUserNotices _notices;
    private HistoryEntry? _restoring;
    private CancellationTokenSource? _replayCancellation;
    private ulong _historyRevision;

    public UndoJournal(
        TransformGestureService gestures,
        Func<string, bool> assetExists,
        Presentation.IUserNotices notices)
    {
        _history = gestures.History;
        _gestures = gestures;
        _assetExists = assetExists;
        _notices = notices;
        _history.Appended += _ =>
        {
            _historyRevision++;
            _replayCancellation?.Cancel();
        };
        _history.Cleared += () =>
        {
            _historyRevision++;
            _restoring = null;
            var cancellation = _replayCancellation;
            _replayCancellation = null;
            cancellation?.Cancel();
        };
    }

    /// <summary>True while an undo or redo is still restoring things.
    /// <see cref="Lifecycle.ActionGate"/> reads it, so a second undo cannot be started meanwhile.</summary>
    public bool IsRestoring => _restoring != null;

    public bool CanUndo => _history.CanUndo || HasUnrecordedChange?.Invoke() == true;

    /// <summary>Answers whether there is a change that is not in the history yet,
    /// such as a camera move that has not come to rest. Undo is offered while
    /// there is one, even with an empty history.</summary>
    public Func<bool>? HasUnrecordedChange { get; set; }
    public bool CanRedo => _history.CanRedo;
    public string? UndoDescription => _history.UndoDescription;
    public string? RedoDescription => _history.RedoDescription;

    /// <summary>A global undo is about to pick its step. A change that is still
    /// settling, such as a camera move, is recorded now, so this undo takes it back.</summary>
    public event Action? Undoing;

    /// <summary>The last step that failed and is meant to be dropped if it fails
    /// again (DropOnRepeat). A second failure of the same step discards it. Steps
    /// marked Keep can always be tried again.</summary>
    private HistoryEntry? _refused;

    private GestureResult GiveUpOnRepeat(HistoryEntry entry, GestureResult result)
    {
        if (result.Success)
        {
            _refused = null;
            return result;
        }
        switch (RefusalPolicy.Decide(entry))
        {
            case RefusalAction.DropNow:
                _refused = null;
                _history.Drop(entry);
                _notices.Note(result.Detail!);
                return result;
            case RefusalAction.Keep:
                _refused = null;
                return Refuse(result.Detail ?? RestoreFailed);
        }
        if (!ReferenceEquals(_refused, entry))
        {
            _refused = entry;
            return Refuse(result.Detail ?? RestoreFailed);
        }
        _refused = null;
        _history.Drop(entry);
        _notices.Note($"{entry.Description} could not be undone twice and was discarded.");
        return result;
    }

    public GestureResult Undo(SelectionId? entity = null) => Replay(true, entity);
    public GestureResult Redo(SelectionId? entity = null) => Replay(false, entity);

    private GestureResult Replay(bool undo, SelectionId? entity)
    {
        if (_gestures.RecoverPending() is { } recovered)
            return recovered.Success ? recovered : Refuse(recovered.Detail ?? RestoreFailed);
        var verb = undo ? "undo" : "redo";
        if (_gestures.ActiveGesture != null)
            return GestureResult.Fail($"Cancel the active gesture before {verb}.");
        if (undo && entity is null) Undoing?.Invoke();
        var entry = undo ? _history.PeekUndo(entity) : _history.PeekRedo(entity);
        if (entry == null)
            return entity is null ? GestureResult.Fail($"Nothing to {verb}.")
                : Refuse($"No independent {verb} step for this entity. Creation, removal, shared or scene-wide steps require global {verb}.");
        if (entry is TransformPatch { AwaitingTargets: true }) return Refuse(TargetsPending);
        if (!undo && entry.RequiredAsset is { } asset && !_assetExists(asset)) return Refuse(AssetGone);

        // Bone recovery can finish on a later press. Move the step only when the write lands.
        void Commit()
        {
            if (undo) _history.CommitUndo(entry, entity);
            else _history.CommitRedo(entry, entity);
        }
        if (entry is TransformPatch patch)
            return GiveUpOnRepeat(entry, _gestures.RestorePatch(patch, undo, Commit));

        var inverse = (InverseEntry)entry;
        var revision = _historyRevision;
        bool landed;
        string? reason;
        try
        {
            landed = undo ? inverse.Undo() : inverse.Redo();
            reason = landed ? null : inverse.FailureDetail?.Invoke();
        }
        catch (Exception exception)
        {
            landed = false;
            reason = exception.Message;
        }
        if (!landed)
            return GiveUpOnRepeat(entry, GestureResult.Fail(reason ?? $"Could not {verb} {entry.Description.ToLowerInvariant()}."));
        _refused = null;
        if (entry is JournalStep { CompleteReplay: not null } step)
            return ReplayUntilComplete(step, undo, entity, revision);
        Commit();
        return GestureResult.Ok();
    }

    private GestureResult ReplayUntilComplete(JournalStep step, bool before, SelectionId? entity, ulong revision)
    {
        if (revision != _historyRevision) return Refuse(Dropped);
        _restoring = step;
        var cancellation = new CancellationTokenSource();
        _replayCancellation = cancellation;
        GestureResult? completed = null;
        bool Current() => _restoring == step
            && revision == _historyRevision
            && (before ? _history.PeekUndo(entity) : _history.PeekRedo(entity))?.Id == step.Id;
        void Finish(GestureResult result)
        {
            if (_restoring != step) { cancellation.Dispose(); return; }
            bool current = Current();
            _restoring = null;
            _replayCancellation = null;
            cancellation.Dispose();
            if (!current) { completed = Refuse(Dropped); return; }
            if (!result.Success) { completed = Refuse(result.Detail ?? RestoreFailed); return; }
            if (before) _history.CommitUndo(step, entity); else _history.CommitRedo(step, entity);
            completed = result;
        }
        step.CompleteReplay!(before, Current, cancellation.Token, Finish);
        return completed ?? GestureResult.Ok();
    }

    internal GestureResult Refuse(string why)
    {
        _notices.Note(why);
        return GestureResult.Fail(why);
    }

}
