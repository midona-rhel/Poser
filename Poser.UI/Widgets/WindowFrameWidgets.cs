using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using static Poser.UI.Widgets.ActionBarWidgets;
using static Poser.UI.Widgets.Themes;
using static Poser.UI.Widgets.WindowMovement;

namespace Poser.UI.Widgets;

public static class WindowFrameWidgets
{
    /// <summary>Draws the glass frame and returns the top left of the content below its title.</summary>
    internal static Vector2 WindowHeader(string id, Vector2 min, Vector2 max, in WindowFrameProps props,
        Action? collapse = null, bool collapsed = false, bool customBody = false)
    {
        var theme = ActiveTheme;
        float s = ImGuiHelpers.GlobalScale;
        float height = collapsed ? max.Y - min.Y : theme.Floating.BarHeight * s;
        var end = new Vector2(max.X, min.Y + height);
        var body = new Vector2(min.X, end.Y);
        var draw = ImGui.GetWindowDrawList();
        FloatingSurface.DrawTitleGlass(draw, min, max, end, collapsed);
        if (!collapsed && !customBody)
            draw.AddRectFilled(body, max,
                ImGui.ColorConvertFloat4ToU32(ColorEx.ApplyAlpha(theme.Surface with { W = FloatingSurface.FillColor.W })),
                theme.Radii.Window * s, ImDrawFlags.RoundCornersBottom);
        if (!customBody)
            FloatingSurface.DrawBorder(min, max, theme.Radii.Window);
        DrawHeaderControls(id, min, end, props, collapse, collapsed);
        return body;
    }

    // Reference images already have a background. Only the title fades in over the image.
    internal static void ImageHeader(string id, Vector2 min, float width, in WindowFrameProps props)
    {
        var end = min + new Vector2(width, ActiveTheme.Floating.BarHeight * ImGuiHelpers.GlobalScale);
        FloatingSurface.DrawTitleFill(ImGui.GetWindowDrawList(), min, end, collapsed: false);
        DrawHeaderControls(id, min, end, props);
    }

    private static void DrawHeaderControls(string id, Vector2 min, Vector2 max, in WindowFrameProps props,
        Action? collapse = null, bool collapsed = false)
    {
        var theme = ActiveTheme;
        float s = ImGuiHelpers.GlobalScale;
        float height = max.Y - min.Y;
        float gap = theme.Page.ActionGap * s;
        float side = theme.Floating.CloseActionSize;
        float right = max.X - theme.Floating.CloseInset * s;
        var origin = min + new Vector2(theme.Floating.HeaderInset * s, 0);
        if (!collapsed)
            ControlPaint.Separator(ImGui.GetWindowDrawList(), new Vector2(min.X, max.Y - MathF.Max(1f, s)),
                max.X, s, theme.FormSeparator);

        void Icon(string name, Action action, string? help, string suffix)
        {
            right -= side * s;
            ImGui.SetCursorScreenPos(new Vector2(right, min.Y + (height - side * s) * 0.5f));
            ButtonWidgets.IconButton(name, action, ControlStyle.Square(side), help: help, id: Ids.Join(id, suffix));
            right -= gap;
        }

        if (collapse != null)
            Icon(collapsed ? "chevron-down" : "chevron-up", collapse,
                collapsed ? "Expand the window" : "Collapse to the title bar", "-collapse");
        if (props.OnClose != null)
            Icon("x", props.OnClose, props.CloseHelp, "-close");
        if (props.HeaderRight != null)
        {
            var actions = new ActionBarScope(Ids.Join(id, "-header-right"));
            props.HeaderRight(actions);
            actions.Draw(origin, new Vector2(right - origin.X, height), s, alignRight: true);
            if (actions.DrawnWidth > 0f)
                right -= actions.DrawnWidth + gap;
        }

        var content = new WindowFrameRect(origin, new Vector2(MathF.Max(origin.X, right), max.Y));
        if (props.TitleContent != null)
            props.TitleContent(content);
        else
            TextWidgets.SurfaceTitle(origin, content.Size, props.Title);

        WindowTitleDrag(min, max, collapse);
    }

