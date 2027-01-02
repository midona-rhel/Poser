using System.Numerics;
using Poser.Application.Posing;
using Poser.Domain.Identity;
using Poser.Domain.Posing;
using Poser.Domain.Transforms;

namespace Poser.Game.Posing;

public sealed partial class ActorColliderCapture
{
    // Match the visible depth, so an actor behind a wall cannot take a click on the wall.
    // The rendered surface and the pose read on the framework thread can be a frame apart.
    private const float DepthTolerance = .02f;

    public async Task<PlantPicker> CapturePlantAsync(ActorId[] actors, BoneId endpoint,
        Vector3 camera, Application.Viewport.SurfaceContact contact, HeldTarget desired, SurfaceAnchor? previous)
    {
        var hit = contact.Point;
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
        return await Task.Run<PlantPicker>(() =>
        {
            var meshes = new List<PlantMesh>();
            var hand = snapshots.FirstOrDefault(b => b.Frames.TryGetValue(endpoint.CanonicalName, out var end) && end.Id == endpoint);
            var palm = hand == null ? null : Palm.Measure(hand, endpoint);
            foreach (var body in snapshots)
            {
                ReadModels(body, (bytes, model, bones) =>
                {
                    var mesh = new PlantMesh(body, bones);
                    ActorColliderMeshBuilder.Append(bytes, model.Attributes, model.Shapes, bones,
                        body.World, body.Origin, mesh.Vertices, mesh.Indices, skinWeights: mesh.Weights,
                        omissions: new(), bindPositions: mesh.Bind);
                    if (body == hand) palm?.AddHandMesh(body, mesh.Vertices, mesh.Indices, mesh.Weights, endpoint);
                    meshes.Add(mesh);
                });
            }

            var ray = Vector3.Normalize(hit - camera);
            var first = Pick(meshes, endpoint, camera, ray, desired, hit, Vector3.Zero, out bool covered);
            if (first.Body == null && covered && previous == null && palm != null)
            {
                // A hand held in World has no previous actor to resume. Look just
                // behind the moving hand, never past an ordinary depth hit.
                var behind = Pick(meshes, endpoint, hit, ray, desired, null, Vector3.Zero, out _);
                if (behind.Body != null && Vector3.Distance(hit, behind.Point) <= palm.Length)
                    first = behind;
            }
            var target = first.Body;
            // Pressing the planted limb itself starts a new slide on its previous
            // actor. A wall or another visible object still wins a normal click.
            if (target == null && covered && previous != null)
            {
                var bone = previous.Bones[0].Bone;
                target = snapshots.Find(body => body.Frames.TryGetValue(bone.CanonicalName, out var frame) && frame.Id == bone);
            }
            if (target == null)
                return new PlantPicker(new(palm == null ? desired : palm.Place(desired, hit, contact.Normal), null, hit), null);

            // The first hit chooses the actor. Once the hand covers it, viewport depth
            // sees the hand. Instead, intersect the pointer ray with that actor alone.
            meshes.RemoveAll(mesh => mesh.Body != target);
            var patch = new List<(Vector3 A, Vector3 B, Vector3 C)>();
            var initial = Fit(first, desired);
            var skeletonId = (first.Contact ?? previous!).Bones[0].Bone.Skeleton;
            var names = meshes.SelectMany(m => m.Weights).SelectMany(w => w).Select(w => w.Bone)
                .Where(target.Frames.ContainsKey).Distinct().ToArray();
            foreach (var mesh in meshes) mesh.Prepare(names);
            return new PlantPicker(initial, Slide);

            async Task<PlantHit> Slide(Vector3 origin, Vector3 direction)
            {
                // Capture only the bone frames used by this model. No native object
                // crosses into the worker that tests the triangles.
                if (bindings.ResolveSkeleton(skeletonId) is not { IsValid: true } skeleton)
                    return default;
                var frames = new Dictionary<string, (BoneId Id, PoseTransform Frame)>(names.Length);
                foreach (var name in names)
                {
                    var id = target.Frames[name].Id;
                    if (skeleton.GetBone(id.PartialId, id.BoneIndex) is not { } bone ||
                        Entities.BoneWorld.ReadCurrent(bone) is not { } frame) return default;
                    frames.Add(name, (id, new(frame.Position, frame.Rotation, frame.Scale)));
                }
                // The render projection can have reversed depth. Orient the ray toward the actor.
                if (Vector3.Dot(direction, hit - origin) < 0) direction = -direction;
                return await Task.Run(() =>
                {
                    var live = target with { Frames = frames };
                    foreach (var mesh in meshes) mesh.Update(live);
                    var next = Pick(meshes, endpoint, origin, direction, desired, null, desired.Target - hit, out _);
                    var point = next.Point + (desired.Target - hit);
                    if (next.Body != null && hand != null &&
                        IkChains.ForEndpoint(endpoint.CanonicalName) is { IsArm: false } leg)
                    {
                        if (!Application.Viewport.SurfaceContact.WithinReach(hand.Frames[leg.FirstJoint].Frame.Position,
                                hand.Frames[leg.SecondJoint].Frame.Position, hand.Frames[endpoint.CanonicalName].Frame.Position,
                                point)) return default;
                    }
                    return Fit(next, desired with { Target = point });
                });
            }

            PlantHit Fit(PickResult pick, HeldTarget point)
            {
                if (pick.Body == null || pick.Contact is not { } best) return default;
                if (palm == null) return new(point, best, pick.Point);
                patch.Clear();
                foreach (var mesh in meshes)
                    palm.AddPatch(patch, pick.Body, mesh.Vertices, mesh.Indices, pick.Point);
                palm.SelectPatch(patch, pick.Normal, pick.Body.Frames[best.Bones[0].Bone.CanonicalName].Frame.Rotation);
                if (palm.Place(best.Capture, pick.Point, pick.Normal) is not { } placed) return default;
                return new(placed, best with { Capture = placed }, pick.Point);
            }
        });
    }

