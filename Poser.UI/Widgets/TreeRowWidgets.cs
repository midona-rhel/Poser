using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using static Poser.UI.Widgets.SidebarPresentation;
using static Poser.UI.Widgets.TablerIconWidgets;
using static Poser.UI.Widgets.TextWidgets;
using static Poser.UI.Widgets.Themes;

namespace Poser.UI.Widgets;

public static class TreeRowWidgets
{
    /// <summary>The indent one level costs.</summary>
    private const float TreeIndent = 26f;

    /// <summary>Depth one's trunk position.</summary>
    private const float TreeRootTrunk = TreeRootSlot + TreeIconSide * 0.5f;

    /// <summary>A nested label's distance from its own trunk.</summary>
    private const float TreeLabelOffset = TreeIndent - TreeIconSide * 0.5f;

    /// <summary>The root row's disclosure slot, left of the icon.</summary>
    private const float TreeRootSlot = 24f;

    /// <summary>Label inset for rows without a disclosure or icon.</summary>
    private const float TreeBareLabelPad = 6f;

    /// <summary>The disclosure's visible and interactive box.</summary>
    private const float TreeChevronBox = 18f;

    private const float TreeChevronCenter = 8f;


    /// <summary>A root pill's horizontal inset.</summary>
    private const float TreeRootPillInset = -4f;

    private const float TreeIconSide = 16f;

    private const float TreeIconGap = 6f;

    /// <summary>Resting icon opacity.</summary>
    private const float TreeIconOpacity = 0.85f;

    /// <summary>The strip's gap, and the gap that ends it at the content edge.
    /// </summary>
    private const float TreeActionGap = 2f;

    /// <summary>Extends free trunk ends to the neighboring row.</summary>
    private const float TreeGuideDrop = 2f;

    internal static void DrawChoiceHighlight(Vector2 min, Vector2 max, bool selected, bool hovered)
    {
        if (selected || hovered)
            DrawNavigationHighlight(min, max,
                selected ? ActiveTheme.Chrome.SegmentSelected : ActiveTheme.Chrome.WeakOverlay, selected);
    }

    internal static void DrawNavigationHighlight(Vector2 min, Vector2 max, Vector4 fill,
        bool selected, float opacity = 1f, Vector4? border = null)
    {
        float scale = ImGuiHelpers.GlobalScale;
        var dl = ImGui.GetWindowDrawList();
        BoxRenderer.Draw(dl, min, max - new Vector2(0, scale), new BoxStyle
        {
            BackgroundColor = fill,
            BorderRadius = TreePillRadius,
            BorderWidth = border is null ? 0f : 1f,
            BorderTopColor = border,
            BorderRightColor = border,
            BorderBottomColor = border,
            BorderLeftColor = border,
        });
        if (selected)
            dl.AddRectFilled(min + new Vector2(0, scale),
                new Vector2(min.X + SidebarStyle.SelectionStripe * scale, max.Y - 2f * scale),
                ImGui.ColorConvertFloat4ToU32(ColorEx.ApplyAlpha(ActiveTheme.Accent.Fade(opacity))),
                SidebarStyle.SelectionStripe * scale * 0.5f, ImDrawFlags.RoundCornersAll);
    }

    private const float TreePillRadius = 5f;

    /// <summary>The one animated channel of the pill's opacity.</summary>
    private const int TreeRowHighlightChannel = 0;

    /// <summary>The connector shape at the row's depth.</summary>
    private enum TreeBranch { None, Tee, Elbow, Fork, ForkLast }

    /// <summary>Returns a trunk's horizontal position.</summary>
    private static float TreeTrunkX(int depth) =>
        TreeRootTrunk + (depth - 1) * TreeIndent;

    /// <inheritdoc cref="TreeRow(string, string, in TreeRowProps, out Vector2, ControlStyle)"/>
    public static TreeRowAction TreeRow(
        string id,
        string label,
        in TreeRowProps props,
        ControlStyle style = default) =>
        TreeRow(id, label, in props, out _, style);

