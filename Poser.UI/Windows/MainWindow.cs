using System;
using Poser.Application.Viewport;
using Poser.Application.Animation;
using Poser.Application.Gaze;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Poser.Application.Scene;
using Poser.Application.Selection;
using Poser.Domain.Identity;
using Poser.Domain.Presentation;
using Poser.Domain.Scene;
using Poser.Domain.Transforms;
using Poser.Domain.Companions;
using Poser.UI.Controls;
using Poser.UI.Views;
using Poser.Application.Transforms;
using Poser.Domain;
using Poser.Domain.Preferences;
using Poser.Application.Catalog;
using Poser.Application.Events;
using Poser.Application.Lifecycle;
using Poser.Application.Settings;
using static Poser.UI.Widgets.Themes;

namespace Poser.UI;

/// <summary>
/// Binds the single retained posing workspace: actor/bone tree, Pose content,
/// inspector rail, and transform chrome. Deferred feature routes do not live
/// behind dormant tabs or callbacks.
/// </summary>
public partial class MainWindow : Window
{
#if DEBUG
    /// <summary>The bone rows retained by the sidebar's real presentation
    /// model. Debug automation reads these instead of rebuilding labels from
    /// bone data and accidentally testing a second formatter.</summary>
    public IReadOnlyList<ShellSidebarRow> DebugMaterializedBoneRows(ActorId actor) =>
        _vm.SidebarRows
            .Where(row => row.Tag is SelectionId
            {
                Bone: { } bone,
            } && bone.Skeleton.Actor.Equals(actor))
            .ToArray();

    public string DebugSidebarFilter => _sidebar.Filter;
#endif

    private readonly IGPoseService _gPoseService;

    private readonly IActorSceneControl _actorControl;
    private readonly Application.Presentation.ICameraControl _cameraControl;
    private readonly Application.Presentation.ILightControl _lightControl;
    private readonly Application.Presentation.IOverlayControl _overlayControl;
    private readonly Application.Presentation.ISceneObjectControl _objectControl;
    private readonly SceneSession _scene;

    private readonly CurrentSelection _selection;

    private readonly ISceneCreation _creation;
    private readonly IScenePlaybackControl _playback;
    private readonly IPendingSceneCreation _duplication;

    private readonly IAnimationPlayback _animation;

    private readonly SkeletonOverlayPresentation _overlayPresentation;

    private readonly WorldAdoptionSource _worldAdoption;

    private readonly IGazeControl _gazeService;

    /// <summary>The reference-picture roster. The sidebar lists it and never
    /// owns it: a picture is not a scene entity — it needs no native
    /// signature, joins no journal, and is laid over the game rather than into
    /// the scene — so its rows restate the session's state and every verb goes
    /// back through the session.</summary>
    private readonly ReferenceImageSession _referenceImages;

    /// <summary>Every entity the shell adds or removes goes through this, so
    /// the act lands in the same history the transforms do.</summary>
    private readonly EntityActions _entityActions;
    private readonly Application.Selection.ISelectedEntityActions _selectedEntities;

    private readonly UserNotices _notices;

    private readonly global::Poser.Application.Scene.SceneGroups _groups;
    private readonly global::Poser.Application.Scene.GroupSteps _groupSteps;
    private readonly global::Poser.Application.Transforms.GroupTransformState _groupTransforms;
    private readonly global::Poser.Application.Transforms.GroupTransformCoordinator _groupCoordinator;

    private readonly SidebarComposer _sidebar;
    private readonly Dalamud.Plugin.Services.IPluginLog _log;
    private readonly EntityContextMenus _contextMenus;
    private readonly EntityRemovalDialog _removalDialog;
    private readonly Application.Transforms.ISelectionPlacement _placement;
    private readonly Controls.IssueReportModal _issueReport;
    private readonly ISceneWorkflow _sceneWorkflow;

    private readonly ICameraProjection _gameCamera;

