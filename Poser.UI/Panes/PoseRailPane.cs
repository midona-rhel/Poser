using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Poser.UI.Controls;
using Poser.Application.Viewport;
using Poser.Application.Presentation;
using Poser.Domain.Identity;
using Poser.UI.Widgets;
using static Poser.UI.Widgets.ButtonWidgets;
using static Poser.UI.Widgets.TextWidgets;
using static Poser.UI.Widgets.Themes;
using static Poser.UI.Widgets.ValueEdits;

namespace Poser.UI;

/// <summary>
/// Inspector rail for the shell's right column. It draws selection context,
/// group actions, the compact gizmo, and sections for the primary selection.
/// </summary>
public class PoseRailPane
{
    private readonly PoseInspectorPane _inspector;
    private readonly ManipulationState _manipulation;
    private readonly ICameraProjection _camera;
    private readonly ICameraControl _cameraValues;
    private CameraId? _joyCameraId;
    private readonly IOverlayControl _overlayValues;
    private OverlayId? _padOverlayId;


    // Measure the total rotation from the frame at the start of the drag.
    private int _dragAxis = -1;
    private Vector3 _dragAxisModel;
    private Vector2 _dragTangent;
    private Vector2 _dragOrigin;
    private float _dragDistance;
    private float _dragAngle;
    private RingHit? _hoverHit;
    private Quaternion _dragFrame = Quaternion.Identity;
    private Vector3 _dragAxisWorld;

    // Right-clicking a ring restricts rotations to that axis until it is unlocked.
    private int _lockedAxis = RotationGizmoRings.NoLock;
    private Vector2 _joyAccumulated;


    public PoseRailPane(
        PoseInspectorPane inspector,
        ICameraProjection camera,
        ICameraControl cameraValues,
        IOverlayControl overlayValues,
        ManipulationState manipulation)
    {
        _manipulation = manipulation;
        _inspector = inspector;
        _camera = camera;
        _cameraValues = cameraValues;
        _overlayValues = overlayValues;
    }

    public void Draw(Vector2 origin, Vector2 size)
    {
        _inspector.RefreshSelection();
        float s = ImGuiHelpers.GlobalScale;
        var dl = ImGui.GetWindowDrawList();
        _inspector.DrawInspector(origin, size, (position, diameter) =>
        {
            if (!_inspector.IsMultiEntitySelection && _inspector.IsCameraSelection)
                DrawCameraJoystick(dl, position, diameter, s);
            else if (!_inspector.IsMultiEntitySelection && _inspector.IsOverlaySelection)
                DrawOverlayPad(dl, position, diameter, s);
            else
                DrawRotationGizmo(dl, position, diameter, s);
        }, _camera, _manipulation);
    }

    private const float JoystickRadiansPerSecond = 1.1f;

    private bool _joyRolling;
    private Vector2 _joyOrigin;
    private float _joyRollStartAngle;
    private float _joyRollStartValue;

