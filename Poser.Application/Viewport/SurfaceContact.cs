using System.Numerics;

namespace Poser.Application.Viewport;

public readonly record struct SurfaceContact(Vector3 Point, Vector3 Normal, float UnitsPerPixel)
{
    public static SurfaceContact? Fit(Vector3 center, Vector3 left, Vector3 right, Vector3 top, Vector3 bottom)
    {
        // Opposite samples should meet at the center. A silhouette or a sky pixel
        // does not define a single surface under the pointer.
        var dx = right - left;
        var dy = bottom - top;
        float width = MathF.Min(dx.Length(), dy.Length());
        if (width <= 0 || Vector3.Distance(center, (left + right) * .5f) > width * .25f
            || Vector3.Distance(center, (top + bottom) * .5f) > width * .25f) return null;
        var normal = Vector3.Normalize(Vector3.Cross(dy, dx));
        if (!float.IsFinite(normal.X) || !float.IsFinite(width)) return null;
        return new(center, normal, width / 2);
    }

    public Vector3? PlantTarget(Vector3 root, Vector3 joint, Vector3 tip, Matrix4x4 inverseModel, float height)
    {
        var target = Point + Normal * (height / Vector3.TransformNormal(Normal, inverseModel).Length());
        return WithinReach(root, joint, tip, Vector3.Transform(target, inverseModel)) ? target : null;
    }

    public static bool WithinReach(Vector3 root, Vector3 joint, Vector3 tip, Vector3 target)
    {
        float a = Vector3.Distance(root, joint), b = Vector3.Distance(joint, tip);
        float distance = Vector3.Distance(root, target);
        return distance >= MathF.Abs(a - b) && distance <= a + b;
    }
}
