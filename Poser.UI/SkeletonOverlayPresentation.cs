using System;
using System.Linq;
using Poser.Application.Presentation;
using System.Collections.Generic;
using Poser.Domain.Identity;
using Poser.Domain.Scene;
using Poser.Application.Settings;

namespace Poser.UI;

/// <summary>How much of a group of bones the overlay is showing.</summary>
public enum OverlayVisibility
{
    None,
    Partial,
    All,
}

/// <summary>Stores which bones the user has made visible in the skeleton overlay.
/// Bones start hidden; selected anchors can still be drawn by the overlay.</summary>
public sealed class SkeletonOverlayPresentation
{
    private object? _mapHoverOwner;
    private BoneId? _mapHover;
    private int _mapHoverFrame = -2;
    public BoneId? MapHoveredBone => Dalamud.Bindings.ImGui.ImGui.GetFrameCount() - _mapHoverFrame <= 1 ? _mapHover : null;

    public void PublishMapHover(object owner, BoneId? bone)
    {
        if (bone == null && !ReferenceEquals(owner, _mapHoverOwner)) return;
        _mapHoverOwner = owner;
        _mapHover = bone;
        _mapHoverFrame = Dalamud.Bindings.ImGui.ImGui.GetFrameCount();
    }

    public bool ShowLimbHandles { get; set; }
    public BoneId? PlantPreview { get; set; }
    public int PlantControlFrame { get; set; }

    /// <summary>The gizmo uses the skeleton window's master visibility switch.</summary>
    public bool ArmatureShown { get; set; } = true;

    /// <summary>The bone whose IK width the inspector's slider is previewing,
    /// and the previewed radius: transient feedback, never saved or used by
    /// the solver.</summary>
    public BoneId? IkWidthTarget { get; set; }
    public float IkWidthRadius { get; set; }

    private readonly ConfigurationService _configuration;

    public SkeletonOverlayPresentation(ConfigurationService configuration) =>
        _configuration = configuration;

    private readonly HashSet<BoneId> _shown = new();
    private readonly Dictionary<string, HashSet<BoneId>> _hiddenSubsets =
        new(StringComparer.Ordinal);

    /// <summary>Whether anything at all is opted in.</summary>
    public bool AnyVisible => _shown.Count > 0;

    public bool IsVisible(BoneId bone) => _shown.Contains(bone);

    /// <summary>Invalidates cached visibility masks after visibility commands
    /// or scene reconciliation, even when the shown set does not change.</summary>
    public int Version { get; private set; }

    /// <summary>Whether any bone with the same actor logical id is visible.
    /// Another actor's visible skeleton must not enable this actor's gizmo.</summary>
    public bool AnyVisibleFor(BoneId bone)
    {
        var actor = bone.Skeleton.Actor.LogicalId;
        foreach (var shown in _shown)
            if (shown.Skeleton.Actor.LogicalId == actor)
                return true;
        return false;
    }

    public bool AreVisible(IReadOnlyList<BoneId> bones) =>
        Resolve(bones) == OverlayVisibility.All;

    public bool CanApplyDefaults(IReadOnlyList<BoneId> scope) =>
        BoneVisibilityDefaults.CanApply(_configuration.Config.Skeleton, scope);

    public void ApplyPresets(IReadOnlyList<BoneId> scope, bool showOther = false)
    {
        var names = _configuration.Config.Skeleton.BoneVisibilityPresets
            .Where(item => showOther || item.ShowByDefault).SelectMany(item => item.Bones);
        var matched = BoneVisibilityDefaults.Match(scope, names);
        if (!showOther && matched.Length == 0) return;
        SetVisible(scope, showOther);
        SetVisible(matched, !showOther);
    }

    /// <summary>Empty groups count as hidden.</summary>
    public OverlayVisibility Resolve(IReadOnlyList<BoneId> bones)
    {
        int shown = 0;
        foreach (var bone in bones)
            if (_shown.Contains(bone))
                shown++;
        if (shown == 0)
            return OverlayVisibility.None;
        return shown == bones.Count
            ? OverlayVisibility.All
            : OverlayVisibility.Partial;
    }

