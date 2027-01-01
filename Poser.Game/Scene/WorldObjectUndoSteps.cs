using System;
using System.Linq;
using System.Numerics;
using Poser.Application.Transforms;
using Poser.Domain.Identity;
using Poser.Domain.Scene;
using Poser.Game.WorldObjects;
using Poser.Application.Scene;
using Poser.Domain.Transforms;
using Poser.Game.Services;

namespace Poser.Game.Scene;

/// <summary>What an undo step for a world object has to put back. Read when
/// the object is released, so redo puts back its last edited state.</summary>
internal readonly record struct WorldObjectState(
    nint Address,
    string Path,
    bool Spawned,
    Transform Placement,
    bool Visible)
{
    public WorldObjectIncarnation Identity { get; init; }
    public string? Name { get; init; }
    public float Opacity { get; init; } = 1f;
    public Vector3? Tint { get; init; }
    public byte Stain { get; init; }
    public FurnitureLightState[] FurnitureLights { get; init; } = [];
    public bool NightState { get; init; }
    public bool AnimationPaused { get; init; }
    public bool LoopVfx { get; init; } = true;
    public float VfxSpeed { get; init; } = 1f;
    public float VfxIntensity { get; init; } = 1f;
    public bool VfxPaused { get; init; }

    public static WorldObjectState Read(AdoptedWorldObject handle)
    {
        return new WorldObjectState(
            handle.Address, handle.Path, handle.Spawned, handle.Transform, handle.Visible)
        {
            Identity = handle.Spawned ? default : handle.Identity,
            Name = handle.Name,
            Opacity = handle.Opacity,
            Tint = handle.Tint,
            Stain = handle.Stain,
            FurnitureLights = handle.FurnitureLights.ToArray(),
            NightState = handle.NightState,
            AnimationPaused = handle.AnimationPaused,
            LoopVfx = handle.LoopVfx,
            VfxSpeed = handle.VfxSpeed,
            VfxIntensity = handle.VfxIntensity,
            VfxPaused = handle.VfxPaused,
        };
    }

    public void Apply(AdoptedWorldObject handle)
    {
        if (Name is { } name)
            handle.Name = name;
        handle.Transform = Placement;
        handle.Opacity = Opacity;
        handle.Tint = Tint;
        handle.Stain = Stain;
        handle.FurnitureLights = FurnitureLights;
        if (handle.IsVfx)
        {
            handle.LoopVfx = LoopVfx;
            handle.VfxSpeed = VfxSpeed;
            handle.VfxIntensity = VfxIntensity;
            handle.VfxPaused = VfxPaused;
        }
        else
        {
            handle.NightState = NightState;
            handle.AnimationPaused = AnimationPaused;
        }
        handle.Visible = Visible;
    }
}

/// <summary>Records taking and releasing world objects as undo steps, with
/// each object's edited state. A step is recorded only once the game has
/// confirmed the release.</summary>
internal sealed class WorldObjectUndoSteps
{
    private sealed class Slot
    {
        public AdoptedWorldObject? Live;
        public WorldObjectState Document;
        public bool HasDocument;
        public TransformTargetId? Target;
        public HistoryEntry? AcquisitionEntry;
        public string? RestoreFailure;
    }

    private readonly EditHistory _history;
    private readonly WorldObjectService _worldObjects;
    private readonly Func<AdoptedWorldObject, TransformTargetId?>? _target;
    private readonly LifecycleSlotOwner<AdoptedWorldObject, Slot> _slots;

    public WorldObjectUndoSteps(
        EditHistory history,
        WorldObjectService worldObjects,
        Func<AdoptedWorldObject, TransformTargetId?>? target = null)
    {
        _history = history;
        _worldObjects = worldObjects;
        _target = target;
        _slots = new(
            worldObject => new Slot { Live = worldObject },
            slot => slot.Live, (slot, live) => slot.Live = live,
            CaptureAndRemove, Restore, history, target);
    }

    public void Clear() => _slots.Clear();

    public void BindReplacement(IWorldObject original, IWorldObject replacement) =>
        _slots.BindReplacement((AdoptedWorldObject)original, (AdoptedWorldObject)replacement);