    /// <summary>
    /// Draws a tree row and reports the first reserved action position.
    /// The disclosure and action controls own presses inside their boxes.
    /// </summary>
    public static TreeRowAction TreeRow(
        string id,
        string label,
        in TreeRowProps props,
        out Vector2 actionsOrigin,
        ControlStyle style = default)
    {
        var theme = ActiveTheme;
        // A fixed width is the only explicit width override.
        var metrics = ControlSizing.Resolve(
            style,
            ImGui.GetContentRegionAvail().X / ImGuiHelpers.GlobalScale,
            theme.Controls.ListRowHeight);
        float scale = metrics.Scale;
        float height = metrics.Height;

        int depth = Math.Max(0, props.Depth);
        bool discloses = props.Expander != SidebarExpander.None;
        var branch = depth == 0
            ? TreeBranch.None
            : discloses
                ? props.IsLastChild ? TreeBranch.ForkLast : TreeBranch.Fork
                : props.IsLastChild ? TreeBranch.Elbow : TreeBranch.Tee;

        // Rows stack without ambient vertical spacing.
        var spacing = ImGui.GetStyle().ItemSpacing;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(spacing.X, 0f));
        uint identity = ImGui.GetID(id);
        var hit = Interactive.Reserve(
            id, new Vector2(metrics.Width, height), disabled: false);
        ImGui.PopStyleVar();
        // Later disclosure and action controls own their overlapping boxes.
        bool chevronReserves = discloses && !props.ExpanderDisabled;
        if (chevronReserves || props.ActionSlots > 0)
            ImGui.SetItemAllowOverlap();

        // A row scrolled outside the host window cannot be hovered, clicked,
        // or seen — its reserve advanced the layout, and that is all a long
        // list needs from it. Everything below is paint and secondary
        // reserves for controls nobody can reach.
        float rowClipTop = ImGui.GetWindowPos().Y;
        if (hit.ScreenMax.Y < rowClipTop
            || hit.ScreenMin.Y > rowClipTop + ImGui.GetWindowSize().Y)
        {
            actionsOrigin = default;
            return TreeRowAction.None;
        }
        var dl = ImGui.GetWindowDrawList();

