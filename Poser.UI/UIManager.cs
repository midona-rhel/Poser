using ActionContext = Poser.Application.Input.ActionContext;
using Poser.Application.Integration;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Poser.Application.Animation;
using Poser.Application.Scene;
using Poser.UI.Composition;
using System;
using System.Collections.Generic;
using System.Linq;
using Poser.Application.Transforms;
using Poser.UI.Widgets;
using Poser.Domain.Preferences;
using Poser.Documents.Config;
using Poser.Application.Events;
using Poser.Application.Lifecycle;
using Poser.Application.Settings;
using static Poser.UI.Widgets.TextWidgets;
using static Poser.UI.Widgets.Themes;
using static Poser.UI.Widgets.ValueEdits;

namespace Poser.UI;

public sealed class UIManager : IUIManager
{
    private readonly IDalamudPluginInterface _pluginInterface;
    private readonly IGPoseService _gPoseService;
    private readonly IEventBus _eventBus;
    private readonly ITransformEditing _transformEditing;
    private readonly UserNotices _notices;
    private readonly CharacterFileNotices _characterFileNotices;
    private readonly IKeyState _keyState;
    private readonly global::Poser.Application.Input.IKeyEvents _keyEvents;
    private readonly global::Poser.Application.Transforms.ValueJournal _values;
    private readonly EditorState _editorState;
    private readonly ConfigurationService _configService;
    private readonly UiWindowSet _windows;
    private readonly PoseFileInspectorSection _poseFileSection;
    private readonly Application.Input.CameraInputState _cameraInput;
    private readonly Application.Presentation.ICameraControl _cameraControl;
    private readonly SceneSession _scene;
    private readonly IScenePlaybackControl _sceneActions;
    private readonly IAnimationPlayback _animation;
    private readonly Dalamud.Plugin.Services.IPluginLog _log;
    private readonly Application.Posing.IkCommands _ik;
    private readonly Application.Presentation.ILightControl _lights;
    private string? _lastBakeNote;
    private readonly Dictionary<string, Keybind> _commands;
    private readonly Keybind[] _keybinds;
    private readonly QuickActions _quick;
    private readonly CameraPane _cameraPane;
    private readonly Keybind _wheel;
    private bool _uiHidden;
    private bool _capturingShortcutThisFrame;

    private readonly UiContext _ui;
    private readonly FrameProfiler _profiler;
    private readonly Controls.ManipulationState _manipulation;
    private readonly global::Poser.Application.Diagnostics.IIssueReports _reports;
    private readonly Controls.IssueReportModal _issueReport;
    private readonly Views.ReleaseNotesView _releaseNotes;

