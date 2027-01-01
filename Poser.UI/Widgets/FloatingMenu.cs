using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using static Poser.UI.Widgets.TablerIconWidgets;
using static Poser.UI.Widgets.TextWidgets;
using static Poser.UI.Widgets.Themes;

namespace Poser.UI.Widgets;

/// <summary>
/// Displays one action menu per UI context, with nested submenus and animated
/// opening and closing. A separate overlay window leaves room for shadows.
/// The caller must draw its menu every frame or EndFrame dismisses it.
/// </summary>
public static class FloatingMenu
{
    /// <summary>The open menu, its submenus and their animation phases.</summary>
    internal sealed class MenuState
    {
        internal Phase Phase;
        internal string Id = string.Empty;
        internal ContextMenuItem[] Items = Array.Empty<ContextMenuItem>();
        internal Vector2 Min;
        internal Vector2 Size;
        internal Vector2 Pivot;
        internal ContextMenuItem[]? SubmenuItems;
        internal int SubmenuParent = -1;
        internal int SubmenuClicked = -1;
        internal int SubmenuClickedParent = -1;
        internal readonly List<SubmenuLevel> Submenus = new();
        internal readonly List<SubmenuLevel> ClosingSubmenus = new();
        internal double PhaseStart;
        internal int LastOwnerFrame = -1;
        internal int OpenedFrame = -1;
    }

    private static MenuState State => UiContext.Current.Menu;

    internal enum Phase { Hidden, Opening, Open, Closing }

    private static Transition Enter =>
        Transition.CubicBezier(
            ActiveTheme.Motion.Fast,
            0.4f, 0f, 0.22f, 1f);
    private static Transition Exit =>
        Transition.CubicBezier(
            ActiveTheme.Motion.MenuExit,
            0.42f, 0f, 1f, 1f); // CSS ease-in

    // Deliberate deviation from Picto: its menu rows sit their text
    // visibly below true center even in the browser, because flex centers
    // the LINE BOX. Poser centers the INK, and a menu row is
    // icon-adjacent by construction — label and shortcut go through
    // TextInBand's besideIcon mode, which owns that seat.

    /// <summary>The submenu's hover GRACE: the geometric bridge misses
    /// the row gaps, the menu padding, and a diagonal pass over other
    /// rows — pixels where the pointer hovers nothing — so an open
    /// submenu survives this long after the pointer left every
    /// keep-region. A row that opens its own submenu still takes over
    /// immediately.</summary>
    private const double SubmenuGraceSeconds = 0.30;

    internal sealed class SubmenuLevel
    {
        public int Parent;
        public int[] Path = [];
        public string[] PathLabels = [];
        public ContextMenuItem[] Items = [];
        public Vector2 Min;
        public Vector2 Size;
        public Vector2 Pivot;
        public double KeepUntil;
        public Phase Phase = Phase.Opening;
        public double PhaseStart;
        public float ExitScale = 1f;
        public float ExitAlpha = 1f;
    }

    /// <summary>Opens the menu for <paramref name="id"/> at the given
    /// screen position (typically the mouse), replacing any open menu.
    /// Rows can be replaced later with Refresh.</summary>
    /// <param name="width">Surface width in LOGICAL units, overriding the
    /// canonical <c>Floating.MenuWidth</c> surface. Null — the default —
    /// keeps the 260px context-menu width every action menu is drawn at;
    /// pass <see cref="MeasureWidth"/> for a menu that fits its own rows.
    /// </param>
    public static void Open(
        string id,
        Vector2 position,
        ContextMenuItem[] items,
        float? width = null)
    {
        if (State.Phase != Phase.Hidden && State.Id == id)
        {
            StartClose();
            return;
        }

        Interactive.ClaimExclusive(ExclusiveKey(id));
        float s = ImGuiHelpers.GlobalScale;
        State.Id = id;
        State.Items = items;
        State.Submenus.Clear();
        State.ClosingSubmenus.Clear();
        State.SubmenuItems = null;
        State.SubmenuParent = -1;
        State.SubmenuClicked = -1;
        State.Size = new Vector2(
            (width ?? ActiveTheme.Floating.MenuWidth) * s,
            HeightFor(items, s));
        State.Min = FloatingSurface.PlaceAtPoint(
            position,
            State.Size,
            s,
            out State.Pivot);

        State.Phase = Phase.Opening;
        State.PhaseStart = ImGui.GetTime();
        State.OpenedFrame = ImGui.GetFrameCount();
    }

