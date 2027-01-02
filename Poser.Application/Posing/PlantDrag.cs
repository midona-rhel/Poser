using System.Numerics;
using Poser.Application.Scene;
using Poser.Domain;
using Poser.Domain.Identity;
using Poser.Domain.Posing;

namespace Poser.Application.Posing;

/// <summary>One worker fits the palm. While it works, keep only the latest pointer position.
/// Only the viewport thread applies a result, so cancelling never leaves a late write.</summary>
public sealed class PlantDrag(SceneSession scene, IIkConfigurationPort port, TransformTargetId target,
    IkChainConfig before, Task<PlantPicker> capture)
{
    private IkChainConfig? _preview;
    private IkChainConfig Current => _preview ?? before;
    private readonly bool _hand = IkChains.ForEndpoint(target.Bone!.Value.CanonicalName)!.IsArm;
    private Task<PlantHit>? _fit;
    private (Vector3 Origin, Vector3 Ray)? _next;
    private PlantPicker? _picker;

    public Vector3? Contact { get; private set; }

    public void Move(Vector3 origin, Vector3 ray) => _next = (origin, ray);

    public Outcome Cancel() => Current != before && port.Get(target) == Current
        ? port.Preview(target, before) : Outcome.Ok();

    // Null means the drag is still active, including the final fit after release.
    public Outcome? Update(bool released)
    {
        if (!capture.IsCompleted || _fit is { IsCompleted: false }) return null;
        if (!capture.IsCompletedSuccessfully || _fit is { IsCompletedSuccessfully: false })
        {
            Cancel();
            return Outcome.Fail("Could not read the actor surface.");
        }
        if (_picker == null || _fit != null)
        {
            var (placed, surface, point) = _fit?.Result ?? capture.Result.First;
            _picker = capture.Result;
            _fit = null;
            if (placed != null)
            {
                if (port.Get(target) != Current) return Outcome.Fail("IK changed while placing the limb.");
                if (surface != null && scene.Snapshot.FindActor(surface.Bones[0].Bone.Skeleton.Actor)?.CharacterSkeleton?.Id
                    != surface.Bones[0].Bone.Skeleton)
                {
                    Cancel();
                    return Outcome.Fail("The actor changed. Choose the surface again.");
                }
                var result = port.Preview(target, before with
                {
                    Enabled = true,
                    SwivelDegrees = before.Enabled ? before.SwivelDegrees : 0,
                    TargetMode = surface == null ? IkTargetMode.World : IkTargetMode.Bone,
                    Surface = surface,
                    EnforceEndRotation = _hand || before.EnforceEndRotation,
                    EndAnchor = _hand ? null : before.EndAnchor,
                    WorldAnchor = surface == null ? placed : null,
                });
                if (!result.Success)
                {
                    Cancel();
                    return result;
                }
                _preview = port.Get(target);
                Contact = point;
            }
        }
        if (_next is { } next && _picker.Slide is { } slide)
        {
            _next = null;
            _fit = slide(next.Origin, next.Ray);
            return null;
        }
        if (!released && _picker.Slide != null) return null;
        if (Current == before) return Outcome.Fail("Choose a reachable point on the surface.");
        if (port.Get(target) != Current) return Outcome.Fail("IK changed while placing the limb.");
        port.RecordChange(target, before, Current);
        return Outcome.Ok();
    }
}