    private void DrawCameraJoystick(
        ImDrawListPtr dl, Vector2 cursor, float width, float s)
    {
        float d = width;
        var center = new Vector2(cursor.X + width / 2f, cursor.Y + d / 2f);
        float ringRadius = d / 2f - 6f * s;
        float discRadius = ringRadius - 10f * s;

        var camera = _inspector.BallCamera();
        bool canEdit = camera is { IsLocked: false };

        ImGui.SetCursorScreenPos(new Vector2(center.X - d / 2f, cursor.Y));
        ImGui.InvisibleButton("##rail-camera-joystick", new Vector2(d, d));
        bool active = ImGui.IsItemActive() && canEdit &&
            (ImGui.IsItemActivated() || _joyCameraId == camera?.Id);
        bool hovered = ImGui.IsItemHovered();
        var mouse = ImGui.GetMousePos();
        float mouseDistance = (mouse - center).Length();

        if (ImGui.IsItemActivated() && canEdit)
        {
            _cameraValues.Seal();
            _joyCameraId = camera!.Id;
            // Grab the ring only near the ring; everything inside is the
            // stick — and the CLICK POINT is the stick's origin, so the
            // gesture is relative from wherever the hand landed.
            _joyRolling = mouseDistance > discRadius + 2f * s;
            _joyOrigin = mouse;
            _joyAccumulated = Vector2.Zero;
            if (_joyRolling && camera != null)
            {
                _joyRollStartAngle = MathF.Atan2(
                    mouse.Y - center.Y, mouse.X - center.X);
                _joyRollStartValue = camera.Roll;
            }
        }

        if (ImGui.IsItemDeactivated() || (_joyCameraId is not null && _joyCameraId != camera?.Id))
        {
            Commit("##rail-camera-joystick");
            _joyCameraId = null;
        }

        var theme = ActiveTheme;
        dl.AddCircleFilled(center, ringRadius + 4f * s,
            ImGui.ColorConvertFloat4ToU32(ColorEx.ApplyAlpha(theme.Glass.Luminosity)));

        Vector2 knob = center;
        if (active && camera != null)
        {
            _manipulation.HoldPointer();
            if (_joyRolling)
            {
                float angle = MathF.Atan2(
                    mouse.Y - center.Y, mouse.X - center.X);
                float delta = angle - _joyRollStartAngle;
                if (delta > MathF.PI) delta -= MathF.Tau;
                if (delta < -MathF.PI) delta += MathF.Tau;
                ChangeValue("##rail-camera-joystick", () =>
                    _cameraValues.Set(camera.Id, CameraProperties.Roll, _joyRollStartValue + delta));
                // The same hide and readout a world drag gets.
                _manipulation.HoldDragFromShell(
                    mouse + new Vector2(18f, 14f) * s,
                    $"Roll  {delta * (180f / MathF.PI):+0.0;-0.0}°");
            }
            else
            {
                // Deflection measures from the CLICK POINT, and dragging
                // past the disc just holds full deflection.
                var offset = mouse - _joyOrigin;
                float length = offset.Length();
                if (length > discRadius)
                    offset *= discRadius / length;
                knob = center + offset;
                // Deflection is a VELOCITY: pan at the deliberate rate,
                // through the property that actually drives this camera
                // kind — Pan for an orbit camera, Rotation for a free one.
                var fraction = offset / discRadius;
                float dt = ImGui.GetIO().DeltaTime;
                float stepX = fraction.X * JoystickRadiansPerSecond * dt;
                // Screen-down drags the view down: vertical inverts.
                float stepY = -fraction.Y * JoystickRadiansPerSecond * dt;
                // A free camera turns the way the stick points; its
                // rotation runs the other way from an orbit pan.
                if (camera.Kind == global::Poser.Domain.Scene.CameraKind.Free)
                    ChangeValue("##rail-camera-joystick", () =>
                        _cameraValues.Set(camera.Id, CameraProperties.Rotation, camera.Rotation with
                    {
                        X = camera.Rotation.X - stepX,
                        Y = camera.Rotation.Y - stepY,
                    }));
                else
                    ChangeValue("##rail-camera-joystick", () =>
                        _cameraValues.Set(camera.Id, CameraProperties.Pan, camera.Pan with
                    {
                        X = camera.Pan.X + stepX,
                        Y = camera.Pan.Y + stepY,
                    }));
                _joyAccumulated += new Vector2(stepX, stepY);
                _manipulation.HoldDragFromShell(
                    mouse + new Vector2(18f, 14f) * s,
                    $"X {_joyAccumulated.X * (180f / MathF.PI):+0.0;-0.0}°  "
                    + $"Y {_joyAccumulated.Y * (180f / MathF.PI):+0.0;-0.0}°");
            }
        }

        // The white roll ring, brightening under the pointer or a roll drag.
        bool ringHot = (active && _joyRolling) ||
            (hovered && !active && mouseDistance > discRadius + 2f * s &&
             mouseDistance < ringRadius + 8f * s);
        dl.AddCircle(center, ringRadius,
            ImGui.ColorConvertFloat4ToU32(ColorEx.ApplyAlpha(
                theme.Text with { W = ringHot ? 0.9f : 0.45f })),
            0, (ringHot ? 2.5f : 1.5f) * s);

        // The stick: a faint travel boundary and the knob.
        dl.AddCircle(center, discRadius,
            ImGui.ColorConvertFloat4ToU32(ColorEx.ApplyAlpha(
                theme.Text with { W = 0.12f })), 0, 1f * s);
        var knobColor = canEdit
            ? theme.Text with { W = active && !_joyRolling ? 1f : 0.8f }
            : theme.Text.Fade(theme.Chrome.DisabledOpacity);
        dl.AddCircleFilled(knob, 7f * s,
            ImGui.ColorConvertFloat4ToU32(ColorEx.ApplyAlpha(knobColor)));

        if (hovered && !active)
        {
            bool overRing = mouseDistance > discRadius + 2f * s;
            HoverHelp.Explain("rail-camera-joystick",
                mouse - new Vector2(4f, 4f), mouse + new Vector2(4f, 4f),
                overRing ? "Roll the camera" : "Pan the camera");
        }

    }

