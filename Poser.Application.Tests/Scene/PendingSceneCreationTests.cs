using NSubstitute;
using Poser.Application.Animation;
using Poser.Application.Lifecycle;
using Poser.Application.Posing;
using Poser.Application.Scene;
using Poser.Application.Selection;
using Poser.Domain.Identity;
using Poser.Domain.Operations;
using Poser.Domain.Posing;
using Poser.Documents.Files;

namespace Poser.Application.Tests.Scene;

public sealed class PendingSceneCreationTests
{
    [Fact]
    public void Session_exit_discards_pending_work_even_if_the_old_receipt_resolves_later()
    {
        var sessions = Substitute.For<ISessionGenerationSource>();
        var creation = Substitute.For<ISceneCreation>();
        var imports = Substitute.For<IPoseImportCommands>();
        var selection = new CurrentSelection();
        var groups = new SceneGroups();
        var history = new Poser.Application.Transforms.EditHistory();
        var pending = new PendingSceneCreation(creation, sessions, selection, imports,
            Substitute.For<IAnimationPlayback>(), groups, new(groups, history, new(history)), history, new Fixtures.NoticeLog());
        var handle = new SceneEntityHandle(SessionGeneration.New(), SceneEntityKind.Actor);
        sessions.ActiveSessionGeneration.Returns(handle.Session);
        pending.ApplyPoseWhenReady(handle, new PoseFile(), new(), "Import");
        sessions.ActiveSessionGeneration.Returns((SessionGeneration?)null);
        pending.Tick();
        sessions.ActiveSessionGeneration.Returns(SessionGeneration.New());
        creation.Resolve(handle, true).Returns(SelectionId.ForActor(ActorId.New()));
        pending.Tick();
        Assert.Null(selection.Primary);
        imports.DidNotReceiveWithAnyArgs().ImportPose(default, (PoseFile)null!, null!, "");
    }
}
