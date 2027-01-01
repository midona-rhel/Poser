using System.Collections.ObjectModel;
using Poser.Domain.Identity;
using Poser.Domain.Scene;
using Poser.Application.Gaze;

namespace Poser.Application.Selection;

/// <summary>
/// An ordered list of selected things and the rules for changing it: bones
/// are selected only with bones of the same actor, scene things only with
/// other scene things. The first item is the primary selection.
/// </summary>
public sealed class CurrentSelection
{
    private readonly List<SelectionId> _selected = new();
    private readonly ReadOnlyCollection<SelectionId> _selectedView;
    private SelectionId? _anchor;
    public event Action<IReadOnlyList<SelectionId>>? SelectionChanged;

    public CurrentSelection() => _selectedView = _selected.AsReadOnly();

    public IReadOnlyList<SelectionId> Selected => _selectedView;

    public SelectionId? Primary =>
        _selected.Count == 0 ? null : _selected[0];

    public SelectionId? Anchor => _anchor;

    public ActorId? PrimaryActor => Primary?.OwningActor;

    /// <summary>
    /// Finds the thing selected together with another, such as a bone's left or
    /// right partner. Select and Add also select the partner, without moving
    /// the clicked anchor, and Remove removes both. Selecting a range, and
    /// finding the selection again after a redraw, do not add partners.
    /// </summary>
    public Func<SelectionId, SelectionId?>? CompanionResolver { get; set; }

    public bool IsSelected(SelectionId id) => _selected.Contains(id);

    public void Select(SelectionId id)
    {
        _selected.Clear();
        Add(id);
    }

    public void Add(SelectionId id)
    {
        if (_selected.Count > 0 && !IsCompatible(_selected[0], id)) _selected.Clear();
        Change(id, remove: false);
        NotifyChanged();
    }

    /// <summary>A category can include both sides of a pair. Change each bone once
    /// and notify the editor only after the whole category has been selected.</summary>
    public void SelectBones(IEnumerable<SelectionId> bones, bool toggle)
    {
        var changed = new HashSet<SelectionId>();
        foreach (var id in bones)
        {
            if (id.Bone == null || !changed.Add(id)) continue;
            if (changed.Count == 1 && (!toggle || _selected.Count > 0 && !IsCompatible(_selected[0], id)))
                _selected.Clear();
            if (_selected.Count > 0 && !IsCompatible(_selected[0], id)) continue;
            Change(id, toggle && IsSelected(id), changed);
        }
        if (changed.Count > 0) NotifyChanged();
    }

    /// <summary>Keep the actor selected when the chosen point stops being editable.</summary>
    public void ReconcileGaze(ActorId actor, GazeTargetMode mode, GazeTargetType parts)
    {
        if (Primary is { Kind: SceneEntityKind.GazeTarget } selected && selected.Actor == actor &&
            (mode != GazeTargetMode.Position || !parts.Includes(selected.Gaze ?? GazePart.Anchor)))
            Select(SelectionId.ForActor(actor));
    }

    public void Toggle(SelectionId id)
    {
        if (IsSelected(id)) Remove(id);
        else Add(id);
    }

    public void Remove(SelectionId id)
    {
        if (!IsSelected(id)) return;
        Change(id, remove: true);
        NotifyChanged();
    }

    private void Change(SelectionId id, bool remove, HashSet<SelectionId>? changed = null)
    {
        void Apply(SelectionId item)
        {
            if (remove) _selected.Remove(item);
            else if (!IsSelected(item)) _selected.Add(item);
        }

        Apply(id);
        if (CompanionResolver?.Invoke(id) is { } partner && partner != id && IsCompatible(id, partner)
            && (changed == null || changed.Add(partner)))
            Apply(partner);
        if (!remove) _anchor = id;
        else if (_anchor is not { } anchor || !IsSelected(anchor)) _anchor = Primary;
    }

    /// <summary>
    /// Removes the actor and everything selected that belongs to it, such as its
    /// bones and bone groups, from the selection in one change. Removing only the actor
    /// row would leave stale selections after actor destruction.
    /// </summary>
    public void RemoveActorLineage(Guid lineage)
    {
        int removed = _selected.RemoveAll(
            id => id.ActorLineage == lineage);
        if (removed == 0)
            return;
        if (_anchor is not { } anchor || !_selected.Contains(anchor))
            _anchor = Primary;
        NotifyChanged();
    }

    public void Promote(SelectionId id)
    {
        if (!_selected.Remove(id))
        {
            Select(id);
            return;
        }

        _selected.Insert(0, id);
        _anchor = id;
        NotifyChanged();
    }

    public void SelectRange(
        SelectionId from,
        SelectionId to,
        IReadOnlyList<SelectionId> displayOrder)
    {
        ArgumentNullException.ThrowIfNull(displayOrder);

        var fromIndex = IndexOf(displayOrder, from);
        var toIndex = IndexOf(displayOrder, to);

        // When the row the range starts from is hidden, or cannot be selected
        // together with the clicked row, only the clicked row is selected.
        if (fromIndex < 0 || toIndex < 0 || !IsCompatible(to, from))
        {
            Select(to);
            return;
        }

        var start = Math.Min(fromIndex, toIndex);
        var end = Math.Max(fromIndex, toIndex);
        _selected.Clear();
        for (var index = start; index <= end; index++)
        {
            var candidate = displayOrder[index];
            // Rows in the range that cannot be selected together with the
            // clicked row are skipped.
            if (IsCompatible(to, candidate) && !_selected.Contains(candidate))
                _selected.Add(candidate);
        }

        _anchor = to;
        NotifyChanged();
    }

    public void Clear()
    {
        if (_selected.Count == 0 && _anchor == null)
            return;

        _selected.Clear();
        _anchor = null;
        NotifyChanged();
    }

    internal void Reconcile(Func<SelectionId, SelectionId?> resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);

        var next = new List<SelectionId>(_selected.Count);
        foreach (var candidate in _selected)
        {
            var resolved = resolver(candidate);
            if (resolved is { } value &&
                (next.Count == 0 || IsCompatible(next[0], value)) &&
                !next.Contains(value))
            {
                next.Add(value);
            }
        }

        var nextAnchor = _anchor is { } current ? resolver(current) : null;
        if (_selected.SequenceEqual(next) && _anchor == nextAnchor)
            return;

        _selected.Clear();
        _selected.AddRange(next);
        _anchor = nextAnchor is { } kept && _selected.Contains(kept)
            ? kept
            : _selected.Count == 0 ? null : _selected[0];
        NotifyChanged();
    }

    private void NotifyChanged() => SelectionChanged?.Invoke(_selected.ToArray());

    private static int IndexOf(
        IReadOnlyList<SelectionId> source,
        SelectionId value)
    {
        for (var index = 0; index < source.Count; index++)
        {
            if (source[index] == value)
                return index;
        }

        return -1;
    }

    private static bool IsCompatible(SelectionId left, SelectionId right)
    {
        // Bones of one actor can be selected together, also from its weapons;
        // scene things of any kind can be selected together.
        // The gaze gizmo edits one point at a time.
        if (left.Kind == SceneEntityKind.GazeTarget || right.Kind == SceneEntityKind.GazeTarget)
            return left == right;
        if (left.Kind == SceneEntityKind.Bone
            || right.Kind == SceneEntityKind.Bone)
            return left.Kind == right.Kind
                && left.ActorLineage == right.ActorLineage;
        if (EntitySelection.IsEntity(left.Kind)
            && EntitySelection.IsEntity(right.Kind))
            return true;
        return left.Kind == right.Kind;
    }
}
