using System.Numerics;
using Poser.Domain.Identity;
using Poser.Domain.Posing;

namespace Poser.Game.Posing;

public sealed partial class ActorColliderCapture
{
    // One placement uses the current glove or hand mesh. No mesh survives the click.
    private sealed class Palm(Vector3 wrist, Vector3 middle, Vector3 facing, float width, Vector3 elbow, Vector3 shoulder)
    {
        private readonly List<Vector3> _skin = [];
        private List<(Vector3 A, Vector3 B, Vector3 C)> _patch = [];
        private Quaternion _anchor = Quaternion.Identity;
        private Vector3 _normal;

        public static Palm? Measure(Snapshot body, BoneId endpoint)
        {
            if (IkChains.ForEndpoint(endpoint.CanonicalName) is not { IsArm: true } arm ||
                !body.Frames.TryGetValue(arm.FirstJoint, out var shoulder) ||
                !body.Frames.TryGetValue(arm.SecondJoint, out var elbow)) return null;
            var side = endpoint.CanonicalName[^1];
            if (!body.Frames.TryGetValue($"j_naka_a_{side}", out var middle) ||
                !body.Frames.TryGetValue($"j_hito_a_{side}", out var index) ||
                !body.Frames.TryGetValue($"j_ko_a_{side}", out var little)) return null;
            var wrist = body.Frames[endpoint.CanonicalName].Frame.Position;
            var forward = middle.Frame.Position - wrist;
            var across = index.Frame.Position - little.Frame.Position;
            var normal = Vector3.Cross(forward, across);
            if (normal.LengthSquared() < 1e-10f) return null;
            return new(wrist, forward, Vector3.Normalize(side == 'l' ? normal : -normal), across.Length(), elbow.Frame.Position, shoulder.Frame.Position);
        }

        public void AddHandMesh(Snapshot body, List<Vector3> vertices, List<int> indices,
            List<ActorColliderMeshBuilder.BoneWeight[]> weights, BoneId endpoint)
        {
            var used = new bool[vertices.Count];
            foreach (int i in indices)
            {
                if (used[i]) continue;
                used[i] = true;
                var offset = vertices[i] + body.Origin - wrist;
                if (offset.LengthSquared() > 9 * middle.LengthSquared()) continue;
                foreach (var influence in weights[i])
                {
                    if (influence.Weight < .5f) continue;
                    for (string? name = influence.Bone; name != null && body.Joints.TryGetValue(name, out var joint); name = joint.Parent)
                    {
                        if (name != endpoint.CanonicalName) continue;
                        _skin.Add(offset);
                        break;
                    }
                }
            }
        }

        public void SelectPatch(List<(Vector3 A, Vector3 B, Vector3 C)> patch, Vector3 normal, Quaternion anchor)
        {
            _normal = normal;
            _anchor = anchor;
            _patch = patch;
        }

        // Include adjacent clothing pieces even when the point itself was on bare skin.
        public void AddPatch(List<(Vector3 A, Vector3 B, Vector3 C)> patch, Snapshot body,
            List<Vector3> vertices, List<int> indices, Vector3 hit)
        {
            float radius = 3 * middle.Length();
            var center = hit - body.Origin;
            for (int i = 0; i < indices.Count; i += 3)
            {
                var a = vertices[indices[i]] - center;
                if (a.LengthSquared() > radius * radius) continue;
                var b = vertices[indices[i + 1]] - center;
                var c = vertices[indices[i + 2]] - center;
                patch.Add((a, b, c));
            }
        }

