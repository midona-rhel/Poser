using System.Numerics;

namespace Poser.Application.Viewport;

/// <summary>The camera's view-projection and the display centre for one
/// frame. Reuse it to project many points without repeated native reads.</summary>
public readonly record struct ScreenProjection(Matrix4x4 ViewProjection, Vector2 Center)
{
    /// <summary>Parallel rays start at different points on the camera plane.
    /// Perspective rays all start at the camera.</summary>
    public static (Vector3 Origin, Vector3 Direction, bool Parallel)? Ray(Matrix4x4 inverse, Vector2 ndc, Vector3 camera)
    {
        var near = Vector4.Transform(new Vector4(ndc, 0f, 1f), inverse);
        var far = Vector4.Transform(new Vector4(ndc, 1f, 1f), inverse);
        // With an infinite far plane one endpoint is a direction (W = 0).
        // The middle depth gives a finite point on the same ray, including reversed Z.
        if (MathF.Abs(near.W) < 1e-6f || MathF.Abs(far.W) < 1e-6f)
        {
            var middle = (near + far) * .5f;
            if (MathF.Abs(middle.W) < 1e-6f) return null;
            if (MathF.Abs(near.W) < 1e-6f) near = middle;
            else far = middle;
        }
        var point = new Vector3(near.X, near.Y, near.Z) / near.W;
        var difference = new Vector3(far.X, far.Y, far.Z) / far.W - point;
        if (difference.LengthSquared() < 1e-8f) return null;
        var direction = Vector3.Normalize(difference);
        bool parallel = near.W == far.W;
        var origin = parallel
            ? point - direction * Vector3.Dot(point - camera, direction)
            : camera;
        return (origin, direction, parallel);
    }

    /// <summary>Projects a world point. Returns false behind the camera.</summary>
    public bool Project(Vector3 v, out Vector2 screen)
    {
        var m = ViewProjection;
        float x = (m.M11 * v.X) + (m.M21 * v.Y) + (m.M31 * v.Z) + m.M41;
        float y = (m.M12 * v.X) + (m.M22 * v.Y) + (m.M32 * v.Z) + m.M42;
        float w = (m.M14 * v.X) + (m.M24 * v.Y) + (m.M34 * v.Z) + m.M44;
        screen = new Vector2(
            Center.X + (Center.X * x / w),
            Center.Y - (Center.Y * y / w));
        return w > 0.001f;
    }
}

public interface ICameraProjection
{
    /// <summary>Sample the rendered surface at a viewport pixel. Null releases the preview.</summary>
    SurfaceContact? SampleSurface(Vector2? pixel);

    /// <summary>This frame's projection, for a surface that projects many
    /// points. False when the camera is not available.</summary>
    bool TryGetProjection(out ScreenProjection projection)
    {
        projection = default;
        return false;
    }

    /// <summary>The game viewport's size in pixels this frame; zero when it
    /// cannot be read.</summary>
    Vector2 DisplaySize { get; }

    /// <summary>
    /// Gets the current view matrix from the active camera.
    /// </summary>
    Matrix4x4 GetViewMatrix();

    /// <summary>
    /// Gets the current projection matrix from the active camera.
    /// </summary>
    Matrix4x4 GetProjectionMatrix();

    /// <summary>
    /// Gets the current camera position in world space.
    /// </summary>
    Vector3 GetCameraPosition();

    /// <summary>
    /// Converts a world position to screen coordinates.
    /// </summary>
    /// <param name="worldPos">The world position to convert.</param>
    /// <param name="screenPos">The resulting screen position.</param>
    /// <returns>True if the conversion succeeded, false if the position is off-screen.</returns>
    bool WorldToScreen(Vector3 worldPos, out Vector2 screenPos);

    /// <summary>
    /// The camera's world-space look direction, derived from the
    /// centre-screen unprojection ray rather than a view-matrix sign
    /// convention. Normalized; Zero when no camera is active.
    /// </summary>
    Vector3 GetLookDirection();
}
