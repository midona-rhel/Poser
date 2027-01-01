using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Poser.UI.Widgets;
using static Poser.UI.Widgets.Themes;

namespace Poser.UI;
internal static class GlassChrome
{
    /// <summary>The surface recipe the settings chose.</summary>
    internal sealed class GlassState
    {
        internal float FillOpacity = 1f;
        internal bool BackdropBlur = true;
    }

    private static GlassState State => UiContext.Current.Glass;

    // Convert translucent theme overlays into the same visible colour on an opaque window.
    internal static Theme ControlFills(in Theme theme)
    {
        float opacity = State.FillOpacity;
        Vector4 Fill(Vector4 color, Vector4 surface) =>
            ColorEx.FlattenOver(color, surface with { W = 1f }) with { W = opacity };
        var chrome = theme.Chrome;
        return theme with { Chrome = chrome with
        {
            SegmentSelected = theme.Accent with { W = 0.22f },
            ControlFill = Fill(chrome.ControlFill, theme.Surface),
            ControlHover = Fill(chrome.ControlHover, theme.Surface),
            InputWell = Fill(chrome.InputWell, theme.Surface),
        }};
    }

    internal static bool ShouldPrependBackdropBlur => State.BackdropBlur;

    internal static IReadOnlyList<GlassBlurSubmission> BlurSubmissions { get; } =
        Array.AsReadOnly(new[]
        {
            new GlassBlurSubmission(1f, Vector4.Zero, Vector4.Zero, 0f),
        });

    /// <summary>Takes the fill and blur from the settings, which already
    /// keep the fill at or above <see cref="Poser.Documents.Config.UIConfiguration.MinimumFillOpacity"/>.</summary>
    public static void Configure(float fillOpacity, bool backdropBlur) =>
        (State.FillOpacity, State.BackdropBlur) = (fillOpacity, backdropBlur);

    public static Vector4 BackgroundColor
    {
        get
        {
            var color = ActiveTheme.Glass.Background;
            return color with { W = State.FillOpacity };
        }
    }

    internal static Vector4 OpaqueBackgroundColor =>
        ActiveTheme.Glass.Background with { W = 1f };

    public static void PrependBlur(
        ImDrawListPtr drawList, Vector2 min, Vector2 max, float rounding,
        float fade = 1f)
    {
        if (!ShouldPrependBackdropBlur) return;
        // The blur cannot linger through a fade — a blurred rectangle
        // over a vanishing surface reads as a smear. It leaves within the
        // first 40% of any fade and returns only across the last 40%,
        // eased smooth: 40 ms of the shell's 100 ms manipulation fade,
        // and the same feel on a menu's 100 ms entrance. The surface's
        // own fade (menus animate vertex colors, not the style alpha)
        // multiplies with the pushed style alpha, so both routes gate it.
        float visibility = fade * ImGui.GetStyle().Alpha;
        float band = Math.Clamp((visibility - 0.6f) / 0.4f, 0f, 1f);
        float eased = band * band * (3f - 2f * band);
        if (eased <= 0f) return;
        GlassBlurSubmission plan = BlurSubmissions[0];
        ImGuiHelpers.PrependBlurBehind(
            drawList, min, max,
            blurStrength: plan.BlurStrength * eased,
            rounding: rounding,
            tintColor: plan.TintColor,
            luminosityColor: plan.LuminosityColor,
            noiseOpacity: plan.NoiseOpacity * eased);
    }
}

internal readonly record struct GlassBlurSubmission(
    float BlurStrength,
    Vector4 TintColor,
    Vector4 LuminosityColor,
    float NoiseOpacity);