    public static void DismissAll()
    {
        State.Submenus.Clear();
        State.ClosingSubmenus.Clear();
        if (State.Phase != Phase.Hidden)
            Interactive.ReleaseExclusive(ExclusiveKey(State.Id));
        State.Phase = Phase.Hidden;
        State.SubmenuItems = null;
        State.SubmenuParent = -1;
        State.SubmenuClicked = -1;
    }

    public static void EndFrame()
    {
        if (State.Phase != Phase.Hidden
            && State.LastOwnerFrame != ImGui.GetFrameCount())
            DismissAll();
    }

    public static bool IsOpen(string id) => State.Phase != Phase.Hidden && State.Id == id;

    /// <summary>Replaces the open menu's rows in place — a menu whose
    /// rows show live state (a toggle's check) is rebuilt by its owner
    /// every frame and handed back here. A closed menu, or another
    /// menu, ignores it.</summary>
    public static void Refresh(string id, ContextMenuItem[] items)
    {
        if (State.Phase == Phase.Hidden || State.Id != id)
            return;
        // Dispatch indices must describe the rows on screen. A changed
        // capability/menu shape closes instead of keeping stale rows.
        if (items.Length != State.Items.Length)
        {
            DismissAll();
            return;
        }
        State.Items = items;
        if (State.SubmenuParent >= 0 && State.SubmenuParent < items.Length)
            State.SubmenuItems = items[State.SubmenuParent].SubmenuItems;
    }

    /// <summary>Returns and clears a submenu click.</summary>
    public static int ConsumeSubmenuClick()
    {
        State.SubmenuClickedParent = -1;
        return ConsumeSubmenuClick(ref State.SubmenuClicked, State.SubmenuItems);
    }

    /// <summary>Returns and clears a submenu click, naming the PARENT
    /// row whose submenu it came from — a menu that carries several
    /// submenus routes the click by it.</summary>
    public static int ConsumeSubmenuClick(out int parent)
    {
        parent = State.SubmenuClickedParent;
        State.SubmenuClickedParent = -1;
        return ConsumeSubmenuClick(ref State.SubmenuClicked, State.SubmenuItems);
    }

    /// <summary>Instantly hides the menu (stale target).</summary>
    public static void Dismiss(string id)
    {
        if (State.Id == id)
            DismissAll();
    }

    private static void StartClose()
    {
        if ((State.Phase is Phase.Opening or Phase.Open)
            && ImGui.GetFrameCount() != State.OpenedFrame)
        {
            State.Phase = Phase.Closing;
            State.PhaseStart = ImGui.GetTime();
        }
    }

    /// <summary>
    /// The narrowest surface that still shows every row of
    /// <paramref name="items"/> whole: the widest label measured through
    /// the menu's own label font, plus the icon slot, the shortcut column
    /// where one exists, and the row and surface insets. Floored at
    /// <c>Floating.MenuMinWidth</c> so a two-command menu is a menu and not
    /// a sliver. Returns LOGICAL units, ready to hand to
    /// <see cref="Open"/>'s <c>width</c>; call it inside a frame, since it
    /// measures through the live font stack.
    /// </summary>
    public static float MeasureWidth(ContextMenuItem[] items)
    {
        float s = ImGuiHelpers.GlobalScale;
        var labelStyle = new TextStyle
        {
            Size = ActiveTheme.Typography.BodySize,
        };
        var shortcutStyle = new TextStyle
        {
            Size = ActiveTheme.Typography.CaptionSize,
        };

        // Everything DrawSurfaceAndRows spends before and after the label:
        // the surface padding on both sides, the row padding on both sides,
        // and the icon seat with its gap.
        float chrome =
            ActiveTheme.Floating.MenuPadding * 2f
            + ActiveTheme.Floating.MenuRowPadding * 2f
            + ActiveTheme.Controls.IconSize
            + ActiveTheme.Floating.MenuIconGap;

        float widest = 0f;
        int actions = ActionCount(items);
        float actionWidth = actions == 0 ? 0 : ActionWidth * ActionColumns + 2 * ActiveTheme.Floating.MenuPadding;
        for (int i = actions; i < items.Length; i++)
        {
            var item = items[i];
            if (item.IsSeparator)
                continue;
            // Measured at the live scale and rounded UP before being taken
            // back to logical units: text does not rasterize linearly in
            // scale, and a half-pixel short would ellipsize the very label
            // this width exists to show.
            float content =
                MathF.Ceiling(MeasureText(item.Label, labelStyle).X) / s;
            if (item.Shortcut is { Length: > 0 } shortcut)
                content +=
                    MathF.Ceiling(MeasureText(shortcut, shortcutStyle).X) / s
                    + ShortcutGap;
            widest = MathF.Max(widest, content);
        }

        return MathF.Max(
            ActiveTheme.Floating.MenuMinWidth,
            MathF.Max(chrome + widest, actionWidth));
    }

