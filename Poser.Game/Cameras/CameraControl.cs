using System.Numerics;
using Poser.Application.Presentation;
using Poser.Application.Transforms;
using Poser.Domain;
using Poser.Domain.Identity;
using Poser.Domain.Scene;
using Poser.Game.Presentation;
using Poser.Game.Entities;
using Poser.Game.Services;

namespace Poser.Game.Cameras;

public sealed class CameraControl : ICameraControl
{
    private const string Unavailable = "The camera is no longer available.";
    private readonly IEntityBindings _bindings;
    private readonly IVirtualCameraService _cameras;
    private readonly ValueJournal _journal;
    private readonly IEntityHistoryResolver<IVirtualCamera> _history;
    private readonly EntityValues<CameraId> _values;
    private readonly IEntityHistoryResolver<IActor> _actorHistory;

    public CameraControl(IEntityBindings bindings, IVirtualCameraService cameras,
        ValueJournal journal, IEntityHistoryResolver<IVirtualCamera> history,
        IEntityHistoryResolver<IActor> actorHistory)
    {
        _actorHistory = actorHistory;
        _bindings = bindings;
        _cameras = cameras;
        _journal = journal;
        _history = history;
        _values = new(journal, new HandleValuePort<CameraId, IVirtualCamera>(Resolve, SelectionId.ForCamera,
            camera => camera.IsValid, history, CameraAccessors.Create(), Unavailable), Unavailable,
            CameraProperties.RefuseWhileLocked);
    }

    private IVirtualCamera? Resolve(CameraId id) =>
        _bindings.Resolve(id) is { Success: true, Value: { IsValid: true } camera } ? camera : null;

    private IVirtualCamera? Current(IVirtualCamera original)
    {
        var current = _history.Resolve(original);
        return current is { IsValid: true } ? current : null;
    }

    public CameraReading? Read(CameraId id) => Resolve(id) is { } c
        ? new(id,
            c.Name, c.Kind, c.IsLive, c.IsDefault, c.IsLocked,
            c.Angle, c.Pan, c.Roll, c.Zoom, c.ZoomLimits, c.FoV, c.BaseFoV,
            c.PositionOffset, c.WorldPosition, c.FixedPosition,
            c.DisableCollision, c.DelimitCamera, c.IsPortraitMode,
            c.Position, c.Rotation, c.MovementEnabled, c.Move2D,
            c.MovementSpeed, c.MouseSensitivity, c.DelimitAngle,
            c.Orthographic, c.OrthographicZoom,
            c.DefaultFoV, c.DefaultRoll, c.DefaultRotation)
        : null;

    public DollyFrame? CaptureDolly(CameraId id, Vector2 viewportPoint)
    {
        if (Read(id) is not { CanDollyZoom: true } || Resolve(id) is not VirtualCamera camera ||
            SceneDepth.Read(viewportPoint) is not { } depth) return null;
        camera.DollyDepth = depth;
        return camera.Dolly;
    }

    public Outcome DollyZoom(CameraId id, float offset, DollyFrame? start = null)
    {
        if (Read(id) is not { CanDollyZoom: true } view || Resolve(id) is not VirtualCamera camera)
            return Outcome.Fail("Choose a live, unlocked perspective camera and unpin its position.");

        if ((start ?? CaptureDolly(id, new Vector2(0.5f))) is not { } frame)
            return Outcome.Fail("Point at a visible surface to set the dolly distance.");
        return _values.Set(id, CameraProperties.DollyZoom,
            frame.Zoom(camera.ViewBack, view.BaseFoV, offset, view.ZoomLimits));
    }

    public void Seal() => _values.Seal();

    public Outcome Set<T>(CameraId id, EntityProperty<CameraId, T> property, T value) =>
        _values.Set(id, property, value);

    public Outcome Update<T>(CameraId id, EntityProperty<CameraId, T> property, Func<T, T> change) =>
        _values.Update(id, property, change);

    public Outcome Cycle(int delta)
    {
        var list = _cameras.Cameras;
        int current = -1;
        for (int i = 0; i < list.Count; i++)
            if (ReferenceEquals(list[i], _cameras.LiveCamera)) { current = i; break; }
        if (current < 0 || list.Count < 2) return Outcome.Ok();
        int next = ((current + delta) % list.Count + list.Count) % list.Count;
        return _bindings.GetCameraId(list[next]) is { } id
            ? SetLive(id, true) : new(false, Unavailable);
    }

