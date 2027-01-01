using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using static Poser.UI.Widgets.Themes;
using static Poser.UI.Widgets.ActionBarWidgets;

namespace Poser.UI;

/// <summary>A frame slot in screen space.</summary>
public readonly record struct WindowFrameRect(Vector2 Min, Vector2 Max)
{
    public Vector2 Size => Max - Min;
}

/// <summary>
/// Rectangles produced by <see cref="WindowFrameWidgets.WindowFrame"/>. The
/// frame paints its bars; the caller fills the rail, body, and optional bands.
/// </summary>
public readonly record struct WindowFrameRects
{
    /// <summary>The title band, rule included.</summary>
    public WindowFrameRect TitleBar { get; init; }

    /// <summary>The band under the title bar, its bottom rule INCLUDED. Empty
    /// when there is no band.</summary>
    public WindowFrameRect Band { get; init; }

    /// <summary>The rail's raised band, its 1px rule EXCLUDED — the rule is
    /// the body's left edge, not the rail's content. Empty when there is no
    /// rail.</summary>
    public WindowFrameRect Rail { get; init; }

    /// <summary>Everything between the two bars and right of the rail rule.
    /// </summary>
    public WindowFrameRect Body { get; init; }

    /// <summary>The full-width band between the columns region and the
    /// footer, its top rule INCLUDED — the mirror of <see cref="Band"/>.
    /// Empty when there is no bottom band.</summary>
    public WindowFrameRect BottomBand { get; init; }

    /// <summary>The footer band, rule included. Empty when there is no footer.
    /// </summary>
    public WindowFrameRect Footer { get; init; }
}

/// <summary>
/// Frame content and optional regions. A zero rail width removes the rail and
/// its rule; omitting footer actions removes the footer.
/// </summary>
public readonly record struct WindowFrameProps
{
    public string Title { get; init; }

    /// <summary>The close button appears when this action is supplied.</summary>
    public Action? OnClose { get; init; }

    public string? CloseHelp { get; init; }

    /// <summary>Actions to the left of the close button.</summary>
    public Action<ActionBarScope>? HeaderRight { get; init; }

    /// <summary>Replaces the title in the space left after padding and actions.</summary>
    public Action<WindowFrameRect>? TitleContent { get; init; }

    /// <summary>Logical rail width, the 1px rule INCLUDED; 0 is no rail.
    /// </summary>
    public float RailWidth { get; init; }

    /// <summary>Logical height of a band between the title bar and the body —
    /// the file surface's navigation row; 0 is no band. The frame reserves it
    /// and rules its bottom edge full width; the caller fills the rect.
    /// </summary>
    public float BandHeight { get; init; }

    /// <summary>Logical height of a full-width band above the footer; zero
    /// removes it. The rail and body stop above the band.</summary>
    public float BottomBandHeight { get; init; }

    /// <summary>Logical width excluded from the bottom-band separator.</summary>
    public float BottomBandRightInset { get; init; }

    /// <summary>The footer's left cluster. Stating either cluster is what
    /// makes the footer band exist.</summary>
    public Action<ActionBarScope>? FooterLeft { get; init; }

    /// <summary>The footer's right cluster.</summary>
    public Action<ActionBarScope>? FooterRight { get; init; }
}

/// <summary>Apply a collapse or restore before the next draw. Remember the expanded size even while dragging a folded window.</summary>
internal sealed class PanelSize(Vector2 initial)
{
    internal Vector2 Expanded { get; private set; } = initial;
    internal bool Collapsed { get; private set; }
    private bool _requested;
    private Vector2? _position;

    internal void Toggle() => _requested = !Collapsed;
    internal void Expand() => _requested = false;

    internal void Place(Vector2 position, Vector2 size)
    {
        _position = position;
        Expanded = size;
    }

    internal void Prepare(Window window, float minWidth, float maxWidth, float minHeight)
    {
        float bar = ActiveTheme.Floating.BarHeight;
        bool resize = Collapsed != _requested || _position.HasValue;
        Collapsed = _requested;
        window.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new(minWidth, Collapsed ? bar : minHeight),
            MaximumSize = new(maxWidth, Collapsed ? bar : float.MaxValue),
        };
        if (_position is { } position)
        {
            window.Position = position;
            window.PositionCondition = ImGuiCond.Always;
            _position = null;
        }
        else if (window.PositionCondition == ImGuiCond.Always)
            window.Position = null;

        if (resize)
            window.Size = new Vector2(Expanded.X, Collapsed ? bar : Expanded.Y);
        window.SizeCondition = resize ? ImGuiCond.Always : ImGuiCond.FirstUseEver;
    }

    internal Vector2 Observe()
    {
        var size = ImGui.GetWindowSize() / ImGuiHelpers.GlobalScale;
        Expanded = Collapsed ? new Vector2(size.X, Expanded.Y) : size;
        return Expanded;
    }
}
