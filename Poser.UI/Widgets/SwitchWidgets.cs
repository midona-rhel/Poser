using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using static Poser.UI.Widgets.Themes;

namespace Poser.UI.Widgets;

public static class SwitchWidgets
{
    /// <summary>The switch keeps its sliding knob in both the standard and Inspector themes.</summary>
    public static bool Switch(
        string id,
        bool value,
        System.Action<bool> onChange,
        ControlStyle style = default,
        bool disabled = false,
        string? help = null)
    {
        float scale = ImGuiHelpers.GlobalScale;
        float logicalHeight = ControlSizing.Height(
            style.Height, ActiveTheme.Controls.SwitchHeight);
        float controlScale =
            logicalHeight / ActiveTheme.Controls.SwitchHeight;
        float logicalWidth = ControlSizing.Width(
            style,
            ActiveTheme.Controls.SwitchWidth * controlScale,
            ImGui.GetContentRegionAvail().X / scale);
        var size = new Vector2(
            logicalWidth,
            logicalHeight) * scale;
        disabled |= Interactive.GreyedOut;
        var hit = Interactive.Reserve(id, size, disabled, activateOnSpace: true);
        if (hit.Activated)
        {
            value = !value;
            onChange(value);
        }

        PaintSwitch(
            ImGui.GetWindowDrawList(), hit.ScreenMin, hit.ScreenMax,
            value, disabled, ImGui.GetID(id));

        if (!string.IsNullOrEmpty(help) && HoverHelp.Gate(
                hit, hit.Disabled, hit.ScreenMin, hit.ScreenMax))
            HoverHelp.Explain(id, hit.ScreenMin, hit.ScreenMax, help!);
        return hit.Activated;
    }

    /// <summary>How the switch animates, as in the picto design: the knob's
    /// slide, its opacity and the track colour all follow this one curve over
    /// 0.2 seconds.</summary>
    private static readonly Transition SwitchTransition =
        Transition.CubicBezier(0.2f, 0.25f, 0.1f, 0.25f, 1f);

    /// <summary>
    /// Draws the switch alone: track, knob shadow and knob. The knob's size
    /// follows the box it is given, so the box alone sets the switch's scale.
    /// The animation is tracked per <paramref name="identity"/>; 0 draws the
    /// end state with no animation.
    /// </summary>
    private static void PaintSwitch(
        ImDrawListPtr dl, Vector2 min, Vector2 max, bool value, bool disabled,
        uint identity = 0)
    {
        float scale = ImGuiHelpers.GlobalScale;
        float logicalWidth = (max.X - min.X) / scale;
        float logicalHeight = (max.Y - min.Y) / scale;
        float controlScale =
            logicalHeight / ActiveTheme.Controls.SwitchHeight;
        // Disabled controls fade by the same amount everywhere.
        float opacity = disabled ? ActiveTheme.Chrome.ControlDisabledOpacity : 1f;

        float eased = value ? 1f : 0f;
        if (identity != 0)
            eased = SwitchTransition.Evaluate(Motion.Progress(
                identity, value, SwitchTransition.DurationSeconds));

        var trackColor = ColorEx.PremultipliedLerp(
                ActiveTheme.Chrome.SwitchOff,
                ActiveTheme.Chrome.Primary,
                eased)
            .Fade(opacity);
        dl.AddRectFilled(min, max,
            ImGui.ColorConvertFloat4ToU32(ColorEx.ApplyAlpha(trackColor)),
            ActiveTheme.Radii.Control * scale);

        float knobInset = ActiveTheme.Spacing.One * controlScale;
        float knobSize =
            ActiveTheme.Controls.SwitchKnobSize * controlScale;
        float knobTravel = logicalWidth - knobSize - knobInset * 2f;
        float knobLeft = (knobInset + knobTravel * eased) * scale;
        float knobRadius = knobSize * 0.5f * scale;
        var center = min + new Vector2(
            knobLeft + knobRadius,
            logicalHeight * 0.5f * scale);

        var half = new Vector2(knobRadius);
        dl.AddRectFilled(center - half, center + half,
            ImGui.ColorConvertFloat4ToU32(ColorEx.ApplyAlpha(ActiveTheme.Chrome.SwitchKnob.Fade(opacity))),
            ActiveTheme.Radii.Control * 0.6f * scale);
    }
}
