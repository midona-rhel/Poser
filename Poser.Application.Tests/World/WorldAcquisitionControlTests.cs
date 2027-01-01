using NSubstitute;
using Poser.Application.Lifecycle;
using Poser.Application.Selection;
using Poser.Application.World;
using Poser.Domain.Identity;
using Poser.Domain.Operations;

namespace Poser.Application.Tests.World;

public sealed class WorldAcquisitionControlTests
{
    [Fact]
    public void Completion_never_enters_a_replacement_session()
    {
        var service = Substitute.For<IWorldBorrowing>();
        var completion = new TaskCompletionSource<WorldAcquisition>();
        service.Acquire(Arg.Any<WorldCandidateId>()).Returns(completion.Task);
        var sessions = Substitute.For<ISessionGenerationSource>();
        sessions.ActiveSessionGeneration.Returns(SessionGeneration.New());
        var selection = new CurrentSelection();
        var failures = new Fixtures.NoticeLog();
        var control = new WorldAcquisitionControl(service, sessions, selection, failures);
        var target = SelectionId.ForActor(ActorId.New());
        control.Acquire(new(Guid.NewGuid()));
        sessions.ActiveSessionGeneration.Returns(SessionGeneration.New());
        completion.SetResult(new(WorldCommandStatus.Applied, target));
        control.Tick();
        Assert.Null(selection.Primary);
        Assert.Empty(failures);
    }
}
