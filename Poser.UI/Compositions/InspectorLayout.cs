using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Poser.UI.Widgets;
using static Poser.UI.Widgets.ScrollRegionWidgets;
using static Poser.UI.Widgets.Themes;

namespace Poser.UI;

/// <summary>All Inspector pages receive screen coordinates inside the same two margins.</summary>
internal sealed class InspectorLayout(Vector2 origin, Vector2 size, InspectorGlass glass)
{
    private readonly float _scale = ImGuiHelpers.GlobalScale;
    private readonly float _bottom = origin.Y + size.Y;
    internal Vector2 Cursor = origin;
    internal float Remaining => MathF.Max(ActiveTheme.Shell.InspectorPageMinimumHeight * _scale, _bottom - Cursor.Y);

    internal static void Draw(Vector2 min, Vector2 max, InspectorGlass glass, Action<Vector2, Vector2> draw)
    {
        using var style = UseInspectorLayout();
        glass.Reset();
        ScrollPage("##shell-rail", min, max, draw);
    }

    internal static void ScrollPage(string id, Vector2 min, Vector2 max, Action<Vector2, Vector2> draw)
    {
        float s = ImGuiHelpers.GlobalScale;
        float inset = InspectorStyle.SideInset;
        float height = (max.Y - min.Y) / s - ActiveTheme.Page.Inset;
        ImGui.SetCursorScreenPos(min);
        ScrollRegion(id, (max.X - min.X) / s, height, _ =>
        {
            var start = ImGui.GetCursorScreenPos() + new Vector2(inset * s, 0);
            ImGui.SetCursorScreenPos(start);
            draw(start, new Vector2(max.X - min.X - 2f * inset * s, height * s));
        });
    }

    /// <summary>The right margin always reserves the scrollbar width, even on the first frame of overflow.</summary>
    internal static void Body(string id, Vector2 start, Vector2 extent, Action<Vector2, Vector2> draw)
    {
        float s = ImGuiHelpers.GlobalScale;
        float gutter = InspectorStyle.SideInset;
        ImGui.SetCursorScreenPos(start);
        ScrollRegion(id, extent.X / s + gutter, extent.Y / s, _ =>
            draw(ImGui.GetCursorScreenPos(), extent));
    }

    private void Divider(Vector2 start)
    {
        float reach = (InspectorStyle.SideInset - 1f) * _scale;
        ImGui.GetWindowDrawList().AddRectFilled(start - new Vector2(reach, 0),
            start + new Vector2(size.X + reach, _scale),
            ImGui.ColorConvertFloat4ToU32(ColorEx.ApplyAlpha(ActiveTheme.FormSeparator)));
    }

    private void Rule()
    {
        Divider(Cursor);
        Cursor.Y += _scale;
    }

    internal void Tabs(Action<Vector2, Vector2> draw, bool primary = false)
    {
        float margin = primary ? (InspectorStyle.SideInset - InspectorStyle.TabInset) * _scale : 0f;
        float height = InspectorStyle.TabHeight * _scale;
        var start = Cursor - new Vector2(margin, 0);
        ImGui.SetCursorScreenPos(start);
        draw(start, new Vector2(size.X + 2f * margin, height));
        Cursor.Y += height;
        Rule();
    }

    internal void Selection(Action<Vector2, float, float> draw)
    {
        float height = InspectorStyle.SelectionHeight * _scale;
        glass.Selection = new Vector2(Cursor.Y, Cursor.Y + height);
        draw(Cursor, size.X, height);
        Cursor.Y += height;
    }

    internal void Transform(float fieldHeight, Action<Vector2, float> gizmo, Action<PageForm.FormScope> fields)
    {
        float pad = InspectorStyle.TransformPadding * _scale;
        float diameter = InspectorStyle.GizmoSize * _scale;
        float offset = diameter + ActiveTheme.Spacing.Six * _scale;
        float grid = fieldHeight * _scale;
        float band = MathF.Max(grid, diameter);
        Cursor.Y += pad;
        gizmo(Cursor + new Vector2(0, (band - diameter) * 0.5f), diameter);
        float consumed = PageForm.Section("inspector-transform", "",
            Cursor + new Vector2(offset, (band - grid) * 0.5f), size.X - offset, true, null, fields, divider: false);
        Cursor.Y += MathF.Max(band, (band - grid) * 0.5f + consumed) + pad;
        Rule();
    }

    internal void Actions(Action<Vector2, float> draw)
    {
        float gap = ActiveTheme.Page.ActionGap * _scale;
        Cursor.Y += gap;
        draw(Cursor, size.X);
        Cursor.Y += ActiveTheme.Controls.WorkspaceHeight * _scale + gap;
        Rule();
    }

    internal float Footer(Action<Vector2, Vector2> draw, float minimumBody)
    {
        float height = (ActiveTheme.Controls.WorkspaceHeight + 2f * ActiveTheme.Page.ActionGap) * _scale;
        float body = MathF.Max(_bottom - Cursor.Y - height, MathF.Max(minimumBody, ActiveTheme.Shell.InspectorPageMinimumHeight) * _scale);
        var start = Cursor + new Vector2(0, body);
        glass.Footer = start.Y;
        Divider(start);
        draw(start, new Vector2(size.X, height));
        return body;
    }
}