    /// <summary>CSS <c>.shortcut</c> padding-left: the minimum
    /// label-to-shortcut gap, shared by the drawn row and
    /// <see cref="MeasureWidth"/>.</summary>
    private const float ShortcutGap = 28f;

    internal static Vector2 PlaceSubmenu(
        Vector2 parentMin,
        Vector2 parentSize,
        Vector2 triggerRowMin,
        Vector2 childSize,
        Vector2 displaySize,
        float scale,
        float menuPadding)
    {
        // Uses screen pixels, so the gap stays one pixel.
        const float gap = 1f;
        float rightX = parentMin.X + parentSize.X + gap;
        if (rightX + childSize.X > displaySize.X)
            rightX = parentMin.X - gap - childSize.X;
        // A tall submenu slides up so its last row stays on screen.
        float top = triggerRowMin.Y - menuPadding * scale;
        top = MathF.Min(top, displaySize.Y - childSize.Y - menuPadding * scale);
        top = MathF.Max(top, menuPadding * scale);
        return new Vector2(Math.Clamp(rightX, 0f, MathF.Max(0f, displaySize.X - childSize.X)), top);
    }

    private static int ActionCount(ContextMenuItem[] items)
    {
        int count = 0;
        while (count < items.Length && items[count].InActionRow) count++;
        return count;
    }

    internal const int ActionColumns = 4;
    private static float ActionWidth => 2 * ActiveTheme.Controls.ListRowHeight + ActiveTheme.Spacing.Six;
    private static float ActionHeight => 2 * ActiveTheme.Controls.ListRowHeight - ActiveTheme.Spacing.Two;

    private static float ActionX(float left, float width, int count, int index, float side) =>
        left + (width - count * side) / 2 + index * side;

    private static float HeightFor(ContextMenuItem[] items, float s)
    {
        int actions = ActionCount(items);
        float height = ActiveTheme.Floating.MenuPadding * 2f * s + (actions > 0 ? ActionHeight * s : 0);
        for (int i = actions; i < items.Length; i++)
        {
            height += (items[i].IsSeparator
                ? ActiveTheme.Floating.MenuSeparatorBlock
                : ActiveTheme.Controls.ListRowHeight) * s;
            if (i > 0)
                height += ActiveTheme.Floating.MenuRowGap * s;
        }
        return height;
    }

