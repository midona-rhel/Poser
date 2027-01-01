namespace Poser.Application.Posing;

/// <summary>The pose preview: a rendered body with its own camera.</summary>
public interface IPosePreview
{
    bool IsActive { get; }
    string? StatusText { get; }
    string? RefusalText { get; }
    nint TextureHandle { get; }
    void Rotate(float yawDelta, float pitchDelta = 0f);
    void Zoom(float distanceDelta);
    void Pan(float viewDelta);
    void ResetCamera();
}
