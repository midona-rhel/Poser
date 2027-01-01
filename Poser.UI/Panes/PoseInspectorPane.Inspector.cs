using System;
using System.Numerics;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Poser.Application.Viewport;
using Poser.UI.Controls;
using Poser.Domain.Identity;
using Poser.Domain.Scene;
using Poser.Domain.Transforms;
using Poser.UI.Widgets;
using static Poser.UI.Widgets.ButtonWidgets;
using static Poser.UI.Widgets.SegmentedControlWidgets;
using static Poser.UI.Widgets.TextWidgets;
using static Poser.UI.Widgets.Themes;

namespace Poser.UI;

public partial class PoseInspectorPane
{
    private enum InspectorPage { Bones, Face, Gear, Animation, Actor }
    private enum BoneView { Map, Matrix, ThreeD, IK }
    private static readonly string[] BoneViews = ["Map", "Matrix", "3D", "IK & Parenting"];
    private BoneView _boneView;
    private static readonly string[] InspectorPages = Enum.GetNames<InspectorPage>();
    internal Action<Vector2, Vector2> DrawItemPage { get; set; } = null!;
    private InspectorPage _inspectorPage;

    internal void CyclePage(int direction)
    {
        if (HasActorInspector)
            _inspectorPage = (InspectorPage)(((int)_inspectorPage + direction + InspectorPages.Length) % InspectorPages.Length);
    }

    internal void CopyPage(PoseInspectorPane source) =>
        (_inspectorPage, _boneView) = (source._inspectorPage, source._boneView);

    internal InspectorGlass Glass { get; set; } = null!;
    internal GraphicalBonePane InspectorMap { get; set; } = null!;
    internal Action<Vector2, Vector2> DrawActorTabs { get; set; } = null!;
    internal Action<Vector2, Vector2> DrawActorPage { get; set; } = null!;
    internal Action<Vector2, Vector2> DrawEquipment { get; set; } = null!;
    internal Action<Vector2, Vector2> DrawAnimation { get; set; } = null!;

    private bool HasActorInspector => !IsMultiEntitySelection &&
        _primary is { Kind: SceneEntityKind.Actor or SceneEntityKind.Bone, OwningActor: not null };