    /// <summary>
    /// Pumps the menu for its owning id; call every frame while the
    /// menu may be open. Returns the clicked item index exactly once,
    /// else -1.
    /// </summary>
    public static int Draw(string id)
    {
        if (State.Phase == Phase.Hidden || State.Id != id)
            return -1;
        State.SubmenuClicked = -1;
        State.SubmenuClickedParent = -1;
        // Hand-rolled surface, same handshake: claim on open, sync
        // every frame it draws, release on dismissal.
        if (!FloatingSurface.SyncExclusive(ExclusiveKey(id)))
        {
            DismissAll();
            return -1;
        }

        var pointer = ImGui.GetMousePos();
        bool pointerOverMenu = InRect(pointer, State.Min, State.Size)
            || PointerWithinSubmenus(pointer, 0);
        bool outsidePressed =
            ImGui.IsMouseClicked(ImGuiMouseButton.Left)
            || ImGui.IsMouseClicked(ImGuiMouseButton.Right);
        if (ImGui.GetFrameCount() != State.OpenedFrame
            && ShouldDismiss(
                outsidePressed,
                pointerOverMenu,
                ImGui.IsKeyPressed(ImGuiKey.Escape)))
        {
            DismissAll();
            return -1;
        }

        State.LastOwnerFrame = ImGui.GetFrameCount();
        float s = ImGuiHelpers.GlobalScale;
        double now = ImGui.GetTime();
        float t = (float)(now - State.PhaseStart);

        // Lifecycle: 100ms in, 80ms out.
        float scale, alpha;
        bool interactive = false;
        switch (State.Phase)
        {
            case Phase.Opening:
            {
                float k = Enter.Evaluate(Math.Clamp(
                    t / ActiveTheme.Motion.Fast,
                    0f,
                    1f));
                scale = 0.92f + 0.08f * k;
                alpha = k;
                // The visual rect is transformed during entrance. Waiting
                // one short transition before enabling input keeps the hit
                // geometry identical to the rendered rows.
                interactive = false;
                if (t >= ActiveTheme.Motion.Fast)
                    State.Phase = Phase.Open;
                break;
            }
            case Phase.Closing:
            {
                if (t >= ActiveTheme.Motion.MenuExit)
                {
                    DismissAll();
                    return -1;
                }
                float k = Exit.Evaluate(Math.Clamp(
                    t / ActiveTheme.Motion.MenuExit,
                    0f,
                    1f));
                scale = 1f - 0.05f * k;
                alpha = 1f - k;
                break;
            }
            default:
                scale = 1f;
                alpha = 1f;
                interactive = true;
                break;
        }

        var io = ImGui.GetIO();
        var menuOwner = Interactive.BeginOwner(
            ExclusiveKey(State.Id),
            InteractionLayer.Popup,
            Vector2.Zero,
            io.DisplaySize);
        const ImGuiWindowFlags hostFlags =
            ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize
            | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoScrollbar
            | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoSavedSettings
            | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoBackground;

        // The backdrop catches clicks outside the menu. Focusing it while a row
        // is pressed would cancel the click before the mouse button is released.
        if (State.Phase is Phase.Opening or Phase.Open)
        {
            ImGui.SetNextWindowPos(Vector2.Zero);
            ImGui.SetNextWindowSize(io.DisplaySize);
            if (!interactive)
                ImGui.SetNextWindowFocus();
            ImGui.Begin("##floating-menu-backdrop",
                hostFlags | ImGuiWindowFlags.NoFocusOnAppearing);
            ImGui.SetCursorScreenPos(Vector2.Zero);
            Interactive.Reserve(
                "##floating-menu-backdrop-hit",
                io.DisplaySize,
                disabled: false);
            ImGui.End();
        }

        float host = ActiveTheme.Floating.HostMargin * s;
        UpdateSubmenus(pointer, s, io.DisplaySize, interactive);
        PruneClosingSubmenus(now);
        var unionMin = State.Min;
        var unionMax = State.Min + State.Size;
        foreach (var level in State.Submenus)
        {
            unionMin = Vector2.Min(unionMin, level.Min);
            unionMax = Vector2.Max(unionMax, level.Min + level.Size);
        }
        foreach (var level in State.ClosingSubmenus)
        {
            unionMin = Vector2.Min(unionMin, level.Min);
            unionMax = Vector2.Max(unionMax, level.Min + level.Size);
        }
        var hostBounds = (Min: unionMin - new Vector2(host),
            Size: unionMax - unionMin + new Vector2(host * 2f));
        ImGui.SetNextWindowPos(hostBounds.Min);
        ImGui.SetNextWindowSize(hostBounds.Size);
        // Only a live menu takes focus. While it plays its exit, the command
        // it ran may have opened a surface that closes when it loses focus
        // (the spawn browser): re-focusing the fading menu every frame closed
        // that surface right after it opened (#500).
        if (State.Phase is Phase.Opening or Phase.Open)
            ImGui.SetNextWindowFocus();
        ImGui.Begin("##floating-menu", hostFlags);
        var dl = ImGui.GetWindowDrawList();
        int vtxStart = dl.VtxBuffer.Size;
        int clicked = DrawSurfaceAndRows(
            dl, s, interactive && !PointerWithinSubmenus(pointer, 0),
            State.Items, State.Min, State.Size, "##fm-row", alpha);
        foreach (var level in State.ClosingSubmenus)
        {
            var motion = SubmenuMotion(level, now);
            int retiringStart = dl.VtxBuffer.Size;
            DrawSurfaceAndRows(
                dl, s, false, level.Items, level.Min, level.Size,
                "##fm-retiring-row", alpha * motion.Alpha);
            int retiringEnd = dl.VtxBuffer.Size;
            VertexTransform.ApplyPop(
                dl, retiringStart, retiringEnd, level.Pivot,
                motion.Scale, Vector2.Zero, motion.Alpha);
        }
        Action? nestedAction = null;
        bool nestedClicked = false;
        bool keepOpen = clicked >= 0 && State.Items[clicked].KeepOpen;
        for (int depth = 0; depth < State.Submenus.Count; depth++)
        {
            var level = State.Submenus[depth];
            var motion = SubmenuMotion(level, now);
            int childStart = dl.VtxBuffer.Size;
            int childClicked = DrawSurfaceAndRows(
                dl, s, interactive && level.Phase == Phase.Open
                    && !PointerWithinSubmenus(pointer, depth + 1),
                level.Items, level.Min, level.Size,
                $"##fm-submenu-{depth}-row", alpha * motion.Alpha);
            int childEnd = dl.VtxBuffer.Size;
            VertexTransform.ApplyPop(
                dl, childStart, childEnd, level.Pivot,
                motion.Scale, Vector2.Zero, motion.Alpha);
            if (childClicked < 0) continue;
            keepOpen = level.Items[childClicked].KeepOpen;
            if (depth == 0)
            {
                State.SubmenuClicked = childClicked;
                State.SubmenuClickedParent = level.Parent;
            }
            else
            {
                // Legacy consumers use a root/child index pair. Deeper
                // leaves carry their command, never an ambiguous index.
                nestedClicked = true;
                nestedAction = level.Items[childClicked].OnInvoke;
            }
        }
        int vtxEnd = dl.VtxBuffer.Size;
        // The whole surface — shadow, ring, chrome, rows — pops as one
        // composited unit about the flip-aware transform origin.
        VertexTransform.ApplyPop(dl, vtxStart, vtxEnd, State.Pivot, scale, Vector2.Zero, alpha);
        ImGui.End();
        Interactive.EndOwner(menuOwner);

        if ((clicked >= 0 || State.SubmenuClicked >= 0 || nestedClicked) && !keepOpen)
            StartClose();
        // Commands may open another surface; never invoke during drawing
        // or close the replacement surface after dispatch.
        nestedAction?.Invoke();
        return clicked;
    }

