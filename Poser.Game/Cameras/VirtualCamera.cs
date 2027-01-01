using System;
using System.Collections.Generic;
using System.Numerics;
using Poser.Domain.Identity;
using Poser.Application.Presentation;
using Poser.Domain.Scene;

using Poser.Domain.Cameras;
using Poser.Game.Entities;

namespace Poser.Game.Cameras;

/// <summary>The live camera reads and writes the game camera. Other cameras keep their settings here until selected.</summary>
internal sealed unsafe class VirtualCamera : IVirtualCamera
{
    private readonly VirtualCameraService _service;

    private Vector2 _angle;
    private Vector2 _pan;
    private float _roll;
    private float _zoom = 2.5f;
    private float _fov;
    private Vector2 _zoomLimits = new(1.5f, 20f);
    private Vector3 _lastWorldPosition;

    internal VirtualCamera(
        VirtualCameraService service, CameraKind kind, bool isDefault)
    {
        _service = service;
        MovementSpeed = DefaultSpeed;
        MouseSensitivity = DefaultSensitivity;
        Kind = kind;
        IsDefault = isDefault;
    }

    public bool IsValid { get; internal set; } = true;

    public string Name { get; set; } = "Camera";

    public CameraKind Kind { get; }

    public bool IsLive { get; internal set; }

    public bool IsDefault { get; }

    public bool IsLocked { get; set; }

    private NativeCamera* Live => IsLive ? _service.Native : null;

    // The game overwrites these values during its update. Apply each edit again at the end of that frame.
    internal Vector2? PendingPan;
    internal float? PendingRoll;
    internal float? PendingZoom;
    internal float? PendingFoV;

    public Vector2 Angle
    {
        get { var native = Live; return native != null ? native->Angle : _angle; }
        set
        {
            var native = Live;
            if (native != null)
            {
                native->SetOrbitAngle(value);
            }
            _angle = value;
        }
    }

    public Vector2 Pan
    {
        get { var native = Live; return native != null ? native->Pan : _pan; }
        set
        {
            var native = Live;
            if (native != null)
            {
                native->Pan = value;
                PendingPan = value;
            }
            _pan = value;
        }
    }

    public float Roll
    {
        get { var native = Live; return native != null ? native->Roll : _roll; }
        set
        {
            var native = Live;
            if (native != null)
            {
                native->Roll = value;
                PendingRoll = value;
            }
            _roll = value;
        }
    }

    public float Zoom
    {
        get { var native = Live; return native != null ? native->Distance : _zoom; }
        set
        {
            var native = Live;
            if (native != null)
            {
                if (Kind == CameraKind.Game && FixedPosition == null && !Orthographic
                    && value != native->Distance && _framing == null
                    && native->TryGetRenderedPose(out _, out var rotation, out _))
                    _framing = (native->Distance, rotation - native->RotationAsVector3);
                native->Distance = value;
                PendingZoom = value;
            }
            DollyDepth = DollyLens = null;
            _zoom = value;
        }
    }

    // GPose raises the look-at point as distance grows. Keep the starting
    // framing relative to the orbit, so turning and panning still work.
    private (float Distance, Vector3 Bias)? _framing;

    internal void FrameOrbit(NativeCamera* camera)
    {
        if (_framing is not { } start || FixedPosition != null || Orthographic) return;
        var scene = &camera->Camera.CameraBase.SceneCamera;
        Vector3 eye = scene->Position;
        Vector3 target = scene->LookAtVector;
        var angles = camera->RotationAsVector3 + start.Bias;
        var back = Direction(angles.X, angles.Y);
        var orbit = Direction(camera->Angle.X, -camera->Angle.Y);
        var moved = eye + (back - orbit) * (camera->Camera.InterpDistance - start.Distance);
        scene->Position = moved;
        scene->LookAtVector = moved - back * Vector3.Distance(eye, target);

        static Vector3 Direction(float yaw, float pitch) => new(
            MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Sin(pitch), MathF.Cos(yaw) * MathF.Cos(pitch));
    }

    public Vector2 ZoomLimits
    {
        get
        {
            var native = Live;
            return native != null
                ? new Vector2(native->MinDistance, native->MaxDistance)
                : _zoomLimits;
        }
    }

    internal Vector3 ViewBack
    {
        get
        {
            var view = Live->Camera.CameraBase.SceneCamera.ViewMatrix;
            return Vector3.Normalize(new Vector3(view.M13, view.M23, view.M33));
        }
    }

    internal float? DollyDepth;
    internal float? DollyLens;

    internal DollyFrame Dolly
    {
        get => new(Kind == CameraKind.Free ? Position : default, FoV, DollyDepth ?? Zoom,
            Kind == CameraKind.Free ? null : Zoom);
        set
        {
            if (value.OrbitDistance is { } distance)
            {
                Zoom = distance;
                // Match the native orbit to this frame's distance. Otherwise the
                // orbit eases behind the lens and reverses the initial movement.
                var native = Live;
                if (native != null)
                    native->Camera.InterpDistance = distance;
            }
            else
                Position = value.Position;
            FoV = value.FoV;
            DollyDepth = value.Depth;
            if (IsLive)
                DollyLens = BaseFoV + value.FoV;
        }
    }

    public float BaseFoV
    {
        get { var native = Live; return native != null ? native->FoV : 0f; }
    }

    public float FoV
    {
        get { var native = Live; return native != null ? native->Zoom : _fov; }
        set
        {
            var native = Live;
            if (native != null)
            {
                DollyLens = null;
                native->Zoom = value;
                PendingFoV = value;
            }
            _fov = value;
        }
    }

