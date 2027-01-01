using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Poser.UI.Composition;
using Poser.UI.Controls;
using Poser.UI.Views;
using Poser.UI.Widgets;
using static Poser.UI.Widgets.Themes;

namespace Poser.UI;

internal readonly record struct PropertiesWindowPlacement(Vector2 Position, Vector2 Size);

/// <summary>A pinned properties window that lasts for this session and has its own selection.</summary>
public sealed class PropertiesWindow : Window, IDisposable
{
    private readonly PropertiesContentLease _lease;
    private readonly AppShellViewModel _vm;
    private readonly ManipulationState _manipulation;
    private readonly Action<PropertiesWindowPlacement> _rememberPlacement;
    private PropertiesWindowPlacement _reportedPlacement;
    private readonly PanelSize _panel;

    internal PropertiesWindow(PropertiesContentLease lease,
        PropertiesWindowPlacement placement, Action<PropertiesWindowPlacement> rememberPlacement,
        ManipulationState manipulation)
        : base($"Properties###poser-properties-{Guid.NewGuid():N}",
            ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoCollapse |
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoBackground)
    {
        _lease = lease;
        _manipulation = manipulation;
        _rememberPlacement = rememberPlacement;
        _reportedPlacement = placement;
        _panel = new PanelSize(placement.Size);
        _vm = new AppShellViewModel
        {
            OwnerId = WindowName,
        };
        lease.Content.Bind(_vm);
        Size = placement.Size;
        SizeCondition = ImGuiCond.FirstUseEver;
        Position = placement.Position;
        PositionCondition = ImGuiCond.FirstUseEver;
        RespectCloseHotkey = false;
        IsOpen = true;
    }

    public override void PreDraw()
    {
        base.PreDraw();
        _panel.Prepare(this, _panel.Expanded.X, _panel.Expanded.X, 340f);
        FloatingSurface.PushPanelStyle();
    }

    public override void PostDraw()
    {
        FloatingSurface.PopPanelStyle();
        base.PostDraw();
    }

    public override void Draw()
    {
        var placement = new PropertiesWindowPlacement(ImGui.GetWindowPos(), _panel.Observe());
        // Only a geometry change updates the shared spawn anchor: draw order
        // must not let an untouched older window win over the one just moved.
        if (placement != _reportedPlacement)
        {
            _reportedPlacement = placement;
            _rememberPlacement(placement);
        }
        _lease.Content.Refresh();
        if (!_manipulation.Hidden || _manipulation.ShellDragHeld)
        {
            using var manipulationFade = _manipulation.FadeScope();
            using var inspector = UseInspectorLayout();
            var min = ImGui.GetWindowPos();
            InspectorPartWindow.DrawPanel(_vm, min, min + ImGui.GetWindowSize(), _panel.Collapsed,
                _panel.Toggle, () => IsOpen = false);
        }
        _lease.Content.DrawDialogs();
    }

    internal string Subject => _vm.InspectorSubject;

    internal void FocusPanel()
    {
        _panel.Expand();
        BringToFront();
    }

    public void Dispose() => _lease.Dispose();
    internal void PumpInteraction(bool pointerHeld)
    {
        _lease.Content.PumpInteraction(pointerHeld);
        _lease.Content.PumpInspectorInteraction(pointerHeld,
            IsOpen && !_panel.Collapsed);
    }

    internal static PropertiesWindowPlacement Cascade(PropertiesWindowPlacement? previous)
    {
        float scale = ImGuiHelpers.GlobalScale;
        var viewport = ImGui.GetMainViewport();
        var size = new Vector2(AppShellView.RailWidth + 2f,
            Math.Clamp(previous?.Size.Y ?? 640f, 340f, MathF.Max(340f, viewport.WorkSize.Y / scale)));
        var offset = new Vector2(ActiveTheme.Page.Inset * 2f * scale);
        var position = (previous?.Position ?? viewport.WorkPos) + offset;
        var last = Vector2.Max(viewport.WorkPos, viewport.WorkPos + viewport.WorkSize - size * scale);
        if (position.X > last.X) position.X = viewport.WorkPos.X + offset.X;
        if (position.Y > last.Y) position.Y = viewport.WorkPos.Y + offset.Y;
        return new(Vector2.Clamp(position, viewport.WorkPos, last), size);
    }
}
