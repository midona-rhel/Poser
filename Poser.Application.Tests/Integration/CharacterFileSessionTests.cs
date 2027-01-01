using NSubstitute;
using Poser.Application.Posing;
using Poser.Domain.Presentation;
using Poser.Domain.Transforms;
using Poser.Application.Integration;
using Poser.Application.Lifecycle;
using Poser.Application.Scene;
using Poser.Application.Transforms;
using Poser.Documents.Appearance;
using Poser.Domain.Identity;
using Poser.Domain.Integration;
using Poser.Domain.Operations;

namespace Poser.Application.Tests.Integration;

public sealed class CharacterFileSessionTests
{
    [Fact]
    public void Ready_spawn_uses_frozen_document_once_and_history_restores_its_exact_actor()
    {
        var f = new Fixture();
        var additions = new List<AppliedCharacterFile>();
        var handle = f.Control.Spawn("actor.chara", additions.Add).Handle;
        Assert.NotNull(handle);
        Assert.Null(f.Control.Advance());
        f.Files.Document = "changed on disk";
        f.Creation.Resolve(handle, requirePose: false).Returns(SelectionId.ForActor(f.Actor));
        Assert.Null(f.Control.Advance());
        Assert.Empty(f.Writes);
        Assert.False(f.History.CanUndo);
        Assert.Empty(additions);
        f.Creation.Resolve(handle, requirePose: true).Returns(SelectionId.ForActor(f.Actor));
        Assert.True(f.Control.Advance()!.Value.Success);
        Assert.Equal("chosen document", f.State);
        Assert.False(f.Control.Busy);
        Assert.Null(f.Control.Advance());
        Assert.Single(f.Writes);
        var step = Assert.IsType<JournalStep>(f.History.PeekUndo());
        Replay(step, true);
        Assert.Equal("original", f.State);
        Replay(step, false);
        Assert.Equal("chosen document", f.State);
        Assert.Equal(new AppliedCharacterFile("actor.chara", "chosen document"), Assert.Single(additions));
        Assert.All(f.Writes, actor => Assert.Equal(f.Actor, actor));
    }

    [Fact]
    public void Cancellation_session_change_and_timeout_never_apply_a_delayed_file()
    {
        var f = new Fixture();
        void QueueSpawn()
        {
            var handle = f.Control.Spawn("actor.chara", _ => Assert.Fail("Unexpected Library copy.")).Handle;
            Assert.NotNull(handle);
            Assert.True(f.Control.Busy);
            Assert.Null(f.Control.Progress);
        }

        QueueSpawn();
        Assert.Null(f.Control.Spawn("actor.mcdf").Handle);
        Assert.False(f.Control.Import(f.Actor, "actor.chara").Success);
        Assert.False(f.Control.Import(f.Actor, "actor.mcdf").Success);
        Assert.False(f.Control.Export(f.Actor, "actor.mcdf", "", true).Success);
        Assert.False(f.Control.Reset(f.Actor).Success);
        f.Control.Cancel();
        Assert.False(f.Control.Busy);
        f.Creation.Resolve(Arg.Any<SceneEntityHandle>(), true).Returns(SelectionId.ForActor(f.Actor));
        Assert.Null(f.Control.Advance());

        QueueSpawn();
        f.ActiveSessionGeneration = SessionGeneration.New();
        Assert.False(f.Control.Busy);
        Assert.Null(f.Control.Advance());
        f.Creation.Resolve(Arg.Any<SceneEntityHandle>(), true).Returns((SelectionId?)null);
        QueueSpawn();
        f.Clock.Seconds = 31;
        Assert.False(f.Control.Advance()!.Value.Success);
        Assert.False(f.Control.Busy);
        Assert.Null(f.Control.Advance());
        Assert.Empty(f.Writes);
        Assert.False(f.History.CanUndo);
    }

    private static void Replay(JournalStep step, bool undo)
    {
        Assert.True(undo ? step.Undo() : step.Redo());
        GestureResult? result = null;
        step.CompleteReplay!(undo, () => true, TestContext.Current.CancellationToken, r => result = r);
        Assert.True(result?.Success, result?.Detail);
    }

    private sealed class Fixture : ISessionGenerationSource, IActorStateSnapshots, IActorReplacements
    {
        // Nothing in these tests removes an actor.
        public Func<ActorId?> Track(ActorId actor) => () => actor;
        public SessionGeneration? ActiveSessionGeneration { get; set; } = SessionGeneration.New();
        public EditHistory History { get; } = new();
        public Files Files { get; } = new();
        public Clock Clock { get; } = new();
        public readonly ISceneCreation Creation = Substitute.For<ISceneCreation>();
        public readonly ActorId Actor = ActorId.New();
        public readonly List<ActorId> Writes = new();
        public string State = "original";
        public CharacterFileSession Control { get; }
        private readonly IntegrationSelectors _integration;
        public Fixture()
        {
            Creation.CreateActor(Arg.Any<ActorCreationRequest>()).Returns(_ =>
                new SceneCreationResult(new(ActiveSessionGeneration!.Value, SceneEntityKind.Actor)));
            var port = Substitute.For<IIntegrationRuntimeFake>();
            port.OnFrameworkThread(Arg.Any<Func<IntegrationResult>>()).Returns(call =>
                Task.FromResult(call.Arg<Func<IntegrationResult>>()()));
            port.ProbeGlamourerAccess(Actor).Returns(GlamourerAccess.Editable);
            port.GetGlamourerStateJson(Actor).Returns(_ => IntegrationValue<string>.Ok(State));
            port.CaptureGlamourerState(Actor).Returns(_ => IntegrationValue<string>.Ok(State));
            port.GetActorName(Actor).Returns(IntegrationValue<string>.Ok("Actor 1"));
            port.ApplyGlamourerStateJson(Arg.Any<ActorId>(), Arg.Any<string>()).Returns(call =>
            {
                Writes.Add(call.Arg<ActorId>());
                State = call.Arg<string>();
                return IntegrationResult.Ok();
            });
            var integration = new IntegrationGraph(port, null!, this);
            _integration = integration.Selectors;
            Control = new(integration.Selectors, integration.Mcdf, Files, new(History, this, new ValueJournal(History), this), Creation, this, new(new()), Clock);
        }
        public IntegrationValue<ActorStateSnapshot> Capture(ActorId actor) =>
            IntegrationValue<ActorStateSnapshot>.Ok(new(actor, ActiveSessionGeneration!.Value,
                new(actor.LogicalId, new object(), []),
                new(0, new(State, null, null, null, null), PresentationOverrides.None, null, null)));
        public void Restore(ActorStateSnapshot snapshot, Func<bool> current, CancellationToken cancellation,
            Action<GestureResult> completed)
        {
            var result = _integration.RestoreHistoryAndWait(snapshot.Actor, snapshot.Properties.Appearance, current, cancellation).GetAwaiter().GetResult();
            completed(result.Success ? GestureResult.Ok() : GestureResult.Fail(result.Detail!));
        }
        public void WaitForReset(ActorId actor, Func<bool> current, CancellationToken cancellation,
            Action<GestureResult> completed) => throw new NotSupportedException();
    }

    private sealed class Files : ICharacterAppearanceFiles
    {
        public string Document = "chosen document";
        public IntegrationValue<CharacterAppearance> Read(string path) =>
            IntegrationValue<CharacterAppearance>.Ok(new(Document, Document));
        public IntegrationValue<string> BuildRequest(string currentState, string characterFile) =>
            IntegrationValue<string>.Ok(characterFile);
    }

    private sealed class Clock : TimeProvider
    {
        public long Seconds;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
    }
}
