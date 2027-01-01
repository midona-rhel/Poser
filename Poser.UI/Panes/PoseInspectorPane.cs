using Poser.Domain;
using Poser.Domain.Transforms;
using System;
using Poser.Application.Viewport;
using Poser.Application.Presentation;
using Poser.Application.Gaze;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Poser.Application.Transforms;
using Poser.Application.Posing;
using Poser.Domain.Posing;
using Poser.Application.Scene;
using Poser.Application.Selection;
using Poser.Domain.Identity;
using Poser.Domain.Scene;
using Poser.UI.Controls;
using Poser.UI.Views;
using DomainOperation = Poser.Domain.Transforms.TransformOperation;
using DomainSpace = Poser.Domain.Transforms.TransformSpace;
using DomainDelta = Poser.Domain.Transforms.TransformDelta;
using DomainDeltaMode = Poser.Domain.Transforms.TransformDeltaMode;
using Poser.UI.Widgets;
using Poser.Domain.Preferences;
using Poser.Application.Settings;
using static Poser.UI.Widgets.ActionBarWidgets;
using static Poser.UI.Widgets.ButtonWidgets;
using static Poser.UI.Widgets.FilterPillWidgets;
using static Poser.UI.Widgets.PageForm;
using static Poser.UI.Widgets.ScrollRegionWidgets;
using static Poser.UI.Widgets.SegmentedControlWidgets;
using static Poser.UI.Widgets.TextWidgets;
using static Poser.UI.Widgets.Themes;
using static Poser.UI.Widgets.TransformGridWidgets;

namespace Poser.UI;

/// <summary>Draws the Inspector and its pose controls.</summary>
public partial class PoseInspectorPane : IDisposable
{
    private readonly IPoseInteraction _interaction;
    private readonly Application.Posing.IIkConfigurationPort _ikPort;
    private readonly IkCommands _ikCommands;
    private readonly ITransformEditing _transformEditing;
    private readonly IPoseCommands _poseCommands;
    private readonly IActorResetControl _actorReset;
    private readonly IGazeControl _gazeValues;
    private readonly EditorState _editorState;
    private readonly CurrentSelection _selection;
    private readonly CurrentSelection _workspaceSelection;
    private readonly SceneSession _scene;
    private readonly global::Poser.Application.Scene.SceneGroups _groups;
    private readonly GroupTransformCoordinator _groupCoordinator;
    private GroupTransformFrame? _cleanGroupFrame;
    private readonly IViewportReads _viewport;
    private readonly ExpressionInspectorSection _expressionSection;
    private readonly ParentingSection _parentingSection;
    private bool _openParenting = true;

    // The Expression workspace supplies this window's picker row.
    public Action<FormScope, ActorId>? DrawExpressionRow;

    // Swaps displayed X and Y rotation columns.
    public Func<bool>? GetSwapRotationXY;

    private BoneMatrixViewModel? _matrixVm;
    private string _matrixFilter = "";
    private ulong _matrixRevision;
    private bool _matrixShowNsfw;
    // A different skeleton empties the bone list cache.
    private SkeletonId? _matrixSkeletonId;

    // The selection, kept as ids for commands to use.
    private SelectionId? _primary;
    private SelectionId[] _selectionSnapshot = Array.Empty<SelectionId>();

    // Keep Euler values stable during a rotation drag.
    private Vector3? _dragEuler;

    // All inspectors share one transform clipboard.
    private readonly TransformClipboard _transformClipboard;
    private readonly BonePick _bonePick;
    private readonly FrameProfiler _profiler;
    private Transform? _dragStart;
    private Transform? _cleanDisplayedCurrent;
    private TransformGestureId? _cleanGesture;

    // The scale fields keep the axis being dragged when Alt is pressed or released.
    private int _scaleGestureAxis = -1;
    private bool _scaleGestureAltApplied;

    // A cancelled drag cannot restart until release.
    private bool _gestureRestartSuppressed;

    private void UpdateGestureGuards()
    {
        if (_gestureRestartSuppressed &&
            !ImGui.IsMouseDown(ImGuiMouseButton.Left))
            _gestureRestartSuppressed = false;

        if (_cleanGesture is not { } gesture)
            return;

        // The move code ended the drag: it failed, Escape was pressed, or the
        // selection changed. Do not start another one until the mouse is released.
        if (_transformEditing.ActiveGesture != gesture)
        {
            ClearTransformSession();
            _gestureRestartSuppressed = ImGui.IsMouseDown(ImGuiMouseButton.Left);
        }
    }

    private bool _openIk = true;
    private bool _openActorIk = true;
    private bool _openPose = true;

    private bool _openSurfaceExpression = true;
    private bool _openSurfaceGaze = true;
    private readonly List<ActorId> _gazeCandidates = new();

    // Reuse gaze picker buffers across frames.
    private readonly List<Domain.Scene.ActorDescriptor> _gazeOthers = new();
    private string[] _gazeNames = Array.Empty<string>();

    private static readonly string[] GazeModeOptions =
        ["Off", "Forward", "Camera", "Point", "Actor"];

    private static readonly (string Label, GazeTargetType Part)[] GazePartChips =
    [
        ("Eyes", GazeTargetType.Eyes),
        ("Head", GazeTargetType.Head),
        ("Body", GazeTargetType.Body),
    ];

    private static readonly string[] NoOtherActors = ["No other actors"];
    private static readonly string[] TwoJointSolverItems = ["Two Joint", "CCD", "FABRIK", "Rope"];
    private static readonly string[] CcdSolverItems = ["CCD", "FABRIK", "Rope"];
    private static readonly string[] TargetModeItems = ["Actor", "World", "Bone", "Scene entity"];
    private sealed record IkEntityChoice(SelectionId Id, string Name, string Kind);
    private readonly SearchPicker<IkEntityChoice> _ikEntityPicker = new("ik-entity-target");
    private IReadOnlyList<IkEntityChoice> _ikEntityChoices = Array.Empty<IkEntityChoice>();

    /// <summary>For an IK target in Bone mode: the actor whose bones the list
    /// shows, the picker, and the choices. The window that shows this pane builds
    /// the choices: the same grouped bone list the camera's tracking picker uses.</summary>
    private (TransformTargetId Target, bool Fabrik, global::Poser.Domain.Identity.ActorId? Actor)? _ikBoneFilter;
    private readonly SearchPicker<global::Poser.UI.BoneChoice> _ikBonePicker =
        new("ik-bone-target");
    private IReadOnlyList<global::Poser.UI.BoneChoice> _ikBoneChoices =
        Array.Empty<global::Poser.UI.BoneChoice>();
    private Func<global::Poser.Domain.Scene.ActorDescriptor,
        IReadOnlyList<global::Poser.UI.BoneChoice>>? _buildBoneChoices;
    public Func<global::Poser.Domain.Scene.ActorDescriptor,
        IReadOnlyList<global::Poser.UI.BoneChoice>>? BuildBoneChoices
    {
        get => _buildBoneChoices;
        set { _buildBoneChoices = value; _parentingSection.BuildBoneChoices = value; }
    }

    private static readonly string[] ArmJointLabels =
        ["Shoulder", "Elbow", "Hand"];
    private static readonly string[] LegJointLabels = ["Hip", "Knee", "Foot"];
    private static readonly string[] ArmJointHelp =
    [
        "How much the shoulder helps reach the target",
        "How much the elbow helps reach the target",
        "How much the hand helps reach the target",
    ];
    private static readonly string[] LegJointHelp =
    [
        "How much the hip helps reach the target",
        "How much the knee helps reach the target",
        "How much the foot helps reach the target",
    ];

    private readonly global::Poser.Application.Settings.ConfigurationService _configuration;

    public PoseInspectorPane(
        global::Poser.Application.Settings.ConfigurationService configuration,
        IPoseInteraction interaction,
        ITransformEditing transformEditing,
        IActorResetControl actorReset,
        IPoseCommands poseCommands,
        IGazeControl gazeValues,
        EditorState editorState,
        SceneSession scene,
        PropertiesContext properties,
        IViewportReads viewport,
        ExpressionInspectorSection expressionSection,
        Application.Posing.IIkConfigurationPort ikPort,
        IkCommands ikCommands,
        CameraPane cameraPane,
        OverlayPane overlayPane,
        SkeletonOverlayPresentation overlayPresentation,
        UserNotices notices,
        ISelectionPlacement placement,
        global::Poser.Application.Scene.SceneGroups groups,
        GroupTransformCoordinator groupCoordinator,
        ParentingSection parentingSection,
        TransformClipboard transformClipboard,
        BonePick bonePick,
        FrameProfiler profiler)
    {
        _transformClipboard = transformClipboard;
        _bonePick = bonePick;
        _profiler = profiler;
        _parentingSection = parentingSection;
        _configuration = configuration;
        _groups = groups;
        _groupCoordinator = groupCoordinator;
        _overlayPresentation = overlayPresentation;
        _notices = notices;
        _placement = placement;
        _ikPort = ikPort;
        _ikCommands = ikCommands;
        _cameraPane = cameraPane;
        _overlayPane = overlayPane;
        _properties = properties;
        _selection = properties.Selection;
        _workspaceSelection = properties.WorkspaceSelection;
        _scene = scene;
        _viewport = viewport;
        _expressionSection = expressionSection;
        _interaction = interaction;
        _transformEditing = transformEditing;
        _actorReset = actorReset;
        _poseCommands = poseCommands;
        _gazeValues = gazeValues;
        _editorState = editorState;
        Reset3DCamera();
    }

    private readonly CameraPane _cameraPane;
    private readonly OverlayPane _overlayPane;
    private readonly SkeletonOverlayPresentation _overlayPresentation;
    private readonly UserNotices _notices;
    private readonly ISelectionPlacement _placement;

    // Which transforms the selection edits, worked out again only when the
    // selection, the scene or the groups change.
    private readonly List<SelectionId> _effectiveKey = new();
    private ulong _effectiveRevision;
    private int _effectiveGroupsRevision;
    private bool _effectivePrimed;
    private EffectiveTransformSelection? _effective;
    private string? _groupTransformUnavailableReason;

    private EffectiveTransformSelection? EffectiveSelection()
    {
        var selected = _selection.Selected;
        if (!selected.Any(x => x.Overlay.HasValue) && _effectivePrimed &&
            _effectiveRevision == _scene.Revision &&
            _effectiveGroupsRevision == _groups.Revision &&
            SameSelection(_effectiveKey, selected))
            return _effective;

        _effectivePrimed = true;
        _effectiveRevision = _scene.Revision;
        _effectiveGroupsRevision = _groups.Revision;
        _effectiveKey.Clear();
        _effectiveKey.AddRange(selected);
        _effective = TransformSelectionPolicy.Editing(selected, _scene.Snapshot, _groups, _viewport);
        return _effective;
    }