    private static void UpdateSubmenus(
        Vector2 pointer,
        float scale,
        Vector2 displaySize,
        bool interactive)
    {
        if (!interactive) return;
        var items = State.Items;
        var min = State.Min;
        var size = State.Size;
        double now = ImGui.GetTime();
        int depth = 0;
        // Bound malformed/self-referencing menu descriptions.
        for (; depth < 16; depth++)
        {
            var previous = depth < State.Submenus.Count ? State.Submenus[depth] : null;
            int parent = -1;
            Vector2 rowMin = default;
            float y = min.Y + ActiveTheme.Floating.MenuPadding * scale;
            bool overDescendant = PointerWithinSubmenus(pointer, depth);
            int actions = ActionCount(items);
            if (actions > 0) y += ActionHeight * scale;
            for (int i = actions; i < items.Length; i++)
            {
                if (i > 0) y += ActiveTheme.Floating.MenuRowGap * scale;
                var item = items[i];
                var candidateMin = new Vector2(
                    min.X + ActiveTheme.Floating.MenuPadding * scale, y);
                var candidateSize = new Vector2(
                    size.X - ActiveTheme.Floating.MenuPadding * 2f * scale,
                    ActiveTheme.Controls.ListRowHeight * scale);
                if (!item.Disabled && item.SubmenuItems is { Length: > 0 }
                    && ((!overDescendant && InRect(pointer, candidateMin, candidateSize))
                        || (previous?.Parent == i
                            && (overDescendant || now < previous.KeepUntil))))
                {
                    parent = i;
                    rowMin = candidateMin;
                    // An actually hovered branch wins over another's grace.
                    if (!overDescendant && InRect(pointer, candidateMin, candidateSize)) break;
                }
                y += (item.IsSeparator
                    ? ActiveTheme.Floating.MenuSeparatorBlock
                    : ActiveTheme.Controls.ListRowHeight) * scale;
            }
            if (parent < 0) break;
            if (previous is null || previous.Parent != parent)
            {
                if (depth < State.Submenus.Count)
                    RetireSubmenus(depth, now);
                var path = new int[depth + 1];
                var pathLabels = new string[depth + 1];
                if (depth > 0)
                {
                    Array.Copy(State.Submenus[depth - 1].Path, path, depth);
                    Array.Copy(State.Submenus[depth - 1].PathLabels, pathLabels, depth);
                }
                path[depth] = parent;
                pathLabels[depth] = items[parent].Label;
                RemoveClosingBranch(path, pathLabels);
                previous = new SubmenuLevel
                {
                    Parent = parent,
                    Path = path,
                    PathLabels = pathLabels,
                    PhaseStart = now,
                };
                State.Submenus.Add(previous);
            }
            previous.Items = items[parent].SubmenuItems!;
            previous.Size = new Vector2(MeasureWidth(previous.Items) * scale,
                HeightFor(previous.Items, scale));
            previous.Min = PlaceSubmenu(min, size, rowMin, previous.Size,
                displaySize, scale, ActiveTheme.Floating.MenuPadding);
            previous.Pivot = new Vector2(
                previous.Min.X > min.X ? previous.Min.X : previous.Min.X + previous.Size.X,
                previous.Min.Y);
            if (overDescendant || InRect(pointer, rowMin, new Vector2(
                    size.X - ActiveTheme.Floating.MenuPadding * 2f * scale,
                    ActiveTheme.Controls.ListRowHeight * scale)))
                previous.KeepUntil = now + SubmenuGraceSeconds;
            items = previous.Items;
            min = previous.Min;
            size = previous.Size;
        }
        if (depth < State.Submenus.Count)
            RetireSubmenus(depth, now);
        State.SubmenuItems = State.Submenus.Count > 0 ? State.Submenus[0].Items : null;
        State.SubmenuParent = State.Submenus.Count > 0 ? State.Submenus[0].Parent : -1;
    }

