using System;
using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using static Poser.UI.Widgets.SliderReadout;
using static Poser.UI.Widgets.TextWidgets;
using static Poser.UI.Widgets.Themes;
using static Poser.UI.Widgets.ValueEdits;

namespace Poser.UI.Widgets;

public static class AxisWellWidgets
{
    /// <summary>The axis field being typed into. Slider fields use the same state.</summary>
    internal sealed class AxisEditState
    {
        internal uint? Id;
        internal float Value;
        internal bool NeedsFocus;
    }

    private static AxisEditState State => UiContext.Current.AxisEdit;

    internal static void BeginAxisEdit(string id, float value, string? format)
    {
        State.Id = ImGui.GetID(id);
        State.Value = format == "0%" ? value * 100f : value;
        State.NeedsFocus = true;
    }

    internal static bool ResetHeld(string id, InteractionResult hit, float? reset)
    {
        if (hit.Clicked)
            UiContext.Current.ResetControl = reset.HasValue && ImGui.GetIO().KeyAlt ? ImGui.GetID(id) : null;
        return UiContext.Current.ResetControl is { } control && control == ImGui.GetID(id);
    }

    public static bool AxisWell(
        string id,
        string axis,
        float value,
        Action<float> onChange,
        Action? onCommit,
        Vector4 accent,
        float perPixel,
        string format,
        ControlStyle style = default,
        bool disabled = false,
        bool adaptiveDisplay = false,
        float? altReset = null)
    {
        float scale = ImGuiHelpers.GlobalScale;
        var metrics = ControlSizing.Resolve(
            style,
            ActiveTheme.Form.ValueColumnWidth,
            ActiveTheme.Controls.WorkspaceHeight);
        var pos = ImGui.GetCursorScreenPos();
        var size = metrics.Size;

        if (State.Id == ImGui.GetID(id) && !disabled)
            return EditAxisWell(
                id, axis, value, onChange, onCommit, accent,
                adaptiveDisplay ? "0.######" : format,
                pos, size, scale);

        disabled |= Interactive.GreyedOut;
        var hit = Interactive.Reserve(id, size, disabled);
        bool changed = false;
        // Alt-click restores the optional default and commits it as one edit.
        if (ResetHeld(id, hit, altReset))
        {
            if (hit.Clicked && altReset is { } fallback && value != fallback)
            {
                ChangeValue(id, () => onChange(fallback));
                value = fallback;
                changed = true;
            }
        }
        else if (hit.DoubleClicked)
        {
            BeginAxisEdit(id, value, format);
        }
        else if (hit.Active)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEw);
            float delta = hit.DragDelta.X;
            if (delta != 0f)
            {
                float next = value + delta * perPixel
                    * DragModifierMultiplier(ImGui.GetIO());
                ChangeValue(id, () => onChange(next));
                value = next;
                changed = true;
            }
        }

        if (hit.DragEnded)
            Commit(id, onCommit);

        // Leave wheel input to the surrounding scroll region.

        // When asked, the number shown is rounded to about four digits.
        // Typing a value above always uses the full value: full precision is
        // for typing, not for the number shown at rest.
        DrawAxisWell(
            pos, size, axis, value, accent,
            adaptiveDisplay ? null : format,
            hit.Active, disabled, scale);
        if (hit.Hovered && State.Id == null)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEw);
            HoverHelp.Explain(id, pos, pos + size,
                "Drag · double-click to edit");
        }
        return changed;
    }

    public static void CancelAxisEdit()
    {
        State.Id = null;
        State.NeedsFocus = false;
    }

    internal static bool EditAxisWell(
        string id,
        string axis,
        float value,
        Action<float> onChange,
        Action? onCommit,
        Vector4 accent,
        string format,
        Vector2 pos,
        Vector2 size,
        float scale)
    {
        DrawAxisWell(pos, size, axis, State.Value, accent, format,
            focused: true, disabled: false, scale, drawValue: false);

        var mono = FontRegistry.Resolve(
            FontFamily.Mono, ActiveTheme.Typography.LabelSize);
        bool fontPushed = mono is { Available: true };
        if (fontPushed)
            mono!.Push();
        float horizontalPadding =
            ActiveTheme.Form.AxisWellHorizontalPadding;
        float axisWidth = axis.Length == 0
            ? 0f
            : ImGui.CalcTextSize(axis).X / scale;
        float axisSlot = axis.Length == 0
            ? horizontalPadding
            : horizontalPadding
                + axisWidth
                + ActiveTheme.Form.AxisLabelGap;
        float horizontalPaddingPx = horizontalPadding * scale;
        float axisSlotPx = axisSlot * scale;
        string editText = State.Value.ToString(
            format == "0%" ? "0" : format,
            CultureInfo.InvariantCulture);
        float inputLeft = MathF.Max(
            axisSlotPx,
            size.X
                - ImGui.CalcTextSize(editText).X
                - horizontalPaddingPx * 2f);

        // Center ImGui's own text field using its line height so its text,
        // selection highlight, and caret move together.
        ImGui.GetWindowDrawList().AddRectFilled(
            pos + new Vector2(inputLeft, 0f),
            pos + new Vector2(size.X, size.Y),
            ImGui.ColorConvertFloat4ToU32(
                ColorEx.ApplyAlpha(ActiveTheme.Chrome.InputWell)),
            ActiveTheme.Radii.Small * scale);
        ImGui.SetCursorScreenPos(
            pos + new Vector2(inputLeft, 0f));
        ImGui.SetNextItemWidth(MathF.Max(
            1f, size.X - inputLeft));
        if (State.NeedsFocus)
            ImGui.SetKeyboardFocusHere();

        float verticalPadding = MathF.Max(
            0f,
            (size.Y - ImGui.GetTextLineHeight()) * 0.5f);
        ImGui.PushStyleVar(
            ImGuiStyleVar.FramePadding,
            new Vector2(
                horizontalPaddingPx,
                verticalPadding));
        ImGui.PushStyleVar(
            ImGuiStyleVar.FrameRounding,
            ActiveTheme.Radii.Small * scale);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, Vector4.Zero);
        ImGui.PushStyleColor(
            ImGuiCol.TextSelectedBg,
            ActiveTheme.Chrome.Primary with { W = 0.32f });
        ImGui.PushStyleColor(ImGuiCol.Text, ActiveTheme.Text);
        bool enter = ImGui.InputFloat(
            $"##axis-edit-{id}",
            ref State.Value,
            0f,
            0f,
            InputFloatFormat(format),
            ImGuiInputTextFlags.AutoSelectAll
                | ImGuiInputTextFlags.EnterReturnsTrue);
        bool editedOnDeactivate = ImGui.IsItemDeactivatedAfterEdit();
        bool deactivated = ImGui.IsItemDeactivated();
        bool cancelled = ImGui.IsKeyPressed(ImGuiKey.Escape);
        ImGui.PopStyleColor(5);
        ImGui.PopStyleVar(2);
        if (fontPushed)
            mono!.Pop();
        State.NeedsFocus = false;

        if (cancelled)
        {
            CancelAxisEdit();
            return false;
        }

        if (enter || editedOnDeactivate)
        {
            float next = format == "0%" ? State.Value / 100f : State.Value;
            ChangeValue(id, () => onChange(next));
            Commit(id, onCommit);
            CancelAxisEdit();
            return next != value;
        }

        if (deactivated)
            CancelAxisEdit();
        return false;
    }

    private static void DrawAxisWell(
        Vector2 pos,
        Vector2 size,
        string axis,
        float value,
        Vector4 accent,
        string? format,
        bool focused,
        bool disabled,
        float scale,
        bool drawValue = true)
    {
        var draw = ImGui.GetWindowDrawList();
        var max = pos + size;
        float radius = ActiveTheme.Radii.Small * scale;
        var fill = ActiveTheme.Chrome.InputWell;
        var border = focused
            ? accent with { W = 0.85f }
            : ActiveTheme.Chrome.ControlBorder;
        if (disabled)
        {
            fill = fill.Fade(ActiveTheme.Chrome.DisabledOpacity);
            border = border.Fade(ActiveTheme.Chrome.DisabledOpacity);
        }
        draw.AddRectFilled(
            pos, max,
            ImGui.ColorConvertFloat4ToU32(ColorEx.ApplyAlpha(fill)),
            radius);
        float inset = 0.5f * scale;
        draw.AddRect(
            pos + new Vector2(inset),
            max - new Vector2(inset),
            ImGui.ColorConvertFloat4ToU32(ColorEx.ApplyAlpha(border)),
            MathF.Max(0f, radius - inset),
            ImDrawFlags.None,
            scale);

        var mono = FontRegistry.Resolve(
            FontFamily.Mono, ActiveTheme.Typography.LabelSize);
        bool pushed = mono is { Available: true };
        if (pushed)
            mono!.Push();
        float pad =
            ActiveTheme.Form.AxisWellHorizontalPadding * scale;
        var axisSize = ImGui.CalcTextSize(axis);
        float axisSlot = axis.Length == 0
            ? pad
            : pad
                + axisSize.X
                + ActiveTheme.Form.AxisLabelGap * scale;
        // The monospace font stays pushed for the measurements above.
        // TextInBand uses the same font and centres both texts in the field
        // by the letters' visible height.
        var wellStyle = new TextStyle
        {
            Size = ActiveTheme.Typography.LabelSize,
            Family = FontFamily.Mono,
        };
        if (axis.Length > 0)
        {
            draw.PushClipRect(
                pos + new Vector2(inset),
                new Vector2(pos.X + axisSlot, max.Y - inset),
                true);
            TextInBand(
                new Vector2(pos.X + pad, pos.Y),
                new Vector2(axisSize.X, size.Y),
                axis,
                wellStyle with { Color = accent });
            draw.PopClipRect();
        }
        if (drawValue)
        {
            string text = format is { } fixedFormat
                ? value.ToString(fixedFormat, CultureInfo.InvariantCulture)
                : AdaptiveValueText(value);
            draw.PushClipRect(
                new Vector2(pos.X + axisSlot, pos.Y + inset),
                max - new Vector2(inset),
                true);
            TextInBand(
                new Vector2(pos.X + axisSlot, pos.Y),
                new Vector2(max.X - pad - (pos.X + axisSlot), size.Y),
                text,
                wellStyle with
                {
                    Color = disabled ? ActiveTheme.TextDim : ActiveTheme.Text,
                },
                TextAlign.End);
            draw.PopClipRect();
        }
        if (pushed)
            mono!.Pop();
    }

    private static float DragModifierMultiplier(ImGuiIOPtr io) =>
        io.KeyCtrl && io.KeyShift ? 1f
        : io.KeyCtrl ? 0.1f
        : io.KeyShift ? 10f
        : 1f;

    private static string InputFloatFormat(string displayFormat)
    {
        int dot = displayFormat.IndexOf('.');
        int decimals = dot < 0 ? 0 : displayFormat.Length - dot - 1;
        return $"%.{decimals}f";
    }
}
