using NSubstitute;
using Dalamud.Plugin.Services;
using Poser.Application.Scene;
using Poser.Application.Selection;
using Poser.Application.Transforms;
using Poser.Application.World;
using Poser.Domain.Identity;
using Poser.Domain.Scene;
using Poser.Game.Journal;
using Poser.Game.Lighting;
using Poser.Game.Selection;
using Poser.Game.Entities;
using Poser.Game.Services;

namespace Poser.Game.Tests.Selection;

public sealed class SelectedEntityActionsTests
{
    [Fact]
    public async Task Refused_actor_removal_preserves_its_history_and_the_successful_light_removal()
    {
        var fixture = new Fixture();
        var actor = SelectionId.ForActor(fixture.Actor);
        var edit = new JournalStep("Actor edit", () => true, () => true)
            { AffectedEntities = new[] { actor } };
        fixture.History.Append(edit);
        fixture.Release.ReleaseCurrent(fixture.Id).Returns(_ =>
        {
            fixture.History.Append(
            new SceneLifecyclePatch("Release light", () => true, () => true)
                { AffectedEntities = new[] { fixture.Id } });
            return new WorldRelease(WorldCommandStatus.Applied);
        });
        fixture.Scene.Selection.Add(actor);
        var result = await fixture.Actions.Remove([actor, fixture.Id, fixture.Id]);
        Assert.Equal(1, result.AppliedCount);
        Assert.Equal(SelectionRemovalStatus.Refused, result.Items[0].Status);
        Assert.True(fixture.Scene.Selection.IsSelected(actor));
        Assert.False(fixture.Scene.Selection.IsSelected(fixture.Id));
        var removal = Assert.IsType<SceneLifecyclePatch>(fixture.History.PeekUndo());
        Assert.Equal(fixture.Id, Assert.Single(removal.ResolveAffectedEntities!()!));
        Assert.Same(edit, fixture.History.PeekUndo(actor));
        Assert.Null(fixture.History.PeekUndo(fixture.Id));
        fixture.History.CommitUndo(edit, actor);
        Assert.True(removal.Undo());
        fixture.History.CommitUndo(removal);
        Assert.Same(edit, fixture.History.PeekRedo(actor));
        Assert.Null(fixture.History.PeekRedo(fixture.Id));
        Assert.True(removal.Redo());
        fixture.History.CommitRedo(removal);
    }

    [Fact]
    public async Task Borrowed_light_reports_refusals_and_failures_without_deselecting()
    {
        foreach (var expected in new[] { SelectionRemovalStatus.Refused, SelectionRemovalStatus.Failed })
        {
            var fixture = new Fixture();
            fixture.Release.ReleaseCurrent(fixture.Id).Returns(_ =>
                expected == SelectionRemovalStatus.Failed ? throw new InvalidOperationException("Release failed")
                    : new WorldRelease(WorldCommandStatus.Refused));
            var result = await fixture.Actions.Remove([fixture.Id]);
            Assert.Equal(expected, Assert.Single(result.Items).Status);
            Assert.Equal(0, result.AppliedCount);
            fixture.Release.Received(1).ReleaseCurrent(fixture.Id);
            Assert.True(fixture.Scene.Selection.IsSelected(fixture.Id));
        }
    }

    [Fact]
    public void Refused_light_visibility_reports_detail_and_records_nothing()
    {
        var fixture = new Fixture();
        var earlier = new JournalStep("Earlier edit", () => true, () => true);
        fixture.History.Append(earlier);
        fixture.History.CommitUndo(earlier);

        var result = Assert.Single(fixture.Actions.SetVisibility([fixture.Id], visible: false).Items).Result;

        Assert.False(result.Success);
        Assert.Equal("The light refused.", result.Detail);
        Assert.False(fixture.History.CanUndo);
        Assert.Same(earlier, fixture.History.PeekRedo());
    }

    private sealed class Fixture
    {
        public readonly ActorId Actor = ActorId.New();
        public readonly LightId Light = LightId.New();
        public SelectionId Id => SelectionId.ForLight(Light);
        public readonly SceneSession Scene = new(new CurrentSelection());
        public readonly SceneGroups Groups = new();
        public readonly EditHistory History = new();
        public readonly IWorldBorrowing Release = Substitute.For<IWorldBorrowing>();
        public readonly SelectedEntityActions Actions;

        public Fixture()
        {
            Assert.True(Scene.TryRefresh(new SceneSnapshot(1, [new ActorDescriptor(Actor, "Actor 1", [])],
                [new LightDescriptor(Light, "Borrowed", LightKind.Point, Ownership: LightOwnership.World)],
                [], [])).Accepted);
            Scene.Selection.Select(Id);
            var light = Substitute.For<ILight>();
            light.IsValid.Returns(true);
            light.Ownership.Returns(LightOwnership.World);
            light.IsOn.Returns(true);
            light.When(x => x.IsOn = Arg.Any<bool>()).Do(_ => throw new InvalidOperationException("The light refused."));
            var bindings = Substitute.For<IEntityBindings>();
            var actor = Substitute.For<IActor>();
            var manager = Substitute.For<IActorManager>();
            manager.Actors.Returns(new[] { actor });
            bindings.Resolve(Actor).Returns(new BindingResult<IActor>(BindingStatus.Success, actor));
            var spawn = Substitute.For<IActorSpawnService>();
            spawn.RemovalRefusal(actor).Returns("This actor cannot be removed.");
            bindings.GetLightId(light).Returns(Light);
            bindings.Resolve(Light).Returns(new BindingResult<ILight>(BindingStatus.Success, light));
            var lighting = Substitute.For<ILightingService>();
            lighting.Lights.Returns(new[] { light });
            var framework = Substitute.For<IFramework>();
            framework.RunOnFrameworkThread(Arg.Any<Func<SelectionRemovalResult>>())
                .Returns(call => Task.FromResult(call.Arg<Func<SelectionRemovalResult>>()()));
            var lights = new LightControl(bindings, lighting, new ValueJournal(History), null!);
            Actions = new SelectedEntityActions(Scene, bindings, null!, null!, lights, null!, manager, spawn,
                null!, lighting, null!, null!, null!, null!, Release, Groups, framework, History);
        }
    }
}
