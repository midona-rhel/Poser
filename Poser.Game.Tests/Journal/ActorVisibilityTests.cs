using NSubstitute;
using Poser.Application.Posing;
using Poser.Application.Transforms;
using Poser.Domain.Identity;
using Poser.Game.Entities;
using Poser.Game.Presentation;
using Poser.Game.Services;

namespace Poser.Game.Tests.Journal;

public sealed class ActorVisibilityTests
{
    [Fact]
    public void Refusing_to_show_an_actor_keeps_the_hide_step_and_undo_uses_the_current_actor()
    {
        var id = ActorId.New();
        var history = new EditHistory();
        var bindings = Substitute.For<IEntityBindings>();
        var spawn = Substitute.For<IActorSpawnService>();
        var replacements = Substitute.For<IActorReplacements>();
        replacements.Track(id).Returns(() => id);
        var values = new ActorValueSession(new ValueJournal(history), null!, bindings, spawn, replacements);
        var actor = Substitute.For<IActor>();
        bindings.Resolve(id).Returns(new BindingResult<IActor>(BindingStatus.Success, actor));
        var visible = true;
        spawn.IsVisible(Arg.Any<IActor>()).Returns(_ => visible);
        spawn.When(x => x.SetVisibility(actor, false)).Do(_ => visible = false);

        Assert.True(values.SetVisibility(id, false).Success);
        var hide = Assert.IsType<JournalStep>(history.PeekUndo());
        var refused = values.SetVisibility(id, true);
        spawn.Received().SetVisibility(actor, true);
        Assert.False(refused.Success);
        Assert.Contains("refused", refused.Detail!, StringComparison.OrdinalIgnoreCase);
        Assert.Same(hide, history.PeekUndo());

        var current = Substitute.For<IActor>();
        bindings.Resolve(id).Returns(new BindingResult<IActor>(BindingStatus.Success, current));
        spawn.When(x => x.SetVisibility(current, true)).Do(_ => visible = true);
        Assert.True(hide.Undo());
        spawn.Received().SetVisibility(current, true);
        Assert.True(visible);
    }
}
