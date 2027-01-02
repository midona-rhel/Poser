using System.Numerics;

namespace Poser.Domain.Posing;

/// <summary>A held position and rotation, plus the bone edits already included when they were captured.</summary>
public readonly record struct HeldTarget(
    Vector3 Target,
    Quaternion Rotation,
    Vector3 Translation,
    Quaternion RotationDelta)
{
    /// <summary>For a planted palm, the preferred forearm direction in wrist space.</summary>
    public Vector3? Approach { get; init; }
    public bool Unseated { get; init; }
}

/// <summary>Each bone moves its share of the clicked point. The strongest bone comes first
/// and sets the orientation used by the existing Bone target.</summary>
public readonly record struct SurfaceBone(Identity.BoneId Bone, Vector3 Local, float Weight, Vector3 LocalNormal);

public sealed record SurfaceAnchor(HeldTarget Capture, SurfaceBone[] Bones);
