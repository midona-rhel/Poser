using Dalamud.Plugin.Services;
using NSubstitute;
using Poser.Domain.Identity;
using Poser.Domain.Posing;
using Poser.Game.Posing;
using Poser.Game.Entities;
using Poser.Game.Services;

namespace Poser.Game.Tests.Posing;

public sealed class PoseExportCaptureTests
{
    [Fact]
    public void Only_complete_refreshes_of_the_original_slots_write_once_per_export()
    {
        var framework = Substitute.For<IFramework>();
        framework.IsInFrameworkUpdateThread.Returns(true);
        var scheduled = new Queue<Action>();
        framework.RunOnTick(Arg.Any<Action>(), delayTicks: Arg.Any<int>()).Returns(call =>
        {
            scheduled.Enqueue(call.Arg<Action>());
            return Task.CompletedTask;
        });
        var log = Substitute.For<IPluginLog>();
        var scheduler = new TransitiveActionScheduler(log);
        var posing = Substitute.For<IBonePosingService>();
        posing.When(x => x.RegisterTransitiveAction(Arg.Any<ISkeleton>(), null, Arg.Any<Action<bool>>()))
            .Do(call => scheduler.Register(call.Arg<ISkeleton>(), null, call.Arg<Action<bool>>(), false));
        using var capture = new PoseExportCapture(framework, posing, log);
        var body = Slot(PoseSlot.Character);
        var weapon = Slot(PoseSlot.MainHand);
        var results = new List<bool>();
        int writes = 0;
        void Begin() => Assert.True(capture.Begin([body, weapon], _ => { writes++; return true; }, results.Add).Success);
        void Apply(ISkeleton slot) => scheduler.Begin(SkeletonKey.Of(slot), slot)!.Executed = true;

        Begin();
        var timeout = scheduled.Dequeue();
        timeout();
        scheduler.Advance();
        scheduler.Advance();
        Assert.False(scheduler.Contains(SkeletonKey.Of(body)));
        Assert.False(capture.IsPending);

        foreach (var change in new[] { "missing", "replacement", "rebuilt", "fault" })
        {
            Begin();
            Apply(body);
            if (change != "missing")
                Apply(change == "replacement" ? Slot(PoseSlot.MainHand) : weapon);
            scheduler.EndTransitiveActions(change != "fault");
            if (change == "rebuilt") weapon.BuildRevision.Returns(2L);
            scheduled.Last()();
            Assert.False(capture.IsPending);
        }
        Assert.Equal(0, writes);
        Assert.Equal(5, results.Count);
        Assert.All(results, result => Assert.False(result));

        Begin();
        Begin();
        timeout();
        Assert.True(capture.IsPending);
        Apply(body);
        bool? late = null;
        scheduler.Register(body, null, ran => late = ran, false);
        Apply(weapon);
        scheduler.EndTransitiveActions(true);
        foreach (var callback in scheduled.Reverse()) callback();
        Assert.False(late);
        Assert.Equal(2, writes);
        Assert.Equal(new[] { true, true }, results.Skip(5));
        Assert.False(capture.IsPending);
    }

    private static ISkeleton Slot(PoseSlot slot)
    {
        var skeleton = Substitute.For<ISkeleton>();
        skeleton.Actor.Id.Returns(new EntityId("Actor 1"));
        skeleton.Slot.Returns(slot);
        skeleton.IsValid.Returns(true);
        return skeleton;
    }
}
