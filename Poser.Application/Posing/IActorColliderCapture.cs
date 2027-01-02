using Poser.Application.Scene;
using Poser.Domain.Posing;
using System.Numerics;
using Poser.Domain.Identity;

namespace Poser.Application.Posing;

public readonly record struct PlantHit(HeldTarget? Target, SurfaceAnchor? Surface, Vector3 Point);
public sealed record PlantPicker(PlantHit First, Func<Vector3, Vector3, Task<PlantHit>>? Slide);

public interface IActorColliderCapture
{
    Task<PlantPicker> CapturePlantAsync(ActorId[] actors, BoneId endpoint, Vector3 camera, Viewport.SurfaceContact contact, HeldTarget desired, SurfaceAnchor? previous);
    bool Busy { get; }
    Task<ActorColliderCaptureResult> CreateAsync(ActorId actorId, string name);
}

public sealed record ActorColliderCaptureResult(SceneGroup Group, string? Warning);
