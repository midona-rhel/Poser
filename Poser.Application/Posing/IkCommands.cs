using Poser.Application.Scene;
using Poser.Domain;
using Poser.Domain.Identity;
using Poser.Domain.Posing;

namespace Poser.Application.Posing;

/// <summary>The Inspector and quick actions use the same IK targets and bake queue.</summary>
public sealed class IkCommands(SceneSession scene, IIkConfigurationPort port, IIkBake bake)
{
    public IReadOnlyList<TransformTargetId> Endpoints(ActorId owner)
    {
        if (scene.Snapshot.FindActor(owner) is not { } actor) return [];
        return actor.Skeletons.SelectMany(skeleton => skeleton.Bones)
            .Where(bone => IkChains.ForEndpoint(bone.Id.CanonicalName) != null)
            .Select(bone => TransformTargetId.ForBone(bone.Id))
            .Where(port.IsSupported)
            .Union(Configured(actor)).ToArray();
    }

    private IEnumerable<TransformTargetId> Configured(Poser.Domain.Scene.ActorDescriptor actor) =>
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