    internal void DrawInspector(Vector2 origin, Vector2 size,
        Action<Vector2, float> drawRotation,
        ICameraProjection projection, ManipulationState manipulation)
    {
        using var profile = _profiler.Scope("Inspector");
        _viewport.RequestBoneSnapshot();
        UpdateGestureGuards();
        var theme = ActiveTheme;
        float s = ImGuiHelpers.GlobalScale;
        float width = size.X;
        if (_primary == null && !IsMultiEntitySelection)
        {
            var hint = new TextStyle { Size = theme.Typography.BodySize, Color = theme.FormHint };
            const string prompt = "Select an actor or a scene item.";
            TextAt(origin + (size - MeasureText(prompt, hint)) * 0.5f, prompt, hint);
            return;
        }
        var layout = new InspectorLayout(origin, size, Glass);
        if (HasActorInspector)
            layout.Tabs((_, band) => InspectorTabs("##inspector-pages", InspectorPages, (int)_inspectorPage,
                index => _inspectorPage = (InspectorPage)index, band), primary: true);
        layout.Selection(DrawSelectionHeading);

        bool camera = !IsMultiEntitySelection && IsCameraSelection;
        bool overlay = !IsMultiEntitySelection && IsOverlaySelection;
        if (IsMultiEntitySelection || !IsGazeSelection)
        {
            float grid = TransformGridWidgets.TransformGridHeightFor(3);
            if (camera)
                grid = _cameraPane.TranslationHeight;
            else if (overlay)
                grid = theme.Controls.FormRowHeight;
            else if (IsCapsule)
                grid = TransformGridWidgets.TransformGridHeightFor(2) + 2f * theme.Controls.FormRowHeight;
            layout.Transform(grid, drawRotation,
                camera ? _cameraPane.DrawRailTranslation : overlay ? _overlayPane.DrawRailPlacement : DrawTransform);
        }
        if (HasActorInspector || camera || IsMultiEntitySelection)
            layout.Actions((start, span) => DrawTransformActions(start, span, projection, manipulation));

        if (!HasActorInspector)
        {
            InspectorLayout.Body(IsMultiEntitySelection ? "Selection" : _primary!.Value.Kind.ToString(),
                layout.Cursor, new Vector2(width, layout.Remaining), (start, extent) =>
            {
                bool gaze = !IsMultiEntitySelection && IsGazeSelection;
                if (!gaze)
                    DrawItemPage(start, extent);
                var stack = new SectionStack("item", gaze ? start : ImGui.GetCursorScreenPos(), extent.X);
                if (!IsMultiEntitySelection && _primary is { } item && _parentingSection.Supports(item))
                    stack.Section("parenting", "Parenting", _openParenting, next => _openParenting = next,
                        form => _parentingSection.Draw(form, item), divider: !gaze);
                if (gaze)
                {
                    if (PrimarySkeletonDescriptor() is { } skeleton)
                    {
                        stack.Section("pose", "Pose", _openPose, next => _openPose = next,
                            form => DrawPoseActions(form, skeleton, wide: false), divider: stack.Any);
                        stack.Section("actor-ik", "Actor IK", _openActorIk, next => _openActorIk = next,
                            form => DrawActorIk(form, skeleton.Id.Actor));
                    }
                }
                stack.Finish();
            });
            return;
        }

        var actor = _primary!.Value.OwningActor!.Value;
        if (_inspectorPage == InspectorPage.Bones)
            layout.Tabs((_, band) => InspectorTabs("##bone-views", BoneViews, (int)_boneView,
                index => _boneView = (BoneView)index, band));
        else if (_inspectorPage == InspectorPage.Actor)
            layout.Tabs(DrawActorTabs);

        var cursor = layout.Cursor;
        float remaining = layout.Remaining;
        float poseHeight = 0f;
        if (_inspectorPage == InspectorPage.Bones && PrimarySkeletonDescriptor() is { } target)
        {
            if (_boneView == BoneView.Map)
            {
                bool open = PageForm.IsSectionOpen("bones-pose/Pose", _openPose);
                poseHeight = theme.Page.SectionMarginTop + PageForm.SectionRuleThickness
                    + theme.Page.SectionPaddingTop + theme.Page.SectionHeaderHeight
                    + (open ? 3f * theme.Controls.FormRowHeight : 0f) + theme.Page.Inset + 2f;
            }
            float minimum = _boneView == BoneView.Map ? InspectorMap.MinimumHeight(actor) + poseHeight : 0f;
            remaining = layout.Footer((at, band) => DrawParentingBar(at, band, target), minimum);
            ImGui.SetCursorScreenPos(cursor);
            switch (_boneView)
            {
                case BoneView.Matrix:
                    DrawMatrixSurface(cursor, width, remaining, s, target);
                    return;
                case BoneView.ThreeD:
                    float bar = (theme.Controls.WorkspaceHeight + 2f * theme.Page.ActionGap) * s;
                    Draw3DView(ImGui.GetWindowDrawList(), cursor, width, remaining - bar, target, s);
                    ActionBarWidgets.ActionBar("view-actions", cursor + new Vector2(0, remaining - bar),
                        new Vector2(width, bar), static _ => { },
                        right => right.Button("Reset view", Reset3DCamera,
                            help: "Reset the 3D view's angle, zoom and pan."), ActionBarSeparator.None);
                    return;
            }
        }

        // A short Inspector can scroll as a whole. The fitted map has no scroll region of its own.
        if (_inspectorPage == InspectorPage.Bones && _boneView == BoneView.Map)
        {
            ImGui.SetCursorScreenPos(cursor);
            float height = InspectorMap.DrawInspectorMap(actor, width, remaining / s - poseHeight);
            if (height == 0f)
            {
                height = theme.Controls.FormRowHeight * s;
                TextInBand(cursor, new Vector2(width, height), "This actor has no bone map.",
                    new TextStyle { Size = theme.Typography.LabelSize, Color = theme.FormHint });
            }
            var stack = new SectionStack("bones", cursor + new Vector2(0, height), width);
            if (PrimarySkeletonDescriptor() is { } skeleton)
                stack.Section("pose", "Pose", _openPose, next => _openPose = next,
                    form => DrawPoseActions(form, skeleton, wide: false));
            return;
        }

        string scrollId = _inspectorPage == InspectorPage.Bones ? BoneViews[(int)_boneView] : InspectorPages[(int)_inspectorPage];
        InspectorLayout.Body(scrollId, cursor, new Vector2(width, remaining), (start, extent) =>
        {
            switch (_inspectorPage)
            {
                case InspectorPage.Bones:
                    if (_boneView == BoneView.IK)
                    {
                        var ik = new SectionStack("ik", start, extent.X);
                        if (_primary.Value.Bone is { } bone && _ikPort.Get(TransformTargetId.ForBone(bone)) is { } config)
                            ik.Section("bone-ik", SlotBonesOf(bone)?.FirstOrDefault(item => item.Id == bone)?.DisplayName ?? bone.CanonicalName, _openIk, next => _openIk = next,
                                form => DrawIk(form, bone, config), divider: false);
                        if (PrimarySkeletonDescriptor() != null)
                            ik.Section("actor-ik", "Actor", _openActorIk, next => _openActorIk = next,
                                form => DrawActorIk(form, actor), divider: ik.Any);
                        if (_parentingSection.Supports(_primary.Value))
                            ik.Section("parenting", "Parenting", _openParenting, next => _openParenting = next,
                                form => _parentingSection.Draw(form, _primary.Value), divider: ik.Any);
                        if (ik.Any)
                        {
                            ik.Finish();
                            ImGui.Dummy(Vector2.Zero);
                        }
                        else
                            TextAt(start, "The selected skeleton is unavailable.", new TextStyle { Color = theme.FormHint });
                        break;
                    }
                    TextAt(start, "The selected skeleton is unavailable.", new TextStyle { Color = theme.FormHint });
                    break;
                case InspectorPage.Face:
                    var face = new SectionStack("face", start, extent.X);
                    if (!_interaction.IsCreature(actor))
                        face.Section("gaze", "Gaze", _openSurfaceGaze, next => _openSurfaceGaze = next,
                            form => DrawGaze(form, actor), divider: false);
                    face.Section("expression", "Expression", _openSurfaceExpression, next => _openSurfaceExpression = next,
                        form => _expressionSection.Draw(form, actor, paired: true, DrawExpressionRow), divider: face.Any);
                    face.Finish();
                    ImGui.Dummy(Vector2.Zero);
                    break;
                case InspectorPage.Actor:
                    DrawActorPage(start, extent);
                    break;
                case InspectorPage.Gear:
                    DrawEquipment(start, extent);
                    break;
                case InspectorPage.Animation:
                    DrawAnimation(start, extent);
                    break;
            }
        });
    }

