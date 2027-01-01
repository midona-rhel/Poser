using System;
using Poser.Domain.Identity;
using Poser.Application.Settings;

namespace Poser.Application.Tests.Settings;

public sealed class ActorNicknameLifetimeTests
{
    [Fact]
    public void NicknameSurvivesSameSessionRebindingButNotNextSessionSlotReuse()
    {
        using var file = new Files.StoreFixture();
        using var names = new ConfigurationService(new Documents.Config.ConfigurationFileStore(file.Path));
        var original = new ActorId(Guid.NewGuid(), 0);
        var restored = new ActorId(original.LogicalId, 1);
        names.SetNickname(original.LogicalId, "My duplicate");
        Assert.Equal("My duplicate", names.GetDisplayName(restored.LogicalId, "Native (202)"));

        names.ResetSessionNames();
        names.ResetSessionNames();
        var unrelated = new ActorId(original.LogicalId, 2);
        Assert.Null(names.GetNickname(unrelated.LogicalId));
        Assert.Equal("Different player", names.GetDisplayName(unrelated.LogicalId, "Different player (202)"));
        names.SetNickname(unrelated.LogicalId, "New nickname");
        Assert.Equal("New nickname", names.GetDisplayName(unrelated.LogicalId, "Different player (202)"));
    }
}
