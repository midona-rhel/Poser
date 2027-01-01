using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using static Poser.UI.Widgets.PageForm;
using static Poser.UI.Widgets.TablerIconWidgets;
using static Poser.UI.Widgets.Themes;
using static Poser.UI.Widgets.TreeRowWidgets;

namespace Poser.UI.Widgets;

public static class ScrollRegionWidgets
{
    internal static void WindowBody(string id, WindowFrameRect body, Action draw)
    {
        float s = ImGuiHelpers.GlobalScale;
        ImGui.SetCursorScreenPos(body.Min);
        ScrollRegion(id, body.Size.X / s, body.Size.Y / s, _ => draw(),
            padding: ActiveTheme.Floating.ModalBodyPadding);
    }

    public static void ScrollRegion(
        string id,
        float width,
        float height,
        Action<ScrollRegionScope> content,
        float edgePadding = 0f,
        float padding = 0f)
    {
        float scale = ImGuiHelpers.GlobalScale;
        float gutter = ActiveTheme.Scrollbar.GutterWidth;
        if (padding > 0f)
            ImGui.SetNextWindowContentSize(new Vector2(MathF.Max(1f, (width - gutter - 2f * padding) * scale), 0f));
        PushScrollbarStyle(gutter);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(padding * scale));
        bool visible = ImGui.BeginChild(
            id,
            new Vector2(width * scale, height * scale),
            false,
            ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.AlwaysUseWindowPadding);
        // ImGui emits window decorations — the scrollbar among them — inside
        // Begin, so the thumb is always in the prefix of the child's vertex
        // buffer that precedes any content. Recording the split here bounds the
        // rewrite below to those few vertices instead of the whole child (a
        // library grid runs to thousands, every frame).
        int decorationVertices = CurrentVertexCount();
        // Always end the child and restore its three style variables and four
        // colours, even if content throws, so later windows keep the correct style.
        try
        {
            if (visible)
            {
                float contentWidth = MathF.Max(0f, width - gutter - 2f * padding);
                // Edge padding lives INSIDE the scrolled content, so the
                // first and last rows can be brought fully into view clear
                // of the viewport's edges and any rule beyond them.
                if (edgePadding > 0f)
                    ImGui.Dummy(new Vector2(0f, edgePadding * scale));
                content(new ScrollRegionScope(contentWidth, scale));
                if (edgePadding > 0f)
                    ImGui.Dummy(new Vector2(0f, edgePadding * scale));
            }
        }
        finally
        {
            NarrowVisibleScrollbarThumb(decorationVertices, gutter * scale);
            ImGui.EndChild();
            ImGui.PopStyleVar();
            PopScrollbarStyle();
        }
    }

    public sealed class ScrollRegionScope
    {
        private readonly float _scale;

        internal ScrollRegionScope(float contentWidth, float scale)
        {
            ContentWidth = contentWidth;
            _scale = scale;
        }

        public float ContentWidth { get; }

        public bool ListRow(
            string id,
            string label,
            TablerIcon icon = TablerIcon.Circle,
            bool selected = false,
            string? badge = null,
            IDalamudTextureWrap? iconTexture = null,
            bool iconVisible = true,
            ControlStyle style = default,
            float? labelSize = null,
            bool centerLabel = false)
        {
            // Reuse a tree row without children; only its selection result matters here.
            return TreeRow(
                id,
                label,
                new TreeRowProps
                {
                    Icon = icon,
                    Selected = selected,
                    Badge = badge,
                    IconTexture = iconTexture,
                    HideIcon = !iconVisible,
                    LabelSize = labelSize,
                    CenterLabel = centerLabel,
                },
                style with { Width = UiWidth.Region(ContentWidth) })
                == TreeRowAction.Selected;
        }

        public void Empty(string text)
        {
            var origin = ImGui.GetCursorScreenPos()
                + new Vector2(
                    ActiveTheme.Spacing.Four,
                    ActiveTheme.Spacing.Three) * _scale;
            DrawText(
                origin,
                ContentWidth * _scale,
                ActiveTheme.Typography.CaptionSize,
                FontWeight.Regular,
                FormHintColor,
                text);
            ImGui.Dummy(new Vector2(
                ContentWidth * _scale,
                ActiveTheme.Controls.ListRowHeight * _scale));
        }
    }

    private static void PushScrollbarStyle(float gutterWidth)
    {
        float scale = ImGuiHelpers.GlobalScale;
        var text = ActiveTheme.Text;
        ImGui.PushStyleVar(
            ImGuiStyleVar.ScrollbarSize,
            gutterWidth * scale);
        ImGui.PushStyleVar(
            ImGuiStyleVar.ScrollbarRounding,
            ActiveTheme.Scrollbar.Radius * scale);
        ImGui.PushStyleColor(ImGuiCol.ScrollbarBg, Vector4.Zero);
        ImGui.PushStyleColor(
            ImGuiCol.ScrollbarGrab,
            text with { W = 0.12f });
        ImGui.PushStyleColor(
            ImGuiCol.ScrollbarGrabHovered,
            text with { W = 0.25f });
        ImGui.PushStyleColor(
            ImGuiCol.ScrollbarGrabActive,
            text with { W = 0.25f });
    }

    private static void PopScrollbarStyle()
    {
        ImGui.PopStyleColor(4);
        ImGui.PopStyleVar(2);
    }

    private static unsafe int CurrentVertexCount() =>
        ImGui.GetWindowDrawList().VtxBuffer.Size;

    /// <summary>Keeps the canonical gutter and hit target intact while
    /// narrowing only ImGui's emitted visible grab geometry.</summary>
    /// <param name="vertexCount">Exclusive end of the decoration prefix
    /// recorded right after BeginChild. Zero means the child drew no
    /// decorations at all, so there is no thumb to narrow.</param>
    /// <param name="gutter">Width reserved by this scroll region in screen pixels.</param>
    private static unsafe void NarrowVisibleScrollbarThumb(int vertexCount, float gutter)
    {
        if (vertexCount <= 0)
            return;

        var draw = ImGui.GetWindowDrawList();
        float right = ImGui.GetWindowPos().X + ImGui.GetWindowSize().X;
        float left = right - gutter;
        float center = (left + right) * 0.5f;
        float widthScale = MathF.Min(0.8f, ActiveTheme.Spacing.Three * ImGuiHelpers.GlobalScale / gutter);
        uint normal = ImGui.GetColorU32(ImGuiCol.ScrollbarGrab);
        uint hovered = ImGui.GetColorU32(ImGuiCol.ScrollbarGrabHovered);
        uint active = ImGui.GetColorU32(ImGuiCol.ScrollbarGrabActive);
        var vertices = (ImDrawVert*)draw.VtxBuffer.Data;
        for (int i = 0; i < vertexCount; i++)
        {
            ref var vertex = ref vertices[i];
            if (vertex.Pos.X < left || vertex.Pos.X > right)
                continue;
            if (vertex.Col != normal
                && vertex.Col != hovered
                && vertex.Col != active)
                continue;
            vertex.Pos.X = center + (vertex.Pos.X - center) * widthScale;
        }
    }
}
