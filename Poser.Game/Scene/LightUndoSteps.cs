using System;
using System.Collections.Generic;
using Poser.Application.Transforms;
using Poser.Domain.Identity;
using Poser.Domain.Scene;
using Poser.Application.Scene;
using Poser.Documents.Files;
using Poser.Game.Entities;
using Poser.Game.Services;

namespace Poser.Game.Scene;

internal sealed class LightLifecycleSlot
{
    public ILight? Live;
    public LightFile Document = new();
    public Poser.Game.Entities.IBone? AttachedBone;
    public WorldLightCandidate? Source;
    public bool HasDocument;
    public SelectionId? LastIdentity;
}

/// <summary>Records adding and removing lights as undo steps. When undo
/// brings a light back as a new object, older undo steps for its settings are
/// pointed at the new one.</summary>
internal sealed class LightUndoSteps
{
    private readonly ILightingService _lighting;
    private readonly Func<ILight, TransformTargetId?>? _lightTarget;
    private readonly LifecycleSlotOwner<ILight, LightLifecycleSlot> _slots;

    public LightUndoSteps(
        EditHistory history,
        ILightingService lighting,
        Func<ILight, TransformTargetId?>? lightTarget = null)
    {
        _lighting = lighting;
        _lightTarget = lightTarget;
        _slots = new(
            light => new LightLifecycleSlot { Live = light, Source = _lighting.GetWorldSource(light) },
            slot => slot.Live, (slot, live) => slot.Live = live,
            CaptureAndRemoveCore, RestoreCore, history, lightTarget);
    }

    public ILight? CurrentLight(ILight light) =>
        _slots.Resolve(light);

    public void Clear() => _slots.Clear();

    public void BindReplacement(ILight original, ILight replacement) =>
        _slots.BindReplacement(original, replacement);

    public ILight? SpawnLight(LightKind kind) =>
        RecordSpawnedLight($"Add {KindName(kind)} light", _lighting.SpawnLight(kind));

    public ILight? CloneLight(ILight source) =>
        RecordSpawnedLight($"Clone light '{source.Name}'", _lighting.CloneLight(source));

    public ILight? RecordSpawnedLight(string description, ILight? light)
    {
        if (light == null) return null;
        var slot = _slots.SlotFor(light);
        _slots.RecordCreation(slot, description, () => Scope(slot, _lightTarget?.Invoke(light)?.ToSelectionId()));
        return light;
    }

    public void DestroyLight(ILight light)
    {
        if (!light.IsValid)
            return;
        if (!_lighting.IsSpawnedLight(light) && _lighting.GetWorldSource(light) is null)
        {
            _lighting.DestroyLight(light);
            return;
        }

        string description = $"{(light.Ownership == LightOwnership.World ? "Release" : "Remove")} light '{light.Name}'";
        var slot = _slots.SlotFor(light);
        var affected = _lightTarget?.Invoke(light)?.ToSelectionId();
        _slots.Remove(slot, description, () => Scope(slot, affected));
    }

    private IReadOnlyList<SelectionId>? Scope(LightLifecycleSlot slot, SelectionId? prior)
    {
        // Attached-light lifecycle also depends on its actor; keep it global
        // until that complete relationship footprint is represented.
        if (slot.AttachedBone is not null || slot.Live?.AttachedBone is not null) return null;
        slot.LastIdentity = (slot.Live is { } live ? _lightTarget?.Invoke(live)?.ToSelectionId() : null)
            ?? slot.LastIdentity ?? prior;
        return slot.LastIdentity is { } id ? new[] { id } : null;
    }

    private bool CaptureAndRemoveCore(LightLifecycleSlot slot)
    {
        if (_slots.CurrentInstance(slot) is not { } light)
            return false;
        if (light.IsValid)
        {
            // Capture the state at removal time so redo restores the last edit.
            slot.Document = Lighting.LightDocument.Capture(light);
            slot.AttachedBone = light.AttachedBone;
            slot.HasDocument = true;
            _lighting.DestroyLight(light);
            if (_lighting.Lights.Contains(light))
                return false;
        }
        return true;
    }

    private bool RestoreCore(LightLifecycleSlot slot)
    {
        if (_slots.CurrentInstance(slot) is { IsValid: true })
            return true;
        if (!slot.HasDocument)
            return false;
        var light = slot.Source is { } source
            ? _lighting.CaptureWorldLight(source)
            : _lighting.SpawnLight(slot.Document.Kind);
        if (light == null)
            return false;
        if (!Lighting.LightDocument.Apply(slot.Document, light, _lighting).Success)
        {
            _lighting.DestroyLight(light);
            return false;
        }
        if (slot.AttachedBone is { Skeleton.IsValid: true } bone)
            light.AttachedBone = bone;
        slot.Live = light;
        return true;
    }

    private static string KindName(LightKind kind) => kind switch
    {
        LightKind.Point => "point",
        LightKind.Area => "area",
        LightKind.Directional => "directional",
        _ => "spot",
    };
}
