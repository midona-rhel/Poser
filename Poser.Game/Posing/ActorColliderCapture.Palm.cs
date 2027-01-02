using System.Numerics;
using Poser.Domain.Identity;
using Poser.Domain.Posing;

namespace Poser.Game.Posing;

public sealed partial class ActorColliderCapture
{
    // The drag uses the hand as it was when the pointer went down.
    private sealed class Palm(Vector3 wrist, Vector3 middle, Vector3 facing, float width,
        Vector3 elbow, Vector3 shoulder, Vector3 pivot, Quaternion upperRotation, Quaternion chest)
    {
        private readonly Dictionary<(int, int), Vector3> _pads = [];
        private readonly List<(float Along, float Lift)> _clearances = [];
        private List<(Vector3 A, Vector3 B, Vector3 C)> _patch = [];
        private readonly List<(Vector2 Min, Vector2 Max)> _bounds = [];
        private Quaternion _anchor = Quaternion.Identity;
        private Vector3 _normal;
        private Quaternion? _lastTurn;
        private Vector3 _lastHit;
        private Vector3? _lastForearm;

        // When the hand hides the contact, search only within a hand's length.
        public float Length => 2 * middle.Length();

        public static Palm? Measure(Snapshot body, BoneId endpoint)
        {
            if (IkChains.ForEndpoint(endpoint.CanonicalName) is not { IsArm: true } arm ||
                !body.Frames.TryGetValue("j_sebo_c", out var chest) ||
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
            var pivot = body.Frames.TryGetValue(arm.Clavicle!, out var collar)
                ? collar.Frame.Position : shoulder.Frame.Position;
            return new(wrist, forward, Vector3.Normalize(side == 'l' ? normal : -normal), across.Length(),
                elbow.Frame.Position, shoulder.Frame.Position, pivot, shoulder.Frame.Rotation, chest.Frame.Rotation);
        }

        public void AddHandMesh(Snapshot body, List<Vector3> vertices, List<int> indices,
            List<ActorColliderMeshBuilder.BoneWeight[]> weights, BoneId endpoint)
        {
            // Keep the outermost skin sample in each cell once for the whole drag.
            var forward = Vector3.Normalize(middle);
            var lateral = Vector3.Cross(facing, forward);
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
                        var point = offset - middle * .5f;
                        var cell = ((int)MathF.Round(Vector3.Dot(point, forward) * 6 / width),
                            (int)MathF.Round(Vector3.Dot(point, lateral) * 6 / width));
                        if (!_pads.TryGetValue(cell, out var low) || Vector3.Dot(point - low, facing) > 0)
                            _pads[cell] = point;
                        break;
                    }
                }
            }
        }

        public void SelectPatch(List<(Vector3 A, Vector3 B, Vector3 C)> patch, Vector3 normal, Quaternion anchor)
        {
            // Estimate the slope across the whole palm.
            // Weight by projected area and taper toward the edge of the palm.
            var sum = Vector3.Zero;
            foreach (var (a, b, c) in patch)
            {
                var centre = (a + b + c) / 3;
                float weight = 1 - centre.LengthSquared() / (width * width);
                if (weight <= 0) continue;
                var area = Vector3.Cross(b - a, c - a);
                float size = area.Length();
                if (size == 0) continue;
                sum += area * (weight * weight * Vector3.Dot(area, normal) / size);
            }
            _normal = sum.LengthSquared() > 1e-12f ? Vector3.Normalize(sum) : normal;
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
            float travel = Vector3.Distance(hit, _lastHit) / width;
            // Limit the change in slope, not the distance the contact may travel.
            // At a seam the palm can bridge both faces while the fingers turn.
            if (_lastTurn is { } last)
            {
                var oldNormal = -Vector3.Transform(facing, last);
                var slope = IKService.FromTo(oldNormal, _normal);
                float angle = 2 * MathF.Acos(Math.Clamp(MathF.Abs(slope.W), 0, 1));
                float limit = MathF.Min(MathF.PI / 18, 2 * travel + MathF.PI / 180);
                if (angle > limit)
                    _normal = Vector3.Transform(oldNormal, Quaternion.Slerp(Quaternion.Identity, slope, limit / angle));
            }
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
            var inverse = Quaternion.Inverse(_anchor);
            var original = _anchor * capture.Rotation;
            var best = float.PositiveInfinity;
            HeldTarget? result = null;
            Vector3 bestForearm = default;
            // All clearance rays are parallel. Project each triangle once so a
            // finger sample only tests triangles below it, even as the hand turns.
            var horizontal = along;
            var vertical = Vector3.Cross(_normal, horizontal);
            Vector2 Project(Vector3 p) => new(Vector3.Dot(p, horizontal), Vector3.Dot(p, vertical));
            _bounds.Clear();
            foreach (var triangle in _patch)
            {
                var a = Project(triangle.A);
                var b = Project(triangle.B);
                var c = Project(triangle.C);
                _bounds.Add((Vector2.Min(a, Vector2.Min(b, c)), Vector2.Max(a, Vector2.Max(b, c))));
            }

            // Prefer a small turn, but allow a larger correction when the slope
            // changes faster than the hand can follow in one sample.
            if (_lastTurn is { } previous)
            {
                // Transport the last heading onto the new surface.
                turn = IKService.FromTo(Vector3.Transform(facing, previous), -_normal) * previous;
                along = Vector3.Normalize(Vector3.Transform(middle, turn));
                Fit(turn, along);
                ReadOnlySpan<float> corrections = [5, 10, 20, 30];
                foreach (float degrees in corrections)
                {
                    if (result != null) break;
                    TryHeading(degrees * MathF.PI / 180);
                    TryHeading(-degrees * MathF.PI / 180);
                }
            }
            else
            {
                for (int i = 0; i < 12; i++) TryHeading(i * MathF.Tau / 12);
            }
            if (result != null)
            {
                _lastHit = hit;
                _lastForearm = bestForearm;
                _lastTurn = Quaternion.Normalize(_anchor * result.Value.Rotation * Quaternion.Inverse(original));
            }
            return result;

            void TryHeading(float angle)
            {
                var yaw = Quaternion.CreateFromAxisAngle(_normal, angle);
                Fit(yaw * turn, Vector3.Transform(along, yaw));
            }

            void Fit(Quaternion heading, Vector3 forward)
            {
                var across = Vector3.Cross(_normal, forward);
                _clearances.Clear();
                foreach (var point in _pads.Values)
                {
                    var p = Vector3.Transform(point, heading);
                    float outer = world ? -Vector3.Dot(p, _normal) : float.NegativeInfinity;
                    var sample = Project(p);
                    for (int i = 0; i < _bounds.Count; i++)
                    {
                        var (min, max) = _bounds[i];
                        if (sample.X < min.X || sample.X > max.X || sample.Y < min.Y || sample.Y > max.Y) continue;
                        var (a, b, c) = _patch[i];
                        if (!RayDepth(p, _normal, a, b - a, c - a, out var depth, out _, out _)) continue;
                        // A garment over skin has two hits. Clear the outer layer even when
                        // the finger starts nearer to the skin underneath.
                        if (MathF.Abs(depth) < width) outer = MathF.Max(outer, depth);
                    }
                    if (float.IsFinite(outer)) _clearances.Add((Vector3.Dot(p, forward), outer));
                }

                // Fit a supporting plane under the hand. A curled finger can raise the finger
                // end while the heel stays near the surface. Limit the tilt to 25 degrees.
                // During a slide, refine the tilt in one-degree steps near the last fit.
                int increment = _lastTurn == null ? 5 : 1;
                for (int step = -25; step <= 25; step += increment)
                {
                    float angle = step * MathF.PI / 180;
                    var candidate = Quaternion.CreateFromAxisAngle(across, -angle) * heading;
                    float rise = MathF.Sin(angle);
                    float lift = 0;
                    foreach (var sample in _clearances)
                        lift = MathF.Max(lift, sample.Lift - sample.Along * rise);
                    var offset = _normal * lift - Vector3.Transform(centre, candidate);
                    var target = hit + offset;
                    var collar = ArmReach.CollarTurn(pivot, shoulder, wrist, target);
                    var root = pivot + Vector3.Transform(shoulder - pivot, collar);
                    var hand = Quaternion.Normalize(candidate * original);
                    if (!ArmReach.TryElbow(root, target, upper, lower, collar * upperRotation, hand, chest,
                            out var arm, out var cost, _lastForearm)) continue;
                    cost += 5 * lift / width + 2 * angle * angle;
                    if (_lastTurn is { } prior)
                        cost += 32 * (1 - MathF.Abs(Quaternion.Dot(prior, candidate)));
                    if (cost >= best || !Clear(offset, arm)) continue;
                    best = cost;
                    bestForearm = arm / lower;
                    result = capture with
                    {
                        Approach = Vector3.Transform(bestForearm, Quaternion.Inverse(hand)),
                        Target = capture.Target + Vector3.Transform(offset, inverse),
                        Rotation = Quaternion.Normalize(inverse * hand),
                    };
                }
            }

            bool Clear(Vector3 offset, Vector3 arm)
            {
                if (world) return Vector3.Dot(offset - arm, _normal) >= 0;
                foreach (var (a, b, c) in _patch)
                    if (RayDepth(offset, -arm, a, b - a, c - a, out float fraction, out _, out _) &&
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