    internal static void DrawFooter(ImDrawListPtr draw, Vector2 min, Vector2 max, float scale)
    {
        var theme = ActiveTheme;
        draw.AddRectFilled(min, max, ImGui.ColorConvertFloat4ToU32(ColorEx.ApplyAlpha(theme.Chrome.ModalFooter)),
            theme.Radii.Window * scale, ImDrawFlags.RoundCornersBottom);
        ControlPaint.Separator(draw, min, max.X, scale, theme.FormSeparator);
    }

    /// <summary>
    /// Draws a floating window's background, title bar, optional sidebar, and
    /// footer. Separators extend beyond the bars' content padding to the window edges.
    /// Returns rectangles for the caller to fill with content and scrolling.
    /// </summary>
    public static WindowFrameRects WindowFrame(
        string id,
        Vector2 min,
        Vector2 size,
        in WindowFrameProps props)
    {
        var theme = ActiveTheme;
        float scale = ImGuiHelpers.GlobalScale;
        var max = min + size;
        var drawList = ImGui.GetWindowDrawList();
        float barHeight = theme.Floating.BarHeight * scale;
        float inset = theme.Floating.HeaderInset * scale;
        float rule = MathF.Max(1f, scale);
        bool hasFooter = props.FooterLeft is not null || props.FooterRight is not null;
        float bandHeight = props.BandHeight * scale;
        float titleBottom = WindowHeader(id, min, max, props).Y;
        float bodyTop = titleBottom + bandHeight;
        float footerTop = hasFooter ? max.Y - barHeight : max.Y;
        float bottomBand = props.BottomBandHeight * scale;
        float bodyBottom = footerTop - bottomBand;

        if (bandHeight > 0f)
            ControlPaint.Separator(
                drawList,
                new Vector2(min.X, bodyTop - rule),
                max.X,
                scale,
                theme.FormSeparator);
        var railRect = default(WindowFrameRect);
        float bodyLeft = min.X;
        if (props.RailWidth > 0f)
        {
            float railWidth = props.RailWidth * scale;
            railRect = new WindowFrameRect(
                new Vector2(min.X, bodyTop),
                new Vector2(min.X + railWidth - rule, bodyBottom));
            drawList.AddRectFilled(
                railRect.Min,
                railRect.Max,
                ImGui.ColorConvertFloat4ToU32(theme.Chrome.RailFill));
            // Separate the sidebar from the body only when a sidebar is present.
            drawList.AddRectFilled(
                new Vector2(railRect.Max.X, bodyTop),
                new Vector2(railRect.Max.X + rule, bodyBottom),
                ImGui.ColorConvertFloat4ToU32(theme.FormSeparator));
            bodyLeft = min.X + railWidth;
        }

        // Separate the bottom band, respecting its optional right inset.
        if (bottomBand > 0f)
            ControlPaint.Separator(
                drawList,
                new Vector2(min.X, bodyBottom),
                MathF.Max(min.X,
                    max.X - props.BottomBandRightInset * scale),
                scale,
                theme.FormSeparator);

        var footerRect = default(WindowFrameRect);
        if (hasFooter)
        {
            footerRect = new WindowFrameRect(
                new Vector2(min.X, footerTop), max);
            DrawFooter(drawList, footerRect.Min, footerRect.Max, scale);
            ActionBar(
                $"{id}-footer",
                new Vector2(min.X + inset, footerTop),
                new Vector2(size.X - inset * 2f, barHeight),
                props.FooterLeft ?? (static _ => { }),
                props.FooterRight,
                ActionBarSeparator.None);
        }

        return new WindowFrameRects
        {
            TitleBar = new WindowFrameRect(
                min, new Vector2(max.X, titleBottom)),
            Band = bandHeight > 0f
                ? new WindowFrameRect(
                    new Vector2(min.X, titleBottom),
                    new Vector2(max.X, bodyTop))
                : default,
            Rail = railRect,
            Body = new WindowFrameRect(
                new Vector2(bodyLeft, bodyTop),
                new Vector2(max.X, bodyBottom)),
            BottomBand = bottomBand > 0f
                ? new WindowFrameRect(
                    new Vector2(min.X, bodyBottom),
                    new Vector2(max.X, footerTop))
                : default,
            Footer = footerRect,
        };
    }
}
