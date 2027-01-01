using Poser.Application.Lifecycle;
using Poser.Application.Scene;
using Poser.Application.Selection;
using Poser.Domain.Identity;
using Poser.Domain.Operations;
using Poser.Domain.Scene;

namespace Poser.Application.Tests.Scene;

public sealed class SceneSessionFloorTests
{
    [Fact]
    public void A_scene_rejects_an_older_generation_until_the_next_session()
    {
        var sessions = new Sessions { ActiveSessionGeneration = SessionGeneration.New() };
        var scene = new SceneSession(new CurrentSelection(), sessions);
        var prop = Guid.NewGuid();
        var current = SelectionId.ForProp(new PropId(prop, 3));

        Assert.True(scene.TryRefresh(Snapshot(1, prop, 1)).Accepted);
        Assert.True(scene.TryRefresh(Snapshot(2, prop, 3)).Accepted);
        Assert.Equal<SelectionId?>(current, scene.Resolve(SelectionId.ForProp(new PropId(prop, 1))));

        // A regressed candidate is refused whole: lookup and floor stay at 3.
        Assert.Equal(
            SceneRefreshOutcome.RejectedInvalidCandidate,
            scene.TryRefresh(Snapshot(3, prop, 2)).Outcome);
        Assert.Equal<SelectionId?>(current, scene.Resolve(SelectionId.ForProp(new PropId(prop, 2))));
        sessions.ActiveSessionGeneration = SessionGeneration.New();
        Assert.True(scene.TryRefresh(Snapshot(3, prop, 2)).StateChanged);
        Assert.Equal(new PropId(prop, 2), scene.Resolve(current)?.Prop);
    }

    private static SceneSnapshot Snapshot(ulong revision, Guid prop, uint generation) =>
        new(revision, [], [], [], [new PropDescriptor(new PropId(prop, generation), "Prop")]);

    private sealed class Sessions : ISessionGenerationSource
    {
        public SessionGeneration? ActiveSessionGeneration { get; set; }
    }
}
