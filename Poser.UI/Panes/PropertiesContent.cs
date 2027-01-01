using System;
using System.Collections.Generic;
using System.Numerics;
using Poser.Application.Animation;
using Poser.Application.Scene;
using Poser.Application.Selection;
using Poser.Application.Presentation;
using Poser.Application.Transforms;
using Poser.Domain.Identity;
using Poser.Domain.Scene;
using Poser.UI.Controls;
using Poser.UI.Views;
using Poser.UI.Widgets;
using Poser.Application.Lifecycle;
using Poser.Application.Settings;
using static Poser.UI.Widgets.TextWidgets;

namespace Poser.UI;

/// <summary>Draws properties in the main window or a pinned properties window.
/// Each window has separate panes and selection state but shares application commands and history.</summary>
public sealed partial class PropertiesContent
{
    public PropertiesContext Context { get; }
    private CurrentSelection _selection => Context.Selection;
    private readonly SceneSession _scene;
    private readonly ConfigurationService _configuration;
    private readonly PoseRailPane _rail;
    private readonly SceneGroups _groups;
    private readonly GroupSteps _groupSteps;
    private readonly ISelectionPlacement _placement;
    private readonly UserNotices _notices;
    private readonly EntityNameModal _names;
    private readonly ICameraTargetControl _cameraTargets;
    private readonly IAnimationCatalogLoader _animationCatalog;
    private readonly IAnimationPlayback _animation;
    private readonly PoseInspectorPane _poseInspector;
    private readonly AnimationPane _animationPane;
    private readonly AppearancePane _appearancePane;
    private readonly LightPane _lightPane;
    private readonly CameraPane _cameraPane;
    private readonly EnvironmentPane _environmentPane;
    private readonly ScenePane _scenePane;
    private readonly PropsPane _propsPane;
    private readonly WorldObjectsPane _worldObjectsPane;
    private readonly OverlayPane _overlayPane;
    private readonly PoseFileInspectorSection _poseFiles;
    private readonly GraphicalBonePane _map;

    // Expose this window's panes so its actions use the same inspector the user sees.
    public PoseInspectorPane PoseInspector => _poseInspector;
    public AppearancePane AppearancePanel => _appearancePane;
    public LightPane LightPanel => _lightPane;
    public CameraPane CameraPanel => _cameraPane;
    public EnvironmentPane EnvironmentPanel => _environmentPane;
    public ScenePane ScenePanel => _scenePane;
    public PoseFileInspectorSection PoseFiles => _poseFiles;
    public GraphicalBonePane BoneMap => _map;
    public EntityNameModal Names => _names;

    private AppShellViewModel _vm = null!;
    public Func<ActorDescriptor, IReadOnlyList<BoneChoice>> BuildBoneChoices { get; set; } = _ => Array.Empty<BoneChoice>();
    private readonly int[] _multiCounts = new int[5];
    private readonly string[] _multiCountText = new string[5];
    private static readonly string[] MultiKindLabels = ["Actors", "Objects", "Lights", "Cameras", "Overlays"];
    private static readonly string[] CameraTrackingModeOptions = ["Follow", "Pan", "Follow and pan", "None"];
    private readonly SearchPicker<BoneChoice> _cameraTrackingBonePicker = new("camera-tracking-bones");
    private IReadOnlyList<BoneChoice> _cameraBoneChoices = Array.Empty<BoneChoice>();
    private CameraId? _cameraBonePickerCamera;
    private ActorId? _cameraBonePickerActor;
    private readonly Controls.BonePick _bonePick;

    public PropertiesContent(PropertiesContext context, SceneSession scene, ConfigurationService configuration,
        PoseRailPane rail, SceneGroups groups, GroupSteps groupSteps,
        ISelectionPlacement placement, UserNotices notices, EntityNameModal names,
        ICameraTargetControl cameraTargets, IAnimationCatalogLoader animationCatalog, IAnimationPlayback animation,
        PoseInspectorPane poseInspector, AnimationPane animationPane, AppearancePane appearancePane,
        LightPane lightPane, CameraPane cameraPane, EnvironmentPane environmentPane, ScenePane scenePane,
        PropsPane propsPane, WorldObjectsPane worldObjectsPane, OverlayPane overlayPane,
        PoseFileInspectorSection poseFiles, GraphicalBonePane map, EntityRemovalDialog removal,
        Controls.BonePick bonePick)
    {
        _bonePick = bonePick;
        Context = context; _scene = scene; _configuration = configuration; _rail = rail;
        _animation = animation;
        _groups = groups; _groupSteps = groupSteps; _placement = placement;
        _notices = notices; _names = names; _cameraTargets = cameraTargets; _animationCatalog = animationCatalog;
        _poseInspector = poseInspector; _animationPane = animationPane; _appearancePane = appearancePane;
        _lightPane = lightPane; _cameraPane = cameraPane; _environmentPane = environmentPane; _scenePane = scenePane;
        _propsPane = propsPane; _worldObjectsPane = worldObjectsPane; _overlayPane = overlayPane;
        _poseFiles = poseFiles; _map = map;
        BindInspectorPages(poseInspector);
        poseInspector.DrawExpressionRow = animationPane.DrawExpressionRow;
        poseInspector.BuildBoneChoices = actor => BuildBoneChoices(actor);
        lightPane.BuildBoneChoices = actor => BuildBoneChoices(actor);
        cameraPane.DrawTrackingActors = DrawCameraTrackingActors;
        map.SetMirror = on =>
        {
            map.SidesSwapped = on;
            configuration.Config.UI.MapMirrorSelection = on;
            configuration.Save();
        };
        poseInspector.GetSwapRotationXY = () => configuration.Config.UI.SwapRotationXY;
        propsPane.RequestDestroyAll = removal.ConfirmDestroyAllProps;
        lightPane.RequestDestroyAll = removal.ConfirmDestroyAllLights;
        cameraPane.RequestDestroyAll = removal.ConfirmDestroyAllCameras;
    }

