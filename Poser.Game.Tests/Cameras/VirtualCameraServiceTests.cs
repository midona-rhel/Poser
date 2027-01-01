using System.Runtime.InteropServices;
using Dalamud.Plugin.Services;
using Poser.Game.Cameras;
using System.Numerics;
using Poser.Application.Events;
using Poser.Application.Lifecycle;
using Poser.Game.Services;
using Poser.Game.Core;
using NSubstitute;

namespace Poser.Game.Tests.Cameras;

public sealed unsafe class VirtualCameraServiceTests : IDisposable
{
    [Theory]
    [InlineData(MouseState.Right, false, true)]
    [InlineData(MouseState.Right, true, false)]
    public void Free_camera_looks_only_on_unlocked_right_drag(MouseState buttons, bool locked, bool looks)
    {
        var setup = NewService();
        using var service = setup.Service;
        var camera = new VirtualCamera(service, Poser.Domain.Scene.CameraKind.Free, false)
        {
            Position = new Vector3(1, 2, 3),
            Rotation = new Vector3(0.2f, 0.1f, 0),
            MouseSensitivity = 1f,
            IsLocked = locked,
        };
        var before = camera.Rotation;
        MouseFrame mouse = new() { ButtonsPressed = buttons, DeltaX = 12, DeltaY = 8 };
        KeyboardFrame keyboard = default;
        service.FreeCamera.HandleInput(camera, &mouse, &keyboard);
        service.FreeCamera.UpdateMatrix(camera);
        Assert.Equal(new Vector3(1, 2, 3), camera.Position);
        Assert.Equal(looks, camera.Rotation != before);
        Assert.Equal(looks ? Vector2.Zero : new Vector2(12, 8), mouse.Delta);
        var after = camera.Rotation;
        service.FreeCamera.UpdateMatrix(camera);
        Assert.Equal(after, camera.Rotation);
    }

    private readonly nint _nativeBlock;
    private readonly nint _renderBlock;

    public VirtualCameraServiceTests()
    {
        _nativeBlock = Marshal.AllocHGlobal(sizeof(NativeCamera));
        new Span<byte>((void*)_nativeBlock, sizeof(NativeCamera)).Clear();
        // A game camera always has a render camera.
        _renderBlock = Marshal.AllocHGlobal(sizeof(RenderCameraEx));
        new Span<byte>((void*)_renderBlock, sizeof(RenderCameraEx)).Clear();
        ((NativeCamera*)_nativeBlock)->Camera.CameraBase.SceneCamera.RenderCamera =
            (FFXIVClientStructs.FFXIV.Client.Graphics.Render.Camera*)_renderBlock;
    }

    public void Dispose()
    {
        Marshal.FreeHGlobal(_nativeBlock);
        Marshal.FreeHGlobal(_renderBlock);
    }

    [Fact]
    public void Property_reset_is_one_undoable_edit_and_respects_lock()
    {
        var setup = NewService(_nativeBlock);
        using var service = setup.Service;
        setup.GPose.IsGPosing.Returns(true);
        setup.Bus.Publish(new GPoseStateChangedEvent(true));
        var camera = service.CreateCamera(Poser.Domain.Scene.CameraKind.Game)!;
        var history = new Poser.Application.Transforms.EditHistory();
        var id = new Poser.Domain.Identity.CameraId(Guid.NewGuid(), 0);
        var control = new CameraControl(CameraBinding(camera, id), service,
            new Poser.Application.Transforms.ValueJournal(history), new SameCamera(), new SameActor());
        camera.FoV = 0.4f;
        camera.Zoom = 7f;
        camera.FixedPosition = new Vector3(1, 2, 3);
        camera.TogglePortraitMode();
        var roll = camera.Roll;
        camera.IsLocked = true;
        Assert.False(control.ResetProperties(id).Success);
        Assert.False(history.CanUndo);
        camera.IsLocked = false;
        Assert.True(control.ResetProperties(id).Success);
        Assert.Null(camera.FixedPosition);
        Assert.False(camera.IsPortraitMode);
        var reset = Assert.IsType<Poser.Application.Transforms.JournalStep>(history.PeekUndo());
        Assert.True(reset.Undo());
        history.CommitUndo(reset);
        Assert.False(history.CanUndo);
        Assert.Equal(0.4f, camera.FoV);
        Assert.Equal(7f, camera.Zoom);
        Assert.Equal(new Vector3(1, 2, 3), camera.FixedPosition);
        Assert.True(camera.IsPortraitMode);
        Assert.Equal(roll, camera.Roll);
        Assert.Same(camera, service.LiveCamera);
        Assert.True(reset.Redo());
        Assert.Null(camera.FixedPosition);
        Assert.False(camera.IsPortraitMode);
        Assert.Equal(0f, camera.FoV);
    }

