using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Poser.Application.Viewport;
using Poser.Domain.Preferences;
using Poser.Domain.Transforms;
using Poser.UI.Controls;
using Poser.UI.Widgets;
using static Poser.UI.Widgets.Themes;

namespace Poser.UI;

public partial class PoseInspectorPane
{
    private static readonly string[] PlaneNames = ["YZ", "XZ", "XY"];

    // Keep the grab in scene coordinates even if the Inspector moves or fades during the drag.
    private sealed class PlaneDrag(WorldGizmo.Layout layout, int axis, Matrix4x4 inverse,
        Vector2 mouse, Vector2 scenePoint, Vector3 hit)
    {
        public readonly WorldGizmo.Layout Layout = layout;
        public readonly int Axis = axis;
        public readonly Matrix4x4 Inverse = inverse;
        public readonly Vector2 MouseOffset = scenePoint - mouse;
        public Vector3 Previous = hit;
        public Vector3 Distance;
    }

    private PlaneDrag? _planeDrag;

    private void DrawPlaneHandles(Vector2 origin, float available, Transform current, bool editable,
        ICameraProjection camera, ManipulationState manipulation)
    {
        float scale = ImGuiHelpers.GlobalScale;
        var io = ImGui.GetIO();
        var layout = _planeDrag?.Layout;
        var model = Matrix4x4.Identity;
        if (layout == null)
        {
            if (_primary?.Bone is { } bone)
            {
                if (_viewport.GetSkeletonModelMatrix(bone) is not { } matrix) return;
                model = matrix;
            }
            if (!Matrix4x4.Decompose(model, out _, out var rotation, out _)) return;
            var pivot = _primary?.Bone is { } id ? _transformEditing.ParentPivotFor(id) : null;
            var projection = WorldGizmoProjection.Create(camera, io.DisplaySize,
                Vector3.Transform(pivot ?? current.Position, model),
                WorldGizmo.HandleSpan * _configuration.Visual.Gizmo.GizmoScale * scale);
            if (projection == null) return;
            var frame = WorldGizmo.TranslationFrame(_editorState.TransformOrientation,
                Quaternion.Normalize(rotation * current.Rotation));
            layout = WorldGizmo.Build(projection, TransformTool.Move, frame,
                Quaternion.Identity, Quaternion.Identity, scale);
        }

        float height = ActiveTheme.Controls.WorkspaceHeight * scale;
        float slot = MathF.Min(InspectorStyle.GizmoSize * scale, available) / 3f;
        if (slot <= 0f) return;
        var size = new Vector2(slot, height);
        Span<Vector2> points = stackalloc Vector2[4];
        for (int axis = 0; axis < 3; axis++)
        {
            if (!layout.PlaneVisible[axis]) continue;
            var start = origin + new Vector2(slot * axis, 0);
            var quad = layout.PlaneQuad[axis];
            var center = (quad[0] + quad[1] + quad[2] + quad[3]) / 4f;
            float radius = 0;
            for (int i = 0; i < 4; i++)
            {
                points[i] = quad[i] - center;
                radius = MathF.Max(radius, MathF.Max(MathF.Abs(points[i].X), MathF.Abs(points[i].Y)));
            }
            if (radius <= 0f) continue;
            float fit = (MathF.Min(slot, height) - ActiveTheme.Spacing.Four * scale) / (2f * radius);
            for (int i = 0; i < 4; i++)
                points[i] = start + size / 2f + points[i] * fit;

            ImGui.SetCursorScreenPos(start);
            ImGui.InvisibleButton("##move-" + PlaneNames[axis], size);
            bool hover = editable && ImGui.IsItemHovered() && _planeDrag == null;
            WorldGizmo.DrawPlane(ImGui.GetWindowDrawList(), axis, points, hover || _planeDrag?.Axis == axis, scale);
            if (!hover) continue;
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            HoverHelp.Explain("move-" + PlaneNames[axis], start, start + size,
                $"Drag to move in the {PlaneNames[axis]} plane. Shift moves faster and Ctrl moves more slowly.");
            if (!ImGui.IsItemActivated() || _gestureRestartSuppressed || _cleanGesture != null ||
                !Matrix4x4.Invert(model, out var inverse)) continue;
            var view = layout.Projection;
            if (view.RayPlane(center, view.Pivot, layout.SignedTranslateAxis(axis)) is not { } hit) continue;
            BeginTransformSession(current, TransformOperation.Translate);
            if (_cleanGesture != null)
                _planeDrag = new PlaneDrag(layout, axis, inverse, io.MousePos, center, hit);
        }

        if (_planeDrag is not { } drag || _dragStart is not { } initial) return;
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            CommitTransformSession();
            ClearTransformSession();
            return;
        }

        manipulation.HoldPointer();
        manipulation.HoldDragFromShell(io.MousePos + new Vector2(height), PlaneNames[drag.Axis]);
        var frozen = drag.Layout.Projection;
        var normal = drag.Layout.SignedTranslateAxis(drag.Axis);
        if (frozen.RayPlane(io.MousePos + drag.MouseOffset, frozen.Pivot, normal) is not { } next) return;
        var step = WorldGizmo.TranslationStep(WorldHandleKind.TranslatePlane, next, drag.Previous, normal);
        drag.Previous = next;
        if (step == Vector3.Zero) return;
        drag.Distance += Vector3.TransformNormal(step * RotationGizmoRings.ModifierMultiplier(io), drag.Inverse);
        var config = _configuration.Config.Gizmo;
        float snap = config.AllowHoldSnap && ImGui.IsKeyDown(ImGuiKey.Z)
            ? GizmoSnap.Increment(config.SnapLinearStep, io.KeyShift) : 0f;
        var position = initial.Position + GizmoSnap.Snap(drag.Distance, snap);
        ApplyTransformSession(initial with { Position = position });
        if (_cleanDisplayedCurrent is { } applied && Vector3.DistanceSquared(applied.Position, position) > 1e-10f)
            drag.Distance = applied.Position - initial.Position;
    }
}
