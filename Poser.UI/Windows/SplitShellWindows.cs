using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Poser.UI.Views;
using Poser.UI.Widgets;
using Poser.Domain;
using static Poser.UI.Widgets.ButtonWidgets;
using static Poser.UI.Widgets.TextWidgets;
using static Poser.UI.Widgets.Themes;
using static Poser.UI.Widgets.WindowMovement;

namespace Poser.UI;

/// <summary>The floating Scene window shares the main window's sidebar and selection.</summary>
public sealed class SidebarPartWindow : Window
{
    private readonly Controls.DetachedPlacementMemory _placement;
    private readonly MainWindow _main;
    private readonly PanelSize _panel = new(new(SidebarStyle.Width, SidebarStyle.Height));

    public SidebarPartWindow(MainWindow main, Application.Settings.ConfigurationService configuration)
        : base($"Sidebar###{PluginConstants.PluginName}_split_sidebar",
            ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoCollapse |
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse |
            ImGuiWindowFlags.NoBackground)
    {
        _main = main;
        _placement = new(configuration, "sidebar");
        Size = _panel.Expanded;
        if (_placement.Saved is { } saved) _panel.Place(saved.Position, saved.Size);
        RespectCloseHotkey = false;
    }

    /// <summary>Restores detached geometry; only first use seats it at the
    /// attached location. Screen-pixel position, logical size.</summary>
    public void RestorePlacement(Vector2 firstPosition, Vector2 firstSize)
    {
        var saved = _placement.Saved;
        _panel.Place(saved?.Position ?? firstPosition, saved?.Size ?? firstSize);
    }

    public override void PreDraw()
    {
        base.PreDraw();
        _panel.Prepare(this, 240f, 420f, 320f);
        FloatingSurface.PushPanelStyle();
    }

    public override void PostDraw()
    {
        FloatingSurface.PopPanelStyle();
        base.PostDraw();
    }

    public override void Draw()
    {
        if (!_main.IsOpen
            || (_main.Manipulation.Hidden && !_main.Manipulation.ShellDragHeld))
            return;
        using var manipulationFade = _main.Manipulation.FadeScope();
        using var sidebar = UseInspectorLayout();
        var min = ImGui.GetWindowPos();
        var max = min + ImGui.GetWindowSize();
        _placement.Remember(min, _panel.Observe());
        var owner = Interactive.BeginOwner(
            "poser-part-sidebar", InteractionLayer.Window, min, max);
        try
        {
            var body = WindowFrameWidgets.WindowHeader("sidebar", min, max, new WindowFrameProps
            {
                TitleContent = bar => AppShellView.DrawSceneHeading(_main.ShellVm, bar, _panel.Collapsed),
                OnClose = () => IsOpen = false,
                CloseHelp = "Close the sidebar",
            }, _panel.Toggle, _panel.Collapsed);
            if (!_panel.Collapsed)
                AppShellView.DrawSidebarContent(_main.ShellVm, body, max);
        }
        finally
        {
            Interactive.EndOwner(owner);
        }
    }

    internal void FocusPanel()
    {
        _panel.Expand();
        BringToFront();
    }
}

/// <summary>The floating toolbar keeps related controls together when it wraps.</summary>
public sealed class ToolbarPartWindow : Window
{
    private readonly MainWindow _main;
    private bool _compact;
    private void ToggleCompact() => _compact = !_compact;

    public ToolbarPartWindow(MainWindow main)
        : base($"Toolbar###{PluginConstants.PluginName}_split_toolbar",
            ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoCollapse |
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse |
            ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoResize)
    {
        _main = main;
        RespectCloseHotkey = false;
    }

    public override void PreDraw()
    {
        base.PreDraw();
        Position = null;
        float s = ImGuiHelpers.GlobalScale;
        var theme = ActiveTheme;
        var extent = AppShellView.Toolbar(_main.ShellVm, _compact);
        Size = extent / s;
        SizeCondition = ImGuiCond.Always;
        FloatingSurface.PushPanelStyle();
    }

    public override void PostDraw()
    {
        FloatingSurface.PopPanelStyle();
        base.PostDraw();
    }

