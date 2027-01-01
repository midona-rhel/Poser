using System.Numerics;
using NSubstitute;
using Poser.Domain.Scene;
using Poser.Application.Transforms;
using Poser.Domain.Identity;
using Poser.Game.Cameras;
using Poser.Application.Presentation;
using Poser.Game.Entities;
using Poser.Game.Services;

namespace Poser.Game.Tests.Cameras;

public sealed class CameraControlTests
{
    [Fact]
    public void Portrait_undo_restores_both_the_mode_and_the_authored_roll()
    {
        using var f = new Fixture();
        f.Camera.Roll = .4f;
        Assert.True(f.Control.SetPortrait(f.Id, true).Success);
        Assert.True(f.Camera.IsPortraitMode);
        Assert.Equal(.4f + MathF.PI / 2, f.Camera.Roll);
        var step = Assert.IsType<JournalStep>(f.History.PeekUndo());
        Assert.True(step.Undo());
        Assert.False(f.Camera.IsPortraitMode);
        Assert.Equal(.4f, f.Camera.Roll);
        Assert.True(step.Redo());
        Assert.True(f.Camera.IsPortraitMode);
        Assert.Equal(.4f + MathF.PI / 2, f.Camera.Roll);
    }

    [Fact]
    public void A_locked_camera_refuses_and_journals_nothing_but_still_switches_live()
    {
        using var f = new Fixture();
        f.Camera.IsLocked = true;
        var refused = f.Control.Set(f.Id, CameraProperties.Position, Vector3.One);
        Assert.Equal((false, "Unlock the camera first."), (refused.Success, refused.Detail));
        Assert.False(f.Control.SetPortrait(f.Id, true).Success);
        Assert.False(f.Control.ResetPosition(f.Id).Success);
        Assert.Equal(Vector3.Zero, f.Camera.Position);
        Assert.False(f.History.CanUndo);
        Assert.True(f.Control.SetLive(f.Id, true).Success);
        Assert.Same(f.Camera, f.Live);
        Assert.True(f.Control.SetLive(f.Id, false).Success);
        Assert.Same(f.Main, f.Live);
    }

    [Fact]
    public void Follow_and_tracking_edits_use_existing_history_and_respect_camera_lock()
    {
        using var f = new Fixture();
        Assert.True(f.Targets.Follow(f.Id, f.ActorId, "Actor 1").Success);
        Assert.Equal(f.ActorId, f.Camera.TargetActorId);
        var step = Assert.IsType<JournalStep>(f.History.PeekUndo());
        Assert.True(step.Undo());
        Assert.Null(f.Camera.TargetActorId);
        Assert.True(step.Redo());
        Assert.Equal(f.ActorId, f.Camera.TargetActorId);

        Assert.True(f.Targets.SetTrackingMode(f.Id, CameraTrackingMode.Pan).Success);
        step = Assert.IsType<JournalStep>(f.History.PeekUndo());
        Assert.True(step.Undo());
        Assert.Equal(CameraTrackingMode.None, f.Camera.TrackingMode);
        Assert.True(step.Redo());
        Assert.Equal(CameraTrackingMode.Pan, f.Camera.TrackingMode);
        Assert.False(f.Targets.Recenter(f.Id, SelectionId.ForActor(f.ActorId)).Success);
        f.Camera.IsLocked = true;
        Assert.False(f.Targets.SetTracking(f.Id, true).Success);
        Assert.False(f.Targets.ToggleTrackedBone(f.Id, f.BoneId).Success);
        Assert.Empty(f.Camera.TrackedBones);
        Assert.Same(step, f.History.PeekUndo());
    }

    [Fact]
    public void Undoing_stop_following_brings_back_the_locked_target_locked()
    {
        // Undo must restore both the followed actor and its target lock (#489).
        using var f = new Fixture();
        Assert.True(f.Targets.Follow(f.Id, f.ActorId, "Actor 1").Success);
        f.Camera.IsTargetLocked = true;
        Assert.True(f.Targets.SetTargetLocked(f.Id, false).Success);
        Assert.Null(f.Camera.TargetActorId);
        Assert.False(f.Camera.IsTargetLocked);

        var step = Assert.IsType<JournalStep>(f.History.PeekUndo());
        Assert.True(step.Undo());
        Assert.Equal(f.ActorId, f.Camera.TargetActorId);
        Assert.True(f.Camera.IsTargetLocked);
        Assert.True(step.Redo());
        Assert.Null(f.Camera.TargetActorId);
        Assert.False(f.Camera.IsTargetLocked);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly VirtualCameraService _service = VirtualCameraServiceTests.NewService().Service;
        public void Dispose() => _service.Dispose();
        public readonly CameraId Id = new(Guid.NewGuid(), 0);
        public readonly ActorId ActorId = ActorId.New();
        public readonly BoneId BoneId;
        // Inactive cameras store edits locally without touching a native camera.
        public readonly VirtualCamera Camera;
        public readonly VirtualCamera Main;
        public IVirtualCamera Live;
        public readonly EditHistory History = new();
        public readonly CameraControl Control;
        public readonly CameraTargetControl Targets;

        public Fixture()
        {
            Camera = new(_service, CameraKind.Game, false);
            Main = new(_service, CameraKind.Game, true);
            Live = Main;
            BoneId = new(new(ActorId, PoseSlot.Character, 0), 0, 1, "j_kao");
            var actor = Substitute.For<IActor>();
            actor.Name.Returns("Actor 1");
            var bindings = Substitute.For<IEntityBindings>();
            bindings.GetCameraId(Camera).Returns(Id);
            bindings.GetActorId(actor).Returns(ActorId);
            bindings.Resolve(Id).Returns(new BindingResult<IVirtualCamera>(BindingStatus.Success, Camera));
            bindings.Resolve(ActorId).Returns(new BindingResult<IActor>(BindingStatus.Success, actor));
            var cameras = Substitute.For<IVirtualCameraService>();
            cameras.IsAvailable.Returns(true);
            cameras.Cameras.Returns([Main, Camera]);
            cameras.LiveCamera.Returns(_ => Live);
            cameras.When(c => c.SetLive(Arg.Any<IVirtualCamera>())).Do(c => Live = c.Arg<IVirtualCamera>());
            cameras.SetTargetActor(Camera, actor, ActorId, Arg.Any<string>()).Returns(_ =>
            {
                Camera.TargetActorId = ActorId;
                Camera.TargetActor = actor;
                return true;
            });
            cameras.When(c => c.ClearTargetActor(Camera)).Do(_ =>
            {
                Camera.TargetActorId = null;
                Camera.TargetActor = null;
                Camera.IsTargetLocked = false;
            });
            var actors = Substitute.For<IActorManager>();
            actors.GetGPoseTarget().Returns(actor);
            var cameraHistory = Substitute.For<IEntityHistoryResolver<IVirtualCamera>>();
            cameraHistory.Resolve(Camera).Returns(Camera);
            var actorHistory = Substitute.For<IEntityHistoryResolver<IActor>>();
            actorHistory.Resolve(actor).Returns(actor);
            var journal = new ValueJournal(History);
            Control = new(bindings, cameras, journal, cameraHistory, actorHistory);
            Targets = new(bindings, cameras, actors, null!, journal, Control, cameraHistory, actorHistory);
        }
    }
}
