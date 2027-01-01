using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using static Poser.UI.Widgets.Themes;

namespace Poser.UI;

/// <summary>The parent window draws the glass behind the Inspector after its child has laid out the rows.</summary>
internal sealed class InspectorGlass
{
    internal Vector2 Selection;
    internal float Footer;

    internal void Reset()
    {
        Selection = Vector2.Zero;
        Footer = float.PositiveInfinity;
    }

    internal void Draw(Vector2 min, Vector2 max, Vector4 panel, ImDrawFlags corners = 0)
    {
        if (max.Y <= min.Y) return;
        var draw = ImGui.GetWindowDrawList();
        float radius = corners == 0 ? 0f : ActiveTheme.Radii.Window * ImGuiHelpers.GlobalScale;
        float top = min.Y;

        // Each pixel receives the configured glass opacity once. Clipping the same
        // rounded rectangle keeps the corners intact when a row scrolls past them.
        void FillTo(float bottom, Vector4 color)
        {
            bottom = MathF.Min(bottom, max.Y);
            if (bottom <= top) return;
            draw.PushClipRect(new Vector2(min.X, top), new Vector2(max.X, bottom), true);
            draw.AddRectFilled(min, max, ImGui.ColorConvertFloat4ToU32(ColorEx.ApplyAlpha(color)), radius, corners);
            draw.PopClipRect();
            top = bottom;
        }

        if (Selection.Y <= Selection.X)
        {
            FillTo(max.Y, panel);
            return;
        }

        var body = ActiveTheme.Surface with { W = panel.W };
        var raised = ActiveTheme.SurfaceRaised with { W = panel.W };
        FillTo(Selection.X, body);
        FillTo(Selection.Y, raised);
        FillTo(Footer, body);
        FillTo(max.Y, raised);
    }
}