    public override void Draw()
    {
        if (!_main.IsOpen
            || (_main.Manipulation.Hidden && !_main.Manipulation.ShellDragHeld))
            return;
        using var manipulationFade = _main.Manipulation.FadeScope();
        float s = ImGuiHelpers.GlobalScale;
        var theme = ActiveTheme;
        var viewport = ImGui.GetMainViewport();
        var size = ImGui.GetWindowSize();
        var min = Vector2.Clamp(ImGui.GetWindowPos(), viewport.WorkPos,
            Vector2.Max(viewport.WorkPos, viewport.WorkPos + viewport.WorkSize - size));
        if (min != ImGui.GetWindowPos()) ImGui.SetWindowPos(min);
        var max = min + size;
        var dl = ImGui.GetWindowDrawList();
        var owner = Interactive.BeginOwner(
            "poser-part-toolbar", InteractionLayer.Window, min, max);
        try
        {
            FloatingSurface.DrawTitleGlass(dl, min, max, max, collapsed: true);
            FloatingSurface.DrawBorder(min, max, theme.Radii.Window);
            AppShellView.Toolbar(_main.ShellVm, _compact, min);
            var grip = AppShellView.Toolbar(_main.ShellVm, compact: true);
            grip.X -= theme.Floating.HeaderInset * s;
            WindowTitleDrag(min, min + grip, ToggleCompact);
        }
        finally
        {
            Interactive.EndOwner(owner);
        }
    }
}

/// <summary>The split INSPECTOR window: the rail exactly as it lives in
/// the shell — same content seam, same width — under its own bar. It
/// can close independently while remaining split from Properties.</summary>
public sealed class InspectorPartWindow : Window
{
    private readonly Controls.DetachedPlacementMemory _placement;
    private readonly MainWindow _main;
    private readonly PanelSize _panel = new(new(AppShellView.RailWidth + 2f, 560f));

    public InspectorPartWindow(MainWindow main, Application.Settings.ConfigurationService configuration)
        : base($"Inspector###{PluginConstants.PluginName}_split_inspector",
            ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoCollapse |
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse |
            ImGuiWindowFlags.NoBackground)
    {
        _main = main;
        _placement = new(configuration, "inspector");
        Size = _panel.Expanded;
        if (_placement.Saved is { } saved) _panel.Place(saved.Position, saved.Size);
        RespectCloseHotkey = false;
    }

    /// <summary>Restores detached geometry, falling back to the attached seat
    /// on first use. Screen-pixel position, logical size.</summary>
    public void RestorePlacement(Vector2 firstPosition, Vector2 firstSize)
    {
        var saved = _placement.Saved;
        _panel.Place(saved?.Position ?? firstPosition, saved?.Size ?? firstSize);
    }

    public override void PreDraw()
    {
        base.PreDraw();
        float width = AppShellView.RailWidth + 2f;
        _panel.Prepare(this, width, width, 320f);
        FloatingSurface.PushPanelStyle();
    }

    public override void PostDraw()
    {
        FloatingSurface.PopPanelStyle();
        base.PostDraw();
    }

    public override void Draw()
    {
        if (!_main.IsOpen
            || (_main.Manipulation.Hidden && !_main.Manipulation.ShellDragHeld))
            return;
        using var manipulationFade = _main.Manipulation.FadeScope();
        using var inspector = UseInspectorLayout();
        var min = ImGui.GetWindowPos();
        var max = min + ImGui.GetWindowSize();
        _placement.Remember(min, _panel.Observe());
        DrawPanel(_main.ShellVm, min, max, _panel.Collapsed, _panel.Toggle, () => IsOpen = false, _main.PopOutInspector);
    }

    internal static void DrawPanel(AppShellViewModel vm, Vector2 min, Vector2 max, bool collapsed,
        Action collapse, Action close, Action? popOut = null)
    {
        var theme = ActiveTheme;
        var owner = Interactive.BeginOwner(
            popOut == null ? vm.OwnerId : "poser-part-inspector", InteractionLayer.Window, min, max);
        try
        {
            var body = WindowFrameWidgets.WindowHeader("inspector", min, max, new WindowFrameProps
            {
                TitleContent = bar => AppShellView.DrawInspectorTitle(vm, bar.Min, bar.Size.X, bar.Size.Y),
                HeaderRight = popOut != null && vm.CanPopOut
                    ? actions => actions.Icon(TablerIcon.ExternalLink, popOut, "Pop out the Inspector for this selection")
                    : null,
                OnClose = close,
                CloseHelp = "Close the inspector",
            }, collapse, collapsed, customBody: true);
            if (!collapsed)
            {
                AppShellView.DrawRailContent(vm, body, max);
                vm.InspectorGlass.Draw(body, max, FloatingSurface.FillColor, ImDrawFlags.RoundCornersBottom);
            }
            FloatingSurface.DrawBorder(min, max, theme.Radii.Window);
        }
        finally
        {
            Interactive.EndOwner(owner);
        }
    }

    internal void FocusPanel()
    {
        _panel.Expand();
        BringToFront();
    }
}
