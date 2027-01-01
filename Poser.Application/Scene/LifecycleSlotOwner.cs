using System.Collections.Generic;
using Poser.Application.Transforms;
using Poser.Domain.Identity;

namespace Poser.Application.Scene;

/// <summary>
/// Undo slots for one kind of entity. Undo and redo of removing an entity make
/// a new game object each time, so all undo steps for one entity share a slot
/// that points at its current object. Removing goes through the kind's own
/// remove code, putting back through its own restore code, and the slot is
/// then pointed at the new object.
/// </summary>
public sealed class LifecycleSlotOwner<TInstance, TSlot>
    where TInstance : class
    where TSlot : class
{
    private readonly Dictionary<TInstance, TSlot> _slots = new(ReferenceEqualityComparer.Instance);
    private readonly Func<TInstance, TSlot> _create;
    private readonly Func<TSlot, TInstance?> _current;
    private readonly Action<TSlot, TInstance?> _setCurrent;
    private readonly Func<TSlot, bool> _captureAndRemove;
    private readonly Func<TSlot, bool> _restore;
    private readonly EditHistory _history;
    private readonly Func<TInstance, TransformTargetId?>? _transformTarget;

    public LifecycleSlotOwner(
        Func<TInstance, TSlot> create,
        Func<TSlot, TInstance?> current,
        Action<TSlot, TInstance?> setCurrent,
        Func<TSlot, bool> captureAndRemove,
        Func<TSlot, bool> restore,
        EditHistory history,
        Func<TInstance, TransformTargetId?>? transformTarget = null)
    {
        _create = create;
        _current = current;
        _setCurrent = setCurrent;
        _captureAndRemove = captureAndRemove;
        _restore = restore;
        _history = history;
        _transformTarget = transformTarget;
    }

    public void RecordCreation(TSlot slot, string description, Func<IReadOnlyList<SelectionId>?>? scope = null) =>
        _history.Append(new SceneLifecyclePatch(description, () => CaptureAndRemove(slot), () => Restore(slot))
        {
            ResolveAffectedEntities = scope,
        });

    public bool Remove(TSlot slot, string description, Func<IReadOnlyList<SelectionId>?>? scope = null)
    {
        if (!CaptureAndRemove(slot)) return false;
        _history.Append(new SceneLifecyclePatch(description, () => Restore(slot), () => CaptureAndRemove(slot))
        {
            ResolveAffectedEntities = scope,
        });
        return true;
    }

    public TSlot SlotFor(TInstance instance)
    {
        if (_slots.TryGetValue(instance, out var slot))
            return slot;
        slot = _create(instance);
        _slots.Add(instance, slot);
        return slot;
    }

    public bool TryGetSlot(TInstance instance, out TSlot slot) =>
        _slots.TryGetValue(instance, out slot!);

    public TInstance? CurrentInstance(TSlot slot) => _current(slot);

    public TInstance? Resolve(TInstance original) =>
        _slots.TryGetValue(original, out var slot) ? _current(slot) : original;

    public void BindReplacement(TInstance original, TInstance replacement)
    {
        if (_slots.TryGetValue(original, out var slot))
            BindCurrent(slot, replacement);
    }

    public bool CaptureAndRemove(TSlot slot)
    {
        var previous = _current(slot);
        // Removing can trigger a scene refresh at once, which drops undo steps
        // for entities that are gone. Keep the old move target first, so its
        // undo steps survive the refresh.
        if (previous is not null && _transformTarget?.Invoke(previous) is { } target)
            _history.RetainLifecycleTarget(target, () =>
                _current(slot) is { } live ? _transformTarget(live) : null);
        if (!_captureAndRemove(slot))
            return false;
        _setCurrent(slot, null);
        return true;
    }

    public bool Restore(TSlot slot)
    {
        if (!_restore(slot))
            return false;
        if (_current(slot) is { } current)
            BindCurrent(slot, current);
        return true;
    }

    private void BindCurrent(TSlot slot, TInstance instance)
    {
        _setCurrent(slot, instance);
        _slots[instance] = slot;
    }

    public void Clear() => _slots.Clear();
}
