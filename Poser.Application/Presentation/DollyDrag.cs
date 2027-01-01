using System.Numerics;
using Poser.Domain;
using Poser.Domain.Identity;

namespace Poser.Application.Presentation;

/// <summary>A horizontal drag edits one live camera until release. Cancel restores its initial framing.</summary>
public sealed class DollyDrag(ICameraControl cameras, CameraId id)
{
    public const float MinDegrees = -44f;
    public const float MaxDegrees = 120f;
    private const float Radians = MathF.PI / 180;
    private DollyFrame? _start;
    private float _origin;

    public static float Minimum(CameraReading camera) => MathF.Max(MinDegrees, 1 - camera.BaseFoV / Radians);
    public bool Dragging => _start.HasValue;
    public bool Matches(CameraReading? live) => live is { CanDollyZoom: true } && live.Id == id;

    public Outcome Begin(Vector2 viewportPoint, float x)
    {
        cameras.Seal();
        _origin = x;
        _start = cameras.CaptureDolly(id, viewportPoint);
        return Dragging ? Outcome.Ok() : Outcome.Fail("Start the drag on a visible surface.");
    }

    public Outcome Move(CameraReading camera, float x)
    {
        if (_start is not { } start || !Matches(camera)) return Outcome.Fail("The live camera changed.");
        float degrees = Math.Clamp(start.FoV / Radians + (x - _origin) / 5, Minimum(camera), MaxDegrees);
        return cameras.DollyZoom(id, degrees * Radians, start);
    }

    public Outcome End(bool cancel)
    {
        if (_start is not { } start) return Outcome.Ok();
        _start = null;
        var result = cancel ? cameras.Set(id, CameraProperties.DollyZoom, start) : Outcome.Ok();
        cameras.Seal();
        return result;
    }
}
