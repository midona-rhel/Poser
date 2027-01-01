using Poser.Application.Animation;
using Poser.Application.Transforms;
using Poser.Application.Lifecycle;
using Poser.Application.Posing;
using Poser.Application.Selection;
using Poser.Domain.Operations;
using Poser.Domain.Identity;
using Poser.Domain.Scene;
using Poser.Documents.Files;

namespace Poser.Application.Scene;

public interface IPendingSceneCreation
{
    void DuplicateAndSelect(SelectionId id, bool withPose = false, bool freezeActor = false);
    void DuplicateGroup(SceneGroup group, bool withPose);
    void DuplicateSelection(bool withPose);
    IReadOnlyDictionary<SelectionId, SceneCreationResult> DuplicateMany(IEnumerable<SelectionId> sources, bool withPose);
    void SelectWhenReady(SceneEntityHandle handle, bool freezeActor = false);
    /// <summary>Selects the new actor once it is ready, then imports
    /// <paramref name="pose"/> onto it as an undo step named <paramref name="description"/>.</summary>
    void ApplyPoseWhenReady(SceneEntityHandle handle, PoseFile pose, PoseImportOptions options, string description);
}

/// <summary>Finishes adding an actor, object or other entity on a later frame,
/// once the game has made it: selects it, freezes it or applies a pose, as the
/// control that asked for it wanted. Works the same whichever control started
/// it.</summary>
public sealed class PendingSceneCreation(
    ISceneCreation creation,
    ISessionGenerationSource sessions,
    CurrentSelection selection,
    IPoseImportCommands imports,
    IAnimationPlayback animation,
    SceneGroups groups, GroupSteps groupSteps, EditHistory history,
    Presentation.IUserNotices notices) : IPendingSceneCreation
{
    private const int BindingFrames = 120;
    private readonly Queue<Pending> _pending = new();
    private readonly record struct Pending(SessionGeneration Session, Func<bool> Ready, Action Complete, int Frames = 0);

    public void Tick()
    {
        // A completion can enqueue another creation. Give it its first attempt next frame.
        for (int i = _pending.Count; i > 0; i--)
        {
            var item = _pending.Dequeue();
            if (sessions.ActiveSessionGeneration != item.Session) continue;
            if (item.Ready() || item.Frames + 1 >= BindingFrames)
                item.Complete();
            else
                _pending.Enqueue(item with { Frames = item.Frames + 1 });
        }
    }

    public void SelectWhenReady(SceneEntityHandle handle, bool freezeActor = false) =>
        Schedule(handle, freezeActor);

    public void ApplyPoseWhenReady(SceneEntityHandle handle, PoseFile pose, PoseImportOptions options, string description) =>
        Schedule(handle, false, pose, options.Clone(), description);

    private void Schedule(SceneEntityHandle handle, bool freeze, PoseFile? pose = null,
        PoseImportOptions? options = null, string description = "")
    {
        SelectionId? selected = null;
        _pending.Enqueue(new(handle.Session, () => (selected = creation.Resolve(handle, pose != null)) != null, Complete));

        void Complete()
        {
            if (selected is not { } id)
            {
                notices.Failed("The created entity never became ready.");
                return;
            }
            selection.Select(id);
            if (id.Actor is not { } actor) return;
            if (freeze)
            {
                var paused = animation.Pause(actor);
                if (!paused.Success)
                    notices.Failed(paused.Detail ?? "The new actor could not be frozen.");
            }
            if (pose is null) return;

            bool reported = false;
            var final = OperationReceipt.WhenFinal(actor, receipt =>
            {
                if (receipt.State != OperationReceiptState.Applied)
                {
                    reported = true;
                    notices.Failed("Apply: " + (receipt.Detail ?? receipt.State.ToString()));
                }
            });
            var result = imports.ImportPose(actor, pose, options!, description, onReceipt: receipt =>
            {
                // A result from a GPose session that has ended is not reported.
                if (sessions.ActiveSessionGeneration == handle.Session
                    && receipt.SessionGeneration == handle.Session)
                    final(receipt);
            });
            if (!result.Success && !reported)
                notices.Failed("Apply: " + (result.Detail ?? "The pose could not be applied."));
        }
    }

    public void DuplicateSelection(bool withPose)
    {
        if (groups.ActiveSelection(selection.Selected) is { } group)
            DuplicateGroup(group, withPose);
        else
            DuplicateMany(selection.Selected, withPose);
    }

    public IReadOnlyDictionary<SelectionId, SceneCreationResult> DuplicateMany(IEnumerable<SelectionId> sources, bool withPose) =>
        CopyMembers(sources, withPose, out _);

    private Dictionary<SelectionId, SceneCreationResult> CopyMembers(
        IEnumerable<SelectionId> sources, bool withPose, out SceneLifecyclePatch? step)
    {
        var copies = new Dictionary<SelectionId, SceneCreationResult>();
        var ids = sources.Distinct().ToArray();
        step = history.RecordLifecycleBatch("Duplicate selection", () =>
        {
            foreach (var id in ids)
                Report(copies[id] = creation.Duplicate(id, withPose));
        });
        return copies;
    }

    public void DuplicateAndSelect(SelectionId id, bool withPose = false, bool freezeActor = false)
    {
        var result = creation.Duplicate(id, withPose);
        if (result.Handle is { } handle) SelectWhenReady(handle, freezeActor);
        else Report(result);
    }

    private void Report(SceneCreationResult result)
    {
        if (result.Handle is null)
            notices.Failed(result.Detail ?? "The entity could not be duplicated.");
    }

    private sealed class GroupCopy
    {
        public string Name = "";
        public bool Hidden, Paused, Night;
        public readonly List<SceneEntityHandle> Members = new();
        public readonly List<GroupCopy> Children = new();
        public Guid? Parent;
        public int Index = -1;
        public RootSlot? Anchor;
    }

    /// <summary>Copies the group beside the original in the sidebar, keeping its
    /// layout, nested groups, visibility and paused state.</summary>
    public void DuplicateGroup(SceneGroup group, bool withPose)
    {
        if (sessions.ActiveSessionGeneration is not { } session) return;
        var copies = CopyMembers(groups.Descendants(group), withPose, out var step);
        var copy = CopyGroupTree(group, copies);
        copy.Parent = group.ParentId;
        if (group.ParentId is { } parentId && groups.Find(parentId) is { } parent)
            copy.Index = parent.Children.IndexOf(group.Id) + 1;
        else
            copy.Anchor = RootSlot.ForGroup(group.Id);
        _pending.Enqueue(new(session, () => CopyBound(copy), () => CompleteGroup(copy, step)));
    }

    private GroupCopy CopyGroupTree(SceneGroup group, IReadOnlyDictionary<SelectionId, SceneCreationResult> copies)
    {
        var copy = new GroupCopy
        {
            Name = group.Name,
            Hidden = group.Hidden,
            Paused = group.Paused,
            Night = group.Night,
        };
        foreach (var member in group.Members)
            if (copies.TryGetValue(member, out var result) && result.Handle is { } made)
                copy.Members.Add(made);
        foreach (var childId in group.Children)
            if (groups.Find(childId) is { } child)
                copy.Children.Add(CopyGroupTree(child, copies));
        return copy;
    }

    private void CompleteGroup(GroupCopy copy, SceneLifecyclePatch? step)
    {
        var made = groupSteps.Run("Duplicate group", () =>
        {
            var result = RealizeGroupCopy(copy);
            if (result == null) return null;
            if (copy.Parent is { } parentId && groups.Find(parentId) != null)
                groupSteps.Nest(result.Id, parentId, copy.Index);
            else if (copy.Anchor is { } anchor)
                groupSteps.MoveRoot(
                    RootSlot.ForGroup(result.Id), anchor, after: true);
            return result;
        }, step);
        if (made == null)
        {
            notices.Failed($"'{copy.Name}' could not be duplicated: nothing in it copied.");
        }
    }

    private bool CopyBound(GroupCopy copy)
    {
        foreach (var member in copy.Members)
            if (creation.Resolve(member) == null)
                return false;
        foreach (var child in copy.Children)
            if (!CopyBound(child))
                return false;
        return true;
    }

    private SceneGroup? RealizeGroupCopy(GroupCopy copy)
    {
        var ids = new List<SelectionId>();
        foreach (var member in copy.Members)
            if (creation.Resolve(member) is { } id)
                ids.Add(id);
        var children = new List<SceneGroup>();
        foreach (var child in copy.Children)
            if (RealizeGroupCopy(child) is { } made)
                children.Add(made);
        if (ids.Count + children.Count == 0)
            return null;
        var group = groupSteps.Create(
            EntityNames.Next(copy.Name, groups.All.Select(x => x.Name)), ids, allowThin: true);
        if (group == null)
            return null;
        foreach (var child in children)
            groupSteps.Nest(child.Id, group.Id);
        if (copy.Hidden)
            groupSteps.SetHidden(group, true);
        if (copy.Paused)
            groupSteps.SetPaused(group, true);
        if (copy.Night)
            groupSteps.SetNight(group, true);
        return group;
    }
}
