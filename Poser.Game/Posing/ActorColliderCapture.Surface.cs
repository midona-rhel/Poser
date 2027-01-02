using System.Numerics;
using Poser.Domain.Identity;
using Poser.Domain.Posing;
using Poser.Domain.Transforms;

namespace Poser.Game.Posing;

public sealed partial class ActorColliderCapture
{
    // Match the visible depth, so an actor behind a wall cannot take a click on the wall.
    // The rendered surface and the pose read on the framework thread can be a frame apart.
    private const float DepthTolerance = .02f;

    public async Task<(HeldTarget? Target, SurfaceAnchor? Surface)> PickAsync(ActorId[] actors, BoneId endpoint,
        Vector3 camera, Vector3 hit, Vector3 normalAtHit, HeldTarget desired)
    {
        var snapshots = await integration.OnFrameworkThread(() =>
        {
            var bodies = new List<Snapshot>();
            foreach (var actor in actors)
            {
                if (!bindings.Resolve(actor).Success) continue;
                try
                {
                    var body = Capture(actor);
                    var point = hit - body.Origin;
                    if (actor == endpoint.Skeleton.Actor || body.Joints.Values.Any(j => Vector3.DistanceSquared(j.Position, point) < 1))
                        bodies.Add(body);
                }
                catch (InvalidOperationException ex) { log.Debug(ex, "Plant could not read an actor."); }
            }
            return bodies;
        });
        return await Task.Run<(HeldTarget?, SurfaceAnchor?)>(() =>
        {
            SurfaceAnchor? best = null;
            float error = DepthTolerance;
            var hand = snapshots.FirstOrDefault(b => b.Frames.TryGetValue(endpoint.CanonicalName, out var end) && end.Id == endpoint);
            var palm = hand == null ? null : Palm.Measure(hand, endpoint);
            var ray = Vector3.Normalize(hit - camera);
            foreach (var body in snapshots)
            {
                var patch = palm == null ? null : new List<(Vector3 A, Vector3 B, Vector3 C)>();
                ReadModels(body, (bytes, model, bones) =>
                {
                    var vertices = new List<Vector3>();
                    var indices = new List<int>();
                    var weights = new List<ActorColliderMeshBuilder.BoneWeight[]>();
                    var bind = new List<Vector3>();
                    ActorColliderMeshBuilder.Append(bytes, model.Attributes, model.Shapes, bones,
                        body.World, body.Origin, vertices, indices, skinWeights: weights,
                        omissions: new(), bindPositions: bind);
                    if (body == hand && palm != null)
                        palm.AddHandMesh(body, vertices, indices, weights, endpoint);
                    palm?.AddPatch(patch!, body, vertices, indices, hit);
                    for (int i = 0; i < indices.Count; i += 3)
                    {
                        int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                        var edge = vertices[b] - vertices[a];
                        var other = vertices[c] - vertices[a];
                        if (!RayDepth(hit - body.Origin, ray, vertices[a], edge, other,
                                out float depth, out float u, out float v)) continue;
                        if (MathF.Abs(depth) >= error) continue;
                        var normal = Vector3.Normalize(Vector3.Cross(edge, other));
                        if (Vector3.Dot(ray, normal) > 0) normal = -normal;
                        var contact = Bind(body, bones, bind, weights, endpoint, desired, normal,
                            desired.Target - hit - ray * depth, a, b, c, u, v);
                        if (contact == null) continue;
                        palm?.SelectPatch(patch!, normal, body.Frames[contact.Bones[0].Bone.CanonicalName].Frame.Rotation);
                        best = contact;
                        error = MathF.Abs(depth);
                    }
                });
            }
            if (palm == null) return (desired, best);
            if (best == null) return (palm.Place(desired, hit, normalAtHit), null);
            return palm.Place(best.Capture, hit, normalAtHit) is { } placed
                ? (placed, best with { Capture = placed }) : (null, null);
        });
    }

    // Combine the three vertex weights per bone once. Later frames need only these local points.
    private static SurfaceAnchor? Bind(Snapshot body, Dictionary<string, Matrix4x4> bones,
        List<Vector3> bind, List<ActorColliderMeshBuilder.BoneWeight[]> weights,
        BoneId endpoint, HeldTarget desired, Vector3 normal, Vector3 correction, int a, int b, int c, float u, float v)
    {
        var parts = new Dictionary<string, (Vector3 Sum, float Weight)>();
        var chain = IkChains.ForEndpoint(endpoint.CanonicalName)!;
        foreach (var (index, fraction) in new[] { (a, 1 - u - v), (b, u), (c, v) })
        {
            if (weights[index].Length == 0) return null;
            foreach (var (name, weight) in weights[index])
            {
                float share = fraction * weight;
                if (share <= 0) continue;
                if (!body.Frames.TryGetValue(name, out var frame)) return null;
                // A wrist cannot follow its own forearm, hand or fingers.
                if (frame.Id.Skeleton == endpoint.Skeleton)
                    for (string? parent = name; parent != null && body.Joints.TryGetValue(parent, out var joint); parent = joint.Parent)
                        if (parent == chain.FirstJoint) return null;
                var part = parts.GetValueOrDefault(name);
                var world = Vector3.Transform(bind[index], bones[name]) + correction;
                parts[name] = (part.Sum + world * share, part.Weight + share);
            }
        }
        var result = new SurfaceBone[parts.Count];
        int i = 0;
        foreach (var (name, part) in parts.OrderByDescending(pair => pair.Value.Weight))
        {
            var (bone, pose) = body.Frames[name];
            if (!Matrix4x4.Invert(Transform.FromPose(pose).ToMatrix(), out var inverse)) return null;
            result[i++] = new(bone, Vector3.Transform(part.Sum / part.Weight, inverse), part.Weight,
                Vector3.Transform(normal, Quaternion.Inverse(pose.Rotation)));
        }
        var rotation = body.Frames[result[0].Bone.CanonicalName].Frame.Rotation;
        return new(desired with { Target = Vector3.Zero, Rotation = Quaternion.Inverse(rotation) * desired.Rotation }, result);
    }
}
