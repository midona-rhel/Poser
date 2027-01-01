using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Poser.UI.Views;
using Poser.UI.Widgets;
using static Poser.UI.Widgets.Themes;

namespace Poser.UI;

internal sealed class EnvironmentWindow : Window
{
    private readonly MainWindow _main;
    private static readonly string[] Tabs = Enum.GetNames<EnvironmentTab>();
    private int _tab;

    internal EnvironmentWindow(MainWindow main)
        : base("Environment###poser-environment",
            ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoCollapse |
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoBackground)
    {
        _main = main;
        RespectCloseHotkey = false;
    }

    internal void ShowPanel()
    {
        IsOpen = true;
        BringToFront();
    }

    public override void PreDraw()
    {
        base.PreDraw();
        FloatingSurface.PushPanelStyle();
        var theme = ActiveTheme;
        Size = new Vector2(theme.Page.MaximumContentWidth, theme.Settings.Height);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(AppShellView.MinimumPropertiesWidth, theme.Settings.Height / 2f),
            MaximumSize = new Vector2(float.MaxValue),
        };
    }

    public override void PostDraw()
    {
        FloatingSurface.PopPanelStyle();
        base.PostDraw();
    }

    public override void Draw()
    {
        if (!_main.IsOpen || _main.Manipulation.Hidden) return;
        using var fade = _main.Manipulation.FadeScope();
        using var style = UseInspectorLayout();
        var min = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();
        var owner = Interactive.BeginOwner(WindowName, InteractionLayer.Window, min, min + size);
        try
        {
            var frame = WindowFrameWidgets.WindowFrame(WindowName, min, size, new WindowFrameProps
            {
                Title = "Environment",
                OnClose = () => IsOpen = false,
                BandHeight = InspectorStyle.TabHeight,
            });
            ImGui.SetCursorScreenPos(frame.Band.Min);
            SegmentedControlWidgets.InspectorTabs("##environment-tabs", Tabs, _tab,
                next => _tab = next, frame.Band.Size);
            float scale = ImGuiHelpers.GlobalScale;
            ImGui.SetCursorScreenPos(frame.Body.Min);
            ScrollRegionWidgets.ScrollRegion(Tabs[_tab],
                frame.Body.Size.X / scale, frame.Body.Size.Y / scale, region =>
                {
                    float inset = ActiveTheme.Page.Inset;
                    var origin = ImGui.GetCursorScreenPos() + new Vector2(inset * scale, 0f);
                    var available = new Vector2((region.ContentWidth - inset - ActiveTheme.Spacing.Three) * scale, frame.Body.Size.Y);
                    _main.EnvironmentPanel.Draw(origin, available, (EnvironmentTab)_tab);
                });
        }
        finally { Interactive.EndOwner(owner); }
    }
}