    public void Bind(AppShellViewModel vm)
    {
        _vm = vm;
        _poseInspector.Glass = vm.InspectorGlass;
        vm.SectionDisclosure = new(_configuration.Config.UI.SectionDisclosure);
        vm.DrawRail = DrawInspector;
        vm.OnPhysics = on => _notices.Report(_animation.SetScenePhysicsFrozen(!on), "Physics");
        vm.OnAnimation = on =>
        {
            if (_selection.PrimaryActor is not { } actor) return;
            if (on) _animation.ClearSpeed(actor);
            else _animation.SetSpeed(actor, 0f);
        };
    }

    private void BindInspectorPages(PoseInspectorPane inspector)
    {
        inspector.InspectorMap = _map;
        inspector.DrawItemPage = DrawSelectionPage;
        inspector.DrawActorTabs = _appearancePane.DrawTabs;
        inspector.DrawActorPage = _appearancePane.DrawBody;
        inspector.DrawEquipment = _appearancePane.DrawInspectorEquipment;
        inspector.DrawAnimation = (origin, size) =>
        {
            _animationCatalog.EnsureLoaded();
            if (_vm.AnimationAvailable)
            {
                float height = Widgets.Themes.ActiveTheme.Controls.NavigationHeight * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
                Widgets.ActionBarWidgets.ActionBar("inspector-playback", origin, new Vector2(size.X, height),
                    static _ => { }, right => right.Switch("Animation", _vm.AnimationOn, _vm.OnAnimation!,
                        "Pause or resume the selected actor"), ActionBarSeparator.Bottom);
                origin.Y += height;
                size.Y -= height;
            }
            _animationPane.Draw(origin, size);
        };
    }

    internal void CopyInspectorPage(PoseInspectorPane source) => _poseInspector.CopyPage(source);

    private void DrawInspector(Vector2 origin, Vector2 size)
    {
        if (Context.IsPinned && !Context.IsAvailable)
        {
            _poseInspector.CancelInteraction();
            TextAt(origin, "Target unavailable", new TextStyle());
            return;
        }
        _rail.Draw(origin, size);
    }

    public void PumpInspectorInteraction(bool pointerHeld, bool visible)
    {
        if (!visible || Context.IsPinned && !Context.IsAvailable)
            _poseInspector.CancelInteraction();
        else
            _poseInspector.PumpInteraction(pointerHeld);
    }

    public void Refresh()
    {
        _map.SidesSwapped = _configuration.Config.UI.MapMirrorSelection;
        var actor = _selection.PrimaryActor;
        _vm.InspectorSubject = _selection.Primary == null ? "" : TitleEntity(_selection.Primary);
        _vm.AnimationAvailable = actor is { } id && _animation.IsSupported(id);
        _vm.AnimationOn = actor is not { } playing || _animation.OverridesFor(playing).OverallSpeed is not 0f;
        _vm.PhysicsOn = !_animation.IsPhysicsFrozen;
        _vm.CanPopOut = _selection.Primary is { Kind: not SceneEntityKind.Environment };
    }

    public void ConfigureNavigation(Action<ActorId?> openActorLibrary)
    {
        _poseFiles.OnLibraryRequested += openActorLibrary;
    }

    public void DrawDialogs()
    {
        _map.DrawEditor();
        _animationPane.DrawExpressionPicker();
        _appearancePane.DrawBrowsers();
        _lightPane.DrawBrowsers();
        _cameraPane.DrawBrowsers();
        _poseFiles.DrawBrowsers();
        _scenePane.DrawBrowsers();
        _names.Draw();
    }


    public void PumpInteraction(bool pointerHeld) => _animationPane.PumpInteraction(pointerHeld);

    private void OpenEntityRename(string title, string current, Action<string> apply) =>
        _names.Open(title, current, apply);
}