    private readonly IViewportReads _viewportProjection;

    private bool _shellMenuOpenRequested;

    private Vector2 _shellMenuAnchor;

    /// <summary>The shell command menu's rows, retained: a warm frame only
    /// re-reads the gate below, and the rows are rewritten in place when — and
    /// only when — that gate flips. ContextMenuItem is a struct, so the menu
    /// costs one allocation for the lifetime of the window.</summary>
    private readonly ContextMenuItem[] _shellMenuItems =
        new ContextMenuItem[(int)ShellCommand.OpenSettings + 1];

    /// <summary>Whether the rows were last built with a posable target.</summary>
    private bool _shellMenuPoseTarget;
    private ActorId? _shellMenuActor;

    private bool _shellMenuRowsBuilt;

    /// <summary>The split flags the rows were last built under, packed.</summary>

    private readonly EditorState _editorState;

    private readonly ITransformEditing _transformEditing;

    private readonly Application.Posing.IPoseCommands _cleanPose;

    private readonly PoseInspectorPane _poseInspector;

    private readonly CameraPane _cameraPane;
    private readonly Application.Presentation.ICameraTargetControl _cameraTargets;

    private readonly PoseLibraryPane _libraryPane;

    private readonly ScenePane _scenePane;

    private readonly PoseFileInspectorSection _poseFileSection;

    private readonly ICompanionCatalogLoader _companionCatalog;

    private readonly AppShellViewModel _vm = new();

    private readonly FirstRunNoticeView _firstRunNotice;

    /// <summary>The per-frame shell view model, for the split-part windows —
    /// they are registered after this window, so a frame's model is already
    /// built when they read it.</summary>
    internal AppShellViewModel ShellVm => _vm;

    /// <summary>The shared manipulation state, for the split-part windows'
    /// hide-while-manipulating fade.</summary>
    internal Controls.ManipulationState Manipulation { get; }

    private readonly PropertiesContent _properties;
    internal void PumpPropertiesInteraction(bool pointerHeld) => _properties.PumpInteraction(pointerHeld);

    /// <summary>The shell keeps workspace mode and entity selection mutually exclusive.</summary>

    /// <summary>Categories shown in the World markers menu.</summary>
    private readonly (WorldAdoptionKind Kind, ShellWorldClass Entry)[]
        _worldClasses = BuildWorldClasses();

    private static (WorldAdoptionKind, ShellWorldClass)[] BuildWorldClasses()
    {
        var classes = WorldAdoptionClasses.All;
        var built = new (WorldAdoptionKind, ShellWorldClass)[classes.Length];
        for (int i = 0; i < classes.Length; i++)
            built[i] = (classes[i], WorldClassEntry(classes[i]));
        return built;
    }

    /// <summary>Labels and help for each category of world markers.</summary>
    private static ShellWorldClass WorldClassEntry(WorldAdoptionKind kind) =>
        kind switch
        {
            WorldAdoptionKind.Light => new ShellWorldClass
            {
                Icon = TablerIcon.Bulb,
                Label = "Lights",
                ShowHelp =
                    "Mark the world's addable lights — click a mark to take "
                    + "it into the scene",
                HideHelp = "Stop marking the world's addable lights",
            },
            WorldAdoptionKind.WorldObject => new ShellWorldClass
            {
                Icon = TablerIcon.Plant,
                Label = "Objects",
                ShowHelp =
                    "Mark the map's own objects — click a mark to borrow it "
                    + "into the scene; releasing it puts it back",
                HideHelp = "Stop marking the map's own objects",
            },
            WorldAdoptionKind.Effect => new ShellWorldClass
            {
                Icon = TablerIcon.Fire,
                Label = "Effects",
                ShowHelp =
                    "Mark the world's playing effects — click a mark to "
                    + "borrow it into the scene; releasing it puts it back",
                HideHelp = "Stop marking the world's playing effects",
            },
            _ => new ShellWorldClass
            {
                Icon = TablerIcon.User,
                Label = "Actors",
                ShowHelp =
                    "Show actors you can adopt. Click a marker to pose that actor",
                HideHelp = "Stop marking the world's addable actors",
            },
        };