    [Fact]
    public void Restored_orbit_translates_once_and_preserves_subsequent_native_zoom()
    {
        using var service = NewService(isAvailable: false).Service;
        var camera = new VirtualCamera(service, Poser.Domain.Scene.CameraKind.Game, false)
        {
            PendingOrbitPosition = new System.Numerics.Vector3(20, 5, 10),
            PositionOffset = System.Numerics.Vector3.One,
            TargetOffset = new System.Numerics.Vector3(2, 0, 0),
        };
        var nativeEye = new System.Numerics.Vector3(3, 4, 5);
        Assert.Equal(camera.PendingOrbitPosition, CameraDocument.CaptureScene(camera).OrbitPosition);
        camera.RestoreOrbitPosition(nativeEye);
        Assert.Equal(new System.Numerics.Vector3(20, 5, 10),
            nativeEye + camera.PositionOffset + camera.TargetOffset);
        var zoomDelta = new System.Numerics.Vector3(0, 0, 2);
        camera.RestoreOrbitPosition(nativeEye + zoomDelta);
        Assert.Equal(new System.Numerics.Vector3(20, 5, 12),
            nativeEye + zoomDelta + camera.PositionOffset + camera.TargetOffset);
        Assert.Null(camera.FixedPosition);
        Assert.Null(camera.PendingOrbitPosition);
    }

    private sealed class SameCamera : Poser.Application.Transforms.IEntityHistoryResolver<Poser.Game.Entities.IVirtualCamera>
    {
        public Poser.Game.Entities.IVirtualCamera? Resolve(Poser.Game.Entities.IVirtualCamera original) => original;
    }

    private sealed class SameActor : Poser.Application.Transforms.IEntityHistoryResolver<Poser.Game.Entities.IActor>
    {
        public Poser.Game.Entities.IActor? Resolve(Poser.Game.Entities.IActor original) => original;
    }

    internal sealed record Setup(
        VirtualCameraService Service,
        IGPoseService GPose,
        EventBus Bus);

    internal static Setup NewService(nint native = 0, bool isAvailable = true)
    {
        var framework = Substitute.For<IFramework>();
        var gPose = Substitute.For<IGPoseService>();
        var bus = new EventBus(null!);
        var service = new VirtualCameraService(
            framework,
            Substitute.For<IPluginLog>(),
            gPose,
            bus,
            () => native,
            isAvailable,
            Substitute.For<IObjectTable>(),
            Substitute.For<IKeyState>());
        return new Setup(service, gPose, bus);
    }

    private static IEntityBindings CameraBinding(Poser.Game.Entities.IVirtualCamera camera, Poser.Domain.Identity.CameraId id)
    {
        var bindings = Substitute.For<IEntityBindings>();
        bindings.Resolve(id).Returns(new BindingResult<Poser.Game.Entities.IVirtualCamera>(BindingStatus.Success, camera));
        bindings.GetCameraId(camera).Returns(id);
        return bindings;
    }
}
