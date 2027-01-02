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
        private readonly List<(Vector3 A, Vector3 B, Vector3 C)> _patch = [];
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

        public void ReadPatch(Snapshot body, List<Vector3> vertices, List<int> indices, Vector3 hit,
            Vector3 normal, BoneId anchor)
        {
            _normal = normal;
            _anchor = body.Frames[anchor.CanonicalName].Frame.Rotation;
            _patch.Clear();
            float radius = 3 * middle.Length();
            var center = hit - body.Origin;
            for (int i = 0; i < indices.Count; i += 3)
            {
                var a = vertices[indices[i]] - center;
                if (a.LengthSquared() > radius * radius) continue;
                var b = vertices[indices[i + 1]] - center;
                var c = vertices[indices[i + 2]] - center;
                _patch.Add((a, b, c));
            }
        }

        public HeldTarget Place(HeldTarget capture, Vector3 hit, Vector3 normalAtHit)
        {
            bool world = _patch.Count == 0;
            if (world) _normal = normalAtHit;
            // Centre the palm over the hit. Keep the existing curl and turn the fingers with the hand.
            var turn = IKService.FromTo(facing, -_normal);
            var centre = middle * .5f;
            var along = Vector3.Normalize(Vector3.Transform(middle, turn));
            // Point the fingers away from the elbow along the surface. When approaching
            // straight on there is no preferred direction, so preserve the hand's roll.
            // As the elbow straightens the shoulder is the reliable direction of approach.
            float length = Vector3.Distance(shoulder, elbow) + Vector3.Distance(elbow, wrist);
            float extension = Math.Clamp((Vector3.Distance(hit, shoulder) - length + middle.Length()) / middle.Length(), 0, 1);
            var reach = hit - Vector3.Lerp(elbow, shoulder, extension);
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
                float closest = world ? -Vector3.Dot(p, _normal) : float.PositiveInfinity;
                foreach (var (a, b, c) in _patch)
                {
                    if (!RayDepth(p, _normal, a, b - a, c - a, out var depth, out _, out _)) continue;
                    if (MathF.Abs(depth) < MathF.Abs(closest)) closest = depth;
                }
                if (closest < width) clearances.Add((Vector3.Dot(p, along), closest));
            }

            // Fit a supporting plane under the hand. A curled finger can raise the finger
            // end while the heel stays near the surface. Limit the tilt to 25 degrees.
            float lift = float.PositiveInfinity, pitch = 0;
            for (int step = 0; step <= 10; step++)
            {
                int degrees = (step + 1) / 2 * (step % 2 == 0 ? -5 : 5);
                float angle = degrees * MathF.PI / 180;
                float rise = MathF.Sin(angle);
                float needed = 0;
                foreach (var sample in clearances)
                    needed = MathF.Max(needed, sample.Lift - sample.Along * rise);
                if (needed >= lift) continue;
                lift = needed;
                pitch = angle;
            }
            turn = Quaternion.CreateFromAxisAngle(across, -pitch) * turn;
            var inverse = Quaternion.Inverse(_anchor);
            var offsetWorld = _normal * lift - Vector3.Transform(centre, turn);
            return capture with
            {
                // Allow a slight extension at the wrist so the elbow stays on the outside.
                Approach = Vector3.Transform(Vector3.Normalize(middle) + facing * .3f,
                    Quaternion.Inverse(_anchor * capture.Rotation)),
                Target = capture.Target + Vector3.Transform(offsetWorld, inverse),
                Rotation = Quaternion.Normalize(inverse * turn * _anchor * capture.Rotation),
            };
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
