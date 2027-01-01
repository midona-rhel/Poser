using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Poser.UI.Views;
using Poser.UI.Widgets;
using Poser.Domain;
using Poser.Domain.Scene;
using static Poser.UI.Widgets.ButtonWidgets;
using static Poser.UI.Widgets.SegmentedControlWidgets;
using static Poser.UI.Widgets.Themes;
using static Poser.UI.Widgets.WindowMovement;

namespace Poser.UI;

/// <summary>
/// Draws the library in a separate window with a title bar, type tabs,
/// file navigator, and permanent details column. The column shows a pose
/// preview, object properties, or file metadata for the active tab.
/// </summary>
public sealed class LibraryWindow : Window
{
    private readonly MainWindow _main;

    /// <summary>The strip's display order as pane types: the tabs that can
    /// preview lead, the file-info tabs stand at the far right. Positional
    /// against <see cref="StripLabels"/>.</summary>
    private static readonly PoseLibraryPane.LibraryType[] StripOrder =
    [
        PoseLibraryPane.LibraryType.Poses,
        PoseLibraryPane.LibraryType.AutoSaves,
        PoseLibraryPane.LibraryType.Objects,
        PoseLibraryPane.LibraryType.Mcdf,
        PoseLibraryPane.LibraryType.Scenes,
    ];

    private static readonly string[] StripLabels =
        ["Poses", "Auto-saves", "Objects", "MCDF", "Scenes"];

    /// <summary>The Objects tab's kind toggles follow spawn search's
    /// category order, with environments and groups last.</summary>
    internal static readonly
        (global::Poser.Domain.Library.PoseLibraryEntryKind Kind, TablerIcon Icon,
            string Name, WorldAssetKind? WorldKind)[]
        KindToggles =
    [
        (global::Poser.Domain.Library.PoseLibraryEntryKind.Actor, TablerIcon.User,
            "Actors", null),
        (global::Poser.Domain.Library.PoseLibraryEntryKind.Light, TablerIcon.Bulb,
            "Lights", null),
        (global::Poser.Domain.Library.PoseLibraryEntryKind.Camera, TablerIcon.Camera,
            "Cameras", null),
        (global::Poser.Domain.Library.PoseLibraryEntryKind.WorldObject, TablerIcon.Couch,
            "Furniture", WorldAssetKind.Furniture),
        (global::Poser.Domain.Library.PoseLibraryEntryKind.Prop, TablerIcon.Moneybag,
            "Props", null),
        (global::Poser.Domain.Library.PoseLibraryEntryKind.WorldObject, TablerIcon.Plant,
            "Objects", WorldAssetKind.Scenery),
        (global::Poser.Domain.Library.PoseLibraryEntryKind.WorldObject, TablerIcon.Fire,
            "VFX", WorldAssetKind.Effect),
        (global::Poser.Domain.Library.PoseLibraryEntryKind.Overlay, TablerIcon.Message,
            "Overlays", null),
        (global::Poser.Domain.Library.PoseLibraryEntryKind.Environment, TablerIcon.Sun,
            "Environments", null),
        (global::Poser.Domain.Library.PoseLibraryEntryKind.Group, TablerIcon.Folder,
            "Groups", null),
    ];

    /// <summary>Width of the details column before UI scaling.</summary>
    private const float PreviewColumnWidth = 224f;



    private readonly PanelSize _panel = new(new(1060f, 680f));

    public LibraryWindow(MainWindow main)
        : base($"Library###{PluginConstants.PluginName}_library",
            ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoCollapse |
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse |
            ImGuiWindowFlags.NoBackground)
    {
        _main = main;
        Size = _panel.Expanded;
        RespectCloseHotkey = false;
    }

    public override void OnClose()
    {
        base.OnClose();
        _main.LibraryPane.OnHidden();
    }

    public override void PreDraw()
    {
        base.PreDraw();
        _panel.Prepare(this, 860f, float.MaxValue, 520f);
        FloatingSurface.PushPanelStyle();
    }

    public override void PostDraw()
    {
        FloatingSurface.PopPanelStyle();
        base.PostDraw();
    }

