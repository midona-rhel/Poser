using NSubstitute;
using Poser.Game.Core;
using Poser.Application.Presentation;
using Poser.Application.Transforms;
using Poser.Domain.Identity;
using Poser.Domain.Presentation;
using Poser.Game.Overlays;
using Poser.Game.Services;

namespace Poser.Game.Tests.Overlays;

public sealed class OverlayControlTests
{
    [Fact]
    public void Refused_or_stale_overlay_write_returns_failure_and_appends_nothing()
    {
        var id = OverlayId.New();
        var history = new EditHistory();
        var earlier = new JournalStep("Earlier edit", () => true, () => true);
        history.Append(earlier);
        history.CommitUndo(earlier);
        var drawer = Substitute.For<IOverlayNodeDrawer>();
        var notices = Substitute.For<IUserNotices>();
        using var overlays = new OverlayNodeService(drawer, new EventBus(null!), Substitute.For<Dalamud.Plugin.Services.IPluginLog>(), notices);
        var node = new OverlayNodeHandle(overlays, 1, new object(), new OverlayNodeState());
        var bindings = Substitute.For<IEntityBindings>();
        bindings.Resolve(id).Returns(new BindingResult<IOverlayNode>(BindingStatus.Success, node));
        var resolver = Substitute.For<IEntityHistoryResolver<IOverlayNode>>();
        resolver.Resolve(node).Returns(node);
        var control = new OverlayControl(bindings, new ValueJournal(history), overlays, resolver);

        var refused = control.EditCollider(id, c => c with { Enabled = false });
        bindings.Resolve(id).Returns(new BindingResult<IOverlayNode>(BindingStatus.StaleTarget));
        var stale = control.Set(id, OverlayProperties.Text, "Hello");

        Assert.Equal((false, "The collider is no longer available."), (refused.Success, refused.Detail));
        Assert.Equal((false, "The overlay is no longer available."), (stale.Success, stale.Detail));
        Assert.Equal(string.Empty, node.Text);
        Assert.False(history.CanUndo);
        Assert.Same(earlier, history.PeekRedo());

        bindings.Resolve(id).Returns(new BindingResult<IOverlayNode>(BindingStatus.Success, node));
        drawer.When(d => d.Apply(Arg.Any<object>(), Arg.Any<OverlayNodeState>())).Do(_ => throw new InvalidOperationException());
        Assert.True(control.Set(id, OverlayProperties.Text, "Updated").Success);
        Assert.Equal("Updated", node.Text);
        notices.Received(1).Note(Arg.Any<string>());
    }
}