    public event Action? OnSettingsRequested;
    public event Action<PropertiesContext>? OnPopOutRequested;

    internal void PopOutInspector() => OnPopOutRequested?.Invoke(_properties.Context.Pin());

    internal void ConfigurePopOut(PropertiesContent content)
    {
        content.CopyInspectorPage(_poseInspector);
        content.BuildBoneChoices = _sidebar.BuildBoneChoices;
        content.ConfigureNavigation(ShowActorLibrary);
    }
    public event Action? OnSkeletonSettingsRequested;
    public event Action? OnLibrarySettingsRequested;

    /// <summary>Raised by every creation affordance — the titlebar plus, the
    /// section header plusses, and the shell menu — with the pointer position
    /// the browser opens at and the tab that affordance answers for.</summary>
    public event Action<Vector2, SpawnBrowserTab>? OnSpawnBrowserRequested;

    private readonly global::Poser.Application.Settings.ConfigurationService _configuration;

    public MainWindow(
        global::Poser.Application.Settings.ConfigurationService configuration,
        IGPoseService gPoseService,
        PropertiesContent properties,
        IActorSceneControl actorControl,
        Application.Presentation.ICameraControl cameraControl,
        Application.Presentation.ILightControl lightControl,
        Application.Presentation.IOverlayControl overlayControl,
        Application.Presentation.ISceneObjectControl objectControl,
        Composition.UiBuildIdentity buildIdentity,
        SceneSession scene,
        EntityRemovalDialog removalDialog,
        Application.Transforms.ISelectionPlacement placement,
        ISceneCreation creation,
        IScenePlaybackControl playback,
        IPendingSceneCreation duplication,
        EditorState editorState,
        ITransformEditing transformEditing,
        Application.Posing.IPoseCommands cleanPose,
        Application.Presentation.ICameraTargetControl cameraTargets,
        PoseLibraryPane libraryPane,
        IAnimationPlayback animation,
        ICompanionCatalogLoader companionCatalog,
        IPropCatalog propService,
        Application.Posing.ActorColliderCommand colliders,
        SkeletonOverlayPresentation overlayPresentation,
        ReferenceImageSession referenceImages,
        WorldAdoptionSource worldAdoption,
        IGazeControl gazeService,
        EntityActions entityActions,
        UserNotices notices,
        Dalamud.Plugin.Services.IPluginLog log,
        global::Poser.Application.Scene.SceneGroups groups,
        global::Poser.Application.Scene.GroupSteps groupSteps,
        global::Poser.Application.Transforms.GroupTransformState groupTransforms,
        global::Poser.Application.Transforms.GroupTransformCoordinator groupCoordinator,
        Controls.IssueReportModal issueReport,
        ISceneWorkflow sceneWorkflow,
        ICameraProjection gameCamera,
        IViewportReads viewportProjection,
        Application.Selection.ISelectedEntityActions selectedEntities,
        IEventBus eventBus,
        Controls.ManipulationState manipulation)
        : base($"{PluginConstants.PluginName}###poser_main_window",
            ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoCollapse |
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse |
            ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoSavedSettings)
    {
        // The main surface's panes are its properties content's own, so the
        // sidebar's verbs reach the instances the inspector draws.
        var poseInspector = properties.PoseInspector;
        var appearancePane = properties.AppearancePanel;
        var lightPane = properties.LightPanel;
        var cameraPane = properties.CameraPanel;
        var scenePane = properties.ScenePanel;
        var poseFileSection = properties.PoseFiles;
        var graphicalBonePane = properties.BoneMap;
        var companions = appearancePane.Companions;
        _configuration = configuration;
        Manipulation = manipulation;
        _properties = properties;
        _properties.Bind(_vm);
        _firstRunNotice = new(configuration) { OnOpenUrl = url => Dalamud.Utility.Util.OpenLink(url) };
        _vm.BranchLabel = buildIdentity.Branch is "" or "unknown" or "detached" or "main" or "master"
            ? ""
            : buildIdentity.Commit.Length == 0
                ? buildIdentity.Branch
                : $"{buildIdentity.Branch} · {buildIdentity.Commit}";
        // This inputless host keeps dialogs alive when their originating panel closes.
        Size = Vector2.One;
        SizeCondition = ImGuiCond.Always;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = Vector2.One, MaximumSize = Vector2.One };
        RespectCloseHotkey = false;

