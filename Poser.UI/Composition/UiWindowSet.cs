using Dalamud.Interface.Windowing;
using System;
using System.Collections.Generic;
using Poser.Application.Selection;
using Poser.UI.Widgets;
using Poser.Domain;
using Poser.Application.Lifecycle;
using Poser.Application.Settings;

namespace Poser.UI.Composition;

public sealed class UiWindowSet : IDisposable
{
    public WindowSystem System { get; } = new(PluginConstants.PluginName);
    public MainWindow Main { get; }
    private GizmoOverlayWindow GizmoOverlay { get; }
    public SkeletonOverlayWindow SkeletonOverlay { get; }
    public SettingsWindow Settings { get; }
    public SpawnBrowserWindow SpawnBrowser { get; }
    private SidebarPartWindow SidebarPart { get; }
    private InspectorPartWindow InspectorPart { get; }
    private ToolbarPartWindow ToolbarPart { get; }
    private LibraryWindow LibraryPart { get; }

    /// <summary>The performance panel. Its open state follows the setting and
    /// is not controlled independently.</summary>
    private FrameProfilerWindow FrameProfilerPanel { get; }

    /// <summary>The native-function health panel. Its open state follows the setting.</summary>
    private NativeHealthWindow? NativeHealthPanel { get; }
    private readonly SkeletonOverlayPresentation _overlayPresentation;
    private readonly WorldAdoptionSource _worldAdoption;
    private readonly ConfigurationService _configService;
    private readonly IServiceProvider _services;
    private readonly UiContext _ui;
    private readonly FrameProfiler _profiler;
    // Requested state can wait for bounded icon warming.
    private bool _primaryOpenRequested;
    private readonly EnvironmentWindow _environment;

    public bool IsPrimaryOpen => _primaryOpenRequested;


    private readonly ReferenceImageSession _referenceImages;

    private readonly List<ReferenceImageWindow> _referenceWindows = new();
    private readonly List<ReferenceImageWindow> _dismissedReference = new();
    private readonly IPropertiesContentFactory _propertiesFactory;
    private readonly EntityRemovalDialog _removalDialog;
    private readonly List<PropertiesWindow> _propertiesWindows = new();
    private PropertiesWindowPlacement? _lastInspectorPlacement;
    private readonly List<PropertiesContext> _pendingProperties = new();

    public UiWindowSet(
        UiContext ui,
        IGPoseService gPoseService,
        ConfigurationService configService,
        IServiceProvider services,
        MainWindow main,
        SkeletonOverlayWindow skeletonOverlay,
        GizmoOverlayWindow gizmoOverlay,
        SettingsWindow settings,
        SpawnBrowserWindow spawnBrowser,
        FrameProfiler profiler,
        SkeletonOverlayPresentation overlayPresentation,
        WorldAdoptionSource worldAdoption,
        ReferenceImageSession referenceImages,
        IPropertiesContentFactory propertiesFactory,
        EntityRemovalDialog removalDialog)
    {
        _removalDialog = removalDialog;
        _propertiesFactory = propertiesFactory;
        _referenceImages = referenceImages;
        _referenceImages.OnAdded += AddReferenceWindow;
        _referenceImages.OnRemoved += DismissReferenceWindow;
        _overlayPresentation = overlayPresentation;
        _worldAdoption = worldAdoption;
        _configService = configService;
        _ui = ui;
        ui.Sections.ReadSectionOpen = key =>
            !_configService.Config.UI.SectionDisclosure.TryGetValue(key, out var open) || open;
        ui.Sections.WriteSectionOpen = (key, open) =>
        {
            _configService.Config.UI.SectionDisclosure[key] = open;
            // UI memory is not a settings change: do not reopen hidden split
            // windows or reconfigure runtime services when a header is clicked.
            _configService.Save(notify: false);
        };
        _services = services;
        // Tight, drawn gizmo handles resolve before the markers' padded hitboxes.
        GizmoOverlay = gizmoOverlay;
        System.AddWindow(GizmoOverlay);

        SkeletonOverlay = skeletonOverlay;
        System.AddWindow(SkeletonOverlay);

        Main = main;
        Main.OnPopOutRequested += QueueProperties;
        System.AddWindow(Main);

        SidebarPart = new SidebarPartWindow(main, configService);
        System.AddWindow(SidebarPart);
        InspectorPart = new InspectorPartWindow(main, configService);
        System.AddWindow(InspectorPart);
        LibraryPart = new LibraryWindow(main);
        System.AddWindow(LibraryPart);
        spawnBrowser.OnLibraryRequested = (kind, worldKind) =>
        {
            Main.LibraryPane.SelectType(
                (int)PoseLibraryPane.LibraryType.Objects);
            Main.LibraryPane.SetOnlyKindFilter(kind, worldKind);
            LibraryPart.IsOpen = true;
            LibraryPart.FocusPanel();
        };
        Main.OnLibraryWindowRequested += () =>
        {
            LibraryPart.IsOpen = true;
            LibraryPart.FocusPanel();
        };
        Main.ShellVm.OpenWindowChoices = OpenWindowChoices;
        ToolbarPart = new ToolbarPartWindow(main);
        System.AddWindow(ToolbarPart);
        _environment = new EnvironmentWindow(main);
        System.AddWindow(_environment);
        Main.ShellVm.OnEnvironment = _environment.ShowPanel;
        Main.ShellVm.EnvironmentOpen = () => _environment.IsOpen;
        Main.ShellVm.OnShowScene = () => { SidebarPart.IsOpen = true; SidebarPart.FocusPanel(); };
        Main.ShellVm.OnShowInspector = () => { InspectorPart.IsOpen = true; InspectorPart.FocusPanel(); };

        Settings = settings;
        System.AddWindow(Settings);

        SpawnBrowser = spawnBrowser;
        System.AddWindow(SpawnBrowser);

        // Keep diagnostics after the main windows in draw order. The profiler
        // displays published measurements from the last completed frame.
        _profiler = profiler;
        FrameProfilerPanel = new FrameProfilerWindow(configService, profiler);
        System.AddWindow(FrameProfilerPanel);


        if (services.GetService(typeof(Poser.Application.Diagnostics.INativeHealth))
            is Poser.Application.Diagnostics.INativeHealth health)
        {
            NativeHealthPanel = new NativeHealthWindow(configService, health);
            System.AddWindow(NativeHealthPanel);
        }

        _configService.OnConfigurationChanged += SyncFrameProfiler;
        SyncFrameProfiler();

        SetPrimaryOpen(
            gPoseService.IsGPosing && configService.Config.OpenOnGPoseEnter);
    }

