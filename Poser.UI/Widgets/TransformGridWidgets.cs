using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using static Poser.UI.Widgets.AxisWellWidgets;
using static Poser.UI.Widgets.TablerIconWidgets;
using static Poser.UI.Widgets.Themes;

namespace Poser.UI.Widgets;

public static class TransformGridWidgets
{
    private const float TransformRowGap = 6f;

    public static float TransformGridHeightFor(int rowCount) =>
        InspectorStyle.FieldHeight * rowCount + TransformRowGap * MathF.Max(0, rowCount - 1);

    /// <summary>Each row has one operation icon and three fields with inline axis labels.</summary>
    public static void TransformGrid(
        string id,
        Vector2 origin,
        float width,
        ReadOnlySpan<(TablerIcon Icon, string Name)> rows,
        Func<int, int, float> value,
        Action<int, int, float> onChange,
        Action<int> onCommit,
        Func<int, float> perPixel,
        Func<int, string> format,
        Func<int, bool> disabled,
        Func<int, string?>? disabledHelp = null,
        Func<int, float?>? altReset = null)
    {
        var theme = ActiveTheme;
        float s = ImGuiHelpers.GlobalScale;
        float rowH = InspectorStyle.FieldHeight * s;
        float rowGap = TransformRowGap * s;
        float iconSide = 18f * s;
        float margin = theme.Spacing.Three * s;
        float boxGap = theme.Spacing.Three * s;
        float boxW = MathF.Max(
            1f, (width - iconSide - margin - boxGap * 2f) / 3f);
        for (int r = 0; r < rows.Length; r++)
        {
            float y = origin.Y + r * (rowH + rowGap);
            IconIn(
                new Vector2(origin.X, y),
                new Vector2(origin.X + iconSide, y + rowH),
                rows[r].Icon,
                theme.FormLabel,
                contentScale: 0.9f,
                disabled: disabled(r));
            if (ImGui.IsMouseHoveringRect(
                    new Vector2(origin.X, y),
                    new Vector2(origin.X + iconSide, y + rowH)))
                HoverHelp.Explain(
                    Ids.Join(id, "-row-", rows[r].Name),
                    new Vector2(origin.X, y),
                    new Vector2(origin.X + iconSide, y + rowH),
                    rows[r].Name);
        }

        Span<Vector4> accents =
        [
            theme.Palette.AxisX,
            theme.Palette.AxisY,
            theme.Palette.AxisZ,
        ];
        ReadOnlySpan<string> letters = ["X", "Y", "Z"];
        for (int a = 0; a < 3; a++)
        {
            float x = origin.X + iconSide + margin + a * (boxW + boxGap);
            for (int r = 0; r < rows.Length; r++)
            {
                float y = origin.Y + r * (rowH + rowGap);
                ImGui.SetCursorScreenPos(new Vector2(x, y));
                int row = r;
                int axis = a;
                AxisWell(
                    Ids.Join(Ids.Join(id, "-r", row), "-a", axis),
                    letters[a],
                    value(row, axis),
                    next => onChange(row, axis, next),
                    () => onCommit(row),
                    accents[axis],
                    perPixel(row),
                    format(row),
                    ControlStyle.Workspace with
                    {
                        Width = UiWidth.Fixed(boxW / s),
                        Height = UiHeight.Fixed(rowH / s),
                    },
                    disabled(row),
                    altReset: altReset?.Invoke(row));
                // Explain disabled values on hover without changing the grid layout.
                if (disabled(row) && disabledHelp?.Invoke(row) is { } why &&
                    ImGui.IsMouseHoveringRect(
                        new Vector2(x, y),
                        new Vector2(x + boxW, y + rowH)))
                    HoverHelp.Explain(
                        Ids.Join(Ids.Join(id, "-why", row), "-", axis),
                        new Vector2(x, y),
                        new Vector2(x + boxW, y + rowH),
                        why);
            }
        }
    }
}
