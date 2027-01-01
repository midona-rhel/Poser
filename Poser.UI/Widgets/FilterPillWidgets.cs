using static Poser.UI.Widgets.TextInputWidgets;

namespace Poser.UI.Widgets;

/// <summary>Draws a search field with a magnifier and a button to clear the text.</summary>
public static class FilterPillWidgets
{
    public static bool FilterPill(
        string id,
        string value,
        System.Action<string> onChange,
        string placeholder,
        ControlStyle style = default)
        => TextInputCore(
            id,
            value,
            onChange,
            style,
            placeholder,
            clearable: true,
            search: true,
            disabled: false,
            help: null);
}