        _gPoseService = gPoseService;
        _actorControl = actorControl;
        _cameraControl = cameraControl;
        _lightControl = lightControl;
        _overlayControl = overlayControl;
        _objectControl = objectControl;
        _scene = scene;
        _selection = scene.Selection;
        // Workspace mode follows the shared scene selection for this window's lifetime.
        _creation = creation;
        _removalDialog = removalDialog;
        _placement = placement;
        _playback = playback;
        _duplication = duplication;
        _issueReport = issueReport;
        _sceneWorkflow = sceneWorkflow;
        _editorState = editorState;
        _transformEditing = transformEditing;
        _cleanPose = cleanPose;

        _propService = propService;
        _poseInspector = poseInspector;
        _cameraPane = cameraPane;
        _cameraTargets = cameraTargets;
        _libraryPane = libraryPane;
        _scenePane = scenePane;
        // The Scene panel's way into the library workspace.
        // The library's "Add source…" and its empty state both mean the same
        // thing the titlebar gear does, so they travel the one settings route.
        _libraryPane.OnSettingsRequested += () => OnLibrarySettingsRequested?.Invoke();
        // Saving from the scenes tab is the scene workspace's own dialog: one
        // destination browser and one description field, wherever it is asked
        // for.
        // The library saves through the MODAL — name plus the appearance
        // choice — never the file-dialog detour.
        _libraryPane.OnSaveSceneRequested += () => _scenePane.RequestLibrarySave();
        _poseFileSection = poseFileSection;
        _animation = animation;
        _overlayPresentation = overlayPresentation;
        _referenceImages = referenceImages;
        _worldAdoption = worldAdoption;
        _gazeService = gazeService;
        _entityActions = entityActions;
        _selectedEntities = selectedEntities;
        _notices = notices;
        _log = log;
        _groups = groups;
        _groupSteps = groupSteps;
        _groupTransforms = groupTransforms;
        _gameCamera = gameCamera;
        _viewportProjection = viewportProjection;
        _groupCoordinator = groupCoordinator;
        // A gaze mode flip changes the sidebar's row set (the gaze anchor row
        // exists only in Position mode) while bumping neither the scene
        // revision nor the disclosure version. The handler arms the cold path
        // and does nothing else: the publisher is not the draw thread.
        _sidebar = new SidebarComposer(
            _vm, _configuration, _scene, _groups, _selection, _animation, _gazeService,
            _cameraControl, _overlayControl, _lightControl, _objectControl,
            _viewportProjection, _selectedEntities, _referenceImages, SidebarActorIcon);
        _contextMenus = new EntityContextMenus(
            colliders, _actorControl, _animation,
            _cameraControl, _cameraPane, _cleanPose, companions,
            _configuration, _groupSteps, _groups, _lightControl,
            lightPane, _notices, _objectControl,
            _overlayControl, _overlayPresentation, _referenceImages, _scene,
            _scenePane, _selection, _sidebar, _poseFileSection,
            _duplication, _selectedEntities, _entityActions, _playback,
            _cameraTargets, properties.Names, () => OnSkeletonSettingsRequested?.Invoke(), _removalDialog, _placement, _transformEditing, graphicalBonePane);
        eventBus.Subscribe<GazeStateChangedEvent>(_ => _sidebar.InvalidateGaze());
        _companionCatalog = companionCatalog;

