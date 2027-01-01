using System;
using Poser.Domain.Identity;
using Poser.Domain.Scene;

namespace Poser.UI;

public partial class MainWindow
{
    private bool ResolveExactActor(ActorId actorId) => _actorControl.Read(actorId) != null;

    private ActorDescriptor? ResolveActorDescriptor(ActorId actorId) =>
        ResolveExactActor(actorId)
            ? _scene.Snapshot.FindActor(actorId)
            : null;

    /// <summary>The selection's actor, if any — the recenter button's
    /// target.</summary>
    private SelectionId? SelectedActorRef()
    {
        foreach (var id in _selection.Selected)
            if (id is { Kind: SceneEntityKind.Actor })
                return id;
        return null;
    }

    /// <summary>Whether the current selection is empty or every selected
    /// entity has <paramref name="parent"/> as its group (null = root).</summary>
    private bool SelectionParentIs(Guid? parent)
    {
        foreach (var selected in _selection.Selected)
            if (_groups.GroupOf(selected)?.Id != parent)
                return false;
        return true;
    }
}
