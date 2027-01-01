using System.Collections.Generic;
using System.Numerics;
using Poser.Domain.Identity;
using Poser.Domain.Scene;

namespace Poser.Game.Entities;

/// <summary>Change camera settings on the framework thread because the live camera writes directly to the game.</summary>
public interface IVirtualCamera
{
    /// <summary>False once the camera has been destroyed.</summary>
    bool IsValid { get; }

    string Name { get; set; }

    /// <summary>An orbit camera circles a target. A free camera moves independently.</summary>
    CameraKind Kind { get; }

    /// <summary>Whether this camera currently drives the game's view. Written
    /// through the service; there may be no live camera outside GPose.
    /// </summary>
    bool IsLive { get; }

    /// <summary>GPose creates the main camera on entry and keeps it until exit.</summary>
    bool IsDefault { get; }

    /// <summary>A lock prevents edits to camera placement while still allowing view switches.</summary>
    bool IsLocked { get; set; }

    // ── orbit (Game) state, native units ─────────────────────────────────

    /// <summary>Horizontal/vertical orbit angle in radians.</summary>
    Vector2 Angle { get; set; }

    /// <summary>Pan/tilt offset in radians.</summary>
    Vector2 Pan { get; set; }

    /// <summary>Roll around the view axis in radians.</summary>
    float Roll { get; set; }

    /// <summary>Orbit distance from the pivot ("zoom").</summary>
    float Zoom { get; set; }

    /// <summary>The minimum and maximum orbit distances change when the user toggles Delimit.</summary>
    Vector2 ZoomLimits { get; }

    /// <summary>The live game camera’s field of view in radians before the lens offset.</summary>
    float BaseFoV { get; }

    /// <summary>FoV offset in radians around the game's base FoV.</summary>
    float FoV { get; set; }

    /// <summary>World-space offset added to the camera position every native
    /// update.</summary>
    Vector3 PositionOffset { get; set; }

    /// <summary>Extra offset aligning the orbit pivot with the followed
    /// actor's draw position.</summary>
    Vector3 TargetOffset { get; set; }

    /// <summary>Display name for the followed actor; empty when none.</summary>
    string TargetActorName { get; set; }

    /// <summary>The camera keeps the target ID after deletion so undo can reconnect it to the restored actor.</summary>
    ActorId? TargetActorId { get; set; }

    /// <summary>Keep following the chosen actor when the game target changes.</summary>
    bool IsTargetLocked
    {
        get => false;
        set { }
    }

    /// <summary>The live actor that corresponds to TargetActorId.</summary>
    IActor? TargetActor { get; }

    /// <summary>Free-camera position, rendered live orbit position, or the saved
    /// orbit position when inactive. A pinned inactive camera includes its offsets.</summary>
    Vector3 WorldPosition { get; }

    /// <summary>Pin the orbit camera to this world position. Poser adds PositionOffset to the pin.</summary>
    Vector3? FixedPosition { get; set; }

    bool DisableCollision { get; set; }

    /// <summary>Expands native distance and vertical-angle limits. Restores saved limits
    /// when cleared.</summary>
    bool DelimitCamera { get; set; }

    /// <summary>Roll pre-set 90° for portrait framing; toggling back removes
    /// exactly the quarter turn it added.</summary>
    bool IsPortraitMode { get; }

    void TogglePortraitMode();

    // ── free-cam state ───────────────────────────────────────────────────

    /// <summary>Free-cam world position.</summary>
    Vector3 Position { get; set; }

    /// <summary>The position the free cam spawned at, for reset.</summary>
    Vector3 SpawnPosition { get; }

    /// <summary>Free-cam yaw (X) and pitch (Y) in radians.</summary>
    Vector3 Rotation { get; set; }

    bool MovementEnabled { get; set; }

    /// <summary>Lateral movement: WASD moves in the horizontal plane instead
    /// of along the look ray.</summary>
    bool Move2D { get; set; }

    float MovementSpeed { get; set; }
    float MouseSensitivity { get; set; }

    /// <summary>Lets free-cam pitch wrap past straight up/down.</summary>
    bool DelimitAngle { get; set; }

    // Projection and tracking.

    /// <summary>Orthographic projection on the render camera.</summary>
    bool Orthographic { get; set; }

    float OrthographicZoom { get; set; }

    /// <summary>Bone tracking: the camera pivot follows the averaged world
    /// position of the tracked bones.</summary>
    bool IsTracking { get; set; }

    CameraTrackingMode TrackingMode { get; set; }

    /// <summary>The camera tracks the average position of these bones.</summary>
    IList<IBone> TrackedBones { get; }

    /// <summary>Resets framing, targeting, and projection to standard values,
    /// and movement speed/sensitivity to configured defaults.</summary>
    void ResetProperties();

    /// <summary>In-memory values captured for individual property resets.
    /// Separate from the standard values used by ResetProperties.</summary>
    float DefaultFoV { get; }
    float DefaultRoll { get; }
    System.Numerics.Vector3 DefaultRotation { get; }

    /// <summary>Save the current values for resetting individual controls.</summary>
    void CaptureOwnedDefaults();
}