    private static void RetireSubmenus(int first, double now)
    {
        for (int i = first; i < State.Submenus.Count; i++)
        {
            var level = State.Submenus[i];
            var motion = SubmenuMotion(level, now);
            level.Phase = Phase.Closing;
            level.PhaseStart = now;
            level.ExitScale = motion.Scale;
            level.ExitAlpha = motion.Alpha;
            State.ClosingSubmenus.Add(level);
        }
        State.Submenus.RemoveRange(first, State.Submenus.Count - first);
    }

    private static void RemoveClosingBranch(int[] path, string[] pathLabels)
    {
        for (int i = State.ClosingSubmenus.Count - 1; i >= 0; i--)
        {
            var closing = State.ClosingSubmenus[i];
            if (closing.Path.AsSpan().SequenceEqual(path)
                && closing.PathLabels.AsSpan().SequenceEqual(pathLabels))
            {
                State.ClosingSubmenus.RemoveAt(i);
                return;
            }
        }
    }

    private static (float Scale, float Alpha) SubmenuMotion(
        SubmenuLevel level,
        double now)
    {
        float elapsed = (float)(now - level.PhaseStart);
        if (level.Phase == Phase.Opening)
        {
            float k = Enter.Evaluate(Math.Clamp(
                elapsed / ActiveTheme.Motion.Fast, 0f, 1f));
            if (elapsed >= ActiveTheme.Motion.Fast)
                level.Phase = Phase.Open;
            return (0.92f + 0.08f * k, k);
        }
        if (level.Phase == Phase.Closing)
        {
            float k = Exit.Evaluate(Math.Clamp(
                elapsed / ActiveTheme.Motion.MenuExit, 0f, 1f));
            return (
                level.ExitScale * (1f - 0.05f * k),
                level.ExitAlpha * (1f - k));
        }
        return (1f, 1f);
    }

    private static void PruneClosingSubmenus(double now)
    {
        for (int i = State.ClosingSubmenus.Count - 1; i >= 0; i--)
        {
            if (now - State.ClosingSubmenus[i].PhaseStart
                >= ActiveTheme.Motion.MenuExit)
                State.ClosingSubmenus.RemoveAt(i);
        }
    }

    private static bool PointerWithinSubmenus(Vector2 pointer, int first)
    {
        for (int i = first; i < State.Submenus.Count; i++)
        {
            var level = State.Submenus[i];
            var parentMin = i == 0 ? State.Min : State.Submenus[i - 1].Min;
            var parentSize = i == 0 ? State.Size : State.Submenus[i - 1].Size;
            if (InRect(pointer, level.Min, level.Size)
                || InSubmenuBridge(pointer,
                    new Vector2(parentMin.X, level.Min.Y),
                    new Vector2(parentMin.X + parentSize.X, level.Min.Y + level.Size.Y),
                    parentMin, parentSize, level.Min, level.Size))
                return true;
        }
        return false;
    }

    private static string ExclusiveKey(string id) =>
        $"floating-menu:{id}";