        public HeldTarget? Place(HeldTarget capture, Vector3 hit, Vector3 normalAtHit)
        {
            bool world = _patch.Count == 0;
            if (world) _normal = normalAtHit;
            // Centre the palm over the hit. Keep the existing curl and turn the fingers with the hand.
            var turn = IKService.FromTo(facing, -_normal);
            var centre = middle * .5f;
            var along = Vector3.Normalize(Vector3.Transform(middle, turn));
            // A nearly straight arm has little freedom to turn the elbow.
            float upper = Vector3.Distance(shoulder, elbow), lower = Vector3.Distance(elbow, wrist);
            var reach = hit - elbow;
            if (Vector3.Dot(reach, hit - shoulder) < 0 || (hit - shoulder).Length() > upper)
                reach = hit - shoulder;
            var tangent = reach - _normal * Vector3.Dot(reach, _normal);
            if (tangent.Length() > width)
            {
                float angle = MathF.Atan2(Vector3.Dot(_normal, Vector3.Cross(along, tangent)), Vector3.Dot(along, tangent));
                turn = Quaternion.CreateFromAxisAngle(_normal, angle) * turn;
                along = Vector3.Normalize(tangent);
            }
            var across = Vector3.Cross(_normal, along);
            // Group nearby mesh samples in the plane of the hand. The lowest point of each
            // group must clear the surface directly beneath it, including under bent fingers.
            var pads = new Dictionary<(int, int), Vector3>();
            foreach (var offset in _skin)
            {
                var p = Vector3.Transform(offset - centre, turn);
                var cell = ((int)MathF.Round(Vector3.Dot(p, along) * 6 / width),
                    (int)MathF.Round(Vector3.Dot(p, across) * 6 / width));
                if (!pads.TryGetValue(cell, out var low) || Vector3.Dot(p - low, _normal) < 0)
                    pads[cell] = p;
            }
            var clearances = new List<(float Along, float Lift)>();
            foreach (var p in pads.Values)
            {
                float outer = world ? -Vector3.Dot(p, _normal) : float.NegativeInfinity;
                foreach (var (a, b, c) in _patch)
                {
                    if (!RayDepth(p, _normal, a, b - a, c - a, out var depth, out _, out _)) continue;
                    // A garment over skin has two hits. Clear the outer layer even when
                    // the finger starts nearer to the skin underneath.
                    if (MathF.Abs(depth) < width) outer = MathF.Max(outer, depth);
                }
                if (float.IsFinite(outer)) clearances.Add((Vector3.Dot(p, along), outer));
            }

            // Fit a supporting plane under the hand. A curled finger can raise the finger
            // end while the heel stays near the surface. Limit the tilt to 25 degrees.
            float lift = float.PositiveInfinity, pitch = 0;
            var approach = Vector3.Normalize(middle) + facing * .3f;
            for (int step = 0; step <= 10; step++)
            {
                int degrees = (step + 1) / 2 * (step % 2 == 0 ? -5 : 5);
                float angle = degrees * MathF.PI / 180;
                float rise = MathF.Sin(angle);
                float needed = 0;
                foreach (var sample in clearances)
                    needed = MathF.Max(needed, sample.Lift - sample.Along * rise);
                if (needed >= lift) continue;
                var candidate = Quaternion.CreateFromAxisAngle(across, -angle) * turn;
                var target = _normal * needed - Vector3.Transform(centre, candidate);
                if (!FitsArm(target, candidate)) continue;
                lift = needed;
                pitch = angle;
            }
            if (!float.IsFinite(lift)) return null;
            turn = Quaternion.CreateFromAxisAngle(across, -pitch) * turn;
            var inverse = Quaternion.Inverse(_anchor);
            var offsetWorld = _normal * lift - Vector3.Transform(centre, turn);
            return capture with
            {
                // Allow a slight extension at the wrist so the elbow stays on the outside.
                Approach = Vector3.Transform(approach,
                    Quaternion.Inverse(_anchor * capture.Rotation)),
                Target = capture.Target + Vector3.Transform(offsetWorld, inverse),
                Rotation = Quaternion.Normalize(inverse * turn * _anchor * capture.Rotation),
            };

            // The possible elbows form a circle about the shoulder-to-wrist line. Predict
            // the same point on it that ApplySwivel chooses, then check the forearm segment.
            bool FitsArm(Vector3 target, Quaternion rotation)
            {
                var axis = hit + target - shoulder;
                float distance = axis.Length();
                if (distance > upper + lower || distance <= MathF.Abs(upper - lower)) return false;
                axis /= distance;
                float alongArm = (distance * distance + lower * lower - upper * upper) / (2 * distance);
                var direction = Vector3.Transform(approach, rotation);
                var radial = direction - axis * Vector3.Dot(direction, axis);
                var arm = axis * alongArm;
                if (radial.LengthSquared() > 1e-8f)
                    arm += Vector3.Normalize(radial) * MathF.Sqrt(MathF.Max(0, lower * lower - alongArm * alongArm));
                if (Vector3.Dot(arm, Vector3.Transform(middle, rotation)) <= 0) return false;
                if (world) return Vector3.Dot(target - arm, _normal) >= 0;
                foreach (var (a, b, c) in _patch)
                    if (RayDepth(target, -arm, a, b - a, c - a, out float fraction, out _, out _) &&
                        fraction is > 0 and < 1) return false;
                return true;
            }
        }
    }

    private static bool RayDepth(Vector3 origin, Vector3 ray, Vector3 a, Vector3 edge, Vector3 other,
        out float depth, out float u, out float v)
    {
        depth = u = v = 0;
        var across = Vector3.Cross(ray, other);
        float det = Vector3.Dot(edge, across);
        if (det == 0) return false;
        var offset = origin - a;
        u = Vector3.Dot(offset, across) / det;
        if (u < 0 || u > 1) return false;
        var cross = Vector3.Cross(offset, edge);
        v = Vector3.Dot(ray, cross) / det;
        if (v < 0 || u + v > 1) return false;
        depth = Vector3.Dot(other, cross) / det;
        return float.IsFinite(depth);
    }
}
