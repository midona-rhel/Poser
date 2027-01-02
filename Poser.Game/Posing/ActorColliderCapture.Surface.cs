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

    public async Task<SurfaceAnchor?> PickAsync(ActorId[] actors, BoneId endpoint,
        Vector3 camera, Vector3 hit, HeldTarget desired)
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
                    if (body.Joints.Values.Any(j => Vector3.DistanceSquared(j.Position, point) < 1))
                        bodies.Add(body);
                }
                catch (InvalidOperationException ex) { log.Debug(ex, "Plant could not read an actor."); }
            }
            return bodies;
        });
        return await Task.Run(() =>
        {
            SurfaceAnchor? best = null;
            float error = DepthTolerance;
            foreach (var body in snapshots)
            {
                ReadModels(body, (bytes, model, bones) =>
                {
                    var vertices = new List<Vector3>();
                    var indices = new List<int>();
                    var weights = new List<ActorColliderMeshBuilder.BoneWeight[]>();
                    var bind = new List<Vector3>();
                    ActorColliderMeshBuilder.Append(bytes, model.Attributes, model.Shapes, bones,
                        body.World, body.Origin, vertices, indices, skinWeights: weights,
                        omissions: new(), bindPositions: bind);
                    var ray = Vector3.Normalize(hit - camera);
                    for (int i = 0; i < indices.Count; i += 3)
                    {
                        int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                        var edge = vertices[b] - vertices[a];
                        var other = vertices[c] - vertices[a];
                        var across = Vector3.Cross(ray, other);
                        float det = Vector3.Dot(edge, across);
                        if (det == 0) continue;
                        var offset = hit - body.Origin - vertices[a];
                        float u = Vector3.Dot(offset, across) / det;
                        if (u < 0 || u > 1) continue;
                        var cross = Vector3.Cross(offset, edge);
                        float v = Vector3.Dot(ray, cross) / det;
                        if (v < 0 || u + v > 1) continue;
                        float depth = Vector3.Dot(other, cross) / det;
                        if (MathF.Abs(depth) >= error) continue;
                        var contact = Bind(body, bones, bind, weights, endpoint, desired,
                            desired.Target - hit - ray * depth, a, b, c, u, v);
                        if (contact == null) continue;
                        best = contact;
                        error = MathF.Abs(depth);
                    }
                });
            }
            return best;
        });
    }

    // Combine the three vertex weights per bone once. Later frames need only these local points.
    private static SurfaceAnchor? Bind(Snapshot body, Dictionary<string, Matrix4x4> bones,
        List<Vector3> bind, List<ActorColliderMeshBuilder.BoneWeight[]> weights,
        BoneId endpoint, HeldTarget desired, Vector3 correction, int a, int b, int c, float u, float v)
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
            result[i++] = new(bone, Vector3.Transform(part.Sum / part.Weight, inverse), part.Weight);
        }
        var rotation = body.Frames[result[0].Bone.CanonicalName].Frame.Rotation;
        return new(desired with { Target = Vector3.Zero, Rotation = Quaternion.Inverse(rotation) * desired.Rotation }, result);
    }
}