    /// <summary>Applies the profiler setting to both the panel and recording.
    /// Keeping them synchronized avoids recording while the panel is hidden.</summary>
    private void SyncFrameProfiler()
    {
        bool showing = _configService.Config.UI.ShowFrameProfiler;
        FrameProfilerPanel.IsOpen = showing;
        _profiler.SetEnabled(showing);
        if (NativeHealthPanel != null)
            NativeHealthPanel.IsOpen = _configService.Config.UI.ShowNativeCheck;
    }

    public void SetPrimaryOpen(bool isOpen)
    {
        _primaryOpenRequested = isOpen;
        if (isOpen)
            return;
        ApplyPrimaryOpen(isOpen);
    }

    public void AdvancePrimaryOpen(bool previewBackingReady)
    {
        if (_primaryOpenRequested
            && !Main.IsOpen
            && _ui.Icons.StartupIconsReady
            && previewBackingReady)
            ApplyPrimaryOpen(true);
    }

    // Standalone windows remain independent of primary readiness.
    private void ApplyPrimaryOpen(bool isOpen)
    {
        if (isOpen)
            _referenceImages.Restore();
        foreach (var window in _referenceWindows)
            window.IsOpen =
                isOpen && !ReferenceImageSession.IsHidden(window.Image);
        Main.IsOpen = isOpen;
        GizmoOverlay.IsOpen = isOpen;
        SkeletonOverlay.IsOpen = isOpen;
        SkeletonOverlay.UserVisible = isOpen;
        if (!isOpen)
        {
            _overlayPresentation.Clear();
            _worldAdoption.EndSession();
        }
        SidebarPart.IsOpen = InspectorPart.IsOpen = ToolbarPart.IsOpen = isOpen;
        if (!isOpen)
            LibraryPart.IsOpen = _environment.IsOpen = false;
    }