    /// <summary>The roll turns with the mode, read from the live camera.</summary>
    public Outcome SetPortrait(CameraId id, bool value) =>
        _values.Update(id, CameraProperties.Portrait, current => (value, current.Roll +
            (current.Portrait == value ? 0f : value ? MathF.PI / 2f : -MathF.PI / 2f)));

    /// <summary>Back to the spawn position (free) or a zero offset (game).</summary>
    public Outcome ResetPosition(CameraId id)
    {
        if (Resolve(id) is not { } camera) return new(false, Unavailable);
        return camera.Kind == CameraKind.Free
            ? _values.Set(id, CameraProperties.Position, camera.SpawnPosition)
            : _values.Set(id, CameraProperties.PositionOffset, Vector3.Zero);
    }

    public Outcome ResetProperties(CameraId id)
    {
        if (Resolve(id) is not { } camera) return new(false, Unavailable);
        if (camera.IsLocked) return new(false, "Unlock the camera first.");
        _journal.Seal();
        var before = ResetState.Read(camera);
        camera.ResetProperties();
        var after = ResetState.Read(camera);
        _journal.Record((_cameras, camera), "Reset camera properties", before, after, state =>
        {
            if (Current(camera) is not { } live) return new(false, Unavailable);
            CameraTargetControl.PutTarget(_bindings, _cameras, _actorHistory, live, state.Target);
            state.Apply(live);
            return Outcome.Ok();
        }, () => Current(camera) is not null);
        return Outcome.Ok();
    }

    // Keep the values reset changes. Importing a camera would also replace its saved defaults.
    private sealed record ResetState(
        Vector3 PositionOffset, Vector3? FixedPosition, Vector3 TargetOffset,
        IActor? Target, string TargetName, bool TargetLocked,
        bool Collision, bool Delimit, bool Portrait, float Roll, float Zoom,
        float FoV, Vector2 Angle, Vector2 Pan, bool Orthographic,
        float OrthoZoom, float Speed, float Sensitivity)
    {
        public static ResetState Read(IVirtualCamera c) => new(
            c.PositionOffset, c.FixedPosition, c.TargetOffset, c.TargetActor,
            c.TargetActorName, c.IsTargetLocked, c.DisableCollision, c.DelimitCamera,
            c.IsPortraitMode, c.Roll, c.Zoom, c.FoV, c.Angle, c.Pan, c.Orthographic,
            c.OrthographicZoom, c.MovementSpeed, c.MouseSensitivity);

        public void Apply(IVirtualCamera c)
        {
            c.PositionOffset = PositionOffset;
            c.FixedPosition = FixedPosition;
            c.TargetOffset = TargetOffset;
            c.TargetActorName = TargetName;
            c.IsTargetLocked = TargetLocked;
            c.DisableCollision = Collision;
            c.DelimitCamera = Delimit;
            if (c.IsPortraitMode != Portrait) c.TogglePortraitMode();
            c.Roll = Roll;
            c.Zoom = Zoom;
            c.FoV = FoV;
            c.Angle = Angle;
            c.Pan = Pan;
            c.OrthographicZoom = OrthoZoom;
            c.Orthographic = Orthographic;
            c.MovementSpeed = Speed;
            c.MouseSensitivity = Sensitivity;
        }
    }

    /// <summary>Makes the camera live; the step's undo makes the previous
    /// live camera live again.</summary>
    public Outcome SetLive(CameraId id, bool value)
    {
        if (Resolve(id) is not { } camera) return new(false, Unavailable);
        // Lock protects framing, not switching views. Turning off a camera
        // goes back to the Main Camera, which GPose always has.
        var next = value || camera.IsDefault ? camera : _cameras.Cameras.First(c => c.IsDefault);
        var before = _cameras.LiveCamera;
        if (ReferenceEquals(before, next)) return Outcome.Ok();
        _cameras.SetLive(next);
        _journal.Record(_cameras, "Switch camera", before, next, ValueWrites.Unchecked<IVirtualCamera?>(target =>
        {
            if (target is not null && Current(target) is { } live)
                _cameras.SetLive(live);
        }));
        return Outcome.Ok();
    }
}