    private sealed class PlantMesh(Snapshot body, Dictionary<string, Matrix4x4> initial)
    {
        public Snapshot Body = body;
        public Dictionary<string, Matrix4x4> Bones = initial;
        public readonly List<Vector3> Vertices = [];
        public readonly List<int> Indices = [];
        public readonly List<ActorColliderMeshBuilder.BoneWeight[]> Weights = [];
        public readonly List<Vector3> Bind = [];
        private readonly Dictionary<string, Matrix4x4> _local = [];

        public void Prepare(string[] names)
        {
            // Keep the model's race conversion when replacing its initial pose.
            foreach (var name in names)
                if (Bones.TryGetValue(name, out var matrix) &&
                    Matrix4x4.Invert(Transform.FromPose(Body.Frames[name].Frame).ToMatrix(), out var inverse))
                    _local.Add(name, matrix * inverse);
            Bones = new(Bones);
        }

        public void Update(Snapshot live)
        {
            Body = live;
            bool changed = false;
            foreach (var (name, local) in _local)
            {
                var matrix = local * Transform.FromPose(live.Frames[name].Frame).ToMatrix();
                if (Bones[name] == matrix) continue;
                Bones[name] = matrix;
                changed = true;
            }
            if (!changed) return;
            for (int i = 0; i < Vertices.Count; i++)
            {
                if (Weights[i].Length == 0) continue;
                var position = Vector3.Zero;
                foreach (var w in Weights[i])
                    position += Vector3.Transform(Bind[i], Bones[w.Bone]) * w.Weight;
                Vertices[i] = position - live.Origin;
            }
        }
    }

    private readonly record struct PickResult(Snapshot? Body, SurfaceAnchor? Contact, Vector3 Normal, Vector3 Point);

    private static PickResult Pick(List<PlantMesh> meshes, BoneId endpoint, Vector3 camera, Vector3 ray,
        HeldTarget desired, Vector3? visible, Vector3 offset, out bool covered)
    {
        covered = false;
        PickResult best = default;
        float error = visible == null ? float.PositiveInfinity : DepthTolerance;
        foreach (var mesh in meshes)
        {
            var origin = camera - mesh.Body.Origin;
            var indices = mesh.Indices;
            var vertices = mesh.Vertices;
            for (int i = 0; i < indices.Count; i += 3)
            {
                int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                var edge = vertices[b] - vertices[a];
                var other = vertices[c] - vertices[a];
                if (!RayDepth(origin, ray, vertices[a], edge, other,
                        out float depth, out float u, out float v) || depth <= 0) continue;
                var point = camera + ray * depth;
                float distance = visible is { } hit ? Vector3.Distance(hit, point) : depth;
                if (distance >= error) continue;
                var normal = Vector3.Normalize(Vector3.Cross(edge, other));
                if (Vector3.Dot(ray, normal) > 0) normal = -normal;
                var correction = visible == null ? offset : desired.Target - point;
                var contact = Bind(mesh.Body, mesh.Bones, mesh.Bind, mesh.Weights, endpoint, desired, normal,
                    correction, a, b, c, u, v, out bool movingLimb);
                covered |= movingLimb;
                if (contact == null) continue;
                best = new(mesh.Body, contact, normal, visible ?? point);
                error = distance;
            }
        }
        return best;
    }

    // Combine the three vertex weights per bone once. Later frames need only these local points.
    private static SurfaceAnchor? Bind(Snapshot body, Dictionary<string, Matrix4x4> bones,
        List<Vector3> bind, List<ActorColliderMeshBuilder.BoneWeight[]> weights,
        BoneId endpoint, HeldTarget desired, Vector3 normal, Vector3 correction, int a, int b, int c, float u, float v, out bool movingLimb)
    {
        movingLimb = false;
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
                        if (parent == chain.FirstJoint)
                        {
                            movingLimb = true;
                            return null;
                        }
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