    public UIManager(
        UiContext ui,
        FrameProfiler profiler,
        Controls.ManipulationState manipulation,
        global::Poser.Application.Diagnostics.IIssueReports reports,
        Controls.IssueReportModal issueReport,
        Views.ReleaseNotesView releaseNotes,
        IDalamudPluginInterface pluginInterface,
        IGPoseService gPoseService,
        IEventBus eventBus,
        ITransformEditing transformEditing,
        UserNotices notices,
        IKeyState keyState,
        global::Poser.Application.Input.IKeyEvents keyEvents,
        global::Poser.Application.Transforms.ValueJournal values,
        EditorState editorState,
        ConfigurationService configService,
        UiWindowSet windows,
        PropertiesContent properties,
        Application.Posing.ActorColliderCommand colliders,
        Application.Posing.IkCommands ik,
        Application.Presentation.ILightControl lights,
        Application.Input.CameraInputState cameraInput,
        Application.Presentation.ICameraControl cameraControl,
        SceneSession scene,
        IScenePlaybackControl sceneActions,
        IAnimationPlayback animation,
        Dalamud.Plugin.Services.IPluginLog log,
        Dalamud.Plugin.Services.IGameGui gameGui,
        ActionGate gate,
        ICharacterFiles characterFiles)
    {
        _characterFileNotices = new CharacterFileNotices(characterFiles, notices, log);
        _colliders = colliders;
        _gate = gate;
        _gameGui = gameGui;
        _ui = ui;
        _profiler = profiler;
        _manipulation = manipulation;
        _reports = reports;
        _issueReport = issueReport;
        _releaseNotes = releaseNotes;
        _log = log;
        _pluginInterface = pluginInterface;
        _gPoseService = gPoseService;
        _eventBus = eventBus;
        _transformEditing = transformEditing;
        _notices = notices;
        _keyState = keyState;
        _editorState = editorState;
        _configService = configService;
        _windows = windows;
        _poseFileSection = properties.PoseFiles;
        _cameraPane = properties.CameraPanel;
        _quick = new QuickActions(cameraControl, notices);
        _ik = ik;
        _lights = lights;
        _cameraInput = cameraInput;
        _cameraControl = cameraControl;
        _scene = scene;
        _sceneActions = sceneActions;
        _animation = animation;

        _keybinds = BuildKeybinds();
        _commands = _keybinds.ToDictionary(bind => bind.Name);
        _wheel = _commands[KeybindRegistry.Wheel];
        SyncBindings();
        _keyEvents = keyEvents;
        _values = values;
        using var startup = new global::Poser.Application.Lifecycle.StartupCleanup(
            error => log.Error(error, "UI activation cleanup failed"));
        startup.OnFailure(Dispose);
        _keyEvents.KeyEvent += OnKeyEvent;
        // Releasing a drag or confirming a typed value closes the current
        // undo step, so each edit to a control is one undo step, press to release.
        _ui.ValueCommitted += _values.CommitEdit;
        _ui.ValueEditBegan += _values.BeginEdit;
        _ui.ValueEditEnded += _values.EndEdit;
        _ui.ValueEditingIdle += _values.Seal;

        _windows.Main.ShellVm.Tools = () => _gPoseService.IsGPosing ? CurrentActions() : null;
        _windows.Main.ShellVm.OnTool = RunTool;
        _windows.Main.ShellVm.OnSearch = _quick.OpenSearch;
        _windows.Main.ContextMenus.OnDolly = _quick.OpenDolly;
        _windows.Main.OnSettingsRequested += ToggleSettingsWindow;
        _windows.Main.OnSkeletonSettingsRequested += OpenSkeletonSettings;
        _windows.Main.OnLibrarySettingsRequested += OpenLibrarySettings;
        _windows.Main.OnSpawnBrowserRequested += OpenSpawnBrowserAt;
        _poseFileSection.OnLibraryRequested += OpenActorPoseLibrary;
        _configService.OnConfigurationChanged += ApplyConfiguration;

        _pluginInterface.UiBuilder.Draw += DrawUI;
        _pluginInterface.UiBuilder.OpenMainUi += ToggleMainWindow;
        ApplyUiHidePolicy();

        _eventBus.Subscribe<GPoseStateChangedEvent>(OnGPoseStateChanged);
        startup.Complete();
    }

    private void OnGPoseStateChanged(GPoseStateChangedEvent e)
    {
        var config = _configService.Config;
        if (e.IsGPosing)
        {
            if (config.OpenOnGPoseEnter)
                _windows.SetPrimaryOpen(true);
        }
        else
        {
            _quick.Reset();
            _windows.SkeletonOverlay.EndSession();
            _windows.CloseProperties();
            if (config.CloseWithGPose)
                _windows.CloseAll();
        }
    }

    private readonly Dalamud.Plugin.Services.IGameGui _gameGui;
    private readonly Application.Posing.ActorColliderCommand _colliders;
    private readonly ActionGate _gate;

    /// <summary>True when Poser's windows are hidden: Poser itself was hidden, or the
    /// game's interface is hidden and Poser is not set to show then. Drawing still
    /// runs while hidden, so shortcuts such as undo and redo still work.</summary>
    private bool WindowsHidden =>
        _uiHidden || (_gameGui.GameUiHidden && !_configService.Config.UI.ShowWhenGameUiHidden);

