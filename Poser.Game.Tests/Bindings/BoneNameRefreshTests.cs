using NSubstitute;
using Dalamud.Plugin.Services;
using Poser.Application.Events;
using Poser.Application.Scene;
using Poser.Application.Selection;
using Poser.Application.Settings;
using Poser.Documents.Config;
using Poser.Domain.Identity;
using Poser.Domain.Scene;
using Poser.Game.Bindings;
using Poser.Game.Entities;
using Poser.Game.Overlays;
using Poser.Game.Scene;
using Poser.Game.Services;
using Poser.Game.WorldObjects;

namespace Poser.Game.Tests.Bindings;

public sealed class BoneNameRefreshTests
{
    [Fact]
    public void Naming_changes_invalidate_idle_discovery_without_walking_bones()
    {
        using var store = new Poser.Application.Tests.Files.StoreFixture("config.json");
        using var config = new ConfigurationService(new ConfigurationFileStore(store.Path));
        var registry = Registry(config, () => throw new InvalidOperationException("Idle poll walked bones"));
        var before = registry.IdleSignature();
        Assert.True(StableBindingRegistry.SameIdleSignature(before, registry.IdleSignature()));

        config.Config.Skeleton.ShowFriendlyBoneNames = false;
        var raw = registry.IdleSignature();
        Assert.False(StableBindingRegistry.SameIdleSignature(before, raw));
        Assert.True(StableBindingRegistry.SameIdleSignature(raw, registry.IdleSignature()));

        Assert.True(config.Reset(ConfigResetScope.Skeleton));
        Assert.True(StableBindingRegistry.SameIdleSignature(before, registry.IdleSignature()));
        config.Config.UndoDepth++;
        Assert.True(StableBindingRegistry.SameIdleSignature(before, registry.IdleSignature()));
    }

    [Fact]
    public void Refreshed_names_keep_exact_bone_identity_and_selection()
    {
        using var store = new Poser.Application.Tests.Files.StoreFixture("config.json");
        using var config = new ConfigurationService(new ConfigurationFileStore(store.Path));
        var bone = Substitute.For<IBone>();
        bone.Name.Returns(_ => config.Config.Skeleton.ShowFriendlyBoneNames ? "Head" : "j_kao");
        bone.BoneName.Returns("j_kao");
        bone.ParentBone.Returns((IBone?)null);
        var registry = Registry(config, () => new[] { bone });
        var selection = new CurrentSelection();
        var scene = new SceneSession(selection);
        BoneDescriptor Publish()
        {
            var candidate = registry.RefreshCandidate();
            Assert.True(scene.TryRefresh(SceneRefreshAndCleanup.CreateAdmissionCandidate(
                candidate.Snapshot, scene.Snapshot)).Accepted);
            registry.CommitCandidate(candidate, scene.Snapshot);
            return Assert.Single(Assert.Single(Assert.Single(scene.Snapshot.Actors).Skeletons).Bones);
        }
        var friendly = Publish();
        selection.Select(SelectionId.ForBone(friendly.Id));
        var revision = scene.Snapshot.Revision;
        config.Config.Skeleton.ShowFriendlyBoneNames = false;
        var raw = Publish();
        Assert.Equal("Head", friendly.DisplayName);
        Assert.Equal("j_kao", raw.DisplayName);
        Assert.Equal(friendly.Id, raw.Id);
        Assert.True(selection.IsSelected(SelectionId.ForBone(friendly.Id)));
        Assert.Equal(revision + 1, scene.Snapshot.Revision);
        Assert.Equal(raw, Publish());
        Assert.Equal(revision + 1, scene.Snapshot.Revision);
    }

    private static StableBindingRegistry Registry(ConfigurationService config, Func<IReadOnlyList<IBone>> bones)
    {
        var actor = Substitute.For<IActor>();
        actor.Id.Returns(new EntityId("actor"));
        actor.Name.Returns("Actor 1");
        actor.IsPlayer.Returns(true);
        var actors = Substitute.For<IActorManager>();
        actors.Actors.Returns([actor]);
        actors.IsAvailable(actor).Returns(true);
        actors.IsLocalPlayer(actor).Returns(true);
        var skeleton = Substitute.For<ISkeleton>();
        skeleton.Slot.Returns(PoseSlot.Character);
        skeleton.IsValid.Returns(true);
        skeleton.BuildRevision.Returns(1L);
        skeleton.Bones.Returns(_ => bones());
        var skeletons = Substitute.For<ISkeletonService>();
        skeletons.GetSkeletons(actor).Returns([skeleton]);
        var framework = Substitute.For<IFramework>();
        framework.IsInFrameworkUpdateThread.Returns(true);
        var events = Substitute.For<IEventBus>();
        return new StableBindingRegistry(actors, skeletons, Substitute.For<IActorSpawnService>(),
            Substitute.For<ILightingService>(), Substitute.For<IVirtualCameraService>(),
            new PropSpawnService(null!, events, null!),
            new OverlayNodeService(Substitute.For<IOverlayNodeDrawer>(), events, null!, null!),
            new WorldObjectService(null!, events, null!), framework, config);
    }
}