        // Selection completes on release.
        var action = hit.Activated
            ? TreeRowAction.Selected
            : TreeRowAction.None;
        // Report dragging each frame after movement from the original press
        // crosses the threshold. Per-frame movement would miss slow drags.
        // The caller handles the eventual drop.
        if (props.Draggable && hit.Active
            && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 5f * scale))
            action = TreeRowAction.Drag;
        // Context menus open on a hovered right-button press.
        if (hit.Hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            action = TreeRowAction.Context;

        float contentRight = hit.ScreenMax.X - props.TrailingInset * scale;

        // Transparent means no highlight rule matched.
        var fill = props.DropTarget
            ? theme.Chrome.AccentFill
            : props.Selected
                ? theme.Chrome.SidebarSelected
                : hit.Hovered && !props.SuppressHover
                    ? theme.Chrome.SidebarHover
                    : Vector4.Zero;
        Span<MotionChannel> highlight =
        [
            MotionChannel.Number(
                TreeRowHighlightChannel, fill.W > 0f ? 1f : 0f),
        ];
        Motion.Toward(identity, Transition.EaseFast, highlight);
        float pillOpacity = highlight[0].Scalar;
        if (fill.W > 0f && pillOpacity > 0f)
        {
            // Root and child selections leave the same space before the disclosure arrow.
            float inset = (depth == 0 ? TreeRootPillInset
                : TreeTrunkX(depth) - TreeChevronCenter - theme.Spacing.Two + TreeRootPillInset) * scale;
            var border = props.DropTarget
                ? theme.Chrome.AccentFillBorder.Fade(pillOpacity)
                : (Vector4?)null;
            DrawNavigationHighlight(
                new Vector2(hit.ScreenMin.X + inset, hit.ScreenMin.Y),
                new Vector2(contentRight, hit.ScreenMax.Y), fill.Fade(pillOpacity),
                props.ShowSelectionStripe && props.Selected, pillOpacity, border);
        }


        if (branch != TreeBranch.None && !props.HideGuides)
            DrawTreeGuides(
                dl, hit.ScreenMin, hit.ScreenMax, props.Trunks, depth, branch,
                scale, theme);

        // Root disclosures use their slot; nested ones center on the trunk.
        if (discloses)
        {
            float chevronLeft = depth == 0
                ? theme.Spacing.Two
                : TreeTrunkX(depth) - TreeChevronCenter;
            var chevronMin = new Vector2(
                hit.ScreenMin.X + chevronLeft * scale, hit.ScreenMin.Y);
            var chevronMax = new Vector2(
                chevronMin.X + TreeChevronBox * scale, hit.ScreenMax.Y);
            bool chevronHovered = false;
            if (chevronReserves)
            {
                // The later reserve gives the chevron ownership of its box.
                var cursorAfterRow = ImGui.GetCursorScreenPos();
                ImGui.SetCursorScreenPos(chevronMin);
                ImGui.PushID(id);
                var chevronHit = Interactive.Reserve(
                    "##expander", chevronMax - chevronMin, disabled: false);
                ImGui.PopID();
                ImGui.SetCursorScreenPos(cursorAfterRow);
                chevronHovered = chevronHit.Hovered;
                if (chevronHit.Activated)
                    action = TreeRowAction.Expander;
                if (chevronHovered)
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            }
            DrawDisclosureChevron(
                dl, chevronMin, chevronMax,
                props.Expander == SidebarExpander.Open,
                props.ExpanderDisabled, chevronHovered, scale, theme);
        }

        // The label begins after its disclosure, connector, and optional mark.
        float zoneWidth = depth == 0
            ? props.Expander == SidebarExpander.None && props.HideIcon
                ? TreeBareLabelPad
                : TreeRootSlot
            : TreeTrunkX(depth) + TreeLabelOffset;
        float x = hit.ScreenMin.X + zoneWidth * scale;
        bool hasMark = props.IconTexture is not null
            || props.Icon is not null
            || props.IconName is not null;
        if (!props.HideIcon && hasMark)
        {
            float side = TreeIconSide * scale;
            // Every child guide runs through the centre of its parent's icon.
            x = hit.ScreenMin.X + (TreeTrunkX(depth + 1) - TreeIconSide * 0.5f) * scale;
            var markMin = theme.Optical.Snap(new Vector2(
                x, hit.ScreenMin.Y + (height - side) * 0.5f));
            var markMax = markMin + new Vector2(side);
            // Marked vector icons use the accent at full opacity;
            // texture icons retain their original colors and normal opacity.
            var markColor = props.Marked ? theme.Accent : theme.Text;
            float markOpacity = props.Marked ? 1f : TreeIconOpacity;
            if (props.IconTexture is { } texture)
                dl.AddImage(
                    texture.Handle,
                    markMin,
                    markMax,
                    Vector2.Zero,
                    Vector2.One,
                    ImGui.ColorConvertFloat4ToU32(ColorEx.ApplyAlpha(
                        new Vector4(1f, 1f, 1f, TreeIconOpacity))));
            else if (props.Icon is { } glyph)
                IconIn(
                    markMin, markMax, glyph, markColor,
                    opacity: markOpacity);
            else
                IconIn(
                    markMin, markMax, props.IconName!, markColor,
                    opacity: markOpacity);
            x += (TreeIconSide + TreeIconGap) * scale;
        }

        float actionSide =
            (props.ActionSide > 0f ? props.ActionSide : theme.Controls.SwitchHeight)
            * scale;
        float actionsWidth = props.ActionSlots > 0
            ? props.ActionSlots * actionSide
                + (props.ActionSlots - 1) * TreeActionGap * scale
            : 0f;
        float actionsTrail = props.ActionSlots > 0 ? TreeActionGap * scale : 0f;
        actionsOrigin = new Vector2(
            contentRight - actionsTrail - actionsWidth,
            hit.ScreenMin.Y + (height - actionSide) * 0.5f);

        float badgeWidth = 0f;
        float badgeTrail = 0f;
        var badgeStyle = new TextStyle
        {
            // Use the theme's caption size and align with the row label.
            Size = theme.Typography.CaptionSize,
            Family = FontFamily.Mono,
            Color = theme.FormLabel,
        };
        if (!string.IsNullOrEmpty(props.Badge))
        {
            badgeWidth = MeasureText(props.Badge, badgeStyle).X;
            badgeTrail = theme.Spacing.Two * scale;
        }

        float labelRight =
            contentRight - actionsTrail - actionsWidth - badgeTrail - badgeWidth;
        if (labelRight > x)
        {
            var labelStyle = SidebarTreeLabelStyle(theme, props.LabelSize);
            float span = labelRight - x;
            var labelMin = new Vector2(x, hit.ScreenMin.Y);
            var labelBand = new Vector2(span, height);
            // Only overflowing labels use a clip rectangle.
            if (MeasureText(label, labelStyle).X <= span)
                TextInBand(
                    labelMin, labelBand, label, labelStyle,
                    props.CenterLabel ? TextAlign.Center : TextAlign.Start,
                    besideIcon: true);
            else
                // Truncated labels stay start-aligned.
                TextInBand(
                    labelMin, labelBand, label, labelStyle,
                    TextConstraint.Truncate(span), TextAlign.Start,
                    besideIcon: true);
        }
        if (badgeWidth > 0f)
            TextInBand(
                new Vector2(labelRight, hit.ScreenMin.Y),
                new Vector2(badgeWidth, height),
                props.Badge!,
                badgeStyle,
                TextAlign.Start,
                besideIcon: true);

        return action;
    }

    /// <summary>Draws connector segments without overlapping endpoints.</summary>
    private static void DrawTreeGuides(
        ImDrawListPtr draw,
        Vector2 min,
        Vector2 max,
        uint trunks,
        int depth,
        TreeBranch branch,
        float scale,
        Theme theme)
    {
        float half = MathF.Max(1f, scale) * 0.5f;
        uint color = ImGui.ColorConvertFloat4ToU32(
            ColorEx.ApplyAlpha(theme.TextMuted));
        // Arms and disclosure gaps share the row's midline.
        float mid = (min.Y + max.Y) * 0.5f;
        float gap = 4f * scale;
        float top = min.Y + TreeGuideDrop;
        float bottom = max.Y + TreeGuideDrop;

        // Draw each continuing ancestor trunk.
        for (int level = 1; level < depth && level < 32; level++)
        {
            if ((trunks & (1u << level)) == 0)
                continue;
            GuideVertical(
                draw, min.X + TreeTrunkX(level) * scale, top, bottom, half,
                color);
        }

        float x = min.X + TreeTrunkX(depth) * scale;
        switch (branch)
        {
            case TreeBranch.Fork:
                GuideVertical(draw, x, top, mid - gap, half, color);
                GuideVertical(draw, x, mid + gap, bottom, half, color);
                GuideHorizontal(
                    draw, x + 4.5f * scale, x + 8.5f * scale, mid, half, color);
                break;
            case TreeBranch.ForkLast:
                GuideVertical(draw, x, top, mid - gap, half, color);
                GuideHorizontal(
                    draw, x + 4.5f * scale, x + 8.5f * scale, mid, half, color);
                break;
            case TreeBranch.Elbow:
                // The vertical leg owns the elbow corner.
                draw.AddRectFilled(
                    new Vector2(x - half, top),
                    new Vector2(x + half, mid + half),
                    color);
                draw.AddRectFilled(
                    new Vector2(x + half, mid - half),
                    new Vector2(x + 8.5f * scale, mid + half),
                    color);
                break;
            default:
                GuideVertical(draw, x, top, bottom, half, color);
                GuideHorizontal(
                    draw, x + 0.5f * scale, x + 8.5f * scale, mid, half, color);
                break;
        }
    }

    private static void GuideVertical(
        ImDrawListPtr draw, float x, float y0, float y1, float half, uint color) =>
        draw.AddRectFilled(
            new Vector2(x - half, y0), new Vector2(x + half, y1), color);

    private static void GuideHorizontal(
        ImDrawListPtr draw, float x0, float x1, float y, float half, uint color) =>
        draw.AddRectFilled(
            new Vector2(x0, y - half), new Vector2(x1, y + half), color);

    /// <summary>Draws the disclosure triangle.</summary>
    private static void DrawDisclosureChevron(
        ImDrawListPtr draw,
        Vector2 min,
        Vector2 max,
        bool open,
        bool disabled,
        bool hovered,
        float scale,
        Theme theme)
    {
        float alpha = disabled ? 0.25f : hovered ? 1f : 0.7f;
        uint color = ImGui.ColorConvertFloat4ToU32(
            ColorEx.ApplyAlpha(theme.Chrome.Text with { W = alpha }));
        var center = new Vector2(
            min.X + TreeChevronCenter * scale, (min.Y + max.Y) * 0.5f);
        if (open)
            draw.AddTriangleFilled(
                center + new Vector2(-3.5f, -2.5f) * scale,
                center + new Vector2(3.5f, -2.5f) * scale,
                center + new Vector2(0f, 2.5f) * scale,
                color);
        else
            draw.AddTriangleFilled(
                center + new Vector2(-2.5f, -3.5f) * scale,
                center + new Vector2(2.5f, 0f) * scale,
                center + new Vector2(-2.5f, 3.5f) * scale,
                color);
    }
}
