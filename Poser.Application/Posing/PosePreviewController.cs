using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Poser.Domain.Identity;
using Poser.Documents.Files;

namespace Poser.Application.Posing;

/// <summary>Shared baseline/rebase workflow for pose import and library previews.</summary>
public sealed class PosePreviewController
{
    // The runtime renders one preview actor. A replaced surface must not
    // close that actor or reuse a baseline captured for another surface.
    private sealed class PreviewSeat { public PosePreviewController? Owner; }
    private static readonly ConditionalWeakTable<IPosePreviewRuntime, PreviewSeat> Seats = new();
    private readonly PreviewSeat _seat;
    private readonly bool _dialog;
    private string? _file;
    private Task<PoseFileReadOutcome>? _read;
    private const string BaselineKey = "##preview-baseline";

    private const int BaselineRetryFrames = 60;

    // Callbacks own distinct slots: an old completion cannot overwrite a newer source.
    private sealed class Capture
    {
        public volatile PoseFile? Pose;
    }

    private readonly IPosePreviewRuntime _preview;
    private readonly IPoseFileCapture _poses;

    private ActorId? _source;
    private string? _path;

    private PoseImportOptions? _candidate;

    private (PosePreviewRequest First, PosePreviewRequest Second)? _sent;

    // ── the baseline ─────────────────────────────────────────────────────
    private PoseFile? _baseline;
    private PoseImportOptions? _baselineOptions;
    private Capture? _captured;
    private int _baselineArmedAt = -1000;

    public PosePreviewController(IPosePreviewRuntime preview, IPoseFileCapture poses, bool dialog = false)
    {
        _dialog = dialog;
        _preview = preview;
        _seat = Seats.GetOrCreateValue(preview);
        _poses = poses;
    }

    public bool OwnsPreview => _seat.Owner == this && _source != null;

    public string? ReadError => _read switch
    {
        { IsFaulted: true } => "The pose file could not be read.",
        { IsCompletedSuccessfully: true } ready => ready.Result.Failure?.Detail,
        _ => null,
    };

    // A worker never publishes into the next selection. A stable highlight
    // shares one read between the face warning and preview option changes.
    public PoseFileReadOutcome? ReadPreview(ActorId source, string path)
    {
        if (OwnsPreview && _source != source)
        {
            _preview.Supersede(keepFrame: false);
            _source = null;
            InvalidateBaseline();
        }
        if (_file != path)
        {
            if (OwnsPreview) _preview.Supersede(keepFrame: true);
            _sent = null;
            _path = null;
            _file = path;
            _read = Task.Run(() => PoseFile.Read(path));
        }
        return _read is { IsCompletedSuccessfully: true } ready ? ready.Result : null;
    }

    /// <summary>Returns true when the caller must build options and call Pose. Frame is the UI clock.</summary>
    public bool Begin(ActorId source, string path, PoseImportOptions candidate, int frame)
    {
        // An independent pinned Inspector can own a file dialog too.
        if (!_dialog && _seat.Owner?._dialog == true) return false;
        if (_seat.Owner != this)
        {
            if (_seat.Owner != null) _preview.Supersede(keepFrame: false);
            _seat.Owner?.InvalidateBaseline();
            _seat.Owner = this;
            InvalidateBaseline();
        }
        if (source != _source)
        {
            // A different source actor needs its own starting pose.
            _source = source;
            InvalidateBaseline();
        }
        // Idempotent by contract, and restated every frame so a preview the
        // service dropped (a scene reload, a gpose exit) re-arms itself.
        _preview.Open(source);

        TakeCapture();
        if (_baseline is null)
        {
            // Do not cache the request before capture completes: the next Begin
            // must still request a rebuild once the starting pose is available.
            _path = null;
            _candidate = null;
            ArmBaseline(source, frame);
            return false;
        }

        if (NeedsRebuild(_path, _candidate, path, candidate))
        {
            _path = path;
            _candidate = candidate.Clone();
            return true;
        }

        // Close() (a gpose exit, a scene drop) forgets the pending pose; an
        // Open() alone re-arms only the body. Restate the sequence until the
        // service renders again — the service dedupes actual imports.
        if (!_preview.IsActive && _sent is { } cached)
            _preview.ShowSequence(cached.First, cached.Second);
        return false;
    }

    public static bool NeedsRebuild(
        string? shownPath,
        PoseImportOptions? shownCandidate,
        string path,
        PoseImportOptions candidate) =>
        !string.Equals(path, shownPath, StringComparison.Ordinal)
        || shownCandidate is null
        || !SameOptions(candidate, shownCandidate);

