using System;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Control;

using Poser.Application.Viewport;

namespace Poser.Game;

public class CameraService : ICameraProjection, IDisposable
{
    private readonly Cameras.SceneDepth _depth = new();

    public SurfaceContact? SampleSurface(Vector2? pixel)
    {
        if (pixel is { } cursor && TryGetProjection(out var view))
            return _depth.Preview(cursor / (view.Center * 2), view);
        _depth.Dispose();
        return null;
    }

    public void Dispose() => _depth.Dispose();

    public Vector2 DisplaySize => Dalamud.Bindings.ImGui.ImGui.GetIO().DisplaySize;

    public unsafe Matrix4x4 GetViewMatrix()
    {
        var cameraManager = CameraManager.Instance();
        if (cameraManager == null)
            return Matrix4x4.Identity;

        var camera = cameraManager->GetActiveCamera();
        if (camera == null)
            return Matrix4x4.Identity;

        var viewMatrix = camera->CameraBase.SceneCamera.ViewMatrix;
        viewMatrix.M44 = 1;
        return viewMatrix;
    }

    public unsafe Matrix4x4 GetProjectionMatrix()
    {
        var cameraManager = CameraManager.Instance();
        if (cameraManager == null)
            return Matrix4x4.Identity;

        var camera = cameraManager->GetActiveCamera();
        if (camera == null)
            return Matrix4x4.Identity;

        var renderCamera = camera->CameraBase.SceneCamera.RenderCamera;
        if (renderCamera == null)
            return Matrix4x4.Identity;
        var proj = renderCamera->ProjectionMatrix;
        proj.M33 = -(renderCamera->FarPlane + renderCamera->NearPlane) / (renderCamera->FarPlane - renderCamera->NearPlane);
        proj.M43 = -(2f * renderCamera->FarPlane * renderCamera->NearPlane) / (renderCamera->FarPlane - renderCamera->NearPlane);

        return proj;
    }

    /// <summary>Gets the rendered camera position from the inverse view matrix.
    /// A free-camera override changes this matrix without moving the native
    /// scene-camera Position field. Returns zero if inversion fails.</summary>
    public Vector3 GetCameraPosition()
    {
        var view = GetViewMatrix();
        return Matrix4x4.Invert(view, out var inverted)
            ? inverted.Translation
            : Vector3.Zero;
    }

    /// <summary>The composed view-projection and the display centre, once
    /// per frame: every overlay point used to re-read the camera and
    /// re-multiply the two matrices (audited 2026-09-03).</summary>
    private Matrix4x4 _viewProjection;
    private Vector2 _center;
    private int _viewProjectionFrame = -1;

    public bool TryGetProjection(out ScreenProjection projection)
    {
        if (!Compose())
        {
            projection = default;
            return false;
        }
        projection = new ScreenProjection(_viewProjection, _center);
        return true;
    }

    public bool WorldToScreen(Vector3 worldPos, out Vector2 screenPos)
    {
        if (!Compose())
        {
            screenPos = Vector2.Zero;
            return false;
        }
        return new ScreenProjection(_viewProjection, _center).Project(worldPos, out screenPos);
    }

    /// <summary>Composes the view-projection and the display centre once
    /// per frame.</summary>
    private unsafe bool Compose()
    {
        int frame = Dalamud.Bindings.ImGui.ImGui.GetFrameCount();
        if (frame == _viewProjectionFrame)
            return true;
        var cameraManager = CameraManager.Instance();
        if (cameraManager == null)
            return false;
        var camera = cameraManager->GetActiveCamera();
        if (camera == null)
            return false;
        // Ktisis-style projection that only filters behind-camera, not off-screen.
        var sceneCamera = camera->CameraBase.SceneCamera;
        var viewMatrix = sceneCamera.ViewMatrix;
        viewMatrix.M44 = 1f;
        var renderCamera = sceneCamera.RenderCamera;
        if (renderCamera == null)
            return false;
        _viewProjection = viewMatrix * renderCamera->ProjectionMatrix;
        var display = Dalamud.Bindings.ImGui.ImGui.GetIO().DisplaySize;
        _center = new Vector2(display.X / 2f, display.Y / 2f);
        _viewProjectionFrame = frame;
        return true;
    }

    public unsafe Vector3 GetLookDirection()
    {
        if (Compose() && Matrix4x4.Invert(_viewProjection, out var inverse) &&
            ScreenProjection.Ray(inverse, Vector2.Zero, GetCameraPosition()) is { } ray)
            return ray.Direction;

        // Fallback uses the native look-at point and the rendered camera position.
        // A free-camera override may leave these in different camera states.
        var cameraManager = CameraManager.Instance();
        if (cameraManager == null)
            return Vector3.Zero;
        var camera = cameraManager->GetActiveCamera();
        if (camera == null)
            return Vector3.Zero;
        Vector3 lookAt = camera->CameraBase.SceneCamera.LookAtVector;
        var forward = lookAt - GetCameraPosition();
        float fallbackLength = forward.Length();
        return fallbackLength < 0.0001f || !float.IsFinite(fallbackLength)
            ? Vector3.Zero
            : forward / fallbackLength;
    }
}
