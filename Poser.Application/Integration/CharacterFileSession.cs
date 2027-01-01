using Poser.Application.Lifecycle;
using Poser.Application.Scene;
using Poser.Application.Transforms;
using Poser.Documents.Appearance;
using Poser.Domain.Identity;
using Poser.Domain.Integration;
using Poser.Domain.Operations;

namespace Poser.Application.Integration;

public sealed class CharacterFileSession(
    IntegrationSelectors integration,
    McdfTransaction mcdf,
    ICharacterAppearanceFiles files,
    DisruptiveSteps history,
    ISceneCreation creation,
    ISessionGenerationSource sessions,
    SceneSession scene,
    TimeProvider? clock = null) : ICharacterFiles
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private PendingSpawn? _pending;
    private sealed record PendingSpawn(SceneEntityHandle Body, string Path, CharacterAppearance? Appearance, long Started, Action<AppliedCharacterFile>? OnApplied);

    private PendingSpawn? Pending
    {
        get
        {
            if (_pending is { } spawn && spawn.Body.Session != sessions.ActiveSessionGeneration)
                _pending = null;
            return _pending;
        }
    }

    public McdfProgress? Progress => Pending == null ? mcdf.Progress : null;
    public OperationReceipt? Receipt => Pending == null ? mcdf.Receipt : null;
    public Guid? Started { get; private set; }
    public bool Busy => Pending != null || mcdf.Busy;
    private string? Refusal => Busy ? "A character file operation is already in progress."
        : sessions.ActiveSessionGeneration == null ? "Open GPose to use character files." : null;

    public void Cancel()
    {
        if (Pending != null)
            _pending = null;
        else if (mcdf.Receipt is { State: OperationReceiptState.Pending } job &&
                 job.SessionGeneration == sessions.ActiveSessionGeneration)
            mcdf.Cancel();
    }

    public IntegrationResult Import(ActorId actor, string path, Action<AppliedCharacterFile>? onApplied = null)
    {
        if (Refusal is { } reason) return IntegrationResult.Fail(reason);
        if (!IsAppearance(path)) return ImportPackage(actor, path, onApplied);
        var read = files.Read(path);
        return read.Success && read.Value is { } document
            ? ApplyAppearance(actor, document, path, onApplied) : new(false, read.Detail);
    }

    public IntegrationResult Export(ActorId actor, string path, string description, bool createOnly) =>
        Refusal is { } reason ? IntegrationResult.Fail(reason) :
        scene.Snapshot.FindActor(actor) is not { IsOwned: true }
            ? IntegrationResult.Fail("Export your own character or an actor you spawned or adopted.") :
        Remember(mcdf.BeginExport(actor, path, description, createOnly));

    public IntegrationResult Reset(ActorId actor) =>
        Refusal is { } reason ? IntegrationResult.Fail(reason) :
        mcdf.CanUndoReset(actor) ? history.Run(actor, "Reset MCDF", () => mcdf.Reset(actor)) : mcdf.Reset(actor);

    public SceneCreationResult Spawn(string path, Action<AppliedCharacterFile>? onApplied = null)
    {
        if (Refusal is { } reason) return new(null, reason);

        // Read the appearance file before spawning, then keep it until the actor is ready.
        CharacterAppearance? appearance = null;
        if (IsAppearance(path))
        {
            var read = files.Read(path);
            if (!read.Success || read.Value is null) return new(null, read.Detail);
            appearance = read.Value;
        }
        var result = creation.CreateActor(new());
        if (result.Handle is { } body)
            _pending = new(body, path, appearance, _clock.GetTimestamp(), onApplied);
        return result;
    }

    /// <summary>Applies the pending character file once the spawned actor is ready.
    /// Called by the framework update.</summary>
    public IntegrationResult? Advance()
    {
        if (Pending is not { } pending) return null;
        // Undo captures the actor's pose before import, so wait for its skeleton.
        if (creation.Resolve(pending.Body, requirePose: true)?.Actor is not { } actor)
        {
            if (_clock.GetElapsedTime(pending.Started) < TimeSpan.FromSeconds(30)) return null;
            _pending = null;
            return IntegrationResult.Fail("The spawned actor never became ready for its character file.");
        }
        _pending = null;
        if (Refusal is { } reason) return IntegrationResult.Fail(reason);
        return pending.Appearance is { } appearance
            ? ApplyAppearance(actor, appearance, pending.Path, pending.OnApplied)
            : ImportPackage(actor, pending.Path, pending.OnApplied);
    }

    public void CancelPendingSpawn() => _pending = null;

    private IntegrationResult ImportPackage(ActorId actor, string path, Action<AppliedCharacterFile>? onApplied) =>
        Remember(history.Run(actor, "Import character file",
            () => mcdf.BeginImport(actor, path, onApplied: onApplied)));

    /// <summary>A job that started now holds the pending receipt.</summary>
    private IntegrationResult Remember(IntegrationResult started)
    {
        if (started.Success && mcdf.Receipt is { State: OperationReceiptState.Pending } pending)
            Started = pending.OperationId;
        return started;
    }

    private IntegrationResult ApplyAppearance(ActorId actor, CharacterAppearance document, string path, Action<AppliedCharacterFile>? onApplied)
    {
        var before = integration.GetStateJson(actor);
        if (!before.Success || before.Value is null)
            return new(false, before.Detail, before.AppearanceRefusal);
        var request = files.BuildRequest(before.Value, document.Document);
        if (!request.Success || request.Value is null) return new(false, request.Detail);
        var applied = history.Run(actor, "Import character appearance",
            () => integration.ApplyStateJson(actor, request.Value));
        if (applied.Success) onApplied?.Invoke(new(path, document.Digest));
        return applied;
    }

    private static bool IsAppearance(string path) =>
        Path.GetExtension(path).Equals(".chara", StringComparison.OrdinalIgnoreCase);
}
