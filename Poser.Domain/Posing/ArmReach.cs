using System.Numerics;

namespace Poser.Domain.Posing;

/// <summary>Two Joint moves the shoulder before bending the elbow. Plant uses the same
/// shoulder position to compare possible arm poses before committing a contact.</summary>
public static class ArmReach
{
    private const float Degree = MathF.PI / 180;

    public static Quaternion CollarTurn(Vector3 pivot, Vector3 shoulder, Vector3 hand, Vector3 target)
    {
        var collar = shoulder - pivot;
        var motion = target - hand;
        var axis = Vector3.Cross(collar, motion);
        if (axis.LengthSquared() < 1e-12f) return Quaternion.Identity;

        // The hand can move across the back as well as up. Only motion across
        // the collarbone turns it. Ease into the limit without a dead zone.
        float travel = axis.Length() / collar.LengthSquared();
        const float limit = 26 * Degree;
        float angle = limit * MathF.Tanh(.11f * travel / limit);
        return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), angle);
    }

    /// <summary>Find the elbow on the circle around the shoulder-to-hand axis that
    /// leaves the least strain at the shoulder and wrist. Positions share one frame.</summary>
    public static bool TryElbow(Vector3 shoulder, Vector3 target, float upper, float lower,
        Quaternion upperRotation, Quaternion handRotation, Quaternion chest, out Vector3 forearm, out float cost, Vector3? previousForearm = null)
    {
        forearm = default;
        cost = float.PositiveInfinity;
        var axis = target - shoulder;
        float distance = axis.Length();
        if (distance > upper + lower || distance <= MathF.Abs(upper - lower)) return false;
        axis /= distance;
        float along = (distance * distance + lower * lower - upper * upper) / (2 * distance);
        float radius = MathF.Sqrt(MathF.Max(0, lower * lower - along * along));
        // Avoid folding the forearm back against the upper arm.
        if (distance * distance < upper * upper + lower * lower - 2 * MathF.Cos(25 * Degree) * upper * lower) return false;

        var side = Vector3.Normalize(Vector3.Cross(axis, MathF.Abs(axis.Y) < .9f ? Vector3.UnitY : Vector3.UnitX));
        // Start at the last elbow direction so crossing a sampling boundary
        // does not move the elbow by a whole step during a slide.
        if (previousForearm is { } previous)
        {
            var radial = previous - axis * Vector3.Dot(previous, axis);
            if (radial.LengthSquared() > 1e-8f) side = Vector3.Normalize(radial);
        }
        var up = Vector3.Cross(axis, side);
        // On the character skeleton the chest points up along X and forward along Y.
        // Use the chest frame so leaning or turning the actor also turns these limits.
        var chestBack = Quaternion.Inverse(chest);
        var handBack = Quaternion.Inverse(handRotation);
        var upperBack = Quaternion.Inverse(upperRotation);
        // Keep the full circle for difficult reaches. Between the two nearest
        // samples, a slide also tries smaller turns on either side of the last fit.
        ReadOnlySpan<float> nearby = [-6, -4.5f, -3, -1.5f, 1.5f, 3, 4.5f, 6];
        int samples = previousForearm == null ? 48 : 48 + nearby.Length;
        for (int step = 0; step < samples; step++)
        {
            float angle = step < 48 ? step * (MathF.Tau / 48) : nearby[step - 48] * Degree;
            var (sin, cos) = MathF.SinCos(angle);
            var radial = cos * side + sin * up;
            var arm = axis * along + radial * radius;
            var upperAxis = Vector3.Normalize(target - shoulder - arm);
            var direction = Vector3.Transform(upperAxis, chestBack);
            if (direction.Y < -.77f || (direction.X > 0 && direction.Y < -.45f)) continue;
            // Both game arms point along local X and bend about negative Z.
            var hinge = Vector3.Cross(radial, axis);
            var upperTurn = upperBack * Frame(upperAxis, hinge);
            var wrist = handBack * Frame(arm / lower, hinge);
            float roll = Twist(wrist);
            float bend = 2 * MathF.Asin(MathF.Min(1, MathF.Sqrt(wrist.Y * wrist.Y + wrist.Z * wrist.Z)));
            float shoulderRoll = Twist(upperTurn);
            if (roll > 100 * Degree || bend > 43 * Degree || shoulderRoll > 100 * Degree) continue;
            // Prefer a low elbow. Raising it behind the back can make the wrist
            // straight at the cost of an impossible shoulder position.
            float high = MathF.Max(0, direction.X + .25f);
            float back = MathF.Max(0, -direction.Y);
            float score = 3 * high * high + 4 * back * back + 3 * bend * bend + .38f * roll * roll + .45f * shoulderRoll * shoulderRoll
                + 2 * (1 - upperTurn.W * upperTurn.W);
            if (previousForearm is { } last)
                score += 12 * Vector3.DistanceSquared(last, arm / lower);
            if (score >= cost) continue;
            cost = score;
            forearm = arm;
        }
        return float.IsFinite(cost);
    }

    private static float Twist(Quaternion q) => 2 * MathF.Atan2(MathF.Abs(q.X), MathF.Abs(q.W));

    private static Quaternion Frame(Vector3 x, Vector3 z)
    {
        var y = Vector3.Cross(z, x);
        return Quaternion.CreateFromRotationMatrix(new Matrix4x4(
            x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1));
    }
}
