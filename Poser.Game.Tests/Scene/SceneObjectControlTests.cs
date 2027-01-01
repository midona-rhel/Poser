using NSubstitute;
using Poser.Domain;
using Dalamud.Plugin.Services;
using Poser.Application.Presentation;
using Poser.Application.Transforms;
using Poser.Domain.Identity;
using Poser.Domain.Scene;
using Poser.Game.Scene;
using Poser.Game.Services;

namespace Poser.Game.Tests.Scene;

public sealed class SceneObjectControlTests
{
    [Fact]
    public void Model_edit_uses_existing_history_and_readings_are_detached()
    {
        var id = new PropId(Guid.NewGuid(), 0);
        var model = new PropModel("Test", 1, 1, 1, "");
        var original = model;
        var prop = Substitute.For<IPropHandle>();
        prop.IsValid.Returns(true);
        prop.Model.Returns(_ => model);
        bool refuse = true;
        prop.Respawn(Arg.Any<PropModel>(), out Arg.Any<string?>()).Returns(call =>
        {
            call[1] = refuse ? "Creation failed." : "Previous model release unconfirmed.";
            if (!refuse) model = call.Arg<PropModel>();
            return !refuse;
        });
        var bindings = Substitute.For<IEntityBindings>();
        bindings.Resolve(id).Returns(new BindingResult<IPropHandle>(BindingStatus.Success, prop));
        var history = new EditHistory();
        var control = Control(bindings, history);
        var reading = control.Read(id)!;
        var edited = model with { AnimationVariant = 3, Stain0 = 12 };
        Assert.False(control.SetModel(id, edited).Success);
        Assert.False(history.CanUndo);
        refuse = false;
        Assert.Equal(new Outcome(true, "Previous model release unconfirmed."), control.SetModel(id, edited));
        Assert.Equal(edited, model);
        Assert.Equal(original, reading.Model);
        var entry = Assert.IsType<JournalStep>(history.PeekUndo());
        Assert.True(entry.Undo());
        Assert.Equal(original, model);
        Assert.True(entry.Redo());
        Assert.Equal(edited, model);
    }

    [Fact]
    public void Pausing_an_effect_adds_no_undo_step_and_fails_once_the_object_is_gone()
    {
        var id = WorldObjectId.New();
        var effect = Substitute.For<IWorldObject>();
        effect.IsValid.Returns(true);
        var bindings = Substitute.For<IEntityBindings>();
        bindings.Resolve(id).Returns(new BindingResult<IWorldObject>(BindingStatus.Success, effect));
        var history = new EditHistory();
        var control = Control(bindings, history);

        Assert.True(control.Set(id, WorldObjectProperties.VfxPaused, true).Success);
        Assert.True(effect.VfxPaused);
        Assert.False(history.CanUndo);

        bindings.Resolve(id).Returns(new BindingResult<IWorldObject>(BindingStatus.StaleTarget));
        var stale = control.Set(id, WorldObjectProperties.VfxPaused, false);
        Assert.Equal((false, "The object is no longer available."), (stale.Success, stale.Detail));
        Assert.True(effect.VfxPaused);
        Assert.False(history.CanUndo);
    }

    [Fact]
    public async Task World_object_model_replacement_is_one_undoable_step()
    {
        var id = WorldObjectId.New();
        string path = "bgcommon/old.sgb";
        bool refuse = false;
        var world = Substitute.For<IWorldObject>();
        world.IsValid.Returns(true);
        world.Path.Returns(_ => path);
        world.Respawn(Arg.Any<string>(), Arg.Any<Func<bool>?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            if (refuse) return Task.FromResult(Outcome.Fail("The game did not take it."));
            path = call.Arg<string>();
            return Task.FromResult(Outcome.Ok());
        });
        var bindings = Substitute.For<IEntityBindings>();
        bindings.Resolve(id).Returns(new BindingResult<IWorldObject>(BindingStatus.Success, world));
        var history = new EditHistory();
        var control = Control(bindings, history);

        Assert.True((await control.Respawn(id, "bgcommon/new.sgb")).Success);
        var step = Assert.IsType<JournalStep>(history.PeekUndo());
        Poser.Domain.Transforms.GestureResult? done = null;
        step.CompleteReplay!(true, () => true, CancellationToken.None, result => done = result);
        Assert.True(done?.Success);
        Assert.Equal("bgcommon/old.sgb", path);
        step.CompleteReplay!(false, () => true, CancellationToken.None, result => done = result);
        Assert.Equal("bgcommon/new.sgb", path);

        // A refused or same-path replacement records nothing.
        refuse = true;
        Assert.False((await control.Respawn(id, "bgcommon/other.sgb")).Success);
        refuse = false;
        Assert.True((await control.Respawn(id, "bgcommon/new.sgb")).Success);
        Assert.Same(step, history.PeekUndo());
    }

    [Fact]
    public async Task Model_replay_forwards_validity_and_completes_when_respawn_faults()
    {
        var id = WorldObjectId.New();
        var pending = new TaskCompletionSource<Outcome>();
        var world = Substitute.For<IWorldObject>();
        world.IsValid.Returns(true);
        string path = "old";
        world.Path.Returns(_ => path);
        world.Respawn("new").Returns(call =>
        {
            path = call.Arg<string>();
            return Task.FromResult(Outcome.Ok());
        });
        world.Respawn("old", Arg.Any<Func<bool>?>(), Arg.Any<CancellationToken>()).Returns(pending.Task);
        var bindings = Substitute.For<IEntityBindings>();
        bindings.Resolve(id).Returns(new BindingResult<IWorldObject>(BindingStatus.Success, world));
        var history = new EditHistory();
        var control = Control(bindings, history);
        await control.Respawn(id, "new");
        using var cancellation = new CancellationTokenSource();
        Func<bool> current = () => !cancellation.IsCancellationRequested;
        var completed = new TaskCompletionSource<Poser.Domain.Transforms.GestureResult>();
        Assert.IsType<JournalStep>(history.PeekUndo()).CompleteReplay!(true, current, cancellation.Token,
            result => completed.SetResult(result));
        _ = world.Received().Respawn("old", current, cancellation.Token);
        cancellation.Cancel();
        pending.SetException(new InvalidOperationException("test failure"));
        var result = await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(result.Success);
        Assert.Equal("test failure", result.Detail);
    }

    private static SceneObjectControl Control(IEntityBindings bindings, EditHistory history)
    {
        var framework = Substitute.For<IFramework>();
        framework.IsInFrameworkUpdateThread.Returns(true);
        return new(bindings, new ValueJournal(history), new SameEntity<IPropHandle>(), new SameEntity<IWorldObject>(),
            history, framework);
    }

    private sealed class SameEntity<TEntity> : IEntityHistoryResolver<TEntity> where TEntity : class
    {
        public TEntity? Resolve(TEntity original) => original;
    }
}