        WireShell();
        _properties.BuildBoneChoices = _sidebar.BuildBoneChoices;
    }

    public override void PreDraw()
    {
        base.PreDraw();

        var ui = _configuration.Config.UI;
        _vm.ShowTreeGuides = ui.ShowTreeGuides;
        _vm.UndoShortcut = PoserKeybinds.Effective(ui, "Undo");
        _vm.RedoShortcut = PoserKeybinds.Effective(ui, "Redo");
        Widgets.FloatingSurface.PushPanelStyle();
    }

    public override void Draw()
    {
        _overlayPresentation.Reconcile(_scene.Snapshot);
        BuildViewModel();
        DrawShellMenu();
        _contextMenus.DrawActorContextMenu();
        _contextMenus.DrawBoneContextMenu();
        _contextMenus.DrawOverlayContextMenu();
        _contextMenus.DrawOverlayNodeContextMenu();
        _contextMenus.DrawReferenceImageContextMenu();
        _contextMenus.DrawLightContextMenu();
        _contextMenus.DrawCameraContextMenu();
        _contextMenus.DrawPropContextMenu();
        _contextMenus.DrawWorldObjectContextMenu();
        _contextMenus.DrawGroupContextMenu();
        _contextMenus.DrawSelectionContextMenu();
        _contextMenus.DrawBonePresetManager();
        _properties.DrawDialogs();
        // Start loading the companion catalog before its picker is needed.
        _companionCatalog.EnsureLoaded();
        // The notice is non-modal like other dialogs; it never locks the game.
        _firstRunNotice.Draw();
    }

    /// <summary>The library is its OWN window — it never replaces the
    /// properties window. Raised for the window set to open it.</summary>
    public event Action? OnLibraryWindowRequested;

    public void ShowLibrary() => OnLibraryWindowRequested?.Invoke();

    public void ShowActorLibrary(ActorId? actor)
    {
        _libraryPane.SelectType((int)PoseLibraryPane.LibraryType.Poses);
        _libraryPane.SetApplyTarget(actor);
        ShowLibrary();
    }

    /// <summary>The library window's seams: it draws from the same panes
    /// the shell owns.</summary>
    internal PoseLibraryPane LibraryPane => _libraryPane;

    internal PoseFileInspectorSection PoseFiles => _poseFileSection;

    internal EnvironmentPane EnvironmentPanel => _properties.EnvironmentPanel;

    public override void PostDraw()
    {
        Widgets.FloatingSurface.PopPanelStyle();
        base.PostDraw();
    }

    // ── view-model assembly (once per frame) ─────────────────────────────

    private void BuildViewModel()
    {
        var primary = _selection.Primary;

        _vm.GPoseActive = _gPoseService.IsGPosing;
        _vm.ShowLimbHandles = _overlayPresentation.ShowLimbHandles;
        _vm.OnLibrary = _openLibrary ??= ShowLibrary;

        _vm.GizmoOperation = (int)_editorState.TransformTool;
        _vm.GizmoSpace = (int)_editorState.TransformOrientation;
        _vm.RotationPivot = (int)_editorState.RotationPivot;
        _vm.SymmetryMode = (int)_editorState.EffectiveSymmetry(_scene.Selection);
        // The pivot selector appears only where pivot choice changes the
        // active transform meaning: Rotate tool with a resolvable bone
        // selection. Parent needs a valid parent on the effective primary.
        // Both facts come from the shared resolver, which builds a dictionary
        // of the selected actor's complete bone set — so they are re-derived only
        // when the resolver's own two inputs move. The tool is not part of that
        // key: it decides whether the facts are shown, not what they are.
        RefreshPivotFacts();
        bool boneRotate = _editorState.TransformTool == TransformTool.Rotate &&
            _pivotPrimaryIsBone;
        _vm.RotationPivotEnabled = boneRotate;
        _vm.RotationPivotParentAvailable = boneRotate && _pivotParentAvailable;
        _vm.CanUndo = _transformEditing.CanUndo;
        _vm.CanRedo = _transformEditing.CanRedo;
        _vm.UndoDescription = _transformEditing.UndoDescription;
        _vm.RedoDescription = _transformEditing.RedoDescription;
        // Entity creation has two entry points by design (approved shell): the
        // titlebar action and a section header's plus. Every one of them opens
        // the same surface, the spawn browser — the lights and cameras pluses
        // once made their own kind from a menu of their own, and no longer do.
        // References stay absent (not disabled) in the browser until their
        // runtime entity type exists.
        _vm.ShowSpawn = true;
        _vm.ShowProject = false;

        _sidebar.Build();
        foreach (var (kind, entry) in _worldClasses)
            entry.On = _worldAdoption.IsShown(kind);
        RefreshProperties();
        BuildStatus(primary);
    }

    // ── effective-selection pivot facts, re-derived only on change ───────
    private readonly List<SelectionId> _pivotKey = new();

    private ulong _pivotRevision;

    private bool _pivotPrimed;

    private bool _pivotPrimaryIsBone;

    private bool _pivotParentAvailable;

    /// <summary>
    /// Restates the two facts the pivot selector needs from the effective
    /// transform selection. The resolver reads exactly two things — the ordered
    /// selection and the scene snapshot — so those two are the whole key, and a
    /// frame that changes neither does no work. A redraw or a slot rebind moves
    /// both (the generations in the ids and the published revision), so the
    /// facts are current on the first frame drawn after one.
    /// </summary>
    private void RefreshPivotFacts()
    {
        var selected = _selection.Selected;
        if (_pivotPrimed &&
            _pivotRevision == _scene.Revision &&
            SameSelection(_pivotKey, selected))
            return;

        _pivotPrimed = true;
        _pivotRevision = _scene.Revision;
        _pivotKey.Clear();
        _pivotKey.AddRange(selected);

        var effective = Application.Transforms.TransformSelectionPolicy.Editing(
            selected, _scene.Snapshot, _groups, _viewportProjection);
        _pivotPrimaryIsBone =
            effective is { Primary.Kind: Domain.Identity.TransformTargetKind.Bone };
        _pivotParentAvailable = false;
        if (!_pivotPrimaryIsBone ||
            effective!.Primary.Bone is not { } effectiveBone)
            return;

        foreach (var actor in _scene.Snapshot.Actors)
        {
            if (actor.Id.LogicalId != effectiveBone.Skeleton.Actor.LogicalId ||
                actor.GetSkeleton(effectiveBone.Slot) is not { } skeleton)
                continue;
            foreach (var bone in skeleton.Bones)
            {
                if (!bone.Id.Equals(effectiveBone))
                    continue;
                _pivotParentAvailable = bone.Parent != null;
                break;
            }
            break;
        }
    }

    /// <summary>Ordered element-wise compare against the retained key. The
    /// resolution depends on selection order (the first entry is the primary),
    /// so a count or set comparison would not be sound.</summary>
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

    private ActorId? SelectedActorId() => _selection.PrimaryActor;
    private SkeletonDescriptor? SelectedSkeleton() =>
        SelectedActorId() is { } id ? ResolveActorDescriptor(id)?.CharacterSkeleton : null;

    private readonly IPropCatalog _propService;

    internal EntityContextMenus ContextMenus => _contextMenus;

    /// <summary>Commands shown in the shell menu.</summary>
    internal enum ShellCommand
    {
        ShowLibrary,
        OpenSpawn,
        Pose,
        Scene,
        LayoutSeparator,
        Environment,
        SceneTree,
        Inspector,
        SettingsSeparator,
        ReportIssue,
        OpenSettings,
    }

}
