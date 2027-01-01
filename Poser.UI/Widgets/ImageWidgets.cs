using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using static Poser.UI.Widgets.TablerIconWidgets;
using static Poser.UI.Widgets.TextWidgets;
using static Poser.UI.Widgets.Themes;

namespace Poser.UI.Widgets;

public static class ImageWidgets
{
    /// <summary>Image element. Renders an <see cref="IImageSource"/> at the given size.</summary>
    public static void Image(IImageSource source, Vector2 size, Vector4? tint = null)
    {
        if (source is null || !source.IsLoaded) return;
        if (tint.HasValue)
            ImGui.Image(source.TextureHandle, size, Vector2.Zero, Vector2.One, tint.Value);
        else
            ImGui.Image(source.TextureHandle, size);
    }

    /// <summary>A square picture that opens something, such as an item's icon on
    /// its card. The image sits inside a box with a small margin. With no image,
    /// the fallback icon shows instead. It is usually two rows tall.</summary>
    public static bool ImageTile(
        string id, nint texture, float side, Action? onClick = null,
        TablerIcon fallback = TablerIcon.Photo, string? help = null,
        bool disabled = false, bool selected = false, bool disruptive = false,
        Action? onRightClick = null)
    {
        var theme = ActiveTheme;
        float scale = ImGuiHelpers.GlobalScale;
        disabled |= Interactive.GreyedOut;
        var hit = Interactive.Reserve(id, new Vector2(side * scale), disabled);
        var draw = ImGui.GetWindowDrawList();
        var fill = !disabled && (hit.Hovered || hit.Active)
            ? theme.Chrome.WeakOverlay
            : selected ? theme.Chrome.ActiveOverlay : theme.Chrome.InputWell;
        BoxRenderer.Draw(draw, hit.ScreenMin, hit.ScreenMax, new BoxStyle
        {
            BackgroundColor = disabled ? fill.Fade(theme.Chrome.DisabledOpacity) : fill,
            BorderRadius = theme.Radii.Control,
            BorderWidth = selected || disruptive ? (disruptive ? 1.5f : 1f) : 0f,
            BorderTopColor = selected ? theme.Chrome.Primary : disruptive ? theme.Chrome.Disruptive : null,
            BorderRightColor = selected ? theme.Chrome.Primary : disruptive ? theme.Chrome.Disruptive : null,
            BorderBottomColor = selected ? theme.Chrome.Primary : disruptive ? theme.Chrome.Disruptive : null,
            BorderLeftColor = selected ? theme.Chrome.Primary : disruptive ? theme.Chrome.Disruptive : null,
        });
        float inset = theme.Spacing.Two * scale;
        if (texture != 0)
            draw.AddImage(
                new ImTextureID(texture),
                hit.ScreenMin + new Vector2(inset),
                hit.ScreenMax - new Vector2(inset),
                Vector2.Zero,
                Vector2.One,
                ImGui.ColorConvertFloat4ToU32(ColorEx.ApplyAlpha(
                    disabled ? Vector4.One.Fade(theme.Chrome.DisabledOpacity) : Vector4.One)));
        else
        {
            var center = (hit.ScreenMin + hit.ScreenMax) * 0.5f;
            var glyph = new Vector2(theme.Controls.IconSize * 0.5f * scale);
            IconIn(center - glyph, center + glyph, fallback, theme.TextDim, disabled: disabled);
        }
        if (!string.IsNullOrEmpty(help) && HoverHelp.Gate(
                hit, hit.Disabled, hit.ScreenMin, hit.ScreenMax))
            HoverHelp.Explain(id, hit.ScreenMin, hit.ScreenMax, help!);
        if (hit.Activated)
            onClick?.Invoke();
        if (hit.RightClicked)
            onRightClick?.Invoke();
        return hit.Activated;
    }

    /// <summary>A box filled with one colour that opens something, such as a
    /// dye's row. Its label is drawn in a colour that stands out against the fill.
    /// With no colour, the box shows as an empty field.</summary>
    public static bool ColorTile(
        string id, Vector4? color, float width, float height,
        Action? onClick = null, string? label = null, string? help = null,
        bool disabled = false, Action? onRightClick = null, Vector4? outline = null)
    {
        var theme = ActiveTheme;
        float scale = ImGuiHelpers.GlobalScale;
        disabled |= Interactive.GreyedOut;
        var hit = Interactive.Reserve(id, new Vector2(width * scale, height * scale), disabled);
        var draw = ImGui.GetWindowDrawList();
        var fill = color is { } paint ? paint with { W = 1f } : theme.Chrome.InputWell;
        if (disabled) fill = fill.Fade(theme.Chrome.DisabledOpacity);
        float swatchInset = outline.HasValue && color.HasValue ? theme.Spacing.One : 0f;
        BoxRenderer.Draw(draw, hit.ScreenMin, hit.ScreenMax, new BoxStyle
        {
            BackgroundColor = swatchInset > 0f ? theme.Chrome.InputWell : fill,
            BorderRadius = theme.Radii.Control,
            BorderWidth = outline.HasValue ? 1f : 0f,
            BorderTopColor = outline.GetValueOrDefault(),
            BorderBottomColor = outline.GetValueOrDefault(),
            BorderLeftColor = outline.GetValueOrDefault(),
            BorderRightColor = outline.GetValueOrDefault(),
        });
        if (swatchInset > 0f)
        {
            var gap = new Vector2(swatchInset * scale);
            BoxRenderer.Draw(draw, hit.ScreenMin + gap, hit.ScreenMax - gap, new BoxStyle
            {
                BackgroundColor = fill,
                BorderRadius = MathF.Max(0f, theme.Radii.Control - swatchInset),
            });
        }
        if (!disabled && (hit.Hovered || hit.Active))
            BoxRenderer.Draw(draw, hit.ScreenMin, hit.ScreenMax, new BoxStyle
            {
                BackgroundColor = theme.Chrome.WeakOverlay,
                BorderRadius = theme.Radii.Control,
            });
        if (!string.IsNullOrEmpty(label))
        {
            var style = new TextStyle
            {
                Size = theme.Typography.LabelSize,
                Color = color is { } painted ? painted.ContrastText() : theme.Text,
                Disabled = disabled,
            };
            float inset = theme.Spacing.Six * scale;
            var bandMin = hit.ScreenMin + new Vector2(inset, 0f);
            var bandSize = hit.ScreenMax - hit.ScreenMin - new Vector2(inset * 2f, 0f);
            TextInBand(bandMin, bandSize, TruncateText(label!, style, bandSize.X), style);
        }
        if (!string.IsNullOrEmpty(help) && HoverHelp.Gate(
                hit, hit.Disabled, hit.ScreenMin, hit.ScreenMax))
            HoverHelp.Explain(id, hit.ScreenMin, hit.ScreenMax, help!);
        if (hit.Activated)
            onClick?.Invoke();
        if (hit.RightClicked)
            onRightClick?.Invoke();
        return hit.Activated;
    }

    /// <summary>Draws a Dalamud texture at the given size.</summary>
    public static void Image(IDalamudTextureWrap texture, Vector2 size, Vector4? tint = null)
    {
        if (texture == null) return;
        if (tint.HasValue)
            ImGui.Image(texture.Handle, size, Vector2.Zero, Vector2.One, tint.Value);
        else
            ImGui.Image(texture.Handle, size);
    }
}