    /// <summary>The primary panels toggle visibility. Other open windows can be brought forward.</summary>
    private ContextMenuItem[] OpenWindowChoices()
    {
        var items = new List<ContextMenuItem>();
        void Add(Window window, string name, TablerIcon icon, Action? focus = null, string? subtitle = null)
        {
            if (!window.IsOpen) return;
            items.Add(new ContextMenuItem(name, icon, shortcut: subtitle) { OnInvoke = focus ?? (() => window.BringToFront()) });
        }

        void Panel(Window window, string name, Action show)
        {
            items.Add(new ContextMenuItem(name, keepOpen: true)
            {
                Checked = window.IsOpen,
                OnInvoke = () =>
                {
                    if (window.IsOpen) window.IsOpen = false;
                    else show();
                },
            });
        }

        Panel(SidebarPart, "Scene", Main.ShellVm.OnShowScene!);
        Panel(InspectorPart, "Inspector", Main.ShellVm.OnShowInspector!);
        Panel(_environment, "Environment", _environment.ShowPanel);
        Add(LibraryPart, "Library", TablerIcon.LayoutGrid, LibraryPart.FocusPanel);
        Add(Settings, "Settings", TablerIcon.Settings);
        Add(SpawnBrowser, "Add to scene", TablerIcon.Plus);
        foreach (var panel in _propertiesWindows)
            Add(panel, "Inspector", TablerIcon.ExternalLink, panel.FocusPanel, panel.Subject);
        int number = 0;
        foreach (var reference in _referenceWindows)
            if (reference.IsOpen) Add(reference, $"Reference image {++number}", TablerIcon.Photo);
        Add(FrameProfilerPanel, "Frame profiler", TablerIcon.LayoutPanel);
        if (NativeHealthPanel != null) Add(NativeHealthPanel, "Native health", TablerIcon.LayoutPanel);
        if (items.Count > 3) items.Insert(3, ContextMenuItem.Separator);
        return items.ToArray();
    }

    public void ToggleSceneWindow() => SidebarPart.IsOpen = !SidebarPart.IsOpen;

    public void CloseAll()
    {
        SetPrimaryOpen(false);
        Settings.IsOpen = false;
    }

    public void PumpReferenceImages()
    {
        PumpProperties();
        _removalDialog.DrawBulkDestroyModal();
        FlushDismissedReference();
        if (Main.IsOpen)
            foreach (var window in _referenceWindows)
                window.IsOpen = !ReferenceImageSession.IsHidden(window.Image);
        _referenceImages.Tick();
        _referenceImages.DrawDialogs();
    }

    public void PumpInteractions(bool pointerHeld, bool hidden)
    {
        SkeletonOverlay.PumpInteraction(hidden);
        GizmoOverlay.PumpInteraction(pointerHeld, hidden);
        pointerHeld &= !hidden;
        Main.PumpPropertiesInteraction(pointerHeld);
        foreach (var window in _propertiesWindows)
            window.PumpInteraction(pointerHeld && window.IsOpen);
    }

    private void AddReferenceWindow(ReferenceImageInstance image)
    {
        FlushDismissedReference();
        var window = new ReferenceImageWindow(_referenceImages, image)
        {
            IsOpen = Main.IsOpen && !ReferenceImageSession.IsHidden(image),
        };
        _referenceWindows.Add(window);
        System.AddWindow(window);
    }

    private void DismissReferenceWindow(ReferenceImageInstance image)
    {
        foreach (var window in _referenceWindows)
            if (window.Image == image)
            {
                window.IsOpen = false;
                _dismissedReference.Add(window);
            }
    }

    private void FlushDismissedReference()
    {
        if (_dismissedReference.Count == 0)
            return;
        foreach (var window in _dismissedReference)
        {
            _referenceWindows.Remove(window);
            System.RemoveWindow(window);
        }
        _dismissedReference.Clear();
    }

    public void Dispose()
    {
        Main.OnPopOutRequested -= QueueProperties;
        CloseProperties();
        _referenceImages.OnAdded -= AddReferenceWindow;
        _referenceImages.OnRemoved -= DismissReferenceWindow;
        _referenceWindows.Clear();
        _dismissedReference.Clear();
        _configService.OnConfigurationChanged -= SyncFrameProfiler;
        _overlayPresentation.Clear();
        System.RemoveAllWindows();
    }

    private void QueueProperties(PropertiesContext context) =>
        _pendingProperties.Add(context);

    public void CloseProperties()
    {
        foreach (var pending in _pendingProperties) pending.Dispose();
        _pendingProperties.Clear();
        foreach (var window in _propertiesWindows)
            window.IsOpen = false;
        PumpProperties();
    }

    private void PumpProperties()
    {
        // Run outside the draw pass. This is the only place that releases a live pin.
        for (int i = _propertiesWindows.Count - 1; i >= 0; i--)
        {
            var window = _propertiesWindows[i];
            if (window.IsOpen) continue;
            System.RemoveWindow(window);
            window.Dispose();
            _propertiesWindows.RemoveAt(i);
        }
        while (_pendingProperties.Count > 0)
        {
            var pending = _pendingProperties[0];
            _pendingProperties.RemoveAt(0);
            var lease = _propertiesFactory.Create(pending);
            Main.ConfigurePopOut(lease.Content);
            var placement = PropertiesWindow.Cascade(_lastInspectorPlacement);
            _lastInspectorPlacement = placement;
            var window = new PropertiesWindow(lease, placement,
                next => _lastInspectorPlacement = next, Main.Manipulation);
            _propertiesWindows.Add(window);
            System.AddWindow(window);
        }
    }
}