    private void DrawUI()
    {
        bool hidden = WindowsHidden;
        if (hidden) _windows.Main.LibraryPane.ClosePreview(allWindowsHidden: true);
        _capturingShortcutThisFrame = _windows.Settings.IsRebindingShortcut;
        _cameraInput.PointerDragHeld = ImGui.IsMouseDown(ImGuiMouseButton.Left);
        // Escape cancels a running drag, whichever window started it. The
        // window then sees that its drag ended and forgets it.
        if (_transformEditing.ActiveGesture is { } drag && ImGui.IsKeyPressed(ImGuiKey.Escape))
            _transformEditing.Cancel(drag);
        _windows.PumpInteractions(_cameraInput.PointerDragHeld, hidden);
        _characterFileNotices.Pump();
        // An IK bake completes on a later pose update, even when the Inspector is closed.
        if (_lastBakeNote != _ik.Note)
        {
            _lastBakeNote = _ik.Note;
            if (_lastBakeNote?.StartsWith("Bake:", StringComparison.Ordinal) == true)
                _notices.Report(Domain.Outcome.Fail(_lastBakeNote["Bake:".Length..].TrimStart()), KeybindRegistry.BakeIk);
        }
        if (!AdvanceTheme())
            return;

        _profiler.BeginFrame();
        try { DrawWindows(hidden); }
        finally { _profiler.EndFrame(); }
        FinishInput();
    }

    private void DrawWindows(bool hidden)
    {
        // Load icons before the main windows draw, timed separately in the profiler.
        using (_profiler.Scope("Shell · icon pump"))
            _ui.Icons.PumpStartupIcons(_configService.Config.Library.IconSize);
        bool previewBackingReady;
        using (_profiler.Scope("Shell · preview backing"))
            previewBackingReady = !_windows.IsPrimaryOpen
                || _poseFileSection.PrewarmPreviewBacking();
        _windows.AdvancePrimaryOpen(previewBackingReady);
        BeginTextFrame();
        FloatingSurface.PushColors();
        try
        {
            Interactive.BeginFrame();
            // While an action runs, the controls start nothing new. A drag only holds the
            // shortcuts, since the mouse is busy with it. A long action also greys them out.
            var running = _gate.Running;
            Interactive.SetBusy(
                running is { Kind: not ActionKind.Drag }, running is { Kind: ActionKind.Long });
            try
            {
                try
                {
                    if (!hidden)
                        _windows.System.Draw();
                }
                catch (Exception ex)
                {
                    // Recorded for the issue report, then thrown again, because
                    // Dalamud decides what happens to a frame that failed.
                    _reports.RecordException(ex);
                    throw;
                }
                if (!hidden)
                {
                    using (_profiler.Scope("Shell · reference images"))
                        _windows.PumpReferenceImages();
                    // The report dialog is a popup, not a window.
                    _issueReport.Draw();
                    _releaseNotes.Draw();
                }
                if (_quick.IsOpen)
                {
                    if (!_gPoseService.IsGPosing || _windows.Settings.IsRebindingShortcut)
                        _quick.Reset();
                    else if (_quick.Draw(_configService.Config.UI, _wheel.Down, CurrentActions()) is { } action)
                        RunTool(action);
                }
                using (_profiler.Scope("Shell · floating menus"))
                    FloatingMenu.EndFrame();
            }
            finally { Interactive.EndBusy(); }
            using (_profiler.Scope("Shell · hover help"))
                if (!hidden)
                    HoverHelp.Render();
            using (_profiler.Scope("Shell · interactive end"))
                Interactive.EndFrame();
        }
        finally
        {
            FloatingSurface.PopColors();
            EndValueFrame();
        }
    }

    private void FinishInput()
    {
        // The windows fade out while something in the scene is being
        // dragged, so the scene is clear to see. Only a held drag hides them;
        // hovering does not.
        bool held = _manipulation.DragHeld;
        bool shellHeld = _manipulation.ShellDragHeld;
        bool active = _configService.Config.UI.HideWhileManipulating
            && (held || shellHeld);
        // Hide while the camera moves: the free camera's own input, or a
        // drag that began on empty space and turns whatever camera is live.
        if (_configService.Config.UI.HideWhileMovingCamera
            && (_cameraInput.FlightActive || EmptySpaceDrag()))
            active = true;
        _manipulation.HideActive = active;
        _manipulation.HideGizmo =
            _configService.Config.UI.HideGizmoWhileManipulating;
        _manipulation.AdvanceHide();
        // Typing suppresses camera flight keys; hovering or dragging UI does not.
        HandleKeybinds();
        _cameraInput.TextInputActive = _quick.IsOpen || ImGui.GetIO().WantTextInput
            || _windows.Settings.IsRebindingShortcut || _capturingShortcutThisFrame;
    }

