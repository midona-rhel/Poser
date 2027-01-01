using Poser.Game.Scene;
using Poser.Application.Scene;
using Poser.Application.Selection;
using Poser.Domain.Identity;
using Poser.Domain.Scene;

namespace Poser.Game.Tests.Scene;

public class CoalescedRefreshTests
{
    [Fact]
    public void FollowUpSeesReplacementAndIdenticalCandidatesDoNotChurnRevision()
    {
        var queue = new CoalescedRefresh();
        var scene = new SceneSession(new CurrentSelection());
        var lineage = Guid.NewGuid();
        void Refresh(uint generation)
        {
            Assert.True(queue.TryTake());
            var candidate = new SceneSnapshot(0,
                [new ActorDescriptor(new ActorId(lineage, generation), "Actor 1", [])], [], [], []);
            Assert.True(scene.TryRefresh(SceneRefreshAndCleanup.CreateAdmissionCandidate(candidate, scene.Snapshot)).Accepted);
        }

        queue.Request();
        queue.Request();
        Refresh(1);
        Assert.False(queue.TryTake());
        queue.Request();
        Refresh(2);
        ulong revision = scene.Snapshot.Revision;
        queue.Request();
        Refresh(2);
        Assert.Equal(revision, scene.Snapshot.Revision);
        Assert.Equal(2u, scene.Snapshot.Actors[0].Id.Generation);
        queue.Request();
        queue.Cancel();
        Assert.False(queue.TryTake());
        queue.Stop();
        queue.Request();
        Assert.False(queue.TryTake());
    }

    [Fact]
    public void Teardown_reports_a_failing_reset_in_order_and_still_runs_every_later_step()
    {
        var ran = new List<string>();
        var reported = new List<string>();
        Func<string?> Step(string name, string? failure = null) => () =>
        {
            ran.Add(name);
            return failure;
        };

        var failures = SceneRefreshAndCleanup.ResetOwnedStateForLifecycle(
            "GPose exited.",
            reason => { ran.Add("face:" + reason); return null; },
            Step("animation", "scene: physics unpatch refused"),
            () => throw new InvalidOperationException("presentation threw"),
            Step("model"),
            Step("integration", "actor: Glamourer unlock refused"),
            Step("groups"),
            reported.Add);

        Assert.Equal(new[] { "face:GPose exited.", "animation", "model", "integration", "groups" }, ran);
        Assert.Equal(new[]
        {
            "Animation: scene: physics unpatch refused",
            "Presentation: presentation threw",
            "Appearance: actor: Glamourer unlock refused",
        }, failures);
        Assert.Equal(string.Join(" | ", failures), Assert.Single(reported));
    }
}