    public void SetVisible(IReadOnlyList<BoneId> bones, bool visible)
    {
        Version++;
        foreach (var bone in bones)
        {
            if (visible)
                _shown.Add(bone);
            else
                _shown.Remove(bone);
        }
    }

    /// <summary>Hides visible bones and restores the same set on the next
    /// toggle.</summary>
    public void ToggleVisibleWithMemory(
        string key, IReadOnlyList<BoneId> bones)
    {
        if (string.IsNullOrWhiteSpace(key) || bones.Count == 0)
            return;
        Version++;

        var state = Resolve(bones);
        if (state != OverlayVisibility.None)
        {
            var remembered = new HashSet<BoneId>();
            foreach (var bone in bones)
            {
                if (_shown.Contains(bone))
                {
                    remembered.Add(bone);
                    _shown.Remove(bone);
                }
            }
            if (remembered.Count > 0)
                _hiddenSubsets[key] = remembered;
            return;
        }

        if (_hiddenSubsets.Remove(key, out var saved))
        {
            var current = new HashSet<BoneId>(bones);
            foreach (var bone in saved)
                if (current.Contains(bone))
                    _shown.Add(bone);
            return;
        }

        SetVisible(bones, true);
    }

    private ulong _reconciledRevision = ulong.MaxValue;
    private readonly HashSet<BoneId> _present = new();
    private readonly List<string> _subsetKeys = new();

    /// <summary>Removes visibility choices for missing bones. Rebuilds the
    /// present-bone set only when the scene revision changes.</summary>
    public void Reconcile(SceneSnapshot snapshot)
    {
        if (snapshot.Revision == _reconciledRevision)
            return;
        _reconciledRevision = snapshot.Revision;
        Version++;
        var present = _present;
        present.Clear();
        foreach (var actor in snapshot.Actors)
            foreach (var skeleton in actor.Skeletons)
                foreach (var bone in skeleton.Bones)
                    present.Add(bone.Id);
        _shown.RemoveWhere(bone => !present.Contains(bone));
        _subsetKeys.Clear();
        _subsetKeys.AddRange(_hiddenSubsets.Keys);
        foreach (var key in _subsetKeys)
        {
            var saved = _hiddenSubsets[key];
            saved.RemoveWhere(bone => !present.Contains(bone));
            if (saved.Count == 0)
                _hiddenSubsets.Remove(key);
        }
    }

    public void Clear()
    {
        Version++;
        _shown.Clear();
        _hiddenSubsets.Clear();
    }

    // ── world manip handles ──────────────────────────────────────────────

    /// <summary>Explicit choices override the UI default. Keyed by lineage so
    /// a generation bump (rebind) keeps the user's choice.</summary>
    private readonly Dictionary<System.Guid, bool> _handleChoices = new();

    public bool IsHandleShown(SelectionId id) =>
        HandleKey(id) is not { } key || IsHandleShown(key);

    public bool IsHandleShown(System.Guid key) =>
        _handleChoices.TryGetValue(key, out var shown)
            ? shown : !_configuration.Config.UI.HideHandlesByDefault;

    public void ToggleHandle(SelectionId id)
    {
        if (HandleKey(id) is not { } key)
            return;
        ToggleHandle(key);
    }

    public void ToggleHandle(System.Guid key)
    {
        _handleChoices[key] = !IsHandleShown(key);
    }

    /// <summary>The lineage a handle choice sticks to; null for kinds that
    /// carry no world handle.</summary>
    private static System.Guid? HandleKey(SelectionId id) => id switch
    {
        { Kind: SceneEntityKind.Actor, Actor: { } actor } => actor.LogicalId,
        { Kind: SceneEntityKind.Light, Light: { } light } => light.LogicalId,
        { Kind: SceneEntityKind.Camera, Camera: { } camera } => camera.LogicalId,
        { Kind: SceneEntityKind.Prop, Prop: { } prop } => prop.LogicalId,
        { Kind: SceneEntityKind.Overlay, Overlay: { } overlay } => overlay.LogicalId,
        { Kind: SceneEntityKind.WorldObject, WorldObject: { } worldObject } =>
            worldObject.LogicalId,
        _ => null,
    };
}
