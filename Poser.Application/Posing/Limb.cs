using System.Numerics;
using Poser.Domain.Identity;

namespace Poser.Application.Posing;

public readonly record struct Limb(int Root, int Bend, int End);

/// <summary>Swivel turns the elbow or knee around the line from shoulder to wrist or hip to ankle.</summary>
public readonly record struct BendGuide(BoneId Endpoint, Vector3 Axis, Vector3 Offset, float Swivel)
{
    public static BendGuide? Fit(BoneId endpoint, Vector3 root, Vector3 joint, Vector3 tip,
        Vector3 hinge, float swivel, BendGuide? previous)
    {
        var axis = tip - root;
        float length = axis.Length();
        if (length < 1e-5f) return null;
        axis /= length;
        Vector3 InPlane(Vector3 v) => v - axis * Vector3.Dot(v, axis);
        var direction = InPlane(joint - root);
        // A straight limb has no visible bend. Preserve the last direction as Swivel changes.
        if (direction.LengthSquared() < length * length * .0001f)
        {
            if (previous is { } last && last.Endpoint == endpoint)
                direction = InPlane(Vector3.Transform(last.Offset, Quaternion.CreateFromAxisAngle(
                    axis, (swivel - last.Swivel) * MathF.PI / 180)));
            else
                direction = Vector3.Cross(axis, hinge);
        }
        if (direction.LengthSquared() < 1e-10f) return null;
        return new(endpoint, axis, Vector3.Normalize(direction) * length * .2f, swivel);
    }

    public float Angle(Vector3 fromJoint)
    {
        var direction = fromJoint - Axis * Vector3.Dot(fromJoint, Axis);
        float angle = MathF.Atan2(Vector3.Dot(Axis, Vector3.Cross(Offset, direction)),
            Vector3.Dot(Offset, direction));
        return MathF.IEEERemainder(Swivel + angle * 180 / MathF.PI, 360);
    }
}