    private static int DrawSurfaceAndRows(
        ImDrawListPtr dl,
        float s,
        bool interactive,
        ContextMenuItem[] items,
        Vector2 min,
        Vector2 size,
        string rowIdPrefix,
        float fade)
    {
        var max = min + size;
        // The lifecycle alpha rides the vertex pop AFTER this draw, so
        // the blur — a prepass, not vertices — takes it here instead.
        FloatingSurface.DrawChrome(
            dl,
            min,
            max,
            ActiveTheme.Radii.Surface,
            fade: fade);

        // Rows.
        int clicked = -1;
        float y = min.Y + ActiveTheme.Floating.MenuPadding * s;
        float left = min.X + ActiveTheme.Floating.MenuPadding * s;
        float right = max.X - ActiveTheme.Floating.MenuPadding * s;
        int actions = ActionCount(items);
        float cell = ActionWidth * s;
        float strip = ActionHeight * s;
        for (int i = 0; i < items.Length; i++)
        {
            if (i > 0 && i >= actions)
                y += ActiveTheme.Floating.MenuRowGap * s;
            var item = items[i];
            if (item.IsSeparator)
            {
                // CSS .separator: 1px --color-border-secondary with
                // 2px block margins. The Border token, not the
                // hover-overlay it previously borrowed (equal in dark,
                // different in lightgray).
                float lineY = y + 2f * s;
                ControlPaint.Separator(
                    dl,
                    new Vector2(left, lineY),
                    right,
                    s,
                    ActiveTheme.Border);
                y += ActiveTheme.Floating.MenuSeparatorBlock * s;
                continue;
            }

            var rowMin = new Vector2(i < actions ? ActionX(left, right - left, actions, i, cell) : left, y);
            var rowMax = i < actions
                ? rowMin + new Vector2(cell, strip)
                : new Vector2(right, y + ActiveTheme.Controls.ListRowHeight * s);
            bool hovered = false;
            if (interactive)
            {
                ImGui.SetCursorScreenPos(rowMin);
                var hit = Interactive.Reserve(
                    $"{rowIdPrefix}{i}",
                    rowMax - rowMin,
                    disabled: item.Disabled);
                if (!string.IsNullOrEmpty(item.Help) && HoverHelp.Gate(hit, item.Disabled, rowMin, rowMax))
                    HoverHelp.Explain($"{rowIdPrefix}{i}", rowMin, rowMax, item.Help);
                if (hit.Activated && item.SubmenuItems is not { Length: > 0 })
                    clicked = i;
                hovered = hit.Hovered;
            }

            if (hovered)
            {
                var fill = item.Danger ? ActiveTheme.Chrome.DangerHover
                    : item.Disruptive ? ActiveTheme.Chrome.DisruptiveHover
                    : ActiveTheme.Chrome.SegmentSelected;
                if (i < actions)
                {
                    var inset = new Vector2(ActiveTheme.Spacing.One * s);
                    dl.AddRectFilled(rowMin + inset, rowMax - inset,
                        ImGui.ColorConvertFloat4ToU32(ColorEx.ApplyAlpha(ActiveTheme.Chrome.SidebarHover)),
                        ActiveTheme.Radii.Medium * s);
                }
                else
                    TreeRowWidgets.DrawNavigationHighlight(rowMin, rowMax, fill,
                        selected: !item.Danger && !item.Disruptive);
            }

            float rowAlpha = item.Disabled ? ActiveTheme.Chrome.DisabledOpacity : 1f;
            var text = (item.Danger
                ? ActiveTheme.Chrome.Danger
                : item.Disruptive
                    ? ActiveTheme.Chrome.Disruptive
                    : ActiveTheme.Chrome.Text).Fade(rowAlpha);
            // Raw tint: the canonical icon path applies the global
            // ImGui alpha exactly once inside the SVG renderer.
            var iconTint = hovered && !item.Danger && !item.Disruptive
                ? ActiveTheme.Accent : text.Fade(hovered ? 1f : 0.8f);

            if (i < actions)
            {
                float pad = ActiveTheme.Spacing.Three * s;
                if (i > 0)
                    dl.AddLine(rowMin + new Vector2(0, pad), rowMin + new Vector2(0, strip - pad),
                        ImGui.ColorConvertFloat4ToU32(ColorEx.ApplyAlpha(ActiveTheme.FormSeparator)), s);
                float side = ActiveTheme.Controls.IconSize * s;
                var origin = rowMin + new Vector2((cell - side) / 2, pad);
                TablerIconWidgets.IconIn(origin, origin + new Vector2(side), item.Icon, iconTint);
                TextInBand(rowMin + new Vector2(0, strip / 2), new Vector2(cell, strip / 2),
                    item.Label, new TextStyle { Size = ActiveTheme.Typography.CaptionSize, Color = text }, TextAlign.Center);
                if (i + 1 == actions) y += strip;
                continue;
            }

            ImGui.SetCursorScreenPos(new Vector2(
                rowMin.X + ActiveTheme.Floating.MenuRowPadding * s,
                rowMin.Y + (ActiveTheme.Controls.ListRowHeight
                    - ActiveTheme.Controls.IconSize) * 0.5f * s));
            if (item.Checked != false)
                Icon(item.Checked == true ? TablerIcon.Check : item.Icon, ActiveTheme.Controls.IconSize, iconTint);

            float textX = rowMin.X
                + (ActiveTheme.Floating.MenuRowPadding
                    + ActiveTheme.Controls.IconSize
                    + ActiveTheme.Floating.MenuIconGap) * s;
            float rowHeightPx =
                ActiveTheme.Controls.ListRowHeight * s;
            float labelRight = rowMax.X
                - ActiveTheme.Floating.MenuRowPadding * s;
            if (item.SubmenuItems is { Length: > 0 })
            {
                float arrowSize = ActiveTheme.Controls.IconSize * 0.8f;
                labelRight -= (arrowSize + ActiveTheme.Floating.MenuIconGap) * s;
                ImGui.SetCursorScreenPos(new Vector2(
                    labelRight,
                    rowMin.Y + (ActiveTheme.Controls.ListRowHeight
                        - arrowSize) * 0.5f * s));
                Icon(TablerIcon.ChevronRight, arrowSize, iconTint);
            }
            if (item.Shortcut is { Length: > 0 } shortcut)
            {
                var shortcutStyle = new TextStyle
                {
                    Size = ActiveTheme.Typography.CaptionSize,
                    Color = text.Fade(0.5f),
                };
                var shortcutSize =
                    MeasureText(shortcut, shortcutStyle);
                TextInBand(
                    new Vector2(rowMin.X, rowMin.Y),
                    new Vector2(labelRight - rowMin.X, rowHeightPx),
                    shortcut,
                    shortcutStyle,
                    TextAlign.End,
                    besideIcon: true);
                labelRight -= shortcutSize.X + ShortcutGap * s;
            }
            var labelStyle = new TextStyle
            {
                Size = ActiveTheme.Typography.BodySize,
                Color = text,
            };
            var labelSize =
                MeasureText(item.Label, labelStyle);
            float labelWidth = MathF.Max(1f, labelRight - textX);
            var labelBand = new Vector2(labelWidth, rowHeightPx);
            // Clip only overflowing labels to avoid cutting off glyph descenders.
            if (labelSize.X > labelWidth)
                TextInBand(
                    new Vector2(textX, rowMin.Y),
                    labelBand,
                    item.Label,
                    labelStyle,
                    TextConstraint.Truncate(labelWidth),
                    besideIcon: true);
            else
                TextInBand(
                    new Vector2(textX, rowMin.Y),
                    labelBand,
                    item.Label,
                    labelStyle,
                    besideIcon: true);

            y += ActiveTheme.Controls.ListRowHeight * s;
        }

        return clicked;
    }