    /// <summary>A drag with either mouse button that started where there was
    /// no window or handle, and has moved since. The game turns its camera
    /// with such a drag.</summary>
    private readonly bool[] _emptyPress = new bool[2];
    private readonly System.Numerics.Vector2[] _pressAt = new System.Numerics.Vector2[2];
    private bool EmptySpaceDrag()
    {
        bool dragging = false;
        var io = ImGui.GetIO();
        for (int button = 0; button < 2; button++)
        {
            var which = (ImGuiMouseButton)button;
            if (ImGui.IsMouseClicked(which))
            {
                _emptyPress[button] = !io.WantCaptureMouse
                    && !_manipulation.PointerOwned;
                _pressAt[button] = io.MousePos;
            }
            if (!ImGui.IsMouseDown(which))
                _emptyPress[button] = false;
            if (_emptyPress[button]
                && (io.MousePos - _pressAt[button]).LengthSquared() > 9f)
                dragging = true;
        }
        return dragging;
    }

    private Keybind[] BuildKeybinds()
    {
        var handlers = new Dictionary<string, Action<ActionContext>>(StringComparer.Ordinal)
        {
            [KeybindRegistry.Search] = _ => _quick.OpenSearch(),
            [KeybindRegistry.Wheel] = _ => _quick.OpenWheel(),
            ["Undo"] = _ => _transformEditing.Undo(),
            ["Redo"] = _ => _transformEditing.Redo(),
            ["Deselect"] = _ => _scene.Selection.Clear(),
            ["Undo selected entity"] = _ => _transformEditing.UndoSelected(),
            ["Redo selected entity"] = _ => _transformEditing.RedoSelected(),
            ["Import pose"] = c => PoseDialog(c, actor => _poseFileSection.RequestImportMenu(actor)),
            ["Import pose from file"] = c => PoseDialog(c, _poseFileSection.OpenImportFromFile),
            ["Export pose"] = c => PoseDialog(c, actor => _poseFileSection.RequestExportMenu(actor)),
            ["Export pose to file"] = c => PoseDialog(c, _poseFileSection.OpenExport),
            ["Copy pose"] = c => _poseFileSection.CopyToClipboard(c.Actor!.Value),
            ["Paste pose"] = c => _poseFileSection.ImportFromClipboard(c.Actor!.Value),
            [KeybindRegistry.GeneratePhysics] = c =>
                _colliders.Create(c.Actor!.Value, KeybindRegistry.GeneratePhysics),
            [KeybindRegistry.IkHandles] = _ => _windows.SkeletonOverlay.ToggleLimbHandles(),
            [KeybindRegistry.Plant] = c => _windows.SkeletonOverlay.StartPlant(c.PlantEndpoint!.Value),
            [KeybindRegistry.Dolly] = c => _quick.OpenDolly(c.Live!.Id),
            [KeybindRegistry.Center] = c => _cameraPane.CenterOnActor(c.Actor!.Value),
            ["Translate mode"] =
                _ => _editorState.TransformTool = TransformTool.Move,
            ["Rotate mode"] =
                _ => _editorState.TransformTool = TransformTool.Rotate,
            ["Scale mode"] =
                _ => _editorState.TransformTool = TransformTool.Scale,
            ["Universal mode"] =
                _ => _editorState.TransformTool = TransformTool.Universal,
            ["Cycle gizmo mode"] = _ => _editorState.TransformTool =
                _editorState.TransformTool switch
                {
                    TransformTool.Move => TransformTool.Rotate,
                    TransformTool.Rotate => TransformTool.Scale,
                    TransformTool.Scale => TransformTool.Universal,
                    _ => TransformTool.Move,
                },
            ["Toggle transform space"] = _ =>
                _editorState.TransformOrientation =
                    _editorState.TransformOrientation
                        == TransformOrientation.Local
                        ? TransformOrientation.Global
                        : TransformOrientation.Local,
            ["Cycle rotation pivot"] = _ => _editorState.RotationPivot =
                _editorState.RotationPivot == RotationPivot.Self
                    ? RotationPivot.Parent
                    : RotationPivot.Self,
            ["Cycle symmetry"] = _ => _editorState.SetSymmetry(_scene.Selection),
            ["Toggle bone overlay"] = _ =>
                _windows.SkeletonOverlay.UserVisible =
                    !_windows.SkeletonOverlay.UserVisible,
            ["Selected bones only"] = _ =>
                _editorState.ShowSelectedBonesOnly =
                    !_editorState.ShowSelectedBonesOnly,
            ["Cycle skeleton view"] = _ => _editorState.SkeletonViewMode =
                _editorState.SkeletonViewMode switch
                {
                    SkeletonViewMode.Default => SkeletonViewMode.Octahedra,
                    SkeletonViewMode.Octahedra => SkeletonViewMode.Joints,
                    _ => SkeletonViewMode.Default,
                },
            ["Hide UI"] = _ => ToggleAllUi(),
            ["Toggle workspace"] = _ => ToggleMainWindow(),
            ["Toggle settings"] = _ => ToggleSettingsWindow(),
            ["Toggle scene panel"] = _ => _windows.ToggleSceneWindow(),
            ["Open pose library"] = _ => OpenPoseLibrary(),
            ["Next tab"] = _ => _windows.Main.CycleTab(1),
            ["Previous tab"] = _ => _windows.Main.CycleTab(-1),
            ["Next camera"] = _ => CycleCamera(1),
            ["Previous camera"] = _ => CycleCamera(-1),
            ["Freeze all actors"] = _ => _notices.Report(_sceneActions.SetActorsPlaying(false), "Freeze all actors"),
            ["Resume all actors"] = _ => _notices.Report(_sceneActions.SetActorsPlaying(true), "Resume all actors"),
        };

        foreach (var (id, edit) in ActionContext.Edits)
            handlers.Add(id, context => _notices.Report(edit(context), id, refusal: true));

        var binds = new Keybind[KeybindRegistry.Actions.Count];
        for (int i = 0; i < binds.Length; i++)
        {
            var action = KeybindRegistry.Actions[i];
            binds[i] = new Keybind(action, action.Group == KeybindRegistry.Flight ? null : handlers[action.Id]);
        }
        return binds;
    }