    // Compared in order, because the first selected entity is the primary one.
    private static bool SameSelection(
        List<SelectionId> cached,
        IReadOnlyList<SelectionId> current)
    {
        if (cached.Count != current.Count)
            return false;
        for (int i = 0; i < cached.Count; i++)
            if (cached[i] != current[i])
                return false;
        return true;
    }

    private Transform? ViewportBoneModel(BoneId id) =>
        _viewport.GetBoneModelTransform(id) is { } value ? Transform.FromPose(value) : (Transform?)null;

    private List<BoneId> SelectedBoneIds()
    {
        var result = new List<BoneId>();
        foreach (var id in _selection.Selected)
            if (id is { Kind: SceneEntityKind.Bone, Bone: { } boneId })
                result.Add(boneId);
        return result;
    }

    private List<ActorId> SelectedActorIds()
    {
        var result = new List<ActorId>();
        foreach (var id in _selection.Selected)
            if (id is
                {
                    Kind: SceneEntityKind.Actor or SceneEntityKind.GazeTarget,
                    Actor: { } actorId
                } && !result.Contains(actorId))
                result.Add(actorId);
        return result;
    }

    private SkeletonDescriptor? PrimarySkeletonDescriptor()
    {
        var actor = OwningActor();
        if (_primary?.Bone is { } bone)
            return actor?.GetSkeleton(bone.Slot) is { } skeleton && skeleton.Id == bone.Skeleton
                ? skeleton : null;
        return actor?.CharacterSkeleton;
    }

    // The bones of the one skeleton this bone belongs to, such as the body or a
    // weapon. Selecting children never crosses into another skeleton.
    private IReadOnlyList<BoneDescriptor>? SlotBonesOf(BoneId bone)
    {
        foreach (var actor in _scene.Snapshot.Actors)
        {
            if (actor.Id.LogicalId != bone.Skeleton.Actor.LogicalId)
                continue;
            foreach (var skeleton in actor.Skeletons)
                if (skeleton.Id == bone.Skeleton)
                    return skeleton.Bones;
            return null;
        }
        return null;
    }