    private void DrawSelectionHeading(Vector2 origin, float width, float height)
    {
        var theme = ActiveTheme;
        float s = ImGuiHelpers.GlobalScale;
        var (name, detail, linked) = RailHeader();
        if (IsMultiEntitySelection)
        {
            (name, detail) = MultiselectHeader();
            linked = 0;
        }
        bool bone = !IsMultiEntitySelection && _primary?.Bone != null;
        float actionsWidth = 0f;
        if (HasActorInspector)
        {
            var parent = MeasureButton("Select parent", ControlStyle.Workspace);
            var children = MeasureButton("Select children", ControlStyle.Workspace);
            float gap = InspectorStyle.ActionGap * s;
            actionsWidth = parent.X + gap + children.X;
            ImGui.SetCursorScreenPos(origin + new Vector2(width - actionsWidth, (height - parent.Y) * 0.5f));
            if (Button("Select parent", style: ControlStyle.Workspace, disabled: !bone || _parentBone == null,
                help: "Select the bone immediately above this one in the skeleton.") && _parentBone is { } id)
                _workspaceSelection.Select(SelectionId.ForBone(id));
            ImGui.SameLine(0, gap);
            Button("Select children", SelectChildren, style: ControlStyle.Workspace, disabled: !bone,
                help: bone ? "Add all bones below the selected bones" : "Select a bone first.");
        }
        var glyph = IsMultiEntitySelection ? TablerIcon.Cube : _primary?.Kind switch
        {
            SceneEntityKind.Camera => TablerIcon.Camera,
            SceneEntityKind.Light => TablerIcon.Bulb,
            SceneEntityKind.Overlay => TablerIcon.Photo,
            SceneEntityKind.Bone => TablerIcon.Bone,
            SceneEntityKind.Actor or SceneEntityKind.GazeTarget => TablerIcon.User,
            _ => TablerIcon.Cube,
        };
        float icon = theme.Controls.SmallIconSize * s;
        var min = origin + new Vector2(0, (height - icon) * 0.5f);
        TablerIconWidgets.IconIn(min, min + new Vector2(icon), glyph, theme.TextMuted);
        float inset = icon + theme.Spacing.Four * s;
        origin.X += inset;
        width -= inset + actionsWidth + theme.Spacing.Four * s;
        var band = new Vector2(width, height);
        TextInBand(origin, band, linked > 1 ? $"{name} \u00b7 {linked} linked" : name,
            new TextStyle { Size = theme.Typography.BodySize, Weight = FontWeight.Medium, Color = theme.Text },
            TextConstraint.Truncate(width));
        if ((bone || IsMultiEntitySelection) && ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(origin, origin + band))
            HoverHelp.Explain("inspector-selection", origin, origin + band,
                linked > 1 ? $"{detail}\nEdits apply to all {linked} linked bones." : detail);
    }