    private void CycleCamera(int delta) => _cameraControl.Cycle(delta);

    private void RunTool(string action)
    {
        if (_gPoseService.IsGPosing && _commands.TryGetValue(action, out var command))
            RunShortcut(command);
    }

    private ActionContext CurrentActions() => new(_scene, _cameraControl, _animation, _lights, _ik, _poseFileSection.HasPosableTarget,
        _colliders.CanCreate);

    private void PoseDialog(ActionContext context, Action<global::Poser.Domain.Identity.ActorId> open)
    {
        _uiHidden = false;
        _windows.SetPrimaryOpen(true);
        open(context.Actor!.Value);
    }

    private void RunShortcut(Keybind bind)
    {
        if (_gate.Running != null || _quick.IsOpen) return;
        var context = CurrentActions();
        if (context.Allows(bind.Definition)) bind.Run?.Invoke(context);
    }

    private void HandleKeybinds()
    {
        foreach (var bind in _keybinds)
        {
            if (bind.Run == null) continue;
            if (_quick.IsOpen && bind == _wheel && _keyEvents.Available)
                continue;
            if (ShortcutsSuppressed || _quick.IsOpen)
            {
                bind.HeldKey = ChordDown(bind.Primary) ? bind.Primary.Key
                    : ChordDown(bind.Secondary) ? bind.Secondary.Key : default;
                bind.Queued = false;
                continue;
            }
            if (_keyEvents.Available)
            {
                // The key hook already took the key from the game; the
                // shortcut itself runs here, during drawing, like every other
                // shortcut.
                if (bind.Queued)
                {
                    bind.Queued = false;
                    RunShortcut(bind);
                }
                continue;
            }

            bool active = ChordDown(bind.Primary) || ChordDown(bind.Secondary);
            if (active && !bind.Down)
            {
                bind.HeldKey = ChordDown(bind.Primary) ? bind.Primary.Key : bind.Secondary.Key;
                RunShortcut(bind);
                // A shortcut that ran takes its key away from the game, so
                // the game does not act on it too. Dalamud only lets a key be
                // set to not pressed, which is exactly what this needs.
                var fired = ChordDown(bind.Primary)
                    ? bind.Primary
                    : bind.Secondary;
                if (bind != _wheel && fired.IsBound
                    && _keyState.IsVirtualKeyValid((int)fired.Key))
                    _keyState[(int)fired.Key] = false;
            }
            else if (!active)
            {
                bind.HeldKey = default;
            }
        }
    }

