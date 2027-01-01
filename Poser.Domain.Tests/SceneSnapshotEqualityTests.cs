using Poser.Domain.Companions;
using Poser.Domain.Identity;
using Poser.Domain.Presentation;
using Poser.Domain.Scene;

namespace Poser.Domain.Tests;

public sealed class SceneSnapshotEqualityTests
{
    private static readonly ActorId ActorA = new(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"), 0);
    private static readonly ActorId ActorB = new(Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"), 0);
    private static readonly SkeletonId Skeleton = new(ActorA, PoseSlot.Character, 0);
    private static readonly BoneId Root = new(Skeleton, 0, 0, "n_root");
    private static readonly BoneId Hand = new(Skeleton, 0, 5, "j_hand_l");
    private static readonly LightId Light = new(Guid.Parse("11111111-1111-1111-1111-111111111111"), 0);
    private static readonly CameraId Camera = new(Guid.Parse("22222222-2222-2222-2222-222222222222"), 0);
    private static readonly PropId Prop = new(Guid.Parse("33333333-3333-3333-3333-333333333333"), 0);
    private static readonly WorldObjectId WorldObject = new(Guid.Parse("44444444-4444-4444-4444-444444444444"), 0);
    private static readonly OverlayId Overlay = new(Guid.Parse("55555555-5555-5555-5555-555555555555"), 0);

    // Built fresh on every call, so two calls share no list instance.
    private static SceneSnapshot Baseline() => new(
        7,
        [new ActorDescriptor(
            ActorA,
            "Actor 1",
            [new SkeletonDescriptor(
                Skeleton,
                [
                    new BoneDescriptor(Root, "Root", null),
                    new BoneDescriptor(Hand, "Hand", Root),
                ])],
            OwnerActor: ActorB,
            AttachmentKind: CompanionKind.Companion)],
        [new LightDescriptor(Light, "Light", LightKind.Point)],
        [new CameraDescriptor(Camera, "Camera", CameraKind.Free)],
        [new PropDescriptor(Prop, "Prop")],
        [new OverlayDescriptor(Overlay, "Overlay", OverlayNodeKind.Talk)],
        [new WorldObjectDescriptor(WorldObject, "Tree", "bg/tree.sgb")]);

    private static SceneSnapshot Actor(SceneSnapshot s, Func<ActorDescriptor, ActorDescriptor> edit) =>
        s with { Actors = [edit(s.Actors[0])] };

    private static SceneSnapshot World(SceneSnapshot s, Func<WorldObjectDescriptor, WorldObjectDescriptor> edit) =>
        s with { WorldObjects = [edit(s.WorldObjects[0])] };

    [Fact]
    public void Scene_refresh_distinguishes_changes_from_new_lists_with_the_same_contents()
    {
        var scene = Baseline();
        Assert.True(scene.ContentEquals(Baseline()));
        Assert.False(scene.ContentEquals(Actor(scene, actor => actor with { IsAdopted = true })));
        Assert.False(scene.ContentEquals(World(scene, world => world with { VfxPaused = true })));
        Assert.False(scene.ContentEquals(World(scene, world => world with { Name = "TREE" })));
    }
}