    public override void Draw()
    {
        if (!_main.IsOpen || _main.Manipulation.Hidden)
        {
            _main.LibraryPane.ClosePreview();
            return;
        }
        using var manipulationFade = _main.Manipulation.FadeScope();
        float s = ImGuiHelpers.GlobalScale;
        var theme = ActiveTheme;
        var min = ImGui.GetWindowPos();
        var max = min + ImGui.GetWindowSize();
        var dl = ImGui.GetWindowDrawList();
        var owner = Interactive.BeginOwner(
            "poser-library", InteractionLayer.Window, min, max);
        try
        {
            _panel.Observe();
            var body = WindowFrameWidgets.WindowHeader("library", min, max, new WindowFrameProps
            {
                Title = "Library",
                HeaderRight = actions => actions.Button("Open in Explorer", _main.LibraryPane.OpenLibraryInExplorer,
                    "Open the configured Poser library root"),
                OnClose = () => IsOpen = false,
                CloseHelp = "Close the library",
            }, _panel.Toggle, _panel.Collapsed);
            if (_panel.Collapsed)
            {
                _main.LibraryPane.ClosePreview();
                return;
            }
            float stripBottom = DrawTypeStrip(min, max, body.Y, s, dl);

            var pane = _main.LibraryPane;

            float inset = theme.Page.Inset * s;
            float columnSpan = (PreviewColumnWidth * s) + inset * 2f;
            float navigatorRight = max.X - columnSpan;
            float rule = MathF.Max(1f, s);

            // The navigator and details column share the full body height.
            // Import options open from the settings button beside the preview.
            pane.Draw(
                new Vector2(min.X, stripBottom),
                new Vector2(
                    navigatorRight - min.X,
                    max.Y - stripBottom));
            dl.AddRectFilled(
                new Vector2(MathF.Round(navigatorRight), stripBottom),
                new Vector2(MathF.Round(navigatorRight) + rule, max.Y),
                ImGui.ColorConvertFloat4ToU32(
                    ColorEx.ApplyAlpha(theme.FormSeparator)));

            var columnOrigin = new Vector2(
                navigatorRight + rule + inset, stripBottom + inset);
            var columnSize = new Vector2(
                PreviewColumnWidth * s,
                max.Y - stripBottom - inset * 2f);
            if (pane.ShowsPosePreview)
            {
                // The options menu opens to the left, over the file list.
                _main.PoseFiles.DrawPreviewColumn(columnOrigin, columnSize);
            }
            else
            {
                pane.DrawInfoRail(columnOrigin, columnSize);
            }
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

    /// <summary>The type strip's own band, between the titlebar and the
    /// navigator — a titlebar carries a title, not navigation.</summary>
    private float DrawTypeStrip(
        Vector2 min, Vector2 max, float top, float s, ImDrawListPtr dl)
    {
        var theme = ActiveTheme;
        float height = theme.Floating.BarHeight * s;
        float inset = theme.Page.Inset * s;

        var pane = _main.LibraryPane;
        int active = Array.IndexOf(
            StripOrder, (PoseLibraryPane.LibraryType)pane.SelectedType);
        // Reserve the object filters on every tab so switching tabs keeps the labels in place.
        float buttonSide = theme.Controls.ShellIconAction * s;
        float gap = theme.Spacing.Three * s;
        int seats = KindToggles.Length + 1;
        float cluster = seats * buttonSide + (seats - 1) * gap;
        float width = MathF.Min(theme.Page.MaximumContentWidth * s, max.X - min.X - cluster - inset * 3f);
        ImGui.SetCursorScreenPos(new Vector2(min.X + inset, top));
        InspectorTabs("##library-type", StripLabels, active,
            index => pane.SelectType((int)StripOrder[index]), new Vector2(width, height));

        if ((PoseLibraryPane.LibraryType)pane.SelectedType == PoseLibraryPane.LibraryType.Objects)
        {
            var seat = new Vector2(
                max.X - inset - cluster,
                top + (height - buttonSide) * 0.5f);
            bool allActive = true;
            foreach (var (kind, _, _, worldKind) in KindToggles)
                allActive &= pane.KindFilterContains(kind, worldKind);

            ImGui.SetCursorScreenPos(seat);
            TemporaryIconToggle(
                TablerIcon.LayersUnion,
                allActive,
                allActive ? pane.SetKindFilterNone : pane.SetKindFilterAll,
                help: allActive ? "Hide all kinds" : "Show all kinds",
                id: "##library-kind-all");
            seat.X += buttonSide + gap;

            foreach (var (kind, icon, name, worldKind) in KindToggles)
            {
                bool latched = pane.KindFilterContains(kind, worldKind);
                ImGui.SetCursorScreenPos(seat);
                TemporaryIconToggle(
                    icon,
                    latched,
                    () => pane.ToggleKindFilter(kind, worldKind),
                    help: name,
                    id: "##library-kind-" + name,
                    dimmed: !latched);
                seat.X += buttonSide + gap;
            }
        }

        float rule = MathF.Max(1f, s);
        dl.AddRectFilled(
            new Vector2(min.X, MathF.Round(top + height - rule)),
            new Vector2(max.X, MathF.Round(top + height)),
            ImGui.ColorConvertFloat4ToU32(
                ColorEx.ApplyAlpha(theme.FormSeparator)));
        return top + height;
    }
}