    /// <summary>Matches a key press from the game against the shortcuts, using the
    /// modifier keys held right now. A match is queued to run during drawing.
    /// ProcessShortcutKey decides whether the game also gets the key.</summary>
    private bool OnKeyEvent(Domain.Preferences.KeyCode code, global::Poser.Application.Input.KeyEventKind kind)
        => ProcessShortcutKey(new KeyChord(_keyState[VirtualKey.CONTROL],
            _keyState[VirtualKey.SHIFT], _keyState[VirtualKey.MENU], code), kind);

    private bool ShortcutsSuppressed => !_gPoseService.IsGPosing
        || ImGui.GetIO().WantTextInput || _windows.Settings.IsRebindingShortcut
        || _capturingShortcutThisFrame;

    private bool ProcessShortcutKey(KeyChord chord, global::Poser.Application.Input.KeyEventKind kind)
    {
        var key = (VirtualKey)chord.Key;
        // A modifier may have been released first, or a dialog may now own input.
        if (kind == Application.Input.KeyEventKind.Released)
        {
            foreach (var binding in _keybinds)
                if (binding.HeldKey == chord.Key)
                    binding.HeldKey = default;
            return false;
        }
        if (_quick.IsOpen)
        {
            if (key == VirtualKey.ESCAPE && kind == Application.Input.KeyEventKind.Down)
                _quick.Cancel();
            return true;
        }
        if (ShortcutsSuppressed)
            return false;
        bool handled = false;
        // When disabled, bindings still run but the game also gets the key.
        // Always pass Escape and Enter through for leaving GPose and dialogs.
        bool keep = _configService.Config.Camera.KeepBoundKeysFromGame
            && key != VirtualKey.ESCAPE && key != VirtualKey.RETURN;
        foreach (var bind in _keybinds)
        {
            if (bind.Run == null || !chord.IsBound || (bind.Primary != chord && bind.Secondary != chord))
                continue;
            if (kind == Application.Input.KeyEventKind.Down && !bind.Down)
            {
                bind.HeldKey = chord.Key;
                bind.Queued = true;
            }
            handled = true;
        }
        return handled && keep;
    }

#if DEBUG
    // Test input for debugging. It goes through the same shortcut matching and
    // runs at the same point during drawing, but sends no keys to the game or desktop.
    public object DebugShortcut(string chord, global::Poser.Application.Input.KeyEventKind kind)
    {
        bool suppressed = ShortcutsSuppressed;
        bool consumed = ProcessShortcutKey(KeyChord.Parse(chord), kind);
        return new { suppressed, consumed,
            queued = _keybinds.Where(bind => bind.Queued).Select(bind => bind.Name).ToArray() };
    }
#endif

    private bool ChordDown(KeyChord chord)
    {
        if (!chord.IsBound)
            return false;
        if (chord.Ctrl != _keyState[VirtualKey.CONTROL])
            return false;
        if (chord.Shift != _keyState[VirtualKey.SHIFT])
            return false;
        if (chord.Alt != _keyState[VirtualKey.MENU])
            return false;
        return _keyState[(VirtualKey)(int)chord.Key];
    }

    private sealed class Keybind(KeybindAction action, Action<ActionContext>? run)
    {
        public KeybindAction Definition { get; } = action;
        public string Name => Definition.Id;
        public Action<ActionContext>? Run { get; } = run;
        public KeyChord Primary { get; private set; }
        public KeyChord Secondary { get; private set; }

        public KeyCode HeldKey { get; set; }
        public bool Down => HeldKey != KeyCode.NO_KEY;

        /// <summary>The hook took the press; the next draw frame runs it.</summary>
        public bool Queued { get; set; }

        public void Sync(KeybindSlots slots)
        {
            Primary = KeyChord.Parse(slots.Primary);
            Secondary = KeyChord.Parse(slots.Secondary);
        }
    }

    private UIConfiguration? _boundUi;