    // Each window that shows this pane reads the shared selection itself,
    // because the Properties window may not be drawn this frame.
    public void RefreshSelection()
    {
        var primary = _selection.Primary;
        var selected = _selection.Selected;
        bool selectionChanged = selected.Count != _selectionSnapshot.Length;
        for (int i = 0; !selectionChanged && i < selected.Count; i++)
            selectionChanged = !selected[i].Equals(_selectionSnapshot[i]);

        if (!Nullable.Equals(primary, _primary) || selectionChanged)
        {
            _railHeaderPrimed = false;
            if (ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows))
                AppShellView.CancelAxisEdit();
        }
        _primary = primary;
        if (selectionChanged) _selectionSnapshot = selected.ToArray();
    }

    private string ActorLabel(ActorId id) =>
        _scene.Snapshot.FindActor(id) is { } actor ? ActorNames.Display(_configuration, actor) : "";

    /// <summary>The rotation ball edits this camera when a camera is selected.</summary>
    public Application.Presentation.CameraReading? BallCamera() =>
        IsCameraSelection ? _cameraPane.BallCamera() : null;

    public (Quaternion FrameWorld, Quaternion AxisConversion, bool CanEdit) GizmoWorldContext()
    {
        // For several entities, the rail's axes are the group's frame (taken
        // from the camera when the group was made) turned by the group's own
        // rotation. Changes from the rail go through that fixed frame into
        // world space.
        if (IsMultiEntitySelection)
        {
            var (group, groupCanEdit) = ReadTransform();
            var groupFrame = _cleanGroupFrame ?? _groupCoordinator.SelectionFrame(_selection.Selected, requireEditable: false);
            return groupFrame is { } value
                ? (value.ToWorldOrientation(group.Rotation), value.Rotation, groupCanEdit)
                : (Quaternion.Identity, Quaternion.Identity, false);
        }
        var (transform, canEdit) = ReadTransform();
        if (_primary is { Kind: SceneEntityKind.Bone, Bone: { } boneId })
        {
            if (_viewport.GetSkeletonModelMatrix(boneId) is not { } actorMatrix)
                return (Quaternion.Identity, Quaternion.Identity, false);
            Matrix4x4.Decompose(actorMatrix, out _, out var actorRotation, out _);

            // The model matrix above resolved this same bone, so its model
            // transform is readable too.
            var model = _cleanGesture != null
                ? transform
                : ViewportBoneModel(boneId)!.Value;

            Quaternion frameWorld;
            if (_transformEditing.ParentPivotFor(boneId) is { } parent)
            {
                frameWorld = Controls.RotationGizmoRings.RadialFrame(
                    Vector3.Transform(parent, actorMatrix),
                    Vector3.Transform(model.Position, actorMatrix));
            }
            else
            {
                frameWorld = _editorState.TransformOrientation == TransformOrientation.Global
                    ? Quaternion.Identity
                    : Quaternion.Normalize(actorRotation * model.Rotation);
            }
            return (frameWorld, actorRotation, canEdit);
        }

        var frame = _editorState.TransformOrientation == TransformOrientation.Global
            ? Quaternion.Identity
            : Quaternion.Normalize(transform.Rotation);
        return (frame, Quaternion.Identity, canEdit);
    }

    // The total rotation is applied to the rotation at the start of the drag,
    // not to last frame's.
    public void RotateSelectionGizmo(Quaternion totalDelta)
    {
        UpdateGestureGuards();
        if (_gestureRestartSuppressed)
            return;
        var (transform, canEdit) = ReadTransform();
        if (!canEdit) return;
        BeginTransformSession(transform, DomainOperation.Rotate);
        // The drag can fail to start, for example while another
        // gesture is running.
        if (_dragStart is not { } start)
            return;
        var rotation = Quaternion.Normalize(totalDelta * start.Rotation);
        _dragEuler = null; // the number fields work their angles out from the rotation again
        ApplyTransformSession(transform with { Rotation = rotation });
    }

    public void CommitRotation()
    {
        CommitTransformSession();
        ClearTransformSession();
    }

    // ── Several entities selected: the rail ──────────────────────────────

    public bool IsMultiEntitySelection =>
        global::Poser.Application.Selection.EntitySelection
            .IsMultiEntity(_selection.Selected);

    private readonly int[] _multiHeadCounts = new int[5];
    private string _multiHeadWho = string.Empty;
    private string _multiHeadSub = string.Empty;

    /// <summary>The "N selected" title and the line that counts each kind,
    /// rebuilt only when the counts change.</summary>
    public (string Who, string Sub) MultiselectHeader()
    {
        Span<int> counts = stackalloc int[5];
        int total = 0;
        foreach (var id in _selection.Selected)
        {
            int slot = id.Kind switch
            {
                SceneEntityKind.Actor => 0,
                SceneEntityKind.Prop or SceneEntityKind.WorldObject => 1,
                SceneEntityKind.Light => 2,
                SceneEntityKind.Camera => 3,
                SceneEntityKind.Overlay => 4,
                _ => -1,
            };
            if (slot < 0)
                continue;
            counts[slot]++;
            total++;
        }
        bool changed = false;
        for (int i = 0; i < 5; i++)
            if (_multiHeadCounts[i] != counts[i])
            {
                _multiHeadCounts[i] = counts[i];
                changed = true;
            }
        var namedGroup = _groups.MatchingSelection(_selection.Selected);
        if (namedGroup is { } matched
            && !string.Equals(_multiHeadWho, matched.Name, StringComparison.Ordinal))
        {
            _multiHeadWho = matched.Name;
            changed = true;
        }
        if (changed || _multiHeadWho.Length == 0)
        {
            if (namedGroup == null)
                _multiHeadWho = $"{total} selected";
            var parts = new List<string>(3);
            ReadOnlySpan<string> singular =
                ["actor", "object", "light", "camera", "overlay"];
            for (int i = 0; i < 5; i++)
                if (counts[i] > 0)
                    parts.Add(counts[i] == 1
                        ? $"1 {singular[i]}"
                        : $"{counts[i]} {singular[i]}s");
            _multiHeadSub = string.Join(" · ", parts);
        }
        return (_multiHeadWho, _multiHeadSub);
    }

    public void MoveSelectionToCamera() =>
        _notices.Report(_placement.MoveToCamera(_selection.Selected).Outcome, "Move to camera");

    private readonly PropertiesContext _properties;
    public bool CanGroupDeselect => _properties.CanDeselectGroup;
    public void GroupDeselect() => _properties.DeselectGroup();

    private struct SectionStack
    {
        private readonly string _prefix;
        private readonly float _originX;
        private readonly float _width;
        private Vector2 _cursor;

        public SectionStack(string prefix, Vector2 origin, float width)
        {
            _prefix = prefix;
            _originX = origin.X;
            _width = width;
            _cursor = origin;
        }

        public bool Any { get; private set; }

        public void Section(
            string id,
            string title,
            bool open,
            Action<bool> setOpen,
            Action<FormScope> content,
            bool divider = true)
        {
            _cursor.Y += PageForm.Section(
                $"{_prefix}-{id}",
                title,
                _cursor,
                _width,
                open,
                setOpen,
                content,
                divider);
            Any = true;
        }

        public readonly float Bottom => _cursor.Y;

        public readonly void Finish() =>
            ImGui.SetCursorScreenPos(new Vector2(_originX, _cursor.Y));
    }

    // The scrolling area takes the width it is given.
    private static bool SurfaceBand(
        Vector2 cursor,
        float width,
        float viewportHeight,
        float s,
        out Vector2 min,
        out Vector2 max)
    {
        var theme = ActiveTheme;
        min = cursor + new Vector2(0f, theme.Page.ActionGap * s);
        max = cursor + new Vector2(width, viewportHeight)
            - new Vector2(0f, theme.Page.Inset * s);
        return max.X > min.X && max.Y > min.Y;
    }

    // The body returns its scroll height in screen pixels.
    private static void InsetScrollSurface(
        string id,
        Vector2 min,
        Vector2 max,
        float s,
        Func<Vector2, float, float> body)
    {
        void DrawRows(Vector2 origin, Vector2 size)
        {
            float consumed = body(origin, size.X);
            if (consumed <= 0f) return;
            ImGui.SetCursorScreenPos(new Vector2(origin.X, origin.Y + consumed));
            ImGui.Dummy(new Vector2(size.X, s));
        }

        if (InInspector)
        {
            InspectorLayout.Body(id, min, max - min, DrawRows);
            return;
        }
        ImGui.SetCursorScreenPos(min);
        ScrollRegion(id, (max.X - min.X) / s, (max.Y - min.Y) / s, region =>
            DrawRows(ImGui.GetCursorScreenPos(), new Vector2(
                MathF.Max(0f, region.ContentWidth - ActiveTheme.Page.Inset) * s, max.Y - min.Y)));
    }

    private float DrawMatrixSurface(
        Vector2 cursor,
        float width,
        float viewportHeight,
        float s,
        SkeletonDescriptor matrixSkeleton)
    {
        using var profile = _profiler.Scope("Surface · Matrix");
        var theme = ActiveTheme;
        if (!SurfaceBand(cursor, width, viewportHeight, s, out var min, out var max))
            return viewportHeight;

        float toolbarHeight = theme.Controls.WorkspaceHeight * s;
        ImGui.SetCursorScreenPos(min);
        FilterPill(
            "##pose-matrix-filter",
            _matrixFilter,
            next =>
            {
                _matrixFilter = next;
                _matrixVm = null;
            },
            "Search",
            ControlStyle.Workspace with
            {
                Width = UiWidth.Region((max.X - min.X) / s),
            });

        // A line under the search field separates it from the scrolling
        // bone list.
        float matrixRuleY = min.Y + toolbarHeight
            + theme.Page.ActionGap * s - 1f * s;
        ImGui.GetWindowDrawList().AddRectFilled(
            new Vector2(min.X, matrixRuleY),
            new Vector2(max.X, matrixRuleY + 1f * s),
            ImGui.ColorConvertFloat4ToU32(ColorEx.ApplyAlpha(
                theme.FormSeparator)));
        var viewMin = new Vector2(
            min.X,
            min.Y + toolbarHeight + theme.Page.ActionGap * s + 1f * s);
        var viewMax = max;
        if (viewMax.Y <= viewMin.Y)
            return viewportHeight;

        if (_matrixVm == null ||
            _matrixRevision != _scene.Revision ||
            _matrixShowNsfw != _configuration.Config.Display.ShowNsfwBones ||
            _matrixSkeletonId != matrixSkeleton.Id)
        {
            _matrixShowNsfw = _configuration.Config.Display.ShowNsfwBones;
            _matrixVm = BoneMatrixBuilder.Build(
                _matrixShowNsfw,
                matrixSkeleton,
                _workspaceSelection,
                (id, additive, range) =>
                {
                    if (range && _workspaceSelection.Anchor is { } anchor)
                    {
                        _workspaceSelection.SelectRange(
                            anchor,
                            id,
                            BoneMatrixBuilder.EnumerateSelectionIds(_matrixVm!));
                    }
                    else if (additive)
                    {
                        _workspaceSelection.Toggle(id);
                    }
                    else
                    {
                        _workspaceSelection.Select(id);
                    }
                },
                (ids, additive) => _workspaceSelection.SelectBones(ids, additive),
                _matrixFilter);
            _matrixRevision = _scene.Revision;
            _matrixSkeletonId = matrixSkeleton.Id;
        }
        using (_profiler.Scope("Matrix · selection sync"))
            BoneMatrixBuilder.SyncSelection(_matrixVm, _workspaceSelection);
        InsetScrollSurface(
            "##pose-matrix-scroll", viewMin, viewMax, s,
            (contentOrigin, contentWidth) =>
            {
                using var rows = _profiler.Scope("Matrix · rows");
                return BoneMatrixView.Draw(
                    _matrixVm,
                    contentOrigin,
                    contentWidth,
                    "livemx");
            });
        return viewportHeight;
    }

    /// <summary>Draws the child propagation controls under the Pose and Bones views.</summary>
    internal void DrawParentingBar(
        Vector2 cursor,
        Vector2 size,
        SkeletonDescriptor skeleton)
    {
        if (_interaction.GetPropagation(skeleton.Id) is not { } propagation) return;
        ActionBar(
            "pose-parenting-footer",
            cursor,
            size,
            bar =>
            {
                bar.Label(
                    "Parenting",
                    "What children follow a moved bone");
                foreach (var (label, component, help) in new[]
                {
                    (
                        "Pos",
                        TransformComponents.Position,
                        "Move children too"),
                    (
                        "Rot",
                        TransformComponents.Rotation,
                        "Rotate children too"),
                    (
                        "Scale",
                        TransformComponents.Scale,
                        "Scale children too"),
                })
                {
                    bool propagates =
                        propagation.HasFlag(component);
                    bar.Checkbox(
                        label,
                        propagates,
                        next =>
                        {
                            _interaction.SetPropagation(skeleton.Id, next
                                ? propagation | component
                                : propagation & ~component);
                        },
                        help);
                }
            },
            right => right.Button("Clear selection", _workspaceSelection.Clear, "Deselect everything"),
            separator: ActionBarSeparator.None);
    }

    private float _orbitYaw;
    private float _orbitPitch;
    private float _orbitZoom;
    private Vector2 _orbitPan;

    private void Reset3DCamera()
    {
        var camera = ActiveTheme.Pose3D;
        _orbitYaw = camera.InitialYaw;
        _orbitPitch = camera.InitialPitch;
        _orbitZoom = 1f;
        _orbitPan = Vector2.Zero;
    }

    private float Draw3DView(ImDrawListPtr dl, Vector2 origin, float width, float height, SkeletonDescriptor skeleton, float s)
    {
        var camera = ActiveTheme.Pose3D;
        float inset = (InInspector ? ActiveTheme.Page.ActionGap : ActiveTheme.Page.Inset) * s;
        var min = origin + new Vector2(InInspector ? 0f : inset, inset);
        var max = origin + new Vector2(width, height) - new Vector2(InInspector ? 0f : inset, inset);
        if (max.X <= min.X || max.Y <= min.Y)
            return height;
        var canvasSize = max - min;
        dl.AddRectFilled(
            min,
            max,
            ImGui.ColorConvertFloat4ToU32(
                ActiveTheme.Chrome.UnavailableFill),
            ActiveTheme.Radii.Surface * s);
        dl.AddRect(
            min,
            max,
            ImGui.ColorConvertFloat4ToU32(
                ColorEx.ApplyAlpha(
                    ActiveTheme.FormSeparator)),
            ActiveTheme.Radii.Surface * s);

        ImGui.SetCursorScreenPos(min);
        ImGui.InvisibleButton("##pose-3d", canvasSize);
        bool canvasHovered = ImGui.IsItemHovered()
            && !Interactive.PointerOccluded();
        var io = ImGui.GetIO();
        if (ImGui.IsItemActive()
            && !Interactive.PointerOccluded())
        {
            _orbitYaw += io.MouseDelta.X * camera.OrbitSensitivity;
            _orbitPitch = Math.Clamp(
                _orbitPitch
                    + io.MouseDelta.Y * camera.OrbitSensitivity,
                -camera.MaximumPitch,
                camera.MaximumPitch);
        }
        if (canvasHovered
            && ImGui.IsMouseDragging(ImGuiMouseButton.Middle))
            _orbitPan += io.MouseDelta;
        if (canvasHovered && io.MouseWheel != 0f)
        {
            float oldZoom = _orbitZoom;
            float nextZoom = Math.Clamp(
                oldZoom + io.MouseWheel * camera.ZoomStep,
                camera.MinimumZoom,
                camera.MaximumZoom);
            if (MathF.Abs(nextZoom - oldZoom) > float.Epsilon)
            {
                var baseCenter = (min + max) * 0.5f;
                var pointerFromCamera =
                    io.MousePos - baseCenter - _orbitPan;
                _orbitPan = io.MousePos
                    - baseCenter
                    - pointerFromCamera * (nextZoom / oldZoom);
                _orbitZoom = nextZoom;
            }
        }

        // Reading the model matrix refreshes this skeleton's bone positions
        // for this frame; the matrix itself is not needed here.
        if (skeleton.Bones.Count > 0)
            _viewport.GetSkeletonModelMatrix(skeleton.Bones[0].Id);

        var positions = new Dictionary<BoneId, Vector3>();
        var center = Vector3.Zero;
        bool showNsfw = _configuration
            .Config.Display.ShowNsfwBones;
        foreach (var bone in skeleton.Bones)
        {
            if (bone.IsHidden) continue;
            if (!showNsfw &&
                Domain.Posing.BoneInfo.BoneInfoService.IsNsfw(bone.Id.CanonicalName))
                continue;
            if (_viewport.GetBoneModelTransform(bone.Id) is not { } value) continue;
            positions[bone.Id] = value.Position;
            center += value.Position;
        }
        if (positions.Count == 0)
        {
            dl.PushClipRect(min, max, true);
            TextAt(min + new Vector2( ActiveTheme.Page.Inset) * s, "No skeleton.", new TextStyle { Size = ActiveTheme.Typography.LabelSize, Color = ActiveTheme.FormHint });
            dl.PopClipRect();
            return height;
        }
        center /= positions.Count;

        var view = Matrix4x4.CreateTranslation(-center)
                 * Matrix4x4.CreateRotationY(_orbitYaw)
                 * Matrix4x4.CreateRotationX(_orbitPitch);
        float scalePx =
            canvasSize.Y * camera.ProjectionScale * _orbitZoom;
        var mid = (min + max) * 0.5f + _orbitPan;
        var selectedIds = _workspaceSelection.Selected.ToHashSet();

        Vector2 Project(Vector3 p)
        {
            var v = Vector3.Transform(p, view);
            return new Vector2(mid.X + v.X * scalePx, mid.Y - v.Y * scalePx);
        }

        uint lineCol = ImGui.ColorConvertFloat4ToU32(
            ActiveTheme.Glass.BorderTop);
        BoneDescriptor? hovered = null;
        float bestDist = camera.HoverRadius * s;
        var mouse = ImGui.GetMousePos();

        dl.PushClipRect(min, max, true);
        foreach (var bone in skeleton.Bones)
        {
            if (!positions.TryGetValue(bone.Id, out var position)) continue;
            var p = Project(position);
            if (bone.Parent is { } parentId && positions.TryGetValue(parentId, out var parentPosition))
                dl.AddLine(Project(parentPosition), p, lineCol, 1f * s);
            bool isSel = selectedIds.Contains(SelectionId.ForBone(bone.Id));
            dl.AddCircleFilled(
                p,
                (isSel
                    ? camera.SelectedDotRadius
                    : camera.DotRadius) * s,
                ImGui.ColorConvertFloat4ToU32(
                    isSel
                        ? ActiveTheme.Text
                        : ActiveTheme.Accent));
            float dist = Vector2.Distance(mouse, p);
            if (dist < bestDist) { bestDist = dist; hovered = bone; }
        }
        if (canvasHovered && hovered != null)
        {
            {
                var mouse3 = ImGui.GetMousePos();
                HoverHelp.Preview("pose-orbit-dot",
                    mouse3 - new Vector2(4f, 4f), mouse3 + new Vector2(4f, 4f),
                    hovered.DisplayName);
            }
            var hoveredId = SelectionId.ForBone(hovered.Id);
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !ImGui.GetIO().KeyCtrl)
                _workspaceSelection.Select(hoveredId);
            else if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                _workspaceSelection.Toggle(hoveredId);
        }
        TextAt(min + new Vector2( ActiveTheme.Page.Inset, canvasSize.Y / s - ActiveTheme.Page.Inset - ActiveTheme.Typography.CaptionSize) * s, "left drag: orbit · middle drag: pan · wheel: zoom · click: select", new TextStyle { Size = ActiveTheme.Typography.CaptionSize, Color = ActiveTheme.FormHint });
        dl.PopClipRect();

        return height;
    }



    // Every axis row edits through the same single drag.
    private bool IsCapsule => !IsMultiEntitySelection && _primary?.Overlay is { } id &&
        _viewport.GetCollider(id)?.Shape == IkColliderShape.Capsule;

    private void DrawTransform(FormScope form)
    {
        using var profile = _profiler.Scope("Rail · TRANSLATION");
        var (transform, canEdit) = ReadTransform();
        var pos = transform.Position;
        var euler = _dragEuler ?? PoseMath.QuaternionToEuler(transform.Rotation);
        var scale = transform.Scale;
        bool capsule = IsCapsule;

        void Apply(Vector3 next, DomainOperation operation)
        {
            if (!canEdit || _gestureRestartSuppressed)
                return;
            int changedScaleAxis = operation == DomainOperation.Scale
                ? ChangedAxis(scale, next)
                : -1;
            BeginTransformSession(transform, operation);
            if (operation == DomainOperation.Translate)
                pos = next;
            else if (operation == DomainOperation.Rotate)
            {
                euler = next;
                _dragEuler = next;
            }
            else
            {
                if (_scaleGestureAxis < 0 && _cleanGesture != null)
                    _scaleGestureAxis = changedScaleAxis;
                scale = next;
                bool altHeld = ImGui.GetIO().KeyAlt;
                if (altHeld && _scaleGestureAxis >= 0 &&
                    _dragStart is { } frozenStart)
                {
                    scale = ScaleFromAxis(
                        frozenStart.Scale,
                        scale,
                        _scaleGestureAxis);
                    _scaleGestureAltApplied = true;
                }
                else if (!altHeld && _scaleGestureAltApplied &&
                    _scaleGestureAxis >= 0 &&
                    _dragStart is { } releasedStart)
                {
                    scale = ScaleAxisOnlyFromStart(
                        releasedStart.Scale,
                        scale,
                        _scaleGestureAxis);
                    _scaleGestureAltApplied = false;
                }
            }
            ApplyTransformSession(new Transform
            {
                Position = pos,
                Rotation = _dragEuler.HasValue
                    ? PoseMath.EulerToQuaternion(euler)
                    : transform.Rotation,
                Scale = scale,
            });
        }

        void Commit()
        {
            if (canEdit && _cleanGesture != null &&
                _scaleGestureAltApplied && !ImGui.GetIO().KeyAlt &&
                _scaleGestureAxis >= 0 &&
                _dragStart is { } releasedStart &&
                _cleanDisplayedCurrent is { } displayedCurrent)
            {
                var resetScale = ScaleAxisOnlyFromStart(
                    releasedStart.Scale,
                    displayedCurrent.Scale,
                    _scaleGestureAxis);
                if (resetScale != displayedCurrent.Scale)
                    ApplyTransformSession(
                        displayedCurrent with { Scale = resetScale });
                _scaleGestureAltApplied = false;
            }
            if (canEdit)
                CommitTransformSession();
            ClearTransformSession();
        }

        float dragSpeed = _configuration.Config
            .Transform.For(_primary?.Kind == SceneEntityKind.Bone);

        // Swap only the displayed rotation columns.
        bool swap = GetSwapRotationXY!();
        static Vector3 SwapXY(Vector3 value) => new(value.Y, value.X, value.Z);

        // One grid for position, rotation and scale: an icon names each
        // row and the columns are the X, Y and Z axes.
        static float Axis(Vector3 v, int axis) =>
            axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;
        static Vector3 WithAxis(Vector3 v, int axis, float next) => axis switch
        {
            0 => v with { X = next },
            1 => v with { Y = next },
            _ => v with { Z = next },
        };
        var displayEuler = swap ? SwapXY(euler) : euler;
        form.Custom(
            string.Empty,
            TransformGridHeightFor(capsule ? 2 : 3),
            row => TransformGrid(
                "rail-transform",
                row.Origin,
                row.Width,
                capsule ? [(TablerIcon.ArrowsMove, "Translation"), (TablerIcon.Rotate, "Rotation")] : [
                    (TablerIcon.ArrowsMove, "Translation"),
                    (TablerIcon.Rotate, "Rotation"),
                    (TablerIcon.ArrowsMaximize, "Scale"),
                ],
                (r, a) => r == 0
                    ? Axis(pos, a)
                    : r == 1 ? Axis(displayEuler, a) : Axis(scale, a),
                (r, a, next) =>
                {
                    if (r == 0)
                        Apply(WithAxis(pos, a, next), DomainOperation.Translate);
                    else if (r == 1)
                    {
                        var display = WithAxis(displayEuler, a, next);
                        Apply(
                            swap ? SwapXY(display) : display,
                            DomainOperation.Rotate);
                    }
                    else
                        Apply(WithAxis(scale, a, next), DomainOperation.Scale);
                },
                r =>
                {
                    Commit();
                    if (r == 1)
                        _dragEuler = null;
                },
                r => r == 1 ? 0.5f : dragSpeed,
                // Rotation is in degrees, so one decimal is enough. Position
                // and scale keep three decimals.
                r => r == 1 ? "0.0" : "0.000",
                _ => !canEdit,
                _ => _groupTransformUnavailableReason
                    ?? (_primary?.Kind == SceneEntityKind.Actor
                        ? "Freeze the animation to move"
                        : canEdit ? null : "Transform is unavailable."),
                altReset: r => r == 1 ? 0f : r == 2 ? 1f : null));

        // If Alt is released between field updates, go straight back to
        // scaling only the dragged axis, from the scale at the start of the drag.
        if (_cleanGesture != null && _scaleGestureAltApplied &&
            !ImGui.GetIO().KeyAlt && _scaleGestureAxis >= 0 &&
            _dragStart is { } releasedStart &&
            _cleanDisplayedCurrent is { } displayedCurrent)
        {
            var resetScale = ScaleAxisOnlyFromStart(
                releasedStart.Scale,
                displayedCurrent.Scale,
                _scaleGestureAxis);
            if (resetScale != displayedCurrent.Scale)
                ApplyTransformSession(
                    displayedCurrent with { Scale = resetScale });
            _scaleGestureAltApplied = false;
        }

        if (capsule)
        {
            var (radius, stem) = new IkCollider
            {
                Shape = IkColliderShape.Capsule,
                Transform = PoseTransform.Identity with { Scale = scale },
            }.RoundDimensions();
            void Dimensions(float nextRadius, float nextStem)
            {
                if (!canEdit || _gestureRestartSuppressed) return;
                BeginTransformSession(transform, DomainOperation.Scale);
                ApplyTransformSession(transform with { Scale = IkCollider.CapsuleScale(nextRadius, nextStem) });
            }
            form.Number("Radius", radius, next => Dimensions(next, stem), dragSpeed, "0.000",
                disabled: !canEdit, onCommit: Commit, fill: true);
            form.Number("Endcap spacing", stem, next => Dimensions(radius, next), dragSpeed, "0.000",
                disabled: !canEdit, onCommit: Commit, fill: true);
        }
    }

    private bool _gazeActorUnavailableNote;

    // A failed gaze change and the actor it was for, so its message shows only
    // for that actor.
    private (ActorId Actor, string Text)? _gazeRefusal;

    private void DrawGaze(FormScope form, ActorId actor)
    {
        using var profile = _profiler.Scope("Gaze");
        if (!_gazeValues.IsAvailable)
        {
            form.Status($"Gaze unavailable: {_gazeValues.UnavailableDetail}");
            return;
        }

        // The actor can despawn between frames. The controls below re-read
        // the gaze after each change; within this frame the actor that was
        // read here is still there.
        if (_gazeValues.Read(actor) is not { } state)
            return;

        var sourceLineage = actor.LogicalId;
        var others = _gazeOthers;
        others.Clear();
        foreach (var candidate in _scene.Snapshot.Actors)
            if (candidate.Id.LogicalId != sourceLineage)
                others.Add(candidate);

        void Record(Outcome result) =>
            _gazeRefusal = result.Success
                ? null
                : (actor, result.Detail ?? "Gaze change refused.");

        int ModeIndex() => state.Settings.Mode switch
        {
            GazeTargetMode.None => 0,
            GazeTargetMode.Forward => 1,
            GazeTargetMode.Camera => 2,
            GazeTargetMode.Position => 3,
            _ => 4,
        };

        void PickMode(int selected)
        {
            var previousMode = state.Settings.Mode;
            if (selected == 4 && others.Count == 0)
            {
                _gazeActorUnavailableNote = true;
            }
            else
            {
                _gazeActorUnavailableNote = false;
                Record(_gazeValues.SetMode(actor, selected switch
                {
                    0 => GazeTargetMode.None,
                    1 => GazeTargetMode.Forward,
                    2 => GazeTargetMode.Camera,
                    3 => GazeTargetMode.Position,
                    _ => GazeTargetMode.Entity,
                }));
            }
            state = _gazeValues.Read(actor)!;
            SyncPointSelection(previousMode, state.Settings.Mode);
        }

        // Position mode selects its gaze point.
        void SyncPointSelection(GazeTargetMode previous, GazeTargetMode current)
        {
            if (previous == current)
                return;
            if (current == GazeTargetMode.Position)
                _workspaceSelection.Select(SelectionId.ForGazeTarget(actor));
        }

        (string[] Items, int Selected) TargetItems()
        {
            if (others.Count == 0)
                return (NoOtherActors, -1);
            if (_gazeNames.Length != others.Count)
                _gazeNames = new string[others.Count];
            int current = -1;
            for (int i = 0; i < others.Count; i++)
            {
                _gazeNames[i] = ActorNames.Display(_configuration, others[i]);
                if (state.Target == others[i].Id)
                    current = i;
            }
            return (_gazeNames, current);
        }

        void PickTarget(int next)
        {
            if (next >= 0 && next < others.Count)
            {
                Record(_gazeValues.SetTarget(actor, others[next].Id));
                state = _gazeValues.Read(actor)!;
            }
        }

        var (items, selected) = TargetItems();
        form.Pair("Mode", cell => cell.Dropdown("##gaze-mode", GazeModeOptions, ModeIndex(), PickMode),
            "At", cell => cell.Dropdown("##gaze-at", items, selected, PickTarget,
                disabled: state.Settings.Mode != GazeTargetMode.Entity || others.Count == 0,
                help: "Choose which actor this one looks at"));

        if (_gazeActorUnavailableNote && others.Count == 0)
            form.Status("Actor mode needs another actor in the scene.");
        else
            _gazeActorUnavailableNote = false;

        if (state.TargetStale && state.Settings.Mode == GazeTargetMode.Entity)
            form.Status("The remembered gaze target has left the scene. Choose another actor.");
        // The game turns the head toward the actor's game target. Actor mode aiming
        // at a live actor sets that target itself; otherwise one left over still
        // turns the head.
        if (state.Settings.Mode != GazeTargetMode.Entity || !state.Active)
        {
            _gazeCandidates.Clear();
            foreach (var other in others)
                _gazeCandidates.Add(other.Id);
            if (_gazeValues.ReadGameTarget(actor, _gazeCandidates) is { } gameTarget)
            {
                string named = "Not in the scene";
                foreach (var other in others)
                    if (other.Id == gameTarget.Actor)
                        named = ActorNames.Display(_configuration, other);
                form.ReadOnlyWithActions("Game target", named,
                    actions => actions.Button("Clear", () => Record(_gazeValues.ClearGameTarget(actor))));
            }
        }
        if (_gazeRefusal is { } refusal && refusal.Actor == actor)
            form.Status(refusal.Text);

        DrawGazeParts(form, actor, state, Record);
    }

    private void DrawGazeParts(
        FormScope form,
        ActorId actor,
        GazeReading state,
        Action<Outcome> record)
    {
        bool off = state.Settings.Mode == GazeTargetMode.None;
        bool point = state.Settings.Mode == GazeTargetMode.Position;

        void SetPart(GazeTargetType part, bool next)
        {
            record(_gazeValues.SetParts(
                actor,
                next
                    ? state.Settings.TargetType | part
                    : state.Settings.TargetType & ~part));
            state = _gazeValues.Read(actor)!;
        }

        void LockIcon(
            ActionScope actions,
            string label,
            GazeTargetType part,
            bool enabled)
        {
            bool locked = state.Settings.IsPartLocked(part);
            actions.IconButton(
                locked ? TablerIcon.Lock : TablerIcon.LockOpen,
                () => record(_gazeValues.SetPartLock(actor, part, !locked)),
                disabled: !enabled,
                help: locked
                    ? "Unfreeze this part so it follows the gaze target again"
                    : "Freeze this part at its current target",
                id: $"lock-{label}");
        }

        void CameraIcon(
            ActionScope actions,
            string label,
            GazeTargetType part,
            bool enabled)
        {
            actions.IconButton(
                TablerIcon.CameraSnap,
                () =>
                {
                    record(_gazeValues.SnapPartToCamera(actor, part));
                    state = _gazeValues.Read(actor)!;
                },
                disabled: !enabled,
                help: "Move this part's point to the camera",
                id: $"camera-{label}");
        }

        void PointIcon(
            ActionScope actions,
            string label,
            GazeTargetType part,
            bool enabled)
        {
            actions.IconButton(
                TablerIcon.GazePoint,
                () =>
                {
                    _workspaceSelection.Select(SelectionId.ForGazeTarget(actor, part switch
                    {
                        GazeTargetType.Eyes => GazePart.Eyes,
                        GazeTargetType.Head => GazePart.Head,
                        _ => GazePart.Body,
                    }));
                },
                disabled: !enabled,
                help: "Select this part's point (the world gizmo grabs it)",
                id: $"point-{label}");
        }

        // Each gaze part keeps its own point.
        Vector3 PartPoint(GazeTargetType part) => part switch
        {
            GazeTargetType.Eyes => state.Settings.EyesPosition,
            GazeTargetType.Head => state.Settings.HeadPosition,
            _ => state.Settings.BodyPosition,
        };

        static string PointLabel(GazeTargetType part) => part switch
        {
            GazeTargetType.Eyes => "Eyes point",
            GazeTargetType.Head => "Head point",
            _ => "Body point",
        };

        void PointRow(string label, GazeTargetType part, bool enabled) =>
            form.AxisVector(
                PointLabel(part),
                PartPoint(part),
                next =>
                {
                    record(_gazeValues.SetPartPosition(actor, part, next));
                    state = _gazeValues.Read(actor)!;
                },
                _gazeValues.Seal,
                0.005f,
                "0.000",
                help: "The world point this part looks at",
                disabled: !enabled,
                fullWidth: InInspector,
                actions: actions =>
                {
                    PointIcon(actions, label, part, enabled);
                    CameraIcon(actions, label, part, enabled);
                });

        form.Actions("Parts", actions =>
        {
            foreach (var (label, part) in GazePartChips)
            {
                var flag = part;
                bool enabled = !off && state.Settings.TargetType.HasFlag(flag);
                // The part buttons share the row equally.
                actions.Button(
                    label,
                    () => SetPart(flag, !enabled),
                    style: ControlStyle.Workspace with
                    { Width = UiWidth.Fill },
                    disabled: off,
                    variant: enabled
                        ? ButtonVariant.Primary
                        : ButtonVariant.Secondary,
                    help: off
                        ? "Choose a gaze mode to control this part"
                        : "Let this part follow the gaze target");
                LockIcon(actions, label, flag, enabled);
            }
        });
        if (point)
            foreach (var (label, part) in GazePartChips)
                PointRow(label, part, state.Settings.TargetType.HasFlag(part));
    }

    /// <summary>The rows for Bone mode: which actor, and which bone, chosen from
    /// a list or picked in the view. Picking keeps the chain end's current offset
    /// from that bone.</summary>
    private void DrawIkBoneTarget(
        FormScope form,
        global::Poser.Domain.Identity.BoneId endpoint,
        TransformTargetId ikTarget, bool fabrik = false)
    {
        var actors = _scene.Snapshot.Actors;
        var current = fabrik
            ? _ikPort.Get(ikTarget)?.Fabrik?.Handle.Bone
            : _ikPort.BoneTarget(ikTarget);
        // The dropdown starts with Any actor. The bone list needs an actor
        // chosen; picking in the view is limited to the chosen actor, or open
        // to every actor with Any actor.
        var shownActor = _ikBoneFilter is { } filter && filter.Target == ikTarget && filter.Fabrik == fabrik
            ? filter.Actor : current?.Skeleton.Actor;
        int actorIndex = -1;
        var names = new string[actors.Count + 1];
        names[0] = "Any actor";
        for (int i = 0; i < actors.Count; i++)
        {
            names[i + 1] = ActorNames.Display(_configuration, actors[i]);
            if (actors[i].Id == shownActor)
                actorIndex = i;
        }
        form.Dropdown(
            "Actor",
            names,
            actorIndex + 1,
            next => _ikBoneFilter = (ikTarget, fabrik, next == 0 ? null : actors[next - 1].Id),
            help: "Whose bone to follow; Any actor lets the pick in the view choose");
        var actorDescriptor = actorIndex >= 0 ? actors[actorIndex] : null;
        string boneLabel = current is { } picked
            ? _ikBoneChoices.FirstOrDefault(choice => choice.BoneId == picked)?.Label
                ?? picked.CanonicalName
            : "Choose a bone";
        void Aim(global::Poser.Domain.Identity.BoneId bone)
        {
            var result = fabrik
                ? _ikPort.SetFabrikTarget(ikTarget, IkTargetMode.Bone, bone)
                : _ikPort.SetBoneTarget(ikTarget, bone);
            if (!_notices.Report(result, "IK ▸ Bone"))
                return;
            _ikBoneFilter = (ikTarget, fabrik, bone.Skeleton.Actor);
            _targetPicking = null;
        }
        form.Actions("Bone", actions =>
        {
            actions.Button(
                boneLabel,
                () =>
                {
                    // The button is disabled until an actor is chosen.
                    _ikBoneChoices = BuildBoneChoices!(actorDescriptor!);
                    var options = new PickerOptions<global::Poser.UI.BoneChoice>
                    {
                        Query = IkBoneSearch,
                        Badge = choice => choice.Badge,
                    };
                    _ikBonePicker.Open(
                        $"ik-bone:{endpoint.CanonicalName}",
                        _ikBoneChoices,
                        choice => choice.Label,
                        choice => choice.Key,
                        options: in options);
                },
                disabled: actorDescriptor == null,
                help: "Pick the bone from a list");
            _bonePick.Button(actions, this, ikTarget.ToSelectionId(), multi: false, Aim, onlyActor: actorDescriptor?.Id,
                help: actorDescriptor == null
                    ? "Pick the bone in the view"
                    : "Pick the bone in the view on this actor");
        });
        if (_ikBonePicker.Draw() is { } chosen)
            Aim(chosen.Item.BoneId);
    }

    private IReadOnlyList<global::Poser.UI.BoneChoice> IkBoneSearch(string query) =>
        global::Poser.UI.BoneChoice.Search(_ikBoneChoices, query);

    private void DrawIkEntityTarget(FormScope form, TransformTargetId endpoint, bool fabrik = false)
    {
        var current = fabrik
            ? _ikPort.Get(endpoint)?.Fabrik?.Handle.Entity
            : _ikPort.EntityTarget(endpoint);
        var scene = _scene.Snapshot;
        string? currentName = current switch
        {
            { Prop: { } id } => scene.Props.FirstOrDefault(x => x.Id == id)?.Name,
            { Light: { } id } => scene.Lights.FirstOrDefault(x => x.Id == id)?.Name,
            { WorldObject: { } id } => scene.WorldObjects.FirstOrDefault(x => x.Id == id)?.Name,
            _ => null,
        };
        form.Actions("Entity", actions =>
        {
            actions.Button(currentName ?? (current == null ? "Choose" : "Target unavailable"),
                () =>
                {
                    var choices = new List<IkEntityChoice>();
                    choices.AddRange(scene.Props.Select(x => new IkEntityChoice(
                        SelectionId.ForProp(x.Id), x.Name, "Object")));
                    choices.AddRange(scene.Lights.Select(x => new IkEntityChoice(
                        SelectionId.ForLight(x.Id), x.Name, "Light")));
                    choices.AddRange(scene.WorldObjects.Select(x => new IkEntityChoice(
                        SelectionId.ForWorldObject(x.Id), x.Name, "World object / VFX")));
                    _ikEntityChoices = choices;
                    var options = new PickerOptions<IkEntityChoice>
                    {
                        Query = query => _ikEntityChoices.Where(x =>
                            x.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                            || x.Kind.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray(),
                        Badge = x => x.Kind,
                    };
                    _ikEntityPicker.Open("ik-scene-target", _ikEntityChoices,
                        x => x.Name, x => x.Id.ToString(), options: in options);
                }, help: "Follow an object, scenery, light or VFX while keeping the current offset");
            actions.Button("Detach", () =>
            {
                if (fabrik)
                {
                    _ikPort.SetFabrikTarget(endpoint, IkTargetMode.World);
                    return;
                }
                // The IK section is only drawn for a bone that has a chain.
                _notices.Report(_ikPort.Set(endpoint, _ikPort.Get(endpoint)! with { TargetMode = IkTargetMode.World }),
                    "IK ▸ Detach");
            }, disabled: current == null, help: "Hold the endpoint at its current world position");
        });
        if (current != null && currentName == null)
            form.Status("Target unavailable — choose another entity or detach.", warning: true);
        if (_ikEntityPicker.Draw() is { } chosen)
        {
            var result = fabrik
                ? _ikPort.SetFabrikTarget(endpoint, IkTargetMode.Entity, entity: chosen.Item.Id)
                : _ikPort.SetEntityTarget(endpoint, chosen.Item.Id);
            if (_notices.Report(result, "IK ▸ Entity"))
                _targetPicking = null;
        }
    }

    // Writes below read the chain again so the rest of this frame shows the
    // stored values. The rail already found this bone's chain this frame, so
    // reading it again cannot come back empty.
    private void DrawIk(FormScope form, BoneId boneId, IkChainConfig config)
    {
        var ikTarget = TransformTargetId.ForBone(boneId);

        // A failure is reported under the name of the control that changed.
        void Apply(Domain.Posing.IkChainConfig next, string control)
        {
            if (_notices.Report(_ikPort.Set(ikTarget, next), control))
                config = _ikPort.Get(ikTarget)!;
        }

        void Adjust(Domain.Posing.IkChainConfig next)
        {
            if (_ikPort.Adjust(ikTarget, next).Success)
                config = _ikPort.Get(ikTarget)!;
        }

        bool armed = config.Enabled;
        bool canBake = armed && _ikCommands.CanBake(ikTarget);

        form.SwitchActions(
            "Live IK",
            armed,
            next => Apply(config with { Enabled = next }, "Live IK"), actions =>
        {
            actions.Button(
                "Reset",
                () =>
                {
                    _notices.Report(_ikPort.ResetDefaults(ikTarget), "Reset", refusal: true);
                    config = _ikPort.Get(ikTarget)!;
                });
            actions.Button(
                "Bake",
                () =>
                {
                    _notices.Report(_ikCommands.Bake([ikTarget]), "Bake", refusal: true);
                    config = _ikPort.Get(ikTarget)!;
                },
                disabled: !canBake);
        });

        bool twoJointAvailable = _ikPort.IsTwoJointAvailable(ikTarget);
        if (twoJointAvailable && boneId.Slot == PoseSlot.Character && _selection.Primary?.Bone == boneId)
        {
            bool available = IkCommands.CanPlant(config);
            if (available) _overlayPresentation.PlantControlFrame = ImGui.GetFrameCount();
            form.Switch("Plant", _overlayPresentation.PlantPreview == boneId,
                active => _overlayPresentation.PlantPreview = active ? boneId : null,
                help: available ? "Click a blue ring to pin in place. Esc cancels."
                    : "Choose Two Joint and set Target to Actor or World.",
                disabled: !available);
        }
        var solverItems = twoJointAvailable
            ? TwoJointSolverItems : CcdSolverItems;
        // On an arm or leg the list starts with Two Joint. Elsewhere it starts
        // with CCD. The offset gives both lists the same numbering.
        int offset = twoJointAvailable ? 0 : 1;
        int solverIndex = config.Solver switch
        {
            Domain.Posing.IkSolver.TwoJoint => 0,
            Domain.Posing.IkSolver.Ccd => 1 - offset,
            Domain.Posing.IkSolver.Fabrik => 2 - offset,
            _ => 3 - offset,
        };
        form.Dropdown("Solver",
            solverItems,
            solverIndex,
            next =>
            {
                var solver = (next + offset) switch
                {
                    0 => Domain.Posing.IkSolver.TwoJoint,
                    1 => Domain.Posing.IkSolver.Ccd,
                    2 => Domain.Posing.IkSolver.Fabrik,
                    _ => Domain.Posing.IkSolver.Rope,
                };
                // The game's CCD handles at most 20 bones, so a longer FABRIK
                // chain is cut to 20 when CCD is chosen.
                Apply(config with
                {
                    Solver = solver,
                    CcdDepth = Math.Min(
                        config.CcdDepth, Domain.Posing.IkChainConfig.MaxDepthFor(solver)),
                }, "Solver");
            },
            help: "Two Joint is a real arm or leg; CCD and FABRIK bend a chain; Rope hangs it");
        form.Slider("Swivel",
            config.SwivelDegrees,
            -Domain.Posing.IkChainConfig.MaxSwivelDegrees,
            Domain.Posing.IkChainConfig.MaxSwivelDegrees,
            next => Adjust(config with { SwivelDegrees = next }),
            format: "0°",
            help: "Spin the bend around the line from root to tip, degrees");
        DrawIkTarget(form, boneId, ikTarget, config,
            mode => Apply(config with { TargetMode = mode }, "Target"),
            value => Apply(config with { HoldRotation = value }, "Keep rotation"));

        if (config.Solver == Domain.Posing.IkSolver.TwoJoint)
        {
            form.Switch(
                "Constraints",
                config.EnforceConstraints,
                next => Apply(config with { EnforceConstraints = next }, "Constraints"),
                help: "Keep the limb inside its natural reach; off snaps this bone onto the target instead");
            // On means the hand or foot turns with the limb. It is stored as the
            // opposite setting, EnforceEndRotation, so saved chains load unchanged.
            form.Switch(
                "End rotation",
                !config.EnforceEndRotation,
                next => Apply(config with { EnforceEndRotation = !next }, "End rotation"),
                help: "On: the hand or foot turns with the limb as the IK moves or swivels it. Off: it keeps its rotation");

            // Two Joint is only ever set on the end bone of an arm or leg.
            bool isArm = Domain.Posing.IkChains.ForEndpoint(boneId.CanonicalName)!.IsArm;
            var labels = isArm ? ArmJointLabels : LegJointLabels;
            var helps = isArm ? ArmJointHelp : LegJointHelp;
            form.Slider(
                labels[0],
                config.FirstJointGain,
                0f,
                1f,
                next => Adjust(config with { FirstJointGain = next }),
                help: helps[0]);
            form.Slider(
                labels[1],
                config.SecondJointGain,
                0f,
                1f,
                next => Adjust(config with { SecondJointGain = next }),
                help: helps[1]);
            form.Slider(
                labels[2],
                config.EndJointGain,
                0f,
                1f,
                next => Adjust(config with { EndJointGain = next }),
                help: helps[2]);
            form.Slider(
                "Hinge min",
                config.HingeMinDegrees,
                0f,
                180f,
                next =>
                    Adjust(config with
                    {
                        HingeMinDegrees = next,
                        HingeMaxDegrees = MathF.Max(
                            next, config.HingeMaxDegrees),
                    }),
                format: "0°",
                help: "Tightest bend allowed at the elbow or knee");
            form.Slider(
                "Hinge max",
                config.HingeMaxDegrees,
                0f,
                180f,
                next =>
                    Adjust(config with
                    {
                        HingeMaxDegrees = next,
                        HingeMinDegrees = MathF.Min(
                            next, config.HingeMinDegrees),
                    }),
                format: "0°",
                help: "Widest bend allowed at the elbow or knee");
        }
        else
        {
            if (config.Solver is not (IkSolver.Fabrik or IkSolver.Rope))
                form.Switch(
                    "Constraints",
                    config.EnforceConstraints,
                    next => Apply(config with { EnforceConstraints = next }, "Constraints"),
                    help: "Keep the limb inside its natural reach; off snaps this bone onto the target instead");
            if (config.Solver is IkSolver.Fabrik or IkSolver.Rope)
            {
                form.Slider("Parent depth", config.ParentDepth, 0, IkChainConfig.MaxDepth - config.ChildDepth,
                    next => Adjust(config with { ParentDepth = (int)MathF.Round(next) }), format: "0",
                    help: "Links toward parents; zero disables this side. The far end stays anchored");
                form.Slider("Child depth", config.ChildDepth, 0, IkChainConfig.MaxDepth - config.ParentDepth,
                    next => Adjust(config with { ChildDepth = (int)MathF.Round(next) }), format: "0",
                    help: "Links toward children; stops at a branch. Zero disables this side");
                form.Switch("Colliders", config.Collisions,
                    next => Apply(config with { Collisions = next }, "Colliders"),
                    help: "Avoid enabled IK colliders with this chain");
                if (config.Collisions)
                    form.Slider("Bone width", config.CollisionRadius * 2f, 0f, 1f,
                        next =>
                        {
                            Adjust(config with { CollisionRadius = next * .5f });
                            _overlayPresentation.IkWidthRadius = next * .5f;
                        },
                        format: "0.000", help: "Diameter of every segment in this chain, in world yalms",
                        onBegin: () => { _overlayPresentation.IkWidthTarget = ikTarget.Bone; _overlayPresentation.IkWidthRadius = config.CollisionRadius; },
                        onCommit: () => _overlayPresentation.IkWidthTarget = null);
            }
            else form.Slider(
                "Depth",
                config.CcdDepth,
                Domain.Posing.IkChainConfig.MinDepth,
                Domain.Posing.IkChainConfig.MaxDepthFor(config.Solver),
                next =>
                    Adjust(config with
                    {
                        CcdDepth = (int)MathF.Round(next),
                    }),
                format: "0",
                help: "How many parent bones the solver may move");
            if (config.Solver != Domain.Posing.IkSolver.Rope)
                form.Slider(
                    "Iterations",
                    config.CcdIterations,
                    1f,
                    60f,
                    next =>
                        Adjust(config with
                        {
                            CcdIterations = (int)MathF.Round(next),
                        }),
                    format: "0",
                    help: "How many passes the solver makes each frame");
            if (config.Solver == Domain.Posing.IkSolver.Ccd)
                form.Slider(
                    "Gain",
                    config.CcdGain,
                    0f,
                    1f,
                    next => Adjust(config with { CcdGain = next }),
                    help: "How far each pass moves the chain toward the target");
        }
    }

    // ── The actor's IK: every chain at once ─────────────────────────────

    private void DrawActorIk(FormScope form, ActorId actorId)
    {
        form.Switch("Limb handles", _overlayPresentation.ShowLimbHandles,
            value => _overlayPresentation.ShowLimbHandles = value,
            help: "Select a wrist or ankle. Turn on Live IK to drag the limb.");
        var chains = _ikCommands.Endpoints(actorId);
        int armed = chains.Count(chain => _ikPort.Get(chain)?.Enabled == true);
        var bakeable = chains.Where(_ikCommands.CanBake).ToArray();

        form.Custom(string.Empty, ActiveTheme.Controls.FormRowHeight, row =>
            ActionBar("actor-ik-actions", row.Origin, new Vector2(row.Width, row.RowHeight * row.Scale),
                left => left.Label($"{armed}/{chains.Count} live"), actions =>
                {
                    actions.Button("Enable all",
                        () => _notices.Report(_ikCommands.SetEnabled(chains, true), "Enable all", refusal: true),
                        disabled: armed == chains.Count);
                    actions.Button("Disable all",
                        () => _notices.Report(_ikCommands.SetEnabled(chains, false), "Disable all", refusal: true),
                        disabled: armed == 0);
                    actions.Button("Bake all",
                        () => _notices.Report(_ikCommands.Bake(bakeable), "Bake all", refusal: true),
                        disabled: bakeable.Length == 0);
                    actions.Button("Show bones",
                        () => ShowChainBones(chains),
                        disabled: armed == 0);
                }, ActionBarSeparator.None));

    }

    private void ShowChainBones(IReadOnlyList<TransformTargetId> chains)
    {
        var bones = new List<BoneId>();
        foreach (var chain in chains)
            foreach (var id in _ikCommands.AffectedChain(chain))
                if (!bones.Contains(id)) bones.Add(id);
        _overlayPresentation.SetVisible(bones, true);
    }


    private void DrawPoseActions(
        FormScope form,
        SkeletonDescriptor skeleton,
        bool wide)
    {
        using var profile = _profiler.Scope(
            wide ? "Surface · POSE" : "Rail · POSE");
        var actorId = skeleton.Id.Actor;
        var boneId = _primary?.Bone;
        var boneName = boneId?.CanonicalName ?? string.Empty;
        bool hasAuthoredEdits = _poseCommands.HasAuthoredEdits(actorId);
        var button = wide ? ControlStyle.Workspace : ControlStyle.Workspace with { Width = UiWidth.Fill };
        form.Actions("Edit", actions =>
        {
            actions.Button("Flip bone", () =>
            {
                if (boneId is { } flipId)
                    _poseCommands.FlipBone(TransformTargetId.ForBone(flipId), boneName);
            }, style: button, disabled: boneId == null,
                help: boneId == null ? "Select a bone first." : "Mirror the selected bone's adjustment.");
            actions.Button(
                "Mirror edits",
                () => _poseCommands.Mirror(actorId),
                style: button, disabled: !hasAuthoredEdits,
                help: hasAuthoredEdits
                    ? "Swap your edits between left and right across this actor"
                    : "No edits to mirror");
        });
        bool hasStash = _poseCommands.HasStash;
        form.Actions("Transfer", actions =>
        {
            actions.Button(
                "Stash",
                () => _poseCommands.Stash(actorId),
                style: button, help: "Save this actor's pose so you can apply it to another actor. Replaces whatever was stashed before.");
            actions.Button(
                "Apply stash",
                () => _poseCommands.ApplyStash(actorId),
                style: button, disabled: !hasStash,
                help: hasStash
                    ? $"Apply the stashed pose to this actor. Stashed from {_poseCommands.StashedFrom} at {_poseCommands.StashedAt:HH:mm:ss} UTC."
                    : "Nothing stashed yet");
        });
        void Resets(ActionScope actions)
        {
            actions.Button("Bone", ResetSelectedBones, style: button, disabled: boneId == null,
                help: boneId == null ? "Select a bone first." : "Reset the pose of the selected bones.");
            actions.Button(
                "Body",
                () => _poseCommands.Reset(actorId, PoseRegion.Body), style: button);
            actions.Button(
                "Face",
                () => _poseCommands.Reset(actorId, PoseRegion.Face), style: button);
            actions.Button(
                "Hair",
                () => _poseCommands.Reset(actorId, PoseRegion.Hair), style: button);
            actions.Button(
                "All",
                () => _notices.Report(_actorReset.ResetAll(actorId).Outcome, "Reset all"),
                help: "Reset this actor's pose, expression, gaze, IK, animation, appearance, and mod integrations. Its placement in the world and the stashed pose are kept.",
                style: button, variant: ButtonVariant.Danger);
        }

        form.Actions("Reset", Resets);
    }

    // Cache the rail header until an input changes.
    private (string Who, string Sub, int Linked) _railHeader = ("", "", 0);
    private bool _railHeaderPrimed;
    private ulong _railHeaderRevision;
    private bool _railHeaderLinked;
    private bool _railHeaderOverride;
    private int _railHeaderNames;
    private bool _railHeaderConfigHooked;

    public (string Who, string Sub, int Linked) RailHeader()
    {
        if (!_railHeaderConfigHooked)
        {
            _railHeaderConfigHooked = true;
            _configuration.OnConfigurationChanged += InvalidateRailHeader;
        }
        bool linked = _interaction.LinkedBonesEnabled;
        bool hasOverride = HasActorTransformOverride;
        if (_railHeaderPrimed &&
            _railHeaderRevision == _scene.Revision &&
            _railHeaderLinked == linked &&
            _railHeaderOverride == hasOverride &&
            _railHeaderNames == _configuration.NamesRevision)
            return _railHeader;
        _railHeaderPrimed = true;
        _railHeaderRevision = _scene.Revision;
        _railHeaderNames = _configuration.NamesRevision;
        _railHeaderLinked = linked;
        _railHeaderOverride = hasOverride;
        _railHeader = ComputeRailHeader();
        return _railHeader;
    }

    private void InvalidateRailHeader() => _railHeaderPrimed = false;

    private BoneId? _parentBone;

    private (string Who, string Sub, int Linked) ComputeRailHeader()
    {
        _parentBone = null;
        if (_primary is { Kind: SceneEntityKind.Bone })
        {
            var bones = SelectedBoneIds();
            if (bones.Count > 1)
            {
                var cats = bones.Select(b => Domain.Posing.KtisisBoneCategories.CategoryOf(b.CanonicalName)?.Label ?? "Other").Distinct().ToList();
                string who = cats.Count == 1
                    ? $"{cats[0]} — {bones.Count} bones"
                    : $"{bones.Count} bones";
                string sub = string.Join(" · ", bones.Take(3).Select(b => b.CanonicalName)) + (bones.Count > 3 ? " …" : "");
                return (who, sub, 0);
            }
            if (bones.Count == 1)
            {
                var bone = bones[0];
                var siblings = SlotBonesOf(bone);
                int linked = _interaction.LinkedBonesEnabled && siblings != null
                    ? 1 + BoneLinkCatalog.GetLinked(bone.CanonicalName).Count(linkName =>
                        siblings.Any(candidate =>
                            candidate.Id.CanonicalName == linkName &&
                            candidate.Id.PartialId == bone.PartialId))
                    : 0;
                if (linked < 2)
                    linked = 0;
                var descriptor = siblings?.FirstOrDefault(candidate => candidate.Id.Equals(bone));
                _parentBone = descriptor?.Parent;
                return (descriptor?.DisplayName ?? bone.CanonicalName, bone.CanonicalName, linked);
            }
        }
        var actors = SelectedActorIds();
        if (actors.Count > 1)
        {
            string names = string.Join(" · ", actors.Take(3).Select(ActorLabel))
                + (actors.Count > 3 ? " …" : "");
            return ($"{actors.Count} actors", names, 0);
        }
        if (_primary is { Kind: SceneEntityKind.GazeTarget, Actor: { } gazeActor })
            return (ActorLabel(gazeActor), _primary?.Gaze switch
            {
                GazePart.Eyes => "gaze \u00b7 eyes point",
                GazePart.Head => "gaze \u00b7 head point",
                GazePart.Body => "gaze \u00b7 body point",
                _ => "gaze \u00b7 point",
            }, 0);
        if (_primary is { Kind: SceneEntityKind.Actor, Actor: { } primaryActor })
            return (ActorLabel(primaryActor), HasActorTransformOverride
                ? "actor \u00b7 transform override"
                : "actor", 0);
        if (_primary is { Kind: SceneEntityKind.Light, Light: { } primaryLight })
        {
            foreach (var light in _scene.Snapshot.Lights)
            {
                if (light.Id.Equals(primaryLight))
                    return (light.Name, light.Kind switch
                    {
                        LightKind.Directional => "directional light",
                        LightKind.Point => "point light",
                        LightKind.Spot => "spot light",
                        _ => "area light",
                    }, 0);
            }
            return ("Light", "light", 0);
        }
        if (_primary is { Kind: SceneEntityKind.Camera, Camera: { } primaryCamera })
        {
            foreach (var camera in _scene.Snapshot.Cameras)
            {
                if (camera.Id.Equals(primaryCamera))
                    return (camera.Name, camera.IsDefault
                        ? "main camera · default"
                        : camera.Kind == CameraKind.Free
                            ? "free camera"
                            : "game camera", 0);
            }
            return ("Camera", "camera", 0);
        }
        if (_primary is { Kind: SceneEntityKind.Prop, Prop: { } primaryProp })
        {
            foreach (var prop in _scene.Snapshot.Props)
            {
                if (prop.Id.Equals(primaryProp))
                    return (prop.Name, prop.Visible ? "object" : "object · hidden", 0);
            }
            return ("Object", "object", 0);
        }
        if (_primary is
            { Kind: SceneEntityKind.WorldObject, WorldObject: { } primaryWorld })
        {
            foreach (var worldObject in _scene.Snapshot.WorldObjects)
            {
                if (worldObject.Id.Equals(primaryWorld))
                    return (
                        worldObject.Name,
                        worldObject.Visible
                            ? "world object"
                            : "world object · hidden",
                        0);
            }
            return ("World object", "world object", 0);
        }
        if (_primary is { Kind: SceneEntityKind.Overlay, Overlay: { } primaryOverlay })
        {
            foreach (var overlay in _scene.Snapshot.Overlays)
            {
                if (overlay.Id.Equals(primaryOverlay))
                    return (
                        overlay.Name,
                        overlay.Kind == Domain.Presentation.OverlayNodeKind.Collider
                            ? "IK collider" : overlay.Visible ? "overlay" : "overlay · hidden",
                        0);
            }
            return ("Overlay", "overlay", 0);
        }
        return ("", "", 0);
    }

    public bool IsGazeSelection =>
        _primary is { Kind: SceneEntityKind.GazeTarget };

    public bool IsCameraSelection =>
        _primary is { Kind: SceneEntityKind.Camera };

    public bool IsOverlaySelection =>
        _primary is { Kind: SceneEntityKind.Overlay, Overlay: { } id } &&
        _viewport.GetCollider(id) is null;

    /// <summary>The overlay the rail's placement pad moves.</summary>
    public OverlayReading? RailOverlayNode() =>
        _overlayPane.RailNode;

    public bool IsActorSelection =>
        _primary is { Kind: SceneEntityKind.Actor or SceneEntityKind.GazeTarget };

    public bool HasActorTransformOverride
        => IsActorSelection && SelectedActorIds().Any(_viewport.HasActorOverride);

    public void ResetActorTransform()
    {
        _notices.Report(_transformEditing.ClearActorOverrides(
            SelectedActorIds().Select(TransformTargetId.ForActor).ToList()).Outcome, "Reset transform");
    }

    /// <summary>Restores the selected camera's framing.</summary>
    public void ResetCameraTransform() => _cameraPane.ResetSelectedCameraTransform();

    public void ResetSelectedBones()
    {
        var bones = SelectedBoneIds();
        if (bones.Count > 1)
            _poseCommands.ResetBones(
                bones.Select(TransformTargetId.ForBone).ToList(),
                $"Reset {bones.Count} bones");
        else if (bones.Count == 1)
            _poseCommands.ResetBone(
                TransformTargetId.ForBone(bones[0]), bones[0].CanonicalName);
    }

    public void SelectChildren()
    {
        var selected = SelectedBoneIds();
        var selectedSet = selected.ToHashSet();
        foreach (var group in selected.GroupBy(bone => bone.Skeleton))
        {
            var bones = SlotBonesOf(group.First());
            if (bones == null) continue;
            var byId = bones.ToDictionary(candidate => candidate.Id);
            foreach (var candidate in bones)
            {
                if (candidate.IsHidden) continue;
                for (var parent = candidate.Parent;
                     parent is { } parentId;
                     parent = byId.TryGetValue(parentId, out var parentDescriptor)
                         ? parentDescriptor.Parent
                         : null)
                {
                    if (!selectedSet.Contains(parentId)) continue;
                    _workspaceSelection.Add(SelectionId.ForBone(candidate.Id));
                    break;
                }
            }
        }
    }


    private (Transform, bool) ReadTransform()
    {
        if (_cleanGesture != null && _cleanDisplayedCurrent is { } current)
            return (current, true);

        if (IsMultiEntitySelection)
        {
            var scaleMode = _configuration.Config.Gizmo.GroupScale;
            if (_groupCoordinator.TryReadSelection(_selection.Selected, scaleMode, out var group, out var error, requireEditable: false))
            {
                bool editable = _groupCoordinator.Resolve(_selection.Selected, out _, out var refusal);
                _groupTransformUnavailableReason = refusal;
                return (new Transform { Position = group.Position, Rotation = group.Rotation,
                    Scale = group.Scale }, editable);
            }
            _groupTransformUnavailableReason = error;
            return (Transform.Identity, false);
        }

        _groupTransformUnavailableReason = null;

        // Read the selected target even when it is locked. Whether it can be
        // edited is decided separately, so a locked group member cannot become
        // editable here.
        var primary = TransformTargetResolver.Resolve(_selection.Selected, _scene.Snapshot)?.Primary;
        bool canEdit = primary is not null && EffectiveSelection()?.Primary == primary;
        switch (primary)
        {
            case { Kind: TransformTargetKind.Collider } collider:
                return _viewport.GetModelTransform(collider) is { } value
                    ? (Transform.FromPose(value), canEdit) : (Transform.Identity, false);
            case { Kind: TransformTargetKind.Actor, Actor: { } actorId }:
                // Poser's placement override keeps the actor's transform steady
                // while it animates.
                return _viewport.GetActorTransform(actorId) is { } actorValue
                    ? (Transform.FromPose(actorValue), canEdit)
                    : (Transform.Identity, false);
            case { Kind: TransformTargetKind.Bone, Bone: { } boneId }:
                // Bone values are relative to the actor's model, not the world.
                return ViewportBoneModel(boneId) is { } model
                    ? (model, canEdit)
                    : (Transform.Identity, false);
            case { Kind: TransformTargetKind.Light, Light: { } lightId }:
                // Attached lights are read-only.
                return _viewport.GetLightTransform(lightId) is { } lightValue
                    ? (Transform.FromPose(lightValue),
                        canEdit && !_viewport.IsLightAttached(lightId))
                    : (Transform.Identity, false);
            case { Kind: TransformTargetKind.Prop, Prop: { } propId }:
                return _viewport.GetPropTransform(propId) is { } propValue
                    ? (Transform.FromPose(propValue), canEdit)
                    : (Transform.Identity, false);
            case
            {
                Kind: TransformTargetKind.WorldObject,
                WorldObject: { } worldObjectId
            }:
                return _viewport.GetWorldObjectTransform(worldObjectId)
                    is { } worldObjectValue
                    ? (Transform.FromPose(worldObjectValue), canEdit)
                    : (Transform.Identity, false);
            default:
                return (Transform.Identity, false);
        }
    }



    private void BeginTransformSession(
        Transform displayedStart,
        DomainOperation operation)
    {
        // Every edit calls this; only the first one of a drag starts it.
        if (_cleanGesture != null)
            return;

        // Callers start a drag only when ReadTransform allowed editing, and
        // that requires this same effective selection.
        var effective = EffectiveSelection()!;
        var begin = _transformEditing.BeginDrag(
            effective.Targets, operation, DomainSpace.World, _selection.Selected);
        if (!begin.Success || begin.GestureId is not { } gesture)
            return;

        _dragStart = displayedStart;
        _cleanDisplayedCurrent = displayedStart;
        _cleanGesture = gesture;
        _cleanGroupFrame = IsMultiEntitySelection ? _groupCoordinator.SelectionFrame(_selection.Selected) : null;
    }

    private void ApplyTransformSession(Transform displayedAfter)
    {
        // Nothing to apply when the drag could not start.
        if (_cleanGesture is not { } gesture ||
            _dragStart is not { } modelStart)
            return;

        if (_primary?.Bone is { } bone && _cleanDisplayedCurrent is { } previous
            && displayedAfter.Position != previous.Position)
            displayedAfter = displayedAfter with { Position = previous.Position
                + _interaction.ClampIkTranslation(bone, displayedAfter.Position - previous.Position, previous.Position) };
        var modelAfter = displayedAfter;
        var delta = new DomainDelta(
            modelAfter.Position - modelStart.Position,
            Quaternion.Normalize(
                modelAfter.Rotation *
                Quaternion.Conjugate(modelStart.Rotation)),
            DivideComponents(modelAfter.Scale, modelStart.Scale));
        if (_cleanGroupFrame is { } frame)
            delta = delta with { Rotation = frame.ToWorldDelta(delta.Rotation) };
        var update = _transformEditing.Update(gesture, delta);
        if (!update.Success)
        {
            // The transform service ended the drag. Do not start another one
            // until the mouse is released.
            ClearTransformSession();
            _gestureRestartSuppressed = ImGui.IsMouseDown(ImGuiMouseButton.Left);
            return;
        }

        _cleanDisplayedCurrent = displayedAfter;
    }

    private void CommitTransformSession()
    {
        if (_cleanGesture is { } gesture)
            _transformEditing.Commit(gesture);
    }

    public void CancelInteraction() => ClearTransformSession(cancel: true);

    public void Dispose()
    {
        CancelInteraction();
        if (_railHeaderConfigHooked)
        {
            _configuration.OnConfigurationChanged -= InvalidateRailHeader;
            _railHeaderConfigHooked = false;
        }
    }

    // A pinned Inspector can stop drawing while a number field or rotation ring
    // is still being dragged. This finishes only this pane's drag, never one
    // that another window started.
    public void PumpInteraction(bool pointerHeld)
    {
        if (_cleanGesture is not { } gesture) return;
        if (_transformEditing.ActiveGesture != gesture)
            ClearTransformSession();
        else if (!pointerHeld)
        {
            CommitTransformSession();
            ClearTransformSession();
        }
    }

    private void ClearTransformSession(bool cancel = false)
    {
        if (cancel && _cleanGesture is { } gesture)
            _transformEditing.Cancel(gesture);
        _planeDrag = null;
        _dragStart = null;
        _dragEuler = null;
        _cleanGesture = null;
        _cleanGroupFrame = null;
        _cleanDisplayedCurrent = null;
        _scaleGestureAxis = -1;
        _scaleGestureAltApplied = false;
    }

    private static int ChangedAxis(Vector3 before, Vector3 after)
    {
        if (before.X != after.X)
            return 0;
        if (before.Y != after.Y)
            return 1;
        if (before.Z != after.Z)
            return 2;
        return -1;
    }

    // With Alt, one factor comes from the dragged axis's starting value, never
    // from an earlier all-axes result, so pressing and releasing Alt keeps the
    // starting proportions.
    private static Vector3 ScaleFromAxis(
        Vector3 frozenStart, Vector3 changed, int axis)
    {
        float start = axis switch
        {
            0 => frozenStart.X,
            1 => frozenStart.Y,
            _ => frozenStart.Z,
        };
        float current = axis switch
        {
            0 => changed.X,
            1 => changed.Y,
            _ => changed.Z,
        };
        float factor = start == 0f
            ? 1f
            : current / start;
        return frozenStart * factor;
    }

    private static Vector3 ScaleAxisOnlyFromStart(
        Vector3 frozenStart, Vector3 changed, int axis)
    {
        var result = frozenStart;
        switch (axis)
        {
            case 0:
                result.X = changed.X;
                break;
            case 1:
                result.Y = changed.Y;
                break;
            default:
                result.Z = changed.Z;
                break;
        }
        return result;
    }

    private static Vector3 DivideComponents(
        Vector3 numerator,
        Vector3 denominator)
    {
        static float Divide(float left, float right) =>
            right == 0f
                ? 1f
                : left / right;
        return new Vector3(
            Divide(numerator.X, denominator.X),
            Divide(numerator.Y, denominator.Y),
            Divide(numerator.Z, denominator.Z));
    }

    private ActorId? OwningActorId() => _primary?.OwningActor;

    private ActorDescriptor? OwningActor() =>
        OwningActorId() is { } actor ? _scene.Snapshot.FindActor(actor) : null;

}
