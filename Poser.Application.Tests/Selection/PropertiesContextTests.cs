using Poser.Application.Scene;
using Poser.Application.Selection;
using Poser.Domain.Identity;
using Poser.Domain.Scene;

namespace Poser.Application.Tests.Selection;

public sealed class PropertiesContextTests
{
    [Fact]
    public void Pinned_actor_follows_only_its_own_bones_and_rebinds_after_restore()
    {
        var first = ActorId.New();
        var second = ActorId.New();
        var scene = new SceneSession(new CurrentSelection());
        scene.Refresh(new SceneSnapshot(1, [Actor(first, "Actor 1"), Actor(second, "Actor 2")], [], [], []));
        scene.Selection.Select(SelectionId.ForActor(first));
        using var live = new PropertiesContext(scene);
        using var pinned = live.Pin();
        var head = SelectionId.ForBone(scene.Snapshot.FindActor(first)!.CharacterSkeleton!.Bones[0].Id);
        scene.Selection.Select(head);
        Assert.Equal(head, pinned.Selection.Primary);
        scene.Selection.Select(SelectionId.ForBone(scene.Snapshot.FindActor(second)!.CharacterSkeleton!.Bones[0].Id));
        Assert.Equal(SelectionId.ForActor(first), pinned.Selection.Primary);

        var point = SelectionId.ForGazeTarget(first, GazePart.Head);
        scene.Selection.Select(SelectionId.ForGazeTarget(first, GazePart.Eyes));
        scene.Selection.Toggle(point);
        Assert.Equal(point, Assert.Single(scene.Selection.Selected));
        scene.Refresh(scene.Snapshot with { Revision = 2, Props = [new(new(Guid.NewGuid(), 0), "Prop")] });
        Assert.Equal(point, scene.Selection.Primary);
        Assert.Equal(point, pinned.Selection.Primary);
        scene.Selection.ReconcileGaze(first, GazeTargetMode.Position, GazeTargetType.Eyes);
        Assert.Equal(SelectionId.ForActor(first), scene.Selection.Primary);
        scene.Selection.Select(point);
        scene.Refresh(new SceneSnapshot(3, [Actor(second, "Actor 2")], [], [], []));
        Assert.Null(scene.Selection.Primary);
        scene.Selection.Select(SelectionId.ForActor(second));
        Assert.False(pinned.IsAvailable);
        Assert.Equal(first, pinned.Selection.PrimaryActor);
        var restored = new ActorId(first.LogicalId, first.Generation + 1);
        scene.Refresh(new SceneSnapshot(4, [Actor(restored, "Actor 1"), Actor(second, "Actor 2")], [], [], []));
        Assert.True(pinned.IsAvailable);
        Assert.Equal(restored, pinned.Selection.PrimaryActor);
        Assert.Equal(second, scene.Selection.PrimaryActor);
    }

    private static ActorDescriptor Actor(ActorId actor, string name)
    {
        var skeleton = new SkeletonId(actor, PoseSlot.Character, 0);
        return new(actor, name, [new(skeleton,
        [
            new(new(skeleton, 0, 0, "j_kao"), "Head", null),
            new(new(skeleton, 0, 1, "j_ago"), "Jaw", null),
        ])]);
    }
}
