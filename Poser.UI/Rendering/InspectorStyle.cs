using System.Numerics;

namespace Poser.UI;

/// <summary>Dimensions are in logical pixels. The header keeps its height when the window is resized.</summary>
internal static class InspectorStyle
{
    internal const float SideInset = 14f;
    internal const float TabHeight = 36f;
    internal const float SelectionHeight = 47f;
    internal const float TransformPadding = 10f;
    internal const float GizmoSize = 99f;
    internal const float FieldHeight = 28f;
    internal const float ActionGap = 7f;
    internal const float ButtonPadding = 11f;
    internal const float PairedLabelWidth = 84f;
    internal const float EditWidth = 58f;
    internal const float MapHeight = 303f;
    internal const float CompactMapHeight = 168f;
    internal const float TabInset = 6f;
    internal const float MapGap = 13f;
    internal const float HandHeight = 119f;
    internal const float TailHeight = 76f;
    internal const float FeetHeight = 63f;
    internal const float DotRing = 3f;

    private static readonly Vector4 PanelColor = Rgb(0x1b1d1f);
    internal static Vector4 TitleColor(in Theme theme) =>
        theme.Surface == PanelColor ? Rgb(0x141618) : theme.SurfaceRaised;

    internal static readonly Vector4 DotFill = Rgb(0x222835) with { W = 0.67f };

    private static Vector4 Rgb(int rgb) =>
        new((rgb >> 16) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, 1f);

    internal static Theme Apply(in Theme source)
    {
        var theme = source with
        {
            Controls = source.Controls with
            {
                NavigationHeight = TabHeight, SearchHeight = FieldHeight,
                SwitchWidth = 30f, SwitchHeight = 18f, SwitchKnobSize = 14f, CheckboxSize = 16f,
                InputPaddingX = 8f, SearchIconGap = 8f, SmallIconSize = 16f,
            },
            Form = source.Form with { AxisWellHorizontalPadding = 7f },
            Page = source.Page with { SectionHeaderHeight = 34f, SectionMarginTop = 4f, SectionPaddingTop = 6f },
            Radii = source.Radii with { Small = 5f, Medium = 5f, Control = 5f, Surface = 6f },
        };

        // Keep the user's accent and the background colours of light and tinted themes.
        if (source.Surface != ColorTokens.Dark.BgApp) return theme;
        var line = Vector4.One with { W = 0.10f };
        var edge = Vector4.One with { W = 0.19f };
        return theme with
        {
            Surface = PanelColor, SurfaceRaised = Rgb(0x1f2023), SurfaceSunken = Rgb(0x181a1d),
            Text = Rgb(0xf5f6f7), TextMuted = Rgb(0xadb1bb), FormLabel = Rgb(0xc9ccd0),
            FormHint = Rgb(0xadb1bb), FormValue = Rgb(0xfafafa), FormSeparator = line,
            Border = line, BorderStrong = edge,
            Chrome = theme.Chrome with
            {
                Text = Vector4.One, ControlBorder = Vector4.One with { W = 0.16f }, InputWell = Rgb(0x121316),
                WeakOverlay = Vector4.One with { W = 0.02f },
                ControlFill = Rgb(0x282a2c),
                ControlHover = Rgb(0x393b3e),
                SwitchOff = Rgb(0x535559), SwitchKnob = Rgb(0xf3f6f9),
            },
            Palette = theme.Palette with
            {
                AxisX = Rgb(0xf18a86), AxisY = Rgb(0x82d6a2), AxisZ = Rgb(0x78baff),
            },
        };
    }
}
