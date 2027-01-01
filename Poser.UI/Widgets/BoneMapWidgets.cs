using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace Poser.UI.Widgets;

internal static class BoneMapWidgets
{
    internal static void Dot(ImDrawListPtr draw, Vector2 at, float radius, uint color,
        bool selected, bool hovered, bool inspector)
    {
        float s = ImGuiHelpers.GlobalScale;
        bool active = selected || hovered;
        if (selected || (inspector && hovered))
        {
            var halo = ImGui.ColorConvertU32ToFloat4(color);
            halo.W *= 0.27f;
            draw.AddCircleFilled(at, radius + InspectorStyle.DotRing * s, ImGui.ColorConvertFloat4ToU32(halo));
        }
        if (inspector)
        {
            uint fill = active ? color : ImGui.ColorConvertFloat4ToU32(ColorEx.ApplyAlpha(InspectorStyle.DotFill));
            uint outline = active ? (color | 0x00ffffff) : color;
            draw.AddCircleFilled(at, radius, fill);
            draw.AddCircle(at, radius, outline, 0, 1.3f * s);
            return;
        }
        draw.AddCircleFilled(at, radius, ImGui.GetColorU32(ImGuiCol.ChildBg));
        draw.AddCircle(at, radius, color);
        if (active) draw.AddCircleFilled(at, radius * (selected ? 0.8f : 0.5f), color);
    }
}