    public Vector3 PositionOffset { get; set; }

    public Vector3 TargetOffset { get; set; }

    public string TargetActorName { get; set; } = string.Empty;

    public IActor? TargetActor { get; internal set; }

    public ActorId? TargetActorId { get; set; }

    public bool IsTargetLocked { get; set; }

    public Vector3 WorldPosition
    {
        get
        {
            if (Kind == CameraKind.Free)
                return Position;
            var native = Live;
            if (native != null)
                return native->GetPosition();
            // For an inactive pinned camera, report the pin plus the offsets
            // that the update hook will apply when this camera becomes live.
            if (FixedPosition is { } pinned)
                return pinned + PositionOffset + TargetOffset;
            // A loaded camera keeps its saved position until its first live update.
            return PendingOrbitPosition ?? _lastWorldPosition;
        }
    }

    public Vector3? FixedPosition { get; set; }

    internal Vector3? PendingOrbitPosition { get; set; }

    internal void RestoreOrbitPosition(Vector3 nativePosition)
    {
        if (PendingOrbitPosition is not { } saved)
            return;
        PendingOrbitPosition = null;
        if (FixedPosition is null)
            PositionOffset = saved - nativePosition - TargetOffset;
    }

    public bool DisableCollision { get; set; }

    private bool _delimit;

    public bool DelimitCamera
    {
        get => _delimit;
        set
        {
            _delimit = value;
            if (IsLive)
                _service.ApplyDelimit(value);
        }
    }

    public bool IsPortraitMode { get; private set; }

    public void TogglePortraitMode()
    {
        IsPortraitMode = !IsPortraitMode;
        Roll += IsPortraitMode ? MathF.PI / 2f : -MathF.PI / 2f;
    }

    public Vector3 Position { get; set; }

    public Vector3 SpawnPosition { get; internal set; }

    public Vector3 Rotation { get; set; }

    public bool MovementEnabled { get; set; } = true;

    public bool Move2D { get; set; }

    public float MovementSpeed { get; set; }

    public float MouseSensitivity { get; set; }

    /// <summary>New cameras use the flight controls from Settings.</summary>
    private float DefaultSpeed => _service.CameraSettings.DefaultMovementSpeed;

    /// <inheritdoc cref="DefaultSpeed"/>
    private float DefaultSensitivity => _service.CameraSettings.DefaultMouseSensitivity;

    public bool DelimitAngle { get; set; }

    private bool _orthographic;

    public bool Orthographic
    {
        get => _orthographic;
        set
        {
            _orthographic = value;
            if (IsLive)
                _service.ApplyOrthographic(value, OrthographicZoom);
        }
    }

    public float OrthographicZoom { get; set; } = 10f;

    public bool IsTracking { get; set; }

    public CameraTrackingMode TrackingMode { get; set; } =
        CameraTrackingMode.None;

    public IList<IBone> TrackedBones { get; } = new List<IBone>();

    /// <summary>Save the current view before switching cameras.</summary>
    internal void SaveState()
    {
        var native = _service.Native;
        _angle = native->Angle;
        _pan = native->Pan;
        _roll = native->Roll;
        _zoom = native->Distance;
        _fov = native->Zoom;
        _zoomLimits = new Vector2(native->MinDistance, native->MaxDistance);
        _lastWorldPosition = native->GetPosition();
        DollyLens = null;
    }

    /// <summary>All views share one game camera, so switching also restores limits and projection.</summary>
    internal void LoadState()
    {
        var native = _service.Native;
        native->SetOrbitAngle(_angle);
        native->Pan = _pan;
        native->Roll = _roll;
        native->Distance = _zoom;
        native->Zoom = _fov;
        PendingPan = _pan;
        PendingRoll = _roll;
        PendingZoom = _zoom;
        PendingFoV = _fov;
        _service.ApplyDelimit(_delimit);
        _service.ApplyOrthographic(_orthographic, OrthographicZoom);
    }

    /// <summary>Start the free camera at the view the player currently sees.</summary>
    internal void SeedFreeCam()
    {
        var native = _service.Native;
        if (native->TryGetRenderedPose(out var position, out var rotation, out var roll))
        {
            Position = position;
            Rotation = rotation;
            Roll = roll;
        }
        else
        {
            Position = native->GetPosition();
            Rotation = native->RotationAsVector3;
        }
        SpawnPosition = Position;
    }

    public float DefaultFoV { get; private set; }
    public float DefaultRoll { get; private set; }
    public System.Numerics.Vector3 DefaultRotation { get; private set; }

    public void CaptureOwnedDefaults()
    {
        DefaultFoV = FoV;
        DefaultRoll = Roll;
        DefaultRotation = Rotation;
    }

    public void ResetProperties()
    {
        PositionOffset = Vector3.Zero;
        FixedPosition = null;
        PendingOrbitPosition = null;
        TargetOffset = Vector3.Zero;
        TargetActorName = string.Empty;
        TargetActor = null;
        TargetActorId = null;
        IsTargetLocked = false;
        DisableCollision = false;
        DelimitCamera = false;
        IsPortraitMode = false;
        Roll = 0f;
        Zoom = 2.5f;
        FoV = 0f;
        Angle = Vector2.Zero;
        Pan = Vector2.Zero;
        Orthographic = false;
        OrthographicZoom = 10f;
        MovementSpeed = DefaultSpeed;
        MouseSensitivity = DefaultSensitivity;
    }
}
