using System.Numerics;
using Poser.Application.Transforms;
using Poser.Domain;
using Poser.Domain.Identity;
using Poser.Domain.Scene;

namespace Poser.Application.Presentation;

public sealed record CameraReading(
    CameraId Id,
    string Name,
    CameraKind Kind,
    bool IsLive,
    bool IsDefault,
    bool IsLocked,
    Vector2 Angle,
    Vector2 Pan,
    float Roll,
    float Zoom,
    Vector2 ZoomLimits,
    float FoV,
    float BaseFoV,
    Vector3 PositionOffset,
    Vector3 WorldPosition,
    Vector3? FixedPosition,
    bool DisableCollision,
    bool DelimitCamera,
    bool IsPortraitMode,
    Vector3 Position,
    Vector3 Rotation,
    bool MovementEnabled,
    bool Move2D,
    float MovementSpeed,
    float MouseSensitivity,
    bool DelimitAngle,
    bool Orthographic,
    float OrthographicZoom,
    float DefaultFoV,
    float DefaultRoll,
    Vector3 DefaultRotation)
{
    public bool CanDollyZoom => IsLive && !IsLocked && !Orthographic &&
        (Kind == CameraKind.Free || FixedPosition is null);
}

/// <summary>All values for one drag come from its initial frame, even while the game eases the lens.</summary>
public readonly record struct DollyFrame(Vector3 Position, float FoV, float Depth, float? OrbitDistance)
{
    public DollyFrame Zoom(Vector3 back, float baseFoV, float offset, Vector2 limits)
    {
        // The visible half-height at the sampled surface stays constant.
        float angle = Math.Clamp(baseFoV + offset, MathF.PI / 180, MathF.PI * 179 / 180);
        float halfHeight = Depth * MathF.Tan((baseFoV + FoV) / 2);
        float distance = halfHeight / MathF.Tan(angle / 2);
        if (OrbitDistance is not { } orbit)
            return new(Position + back * (distance - Depth), angle - baseFoV, distance, null);

        // The sampled surface can be closer than the actor. Move the eye by
        // the change in depth and keep the actor as the center of rotation.
        float zoom = Math.Clamp(orbit + (distance - Depth), limits.X, limits.Y);
        if (zoom == orbit) return this;
        distance = Depth + (zoom - orbit);
        return new(Position, 2 * MathF.Atan2(halfHeight, distance) - baseFoV, distance, zoom);
    }
}

/// <summary>Reads camera settings and records edits for undo.</summary>
public interface ICameraControl
{
    CameraReading? Read(CameraId id);
    DollyFrame? CaptureDolly(CameraId id, Vector2 viewportPoint);
    Outcome DollyZoom(CameraId id, float offset, DollyFrame? start = null);
    void Seal();
    Outcome Set<T>(CameraId id, EntityProperty<CameraId, T> property, T value);
    Outcome Update<T>(CameraId id, EntityProperty<CameraId, T> property, Func<T, T> change);
    Outcome Cycle(int delta);
    Outcome ResetProperties(CameraId id);
    /// <summary>Quarter-turns the roll with the mode, as one step.</summary>
    Outcome SetPortrait(CameraId id, bool value);
    Outcome SetLive(CameraId id, bool value);
    Outcome ResetPosition(CameraId id);
}