    internal static int AcceptSubmenuClick(
        int clicked,
        ContextMenuItem[] items) =>
        clicked >= 0 && clicked < items.Length && !items[clicked].Disabled
            ? clicked
            : -1;

    internal static int ConsumeSubmenuClick(
        ref int clicked,
        ContextMenuItem[]? items)
    {
        int result = items is null ? -1 : AcceptSubmenuClick(clicked, items);
        clicked = -1;
        return result;
    }

    internal static bool ShouldDismiss(
        bool outsidePressed,
        bool pointerWithinMenu,
        bool escapePressed) =>
        (outsidePressed && !pointerWithinMenu) || escapePressed;

    private static bool InRect(Vector2 point, Vector2 min, Vector2 size) =>
        point.X >= min.X && point.X < min.X + size.X
        && point.Y >= min.Y && point.Y < min.Y + size.Y;

    private static bool InSubmenuBridge(
        Vector2 point,
        Vector2 parentRowMin,
        Vector2 parentRowMax,
        Vector2 parentMenuMin,
        Vector2 parentMenuSize,
        Vector2 submenuMin,
        Vector2 submenuSize)
    {
        // Use the facing edges. A left-opening child must not turn its
        // parent's entire width into a bridge that steals row hover/clicks.
        bool opensLeft = submenuMin.X < parentMenuMin.X;
        float left = opensLeft ? submenuMin.X + submenuSize.X
            : parentMenuMin.X + parentMenuSize.X;
        float right = opensLeft ? parentMenuMin.X : submenuMin.X;
        float top = MathF.Min(parentRowMin.Y, submenuMin.Y);
        float bottom = MathF.Max(
            parentRowMax.Y,
            submenuMin.Y + submenuSize.Y);
        return point.X >= left && point.X <= right
            && point.Y >= top && point.Y < bottom;
    }
}