    /// <summary>Shows the file on the preview actor, on top of the actor's
    /// starting pose. <paramref name="read"/> is the caller's one read of the
    /// file; a failed read is shown over the preview.</summary>
    public void Pose(string path, PoseFileReadOutcome read, PoseImportOptions options)
    {
        if (_baseline is not { } baseline || _baselineOptions is not { } rebase)
            return;
        var sequence = (
            PosePreviewRequest.Memory(baseline, BaselineKey, rebase),
            PosePreviewRequest.File(path, read, options));
        _sent = sequence;
        _preview.ShowSequence(sequence.Item1, sequence.Item2);
    }

    public void InvalidateFile()
    {
        _file = null;
        _read = null;
        InvalidateBaseline();
    }

    public void InvalidateBaseline()
    {
        _baseline = null;
        _baselineOptions = null;
        _captured = null;
        _baselineArmedAt = -1000;
        _path = null;
        _candidate = null;
        _sent = null;
    }

    /// <summary>When the whole UI is hidden, release whichever surface owns this preview.</summary>
    public void CloseActive() => _seat.Owner?.Close();

    /// <summary>Hand the shared preview back to a visible Library, or release it if nobody needs it.</summary>
    public void Close(PosePreviewController? resume = null)
    {
        _file = null;
        _read = null;
        if (_source is null && _seat.Owner != this) return;
        _source = null;
        InvalidateBaseline();
        if (_seat.Owner != this) return;
        _seat.Owner = resume?._seat == _seat ? resume : null;
        if (_seat.Owner == null) _preview.Close();
        else _preview.Supersede(keepFrame: false);
    }

    private void TakeCapture()
    {
        if (_captured is not { } capture)
            return;
        if (capture.Pose is not { } pose)
            return;
        _captured = null;
        _baseline = pose;
        _baselineOptions = BaselineOptions();
    }

    private void ArmBaseline(ActorId target, int frame)
    {
        if (frame - _baselineArmedAt < BaselineRetryFrames)
            return;
        _baselineArmedAt = frame;
        var capture = new Capture();
        _captured = capture;
        // Capture authored edits only. Capturing evaluated animation would freeze
        // transient poses, such as a blink, into the preview's starting pose.
        var armed = _poses.CapturePoseFile(
            target,
            pose => capture.Pose = pose,
            authoredOnly: true);
        if (!armed.Success)
            _captured = null;
    }

    private static PoseImportOptions BaselineOptions() => new()
    {
        ApplyRotation = true,
        ApplyPosition = true,
        ApplyScale = true,
        ApplyBody = true,
        ApplyFace = true,
        ApplyMainHand = true,
        ApplyOffHand = true,
        ApplyProp = true,
        ApplyOrnament = true,
        AsExpression = false,
        ResetBeforeImport = true,
        ApplyModelTransform = false,
        FreezeOnImport = false,
    };

    // Compare candidate options, not file-forced options. They describe different scopes.
    public static bool SameOptions(PoseImportOptions a, PoseImportOptions b) =>
        a.ApplyRotation == b.ApplyRotation
        && a.ApplyPosition == b.ApplyPosition
        && a.ApplyScale == b.ApplyScale
        && a.ApplyBody == b.ApplyBody
        && a.ApplyFace == b.ApplyFace
        && a.ApplyMainHand == b.ApplyMainHand
        && a.ApplyOffHand == b.ApplyOffHand
        && a.ApplyProp == b.ApplyProp
        && a.ApplyOrnament == b.ApplyOrnament
        && a.ApplyModelTransform == b.ApplyModelTransform
        && a.ResetBeforeImport == b.ResetBeforeImport
        && a.AsExpression == b.AsExpression
        && a.FilterIncludesDescendants == b.FilterIncludesDescendants
        && a.AnchorSelectedPositions == b.AnchorSelectedPositions
        && a.ExcludeUncategorizedBones == b.ExcludeUncategorizedBones
        && a.FreezeOnImport == b.FreezeOnImport
        && a.SuppressHistory == b.SuppressHistory
        && SameSet(a.ExcludedBonePrefixes, b.ExcludedBonePrefixes)
        && SameSet(a.BoneFilter, b.BoneFilter);

    private static bool SameSet<T>(ISet<T>? a, ISet<T>? b)
    {
        if (ReferenceEquals(a, b))
            return true;
        if (a is null || b is null || a.Count != b.Count)
            return false;
        foreach (var item in a)
            if (!b.Contains(item))
                return false;
        return true;
    }

    public static PoseImportOptions Trim(PoseImportOptions options)
    {
        options.ApplyModelTransform = false;
        options.FreezeOnImport = false;
        return options;
    }
}
