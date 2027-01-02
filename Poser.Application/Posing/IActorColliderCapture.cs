using Poser.Application.Scene;
using Poser.Domain.Posing;
using System.Numerics;
using Poser.Domain.Identity;

namespace Poser.Application.Posing;

public interface IActorColliderCapture
{
    Task<(HeldTarget? Target, SurfaceAnchor? Surface)> PickAsync(ActorId[] actors, BoneId endpoint, Vector3 camera, Vector3 hit, Vector3 normalAtHit, HeldTarget desired);
    bool Busy { get; }
    Task<ActorColliderCaptureResult> CreateAsync(ActorId actorId, string name);
}

public sealed record ActorColliderCaptureResult(SceneGroup Group, string? Warning);
