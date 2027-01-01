using NSubstitute;
using Dalamud.Plugin.Services;
using Poser.Domain.Identity;
using Poser.Game.Bindings;
using Poser.Game.Services;

namespace Poser.Game.Tests.Bindings;

public sealed class StableBindingThreadTests
{
    [Fact]
    public void Actor_and_light_resolution_stop_before_game_access_off_the_framework_thread()
    {
        var framework = Substitute.For<IFramework>();
        framework.IsInFrameworkUpdateThread.Returns(false);
        var registry = new StableBindingRegistry(
            null!, null!, null!, null!, null!, null!, null!, null!, framework, null!);
        Assert.Equal(BindingStatus.WrongThread, registry.Resolve(ActorId.New()).Status);
        Assert.Equal(BindingStatus.WrongThread, registry.Resolve(LightId.New()).Status);
    }
}