    public IWorldObject? CurrentWorldObject(IWorldObject worldObject) =>
        _slots.Resolve((AdoptedWorldObject)worldObject);

    public AdoptedWorldObject? Adopt(nint address)
    {
        var worldObject = _worldObjects.Adopt(address);
        if (worldObject == null)
            return null;
        AppendAcquisition(worldObject);
        return worldObject;
    }

    public AdoptedWorldObject? Spawn(string path, Transform placement, bool visible)
    {
        var worldObject = _worldObjects.Spawn(path, placement, visible, out _);
        if (worldObject == null)
            return null;
        AppendAcquisition(worldObject);
        return worldObject;
    }

    public IWorldObject? Clone(IWorldObject source)
    {
        var name = EntityNames.Next(source.Name,
            _worldObjects.Adopted.Select(x => x.Name));
        if (Spawn(source.Path, source.Transform, source.Visible) is not IWorldObject copy)
            return null;
        copy.Name = name;
        copy.Opacity = source.Opacity;
        copy.Tint = source.Tint;
        copy.Stain = source.Stain;
        copy.FurnitureLights = source.FurnitureLights.ToArray();
        if (source.IsVfx)
        {
            copy.LoopVfx = source.LoopVfx;
            copy.VfxSpeed = source.VfxSpeed;
            copy.VfxIntensity = source.VfxIntensity;
            copy.VfxPaused = source.VfxPaused;
        }
        else
            copy.NightState = source.NightState;
        return copy;
    }

    public bool Release(AdoptedWorldObject worldObject)
    {
        var slot = _slots.SlotFor(worldObject);
        if (!_slots.CaptureAndRemove(slot))
            return false;
        Record(slot, acquired: false);
        return true;
    }

    internal void AppendAcquisition(AdoptedWorldObject worldObject)
    {
        var slot = _slots.SlotFor(worldObject);
        Record(slot, acquired: true);
    }

    private void Record(Slot slot, bool acquired)
    {
        bool Release() => _slots.CaptureAndRemove(slot);
        bool Restore() => _slots.Restore(slot);
        var entry = new SceneLifecyclePatch(acquired ? "Add world object" : "Remove world object",
            acquired ? Release : Restore, acquired ? Restore : Release)
        {
            FailureDetail = () => slot.RestoreFailure,
            OnRefusal = () => DiscardUnrestorable(slot) ? RefusalAction.DropNow : RefusalAction.Keep,
        };
        if (acquired) slot.AcquisitionEntry = entry;
        _history.Append(entry);
    }

    private bool CaptureAndRemove(Slot slot)
    {
        if (_slots.CurrentInstance(slot) is not { } worldObject)
            return false;
        bool wasLive = worldObject.IsValid;
        WorldObjectState document = default;
        TransformTargetId? target = null;
        if (wasLive)
        {
            document = WorldObjectState.Read(worldObject);
            target = _target?.Invoke(worldObject);
        }
        if (!_worldObjects.Release(worldObject) && (wasLive || _worldObjects.Adopted.Contains(worldObject)))
            return false;
        if (wasLive)
        {
            slot.Document = document;
            slot.HasDocument = true;
            slot.Target = target;
        }
        return true;
    }

    private bool Restore(Slot slot)
    {
        slot.RestoreFailure = null;
        if (_slots.CurrentInstance(slot) != null)
            return true;
        if (!slot.HasDocument)
            return false;
        var state = slot.Document;
        var worldObject = state.Spawned
            ? _worldObjects.Spawn(state.Path, state.Placement, state.Visible, out _)
            : _worldObjects.Adopt(state.Address, state.Identity, out slot.RestoreFailure);
        if (worldObject == null)
            return false;
        state.Apply(worldObject);
        slot.Live = worldObject;
        return true;
    }

    private bool DiscardUnrestorable(Slot slot)
    {
        if (!slot.HasDocument || slot.Document.Spawned
            || string.IsNullOrWhiteSpace(slot.RestoreFailure))
            return false;
        if (slot.AcquisitionEntry is { } acquisition)
            _history.Drop(acquisition);
        if (slot.Target is { } target)
            _history.DropTransformsFor(target);
        return true;
    }
}
