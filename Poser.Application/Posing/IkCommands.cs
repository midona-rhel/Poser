using Poser.Application.Scene;
using System.Numerics;
using Poser.Domain;
using Poser.Domain.Identity;
using Poser.Domain.Posing;
using Poser.Domain.Scene;

namespace Poser.Application.Posing;

/// <summary>The Inspector and quick actions use the same IK targets and bake queue.</summary>
public sealed class IkCommands(SceneSession scene, IIkConfigurationPort port, IIkBake bake,
    Presentation.IReferenceSkeletonReadPort reference, IActorColliderCapture bodies,
    Integration.IIntegrationResolutionPort integration)
{
    public bool CanPlant(TransformTargetId target) =>
        !bake.IsPending && target.Bone is { Slot: PoseSlot.Character } bone &&
        IkChains.ForEndpoint(bone.CanonicalName) != null &&
        port.Get(target) is { Solver: IkSolver.TwoJoint } config &&
        (config.TargetMode is IkTargetMode.Actor or IkTargetMode.World || config.Surface != null) &&
        port.IsTwoJointAvailable(target);

    // Measure the standing ankle once when aiming starts. Its current height can include a raised leg.
    public float PlantHeight(BoneId endpoint) =>
        IkChains.ForEndpoint(endpoint.CanonicalName) is { IsArm: false } &&
        reference.Read(endpoint.Skeleton).TryGetValue(endpoint, out var ankle) ? ankle.Y : 0;

    public async Task<Outcome> Plant(BoneId endpoint, Vector3 camera, Viewport.SurfaceContact hit, Vector3? point, CancellationToken cancel)
    {
        if (point == null) return Outcome.Fail("Choose a point within reach.");
        var target = TransformTargetId.ForBone(endpoint);
        if (!CanPlant(target) || port.Get(target) is not { } config || port.CaptureWorldTarget(endpoint) is not { } anchor)
            return Outcome.Fail("Select a hand or foot with Two Joint and an Actor or World target.");

        var desired = anchor with { Target = point.Value };
        var actors = scene.Snapshot.Actors.Where(actor => !actor.IsHidden && actor.CharacterSkeleton != null)
            .Select(actor => actor.Id).ToArray();
        try
        {
            var (placed, surface) = await bodies.PickAsync(actors, endpoint, camera, hit.Point, hit.Normal, desired);
            bool hand = IkChains.ForEndpoint(endpoint.CanonicalName) is { IsArm: true };
            return await integration.OnFrameworkThread(() =>
            {
                if (cancel.IsCancellationRequested || scene.Selection.Primary?.Bone != endpoint)
                    return Outcome.Ok();
                if (placed == null)
                    return Outcome.Fail("The arm cannot reach this side of the surface. Choose a nearer point.");
                if (port.Get(target) != config || !CanPlant(target))
                    return Outcome.Fail("IK changed while placing the limb.");
                if (surface != null && scene.Snapshot.FindActor(surface.Bones[0].Bone.Skeleton.Actor)?.CharacterSkeleton?.Id
                    != surface.Bones[0].Bone.Skeleton)
                    return Outcome.Fail("The actor changed. Choose the surface again.");
                return port.Set(target, config with
                {
                    Enabled = true,
                    TargetMode = surface == null ? IkTargetMode.World : IkTargetMode.Bone,
                    Surface = surface,
                    EnforceEndRotation = hand || config.EnforceEndRotation,
                    EndAnchor = hand ? null : config.EndAnchor,
                    WorldAnchor = surface == null ? placed : null,
                });
            });
        }
        catch (Exception)
        {
            return Outcome.Fail("Could not read the actor surface.");
        }
    }

    public IReadOnlyList<TransformTargetId> Endpoints(ActorId owner)
    {
        if (scene.Snapshot.FindActor(owner) is not { } actor) return [];
        return actor.Skeletons.SelectMany(skeleton => skeleton.Bones)
            .Where(bone => IkChains.ForEndpoint(bone.Id.CanonicalName) != null)
            .Select(bone => TransformTargetId.ForBone(bone.Id))
            .Where(port.IsSupported)
            .Union(Configured(actor)).ToArray();
    }

    // A redraw can replace the bone list. The overlay keeps these indices only for that list.
    public static Limb[] LimbMarkers(IReadOnlyList<BoneDescriptor> bones)
    {
        var endpoints = new Dictionary<string, Limb>();
        for (int i = 0; i < bones.Count; i++)
        {
            var bone = bones[i];
            if (bone.IsHidden || IkChains.ForEndpoint(bone.Id.CanonicalName) is not { } chain)
                continue;
            int Joint(string name)
            {
                for (int j = 0; j < bones.Count; j++)
                    if (bones[j].Id.PartialId == bone.Id.PartialId && bones[j].Id.CanonicalName == name)
                        return j;
                return -1;
            }
            int root = Joint(chain.FirstJoint), bend = Joint(chain.SecondJoint);
            if (root < 0 || bend < 0) continue;

            // Prefer the standard endpoint when the skeleton also contains its alias.
            if (bone.Id.CanonicalName == chain.Endpoint || !endpoints.ContainsKey(chain.Endpoint))
                endpoints[chain.Endpoint] = new(root, bend, i);
        }
        return endpoints.Values.ToArray();
    }

    private IEnumerable<TransformTargetId> Configured(ActorDescriptor actor) =>
        actor.Skeletons.SelectMany(skeleton => port.Chains(skeleton.Id))
            .Select(chain => TransformTargetId.ForBone(chain.Endpoint));

    public bool CanBake(TransformTargetId target) => !bake.IsPending && bake.CanBake(target);
    public IReadOnlyList<BoneId> AffectedChain(TransformTargetId target) => bake.AffectedChain(target);

    // Selected bones limit the operation to those endpoints. An actor selection covers its live chains.
    public IReadOnlyList<TransformTargetId> BakeTargets(ActorId owner)
    {
        if (bake.IsPending || scene.Snapshot.FindActor(owner) is not { } actor) return [];
        if (scene.Selection.Primary?.Bone != null)
            return scene.Selection.Selected.Where(item => item.Bone.HasValue)
                .Select(item => TransformTargetId.ForBone(item.Bone!.Value)).Where(bake.CanBake).ToArray();
        return Configured(actor).Where(bake.CanBake).ToArray();
    }

    public Outcome Bake(IEnumerable<TransformTargetId> chains)
    {
        bool started = false;
        foreach (var chain in chains)
        {
            var result = bake.Begin(chain).Outcome;
            if (!result.Success) return result;
            started = true;
        }
        return started ? Outcome.Ok() : Outcome.Fail("Select an actor or a chain end with live IK.");
    }

    public Outcome SetEnabled(IEnumerable<TransformTargetId> chains, bool enabled)
    {
        foreach (var chain in chains)
        {
            if (port.Get(chain) is not { } config || config.Enabled == enabled) continue;
            var result = port.Set(chain, config with { Enabled = enabled });
            if (!result.Success) return result;
        }
        return Outcome.Ok();
    }

    public bool CanEnable(TransformTargetId target) => !bake.IsPending && port.Get(target) is { Enabled: false };
    public string? Note => bake.Note?.Text;
}