    private void DrawTransformActions(Vector2 origin, float width, ICameraProjection projection, ManipulationState manipulation)
    {
        if (IsMultiEntitySelection)
        {
            ActionBarWidgets.ActionBar("selection-actions", origin,
                new Vector2(width, ActiveTheme.Controls.WorkspaceHeight * ImGuiHelpers.GlobalScale),
                static _ => { }, right =>
                {
                    right.Button("Move to camera", MoveSelectionToCamera);
                    if (CanGroupDeselect) right.Button("Deselect", GroupDeselect);
                }, ActionBarSeparator.None);
            return;
        }
        if (IsCameraSelection)
        {
            ImGui.SetCursorScreenPos(origin + new Vector2(width - MeasureButton("Reset transform", ControlStyle.Workspace).X, 0));
            Button("Reset transform", ResetCameraTransform, style: ControlStyle.Workspace,
                disabled: BallCamera() is not { IsLocked: false });
            return;
        }
        bool bone = _primary?.Bone != null;
        var (current, editable) = ReadTransform();
        var target = EffectiveSelection()?.Primary;
        bool single = _selection.Selected.Count == 1 && target != null;
        var copied = bone ? _transformClipboard.Bone : _transformClipboard.Actor;
        float s = ImGuiHelpers.GlobalScale;
        float gap = InspectorStyle.ActionGap * s;
        float separator = ActiveTheme.Spacing.Four * s;
        float resetWidth = MeasureButton("Reset transform", ControlStyle.Workspace).X;
        var resetStyle = ControlStyle.Workspace with { Width = UiWidth.Fixed(resetWidth / s) };
        float actions = MeasureButton("Copy", ControlStyle.Workspace).X
            + MeasureButton("Paste", ControlStyle.Workspace).X
            + resetWidth
            + 2f * gap + separator;
        DrawPlaneHandles(origin, width - actions - gap, current, editable, projection, manipulation);
        ImGui.SetCursorScreenPos(origin + new Vector2(width - actions, 0));
        if (Button("Copy", style: ControlStyle.Workspace, disabled: !single,
            help: "Copy the position, rotation and scale of this selection."))
        {
            if (bone) _transformClipboard.Bone = current;
            else _transformClipboard.Actor = current;
        }
        ImGui.SameLine(0, gap);
        if (Button("Paste", style: ControlStyle.Workspace, disabled: !single || !editable || copied == null,
            help: copied == null ? (bone ? "Copy a bone first." : "Copy an actor first.")
                : "Apply the copied position, rotation and scale.")
            && copied is { } value && target is { } destination)
            _notices.Report(_transformEditing.SetAbsolute(destination,
                new PoseTransform(value.Position, value.Rotation, value.Scale), "Paste transform").Outcome, "Paste");
        var line = ImGui.GetItemRectMax();
        ImGui.SameLine(0, gap + separator);
        line.X = MathF.Round((line.X + ImGui.GetCursorScreenPos().X - s) * 0.5f);
        ImGui.GetWindowDrawList().AddRectFilled(new Vector2(line.X, origin.Y + separator * 0.5f),
            new Vector2(line.X + s, line.Y - separator * 0.5f),
            ImGui.ColorConvertFloat4ToU32(ColorEx.ApplyAlpha(ActiveTheme.FormSeparator)));
        if (bone)
            Button("Reset bone", ResetSelectedBones, style: resetStyle);
        else
            Button("Reset transform", ResetActorTransform, style: resetStyle);
    }
}