    // ── The overlay pad ──────────────────────────────────────────────
    // Same footprint as the rotation ball. The disc maps pointer deltas
    // directly to overlay screen-pixel movement. Overlays do not rotate.

    private Vector2 _padOffset;

    private void DrawOverlayPad(
        ImDrawListPtr dl, Vector2 cursor, float width, float s)
    {
        float d = width;
        var center = new Vector2(cursor.X + width / 2f, cursor.Y + d / 2f);
        float ringRadius = d / 2f - 6f * s;
        float discRadius = ringRadius - 10f * s;

        var node = _inspector.RailOverlayNode();
        bool canEdit = node != null;

        ImGui.SetCursorScreenPos(new Vector2(center.X - d / 2f, cursor.Y));
        ImGui.InvisibleButton("##rail-overlay-pad", new Vector2(d, d));
        bool active = ImGui.IsItemActive() && canEdit;
        bool hovered = ImGui.IsItemHovered();
        var mouse = ImGui.GetMousePos();

        if (ImGui.IsItemActivated() && canEdit)
        {
            _padOverlayId = node!.Id;
            _padOffset = Vector2.Zero;
        }

        var theme = ActiveTheme;
        dl.AddCircleFilled(center, ringRadius + 4f * s,
            ImGui.ColorConvertFloat4ToU32(ColorEx.ApplyAlpha(theme.Glass.Luminosity)));

        Vector2 knob = center;
        if (active && _padOverlayId is { } id && _overlayValues.Read(id) is not null)
        {
            _manipulation.HoldPointer();
            // Apply this frame's pointer delta directly.
            var step = ImGui.GetIO().MouseDelta;
            if (step != Vector2.Zero)
                ChangeValue("##rail-overlay-pad",
                    () => _overlayValues.Update(id, OverlayProperties.Position, position => position + step));
            // The knob shows the gesture, clamped to the disc, and
            // springs home on release.
            _padOffset += step;
            // The same hide and readout every rail drag gets: the move
            // since the press, in screen pixels.
            _manipulation.HoldDragFromShell(
                mouse + new Vector2(18f, 14f) * s,
                $"X {_padOffset.X / s:+0;-0} px  Y {_padOffset.Y / s:+0;-0} px");
            var shown = _padOffset;
            float length = shown.Length();
            if (length > discRadius)
                shown *= discRadius / length;
            knob = center + shown;
        }

        if (ImGui.IsItemDeactivated())
        {
            Commit("##rail-overlay-pad");
            _padOverlayId = null;
        }

        // The pad: a faint travel boundary and the knob.
        dl.AddCircle(center, discRadius,
            ImGui.ColorConvertFloat4ToU32(ColorEx.ApplyAlpha(
                theme.Text with { W = 0.12f })), 0, 1f * s);
        var knobColor = canEdit
            ? theme.Text with { W = active ? 1f : 0.8f }
            : theme.Text.Fade(theme.Chrome.DisabledOpacity);
        dl.AddCircleFilled(knob, 7f * s,
            ImGui.ColorConvertFloat4ToU32(ColorEx.ApplyAlpha(knobColor)));

        if (hovered && !active)
            HoverHelp.Explain("rail-overlay-pad",
                mouse - new Vector2(4f, 4f), mouse + new Vector2(4f, 4f),
                "Move the overlay");

    }