    private void SyncBindings()
    {
        var ui = _configService.Config.UI;
        if (_boundUi == ui) return;
        _boundUi = ui;
        _cameraInput.Shortcuts.Clear();
        foreach (var bind in _keybinds)
        {
            bind.Sync(KeybindRegistry.Slots(ui, bind.Name));
            if (bind.Primary.IsBound) _cameraInput.Shortcuts.Add(bind.Primary);
            if (bind.Secondary.IsBound) _cameraInput.Shortcuts.Add(bind.Secondary);
            if (bind.Run == null)
                _cameraInput.FlightKeys[bind.Name] = (bind.Primary, bind.Secondary);
        }
    }

    // Hiding is not closing: each window stays open underneath, Settings
    // keeps its unsaved changes, and nothing that runs on opening is triggered.
    private void ToggleAllUi() => _uiHidden = !_uiHidden;

    public void ToggleMainWindow()
        => _windows.SetPrimaryOpen(!_windows.IsPrimaryOpen);

    private void ToggleSettingsWindow()
        => _windows.Settings.IsOpen = !_windows.Settings.IsOpen;

    private void OpenLibrarySettings() => _windows.Settings.OpenLibrary();
    private void OpenSkeletonSettings() => _windows.Settings.OpenSkeleton();

    private void OpenSpawnBrowserAt(
        System.Numerics.Vector2 anchor, Views.SpawnBrowserTab tab)
        => _windows.SpawnBrowser.OpenAt(anchor, tab);

    private void OpenPoseLibrary()
    {
        _windows.SetPrimaryOpen(true);
        _windows.Main.ShowLibrary();
    }

    private void OpenActorPoseLibrary(Poser.Domain.Identity.ActorId? actor)
    {
        _windows.SetPrimaryOpen(true);
        _windows.Main.ShowActorLibrary(actor);
    }

    /// <summary>Applies the theme, the window fill and blur, and when the
    /// game may hide Poser, every time the settings change.</summary>
    private void ApplyConfiguration()
    {
        SyncBindings();
        var ui = _configService.Visual.UI;
        ThemeSelection.Apply(ui.Theme, ui.AccentIndex);
        FloatingSurface.ConfigureEffects(ui.FillOpacity, ui.BackdropBlur);
        ApplyUiHidePolicy();
    }

    private void ApplyUiHidePolicy()
    {
        var ui = _configService.Config.UI;
        var builder = _pluginInterface.UiBuilder;
        builder.DisableGposeUiHide = ui.ShowInGPose;
        builder.DisableCutsceneUiHide = ui.ShowInCutscene;
        builder.DisableAutomaticUiHide = ui.ShowWhenGameUiHidden;
        // Poser hides its own windows when the game's interface is hidden
        // (WindowsHidden), because drawing must keep running for shortcuts to work.
        builder.DisableUserUiHide = true;
    }

    public void Dispose()
    {
        _eventBus.Unsubscribe<GPoseStateChangedEvent>(OnGPoseStateChanged);
        _keyEvents.KeyEvent -= OnKeyEvent;
        _ui.ValueCommitted -= _values.CommitEdit;
        _ui.ValueEditBegan -= _values.BeginEdit;
        _ui.ValueEditEnded -= _values.EndEdit;
        _ui.ValueEditingIdle -= _values.Seal;

        _windows.Main.ShellVm.Tools = null;
        _windows.Main.ShellVm.OnTool = null;
        _windows.Main.ShellVm.OnSearch = null;
        _windows.Main.ContextMenus.OnDolly = null;
        _windows.Main.OnSettingsRequested -= ToggleSettingsWindow;
        _windows.Main.OnSkeletonSettingsRequested -= OpenSkeletonSettings;
        _windows.Main.OnLibrarySettingsRequested -= OpenLibrarySettings;
        _windows.Main.OnSpawnBrowserRequested -= OpenSpawnBrowserAt;
        _poseFileSection.OnLibraryRequested -= OpenActorPoseLibrary;
        _configService.OnConfigurationChanged -= ApplyConfiguration;

        _pluginInterface.UiBuilder.Draw -= DrawUI;
        _pluginInterface.UiBuilder.OpenMainUi -= ToggleMainWindow;
        // The shared UI state is disposed elsewhere, not here. Closing the panes
        // still closes menus through it after drawing stops, so it must live until then.
    }
}