    private void DrawRotationGizmo(ImDrawListPtr dl, Vector2 cursor, float width, float s)
    {
        float d = width;
        var center = new Vector2(cursor.X + width / 2f, cursor.Y + d / 2f);
        float widgetRadius = d / 2f - 14f * s; // roll ring adds +8px outside
        float pickTolerance = 8f * s;

        ImGui.SetCursorScreenPos(new Vector2(center.X - d / 2f, cursor.Y));
        ImGui.InvisibleButton("##rail-gizmo", new Vector2(d, d));
        // A held drag rides the mouse button, not the item: the shell can
        // fade to nothing under it and rebuild its items without the drag
        // ending until the button is released.
        bool active = ImGui.IsItemActive()
            || (_dragAxis >= 0 && ImGui.IsMouseDown(ImGuiMouseButton.Left));
        bool hovered = ImGui.IsItemHovered();
        var io = ImGui.GetIO();
        var mouse = ImGui.GetMousePos();

        var (frameWorld, axisConversion, canEdit) =
            _inspector.GizmoWorldContext();
        if (active && _dragAxis >= 0)
        {
            frameWorld = Quaternion.Normalize(
                Quaternion.CreateFromAxisAngle(_dragAxisWorld, _dragAngle) *
                _dragFrame);
        }

        dl.AddCircleFilled(center, widgetRadius + 12f * s,
            ImGui.ColorConvertFloat4ToU32(
                ColorEx.ApplyAlpha(ActiveTheme.Glass.Luminosity)));

        // The inspector's own direction-only projection, straight at the
        // fixed widget centre — no perspective and no recentring, so the
        // widget's shape and size never depend on where the actor stands
        // on screen. The world ball instead anchors to the projected pivot.
        var rings = RotationGizmoRings.Project(
            _camera, center, frameWorld, widgetRadius);
        if (!rings.Valid)
            return;

        int hoverAxis = -1;
        _hoverHit = null;
        if (hovered &&
            RotationGizmoRings.HitTest(rings, mouse, pickTolerance, _lockedAxis)
                is { } hit)
        {
            hoverAxis = hit.Axis;
            _hoverHit = hit;
        }

        // Right-click outside the rings to release the axis lock.
        if (hovered && !active
            && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            _lockedAxis = hoverAxis >= 0 && hoverAxis != _lockedAxis
                ? hoverAxis
                : RotationGizmoRings.NoLock;
        }

        RotationGizmoRings.Draw(
            dl, rings, hoverAxis, active ? _dragAxis : -1,
            drawRearArcs: true, s, _lockedAxis);

        if (ImGui.IsItemActivated() && canEdit && hoverAxis >= 0 &&
            _hoverHit is { } grabHit)
        {
            _dragAxis = hoverAxis;
            var axisWorld = RotationGizmoRings.AxisWorld(rings, hoverAxis);
            _dragAxisModel = Vector3.Normalize(Vector3.Transform(
                axisWorld, Quaternion.Inverse(axisConversion)));
            _dragTangent = RotationGizmoRings.PositiveTangent(
                rings, grabHit, mouse);
            _dragOrigin = mouse;
            _dragDistance = 0f;
            _dragAngle = 0f;
            _dragFrame = frameWorld;
            _dragAxisWorld = axisWorld;
        }

        if (active && _dragAxis >= 0)
        {
            _manipulation.HoldPointer();
            // The same hide and the same readout a world drag gets.
            _manipulation.HoldDragFromShell(
                mouse + new Vector2(18f, 14f) * s,
                $"{RotationGizmoRings.AxisName(_dragAxis)}  {_dragAngle * (180f / MathF.PI):+0.0;-0.0}°");
            float newDistance = Vector2.Dot(mouse - _dragOrigin, _dragTangent);
            float delta = (newDistance - _dragDistance) *
                RotationGizmoRings.ModifierMultiplier(io);
            _dragDistance = newDistance;
            if (delta != 0f)
            {
                _dragAngle += delta / RotationGizmoRings.PixelsPerRadian;
                _inspector.RotateSelectionGizmo(
                    Quaternion.CreateFromAxisAngle(
                        _dragAxisModel, _dragAngle));
            }
        }

        if (_dragAxis >= 0 && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            _inspector.CommitRotation();
            _dragAxis = -1;
            _dragAngle = 0f;
            _dragDistance = 0f;
        }

        if (hovered && !active && hoverAxis >= 0)
        {
            // Ring emphasis only — no cursor-following markers.
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            var ringMouse = ImGui.GetMousePos();
            HoverHelp.Explain("rail-gizmo-ring",
                ringMouse - new Vector2(4f, 4f), ringMouse + new Vector2(4f, 4f),
                $"{RotationGizmoRings.AxisName(hoverAxis)} · drag along the ring to rotate · Shift faster, Ctrl finer · "
                + (_lockedAxis == hoverAxis
                    ? "right-click to unlock this axis"
                    : "right-click to lock this axis"));
        }

    }
}
