using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using static Poser.UI.Widgets.ButtonWidgets;
using static Poser.UI.Widgets.FilterPillWidgets;
using static Poser.UI.Widgets.ScrollRegionWidgets;
using static Poser.UI.Widgets.SidebarPresentation;
using static Poser.UI.Widgets.TextWidgets;
using static Poser.UI.Widgets.Themes;
using static Poser.UI.Widgets.TreeRowWidgets;

namespace Poser.UI.Views;

/// <summary>
/// Draws the shell sidebar from a flattened structural cache. Live row state
/// is read from the current view model and expansion remains caller-owned.
/// </summary>
public sealed class ShellSidebar
{
    /// <summary>Gap between row actions.</summary>
    private const float ActionGap = 2f;

    private const string SearchId = "##shell-sidebar-search";
    private const string TreeId = "##shell-sidebar-tree";

    private readonly record struct Entry(
        ShellSidebarRow Row, string Id, uint Trunks, int Actions, float Top, float Height)
    {
        internal float Bottom => Top + Height;
    }

    private readonly List<Entry> _entries = new();
    private readonly List<int> _slots = new();
    private bool[] _kept = [];

    private readonly Action<ScrollRegionScope> _drawTree;
    private readonly Action<string> _setSearch;

    /// <summary>The current frame's view model.</summary>
    private AppShellViewModel _vm = null!;

    private bool _dirty = true;
    private ulong _revision;
    private string _filter = string.Empty;
    private float _totalHeight;
    private int _slotCount;

    /// <summary>The current tree-guide setting.</summary>
    private bool _hideGuides;

    public ShellSidebar()
    {
        // Reuse callbacks across frames.
        _drawTree = DrawTree;
        _setSearch = next => _vm.SidebarSearch = next;
    }

    /// <summary>Draws the search band and scrollable tree.</summary>
    public void Draw(AppShellViewModel vm, Vector2 origin, Vector2 size)
    {
        ArgumentNullException.ThrowIfNull(vm);
        _vm = vm;
        var theme = ActiveTheme;
        float scale = ImGuiHelpers.GlobalScale;
        float inset = theme.Page.Inset;
        float width = size.X / scale;

        float fieldWidth = MathF.Max(1f, width - 2f * inset);
        ImGui.SetCursorScreenPos(origin + new Vector2(inset, SidebarStyle.SearchTop) * scale);
        FilterPill(SearchId, vm.SidebarSearch, _setSearch, "Search",
            new ControlStyle
            {
                Width = UiWidth.Fixed(fieldWidth),
                Height = UiHeight.Fixed(SidebarStyle.SearchHeight),
            });

        if (_dirty || _revision != vm.SidebarRevision || _filter != vm.SidebarSearch)
            Rebuild(vm);

        _hideGuides = !vm.ShowTreeGuides;

        // Search remains fixed above the scrolling tree.
        float treeTop = SidebarStyle.SearchTop + SidebarStyle.SearchHeight + SidebarStyle.TreeTop;
        // Environment opens a workspace. It has no scene entity, context menu or drag target.
        bool environment = vm.EnvironmentOpen?.Invoke() == true;
        ImGui.SetCursorScreenPos(origin + new Vector2(inset, treeTop) * scale);
        var props = new TreeRowProps
        {
            Icon = TablerIcon.Sun,
            Selected = environment,
            Marked = environment,
            ShowSelectionStripe = true,
            TrailingInset = theme.Scrollbar.GutterWidth,
        };
        if (TreeRow("##scene-environment", "Environment", props, new ControlStyle
            {
                Width = UiWidth.Fixed(width - inset),
                Height = UiHeight.Fixed(SidebarStyle.RowHeight),
            }) == TreeRowAction.Selected)
            vm.OnEnvironment?.Invoke();
        treeTop += SidebarStyle.RowHeight;
        float treeHeight = MathF.Max(1f, size.Y / scale - treeTop);
        ImGui.SetCursorScreenPos(origin + new Vector2(0f, treeTop * scale));
        ScrollRegion(TreeId, width, treeHeight, _drawTree);
    }

    private void Rebuild(AppShellViewModel vm)
    {
        _dirty = false;
        _revision = vm.SidebarRevision;
        _filter = vm.SidebarSearch;
        var rows = vm.SidebarRows;
        string search = _filter.Trim();
        if (search.Length > 0) KeepMatches(rows, search);

        _entries.Clear();
        float y = 0f;
        for (int i = 0; i < rows.Count; i++)
        {
            if (search.Length > 0 && !_kept[i]) continue;
            var row = rows[i];
            int actions = row.ActorActions || row.CameraActions || row.GroupActions ? 4
                : row.LightActions ? (row.ColliderActions ? 4 : row.PauseAction || row.NightAction ? 3 : 2)
                : row.OverlayBones != null ? (row.DefaultBonePresetAction ? 2 : 1) : 0;
            float height = row.Depth == 0 ? SidebarStyle.RootHeight : SidebarStyle.RowHeight;
            _entries.Add(new(row, RowId(row), Trunks(row.TreeLines), actions, y, height));
            y += height;
        }

        _totalHeight = y;
        // Fold the tail into the final clipper slot.
        _slotCount = Math.Max(1, (int)(_totalHeight / SidebarStyle.RowHeight));
        _slots.Clear();
        int at = 0;
        for (int slot = 0; slot < _slotCount; slot++)
        {
            float top = slot * SidebarStyle.RowHeight;
            while (at + 1 < _entries.Count && _entries[at].Bottom <= top)
                at++;
            _slots.Add(at);
        }
    }

    private void KeepMatches(List<ShellSidebarRow> rows, string search)
    {
        if (_kept.Length < rows.Count) _kept = new bool[rows.Count];
        // Keep matching subtrees, then walk back up to include their parents.
        int inside = int.MaxValue;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.Depth <= inside) inside = int.MaxValue;
            if (inside == int.MaxValue && (row.Label.Contains(search, StringComparison.OrdinalIgnoreCase)
                || row.Tag is Domain.Identity.SelectionId { Bone: { } bone }
                    && bone.CanonicalName.Contains(search, StringComparison.OrdinalIgnoreCase)))
                inside = row.Depth;
            _kept[i] = inside != int.MaxValue;
        }
        int wanted = -1;
        for (int i = rows.Count - 1; i >= 0; i--)
            if (_kept[i] || rows[i].Depth <= wanted)
            {
                _kept[i] = true;
                wanted = rows[i].Depth - 1;
            }
    }

    /// <summary>Converts ancestor sibling flags to the painter's trunk mask.</summary>
    private static uint Trunks(bool[]? lines)
    {
        if (lines == null)
            return 0u;
        uint mask = 0u;
        int levels = Math.Min(lines.Length, 32);
        for (int level = 1; level < levels; level++)
            if (lines[level])
                mask |= 1u << level;
        return mask;
    }

    /// <summary>Returns a stable row identity.</summary>
    private static string RowId(ShellSidebarRow row)
    {
        string key = row.Key ?? row.Tag as string ?? row.Tag?.ToString() ?? row.Label;
        return key;
    }

    /// <summary>The row being dragged, and this frame's drop candidate.
    /// The candidate is re-derived every frame from the pointer; the drop
    /// commits on release, wherever the pointer stands.</summary>
    private ShellSidebarRow? _dragSource;
    private ShellSidebarRow? _dropTarget;
    private RowDropPosition _dropPosition;
    private bool _dropOnSelf;
    private bool _paintDropOnSelf;
    private int _dropLevel = -1;
    private ShellSidebarRow? _hoverRow;
    private double _hoverSince;
    private const double HoverExpandSeconds = 0.6;
    private ShellSidebarRow? _paintDropTarget;
    private RowDropPosition _paintDropPosition;

    private void DrawTree(ScrollRegionScope region)
    {
        var theme = ActiveTheme;
        float scale = ImGuiHelpers.GlobalScale;
        float inset = theme.Page.Inset;
        float gutter = theme.Scrollbar.GutterWidth;
        // Row fills extend beneath the gutter while content stops before it.
        float width = MathF.Max(1f, region.ContentWidth + gutter - inset);
        var origin = ImGui.GetCursorScreenPos() + new Vector2(inset * scale, 0f);

        // Each frame re-derives the candidate; Paint fills it back in for
        // whichever row the pointer crosses.
        _paintDropTarget = _dropTarget;
        _paintDropPosition = _dropPosition;
        _paintDropOnSelf = _dropOnSelf;
        _dropTarget = null;
        _dropPosition = RowDropPosition.Out;
        _dropOnSelf = false;
        _dropLevel = -1;

        var clipper = new ImGuiListClipper();
        clipper.Begin(_slotCount, SidebarStyle.RowHeight * scale);
        while (clipper.Step())
        {
            int first = _slots[Math.Clamp(clipper.DisplayStart, 0, _slotCount - 1)];
            float bottom = clipper.DisplayEnd >= _slotCount
                ? _totalHeight
                : clipper.DisplayEnd * SidebarStyle.RowHeight;
            for (int i = first; i < _entries.Count; i++)
            {
                var entry = _entries[i];
                if (entry.Top >= bottom)
                    break;
                Paint(in entry, origin, width, scale, theme);
            }
        }
        clipper.End();

        // The drag's ghost and its release, after every row painted.
        if (_dragSource is { } dragging)
        {
            // No row is the candidate: the drop lands at the END of the
            // root list, leaving any group — the caret at the tree's tail
            // says so instead of saying nothing.
            if (_paintDropTarget == null && !_paintDropOnSelf)
            {
                var tailDl = ImGui.GetWindowDrawList();
                float tailY = origin.Y + _totalHeight * scale;
                float x0 = origin.X + 6f * scale;
                float x1 = origin.X + (width - gutter) * scale;
                uint accent = ImGui.ColorConvertFloat4ToU32(theme.Accent);
                tailDl.AddRectFilled(
                    new Vector2(x0, tailY - 1f * scale),
                    new Vector2(x1, tailY + 1f * scale),
                    accent);
                float tri = 4f * scale;
                tailDl.AddTriangleFilled(
                    new Vector2(x0 - tri, tailY - tri),
                    new Vector2(x0 - tri, tailY + tri),
                    new Vector2(x0 + tri * 0.5f, tailY),
                    accent);
            }

            var mouse = ImGui.GetMousePos();
            var ghostStyle = new TextStyle
            {
                Size = ActiveTheme.Typography.LabelSize,
                Color = ActiveTheme.Text,
            };
            var text = _vm.DragGhostText?.Invoke(dragging) ?? dragging.Label;
            var size = MeasureText(text, ghostStyle);
            var pad = new Vector2(6f, 3f) * scale;
            var min = mouse + new Vector2(14f, 6f) * scale;
            ImGui.GetWindowDrawList().AddRectFilled(
                min, min + size + pad * 2f,
                ImGui.ColorConvertFloat4ToU32(
                    ActiveTheme.SurfaceRaised),
                ActiveTheme.Radii.Surface * scale);
            TextAt(min + pad, text, ghostStyle);

            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                _vm.DropLevel = _dropLevel;
                if (!_dropOnSelf && !_paintDropOnSelf)
                    _vm.OnRowDrop?.Invoke(dragging, _dropTarget, _dropPosition);
                _dragSource = null;
                _dropTarget = null;
                _hoverRow = null;
                _dirty = true;
            }
        }
        else if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)
            && ImGui.IsWindowHovered()
            && ImGui.GetMousePos().Y > origin.Y + _totalHeight * scale)
        {
            // A click on the open space below the last row DESELECTS —
            // the tree's own background is the "nothing" target.
            _vm.OnEmptyClick?.Invoke();
        }

        // The tail band preserves the exact scroll extent.
        ImGui.SetCursorScreenPos(
            origin + new Vector2(-inset * scale, (_totalHeight + SidebarStyle.TreeBottom) * scale));
        ImGui.Dummy(Vector2.Zero);
    }

    private void Paint(
        in Entry entry, Vector2 origin, float width, float scale, Theme theme)
    {
        var at = new Vector2(origin.X, origin.Y + entry.Top * scale);
        var row = entry.Row;

        // Containers accept an Into drop in their middle half and insertions
        // in their outer quarters. Other rows split into before/after halves.
        // The caller validates nesting and the requested depth.
        if (_dragSource is { } self && ReferenceEquals(self, row))
        {
            // Over the row being dragged: nothing to do, and no caret —
            // an empty target used to read as "to the end of the root".
            float selfHeight = entry.Height * scale;
            var selfMouse = ImGui.GetMousePos();
            if (selfMouse.X >= at.X && selfMouse.X < at.X + width * scale
                && selfMouse.Y >= at.Y && selfMouse.Y < at.Y + selfHeight)
                _dropOnSelf = true;
        }
        if (_dragSource is { } source && !ReferenceEquals(source, row))
        {
            float rowHeight = entry.Height * scale;
            var rectMin = at;
            var rectMax = at + new Vector2(width * scale, rowHeight);
            var mouse = ImGui.GetMousePos();
            if (mouse.X >= rectMin.X && mouse.X < rectMax.X
                && mouse.Y >= rectMin.Y && mouse.Y < rectMax.Y)
            {
                // A group goes into a group too (nesting); the handler
                // refuses what would nest too deep.
                bool canInto = row.DropContainer;
                // A container takes the middle HALF as "into"; the seams
                // are the outer quarters.
                float third = rowHeight / 4f;
                _dropTarget = row;
                // The level the pointer points at: the row's own, one
                // in per 20px to the right of its indent, one out per
                // 20px to the left.
                float indent = 20f * scale;
                float rowContentX = rectMin.X + 12f * scale + row.Depth * indent;
                _dropLevel = Math.Clamp(
                    row.Depth + (int)MathF.Floor((mouse.X - rowContentX) / indent),
                    0, row.Depth + 1);
                // A collapsed container held under the drag opens up.
                if (row.HasChildren && !row.Expanded)
                {
                    double now = ImGui.GetTime();
                    if (!ReferenceEquals(_hoverRow, row))
                    {
                        _hoverRow = row;
                        _hoverSince = now;
                    }
                    else if (now - _hoverSince > HoverExpandSeconds)
                    {
                        _hoverSince = double.MaxValue;
                        _vm.OnRowExpandToggled?.Invoke(row);
                    }
                }
                else
                {
                    _hoverRow = null;
                }
                _dropPosition = canInto
                    ? mouse.Y < rectMin.Y + third
                        ? RowDropPosition.Before
                        : mouse.Y > rectMax.Y - third
                            ? RowDropPosition.After
                            : RowDropPosition.Into
                    : mouse.Y < rectMin.Y + rowHeight / 2f
                        ? RowDropPosition.Before
                        : RowDropPosition.After;
            }
        }

        var props = new TreeRowProps
        {
            Icon = row.IconName == null ? row.Icon : null,
            IconName = row.IconName,
            // Nested groups omit marks unless the row forces one.
            HideIcon = row.Depth > 0 && !row.ForceIcon,
            Badge = string.IsNullOrEmpty(row.Count) ? null : row.Count,
            Depth = row.Depth,
            Trunks = entry.Trunks,
            IsLastChild = row.IsLastChild,
            // Guide visibility does not change row geometry.
            HideGuides = _hideGuides,
            Expander = row.HasChildren
                ? row.Expanded
                    ? SidebarExpander.Open
                    : SidebarExpander.Collapsed
                : SidebarExpander.None,
            ExpanderDisabled = row.ExpanderDisabled,
            Selected = row.Active,
            ShowSelectionStripe = true,
            TrailingInset = theme.Scrollbar.GutterWidth,
            ActionSlots = entry.Actions,
            Draggable = row.Draggable,
            // The row-fill highlight means INTO; an insert shows as the
            // caret line instead, and plain hover goes silent for the
            // drag's duration.
            DropTarget = ReferenceEquals(_paintDropTarget, row)
                && _paintDropPosition == RowDropPosition.Into,
            SuppressHover = _dragSource != null,
            // Highlight the icon of the game's target actor or live camera.
            Marked = row.ActorTargeted || row.CameraLive,
        };

        ImGui.SetCursorScreenPos(at);
        var action = TreeRow(
            entry.Id,
            row.Label,
            in props,
            out var actions,
            new ControlStyle { Width = UiWidth.Fixed(width), Height = UiHeight.Fixed(entry.Height) });
        if (entry.Actions > 0 && actions != default)
            PaintActions(row, entry.Id, actions, scale, theme);

        // The insert indicator: an accent line at the seam with a small
        // caret at its head, exactly where the drop will land.
        if (ReferenceEquals(_paintDropTarget, row)
            && _paintDropPosition is RowDropPosition.Before
                or RowDropPosition.After)
        {
            var dl = ImGui.GetWindowDrawList();
            float y = _paintDropPosition == RowDropPosition.Before
                ? at.Y
                : at.Y + entry.Height * scale;
            float x0 = at.X + (row.Depth * 20f + 6f) * scale;
            float x1 = at.X + (width - theme.Scrollbar.GutterWidth) * scale;
            uint accent = ImGui.ColorConvertFloat4ToU32(theme.Accent);
            dl.AddRectFilled(
                new Vector2(x0, y - 1f * scale),
                new Vector2(x1, y + 1f * scale),
                accent);
            float tri = 4f * scale;
            dl.AddTriangleFilled(
                new Vector2(x0 - tri, y - tri),
                new Vector2(x0 - tri, y + tri),
                new Vector2(x0 + tri * 0.5f, y),
                accent);
        }

        switch (action)
        {
            case TreeRowAction.Selected:
                // The release that ends a drag is the DROP, not a click.
                if (_dragSource == null)
                    _vm.OnRowClicked?.Invoke(row);
                break;
            case TreeRowAction.Drag:
                _dragSource ??= row;
                break;
            case TreeRowAction.Expander:
                _vm.OnRowExpandToggled?.Invoke(row);
                // The builder owns expansion; this only invalidates structure.
                _dirty = true;
                break;
            case TreeRowAction.Context:
                _vm.OnRowContextMenu?.Invoke(row);
                break;
        }
    }

    /// <summary>Draws and dispatches the row's live action strip.</summary>
    private void PaintActions(
        ShellSidebarRow row,
        string id,
        Vector2 origin,
        float scale,
        Theme theme)
    {
        float side = theme.Controls.SwitchHeight;
        float step = (side + ActionGap) * scale;
        var square = ControlStyle.Square(side);
        ImGui.PushID(id);
        try
        {
            if (row.ActorActions)
            {
                // The first action toggles the actor's world handle.
                bool handleShown = _vm.IsHandleShown?.Invoke(row) ?? true;
                ImGui.SetCursorScreenPos(origin);
                if (TemporaryIconToggle(
                        TablerIcon.ArrowsMove,
                        selected: false,
                        style: square,
                        help: handleShown ? "Hide handle" : "Show handle",
                        id: "##handle",
                        dimmed: !handleShown))
                    _vm.OnHandleToggle?.Invoke(row);

                // The crosshair marks the game's current target — accent
                // fill when this row IS it, the same voice the camera's
                // live mark speaks in.
                ImGui.SetCursorScreenPos(origin + new Vector2(step, 0f));
                if (TemporaryIconToggle(
                        TablerIcon.Crosshair,
                        selected: row.ActorTargeted,
                        style: square,
                        help: row.ActorTargeted ? "Targeted" : "Target",
                        id: "##target",
                        dimmed: !row.ActorTargeted))
                    _vm.OnActorTarget?.Invoke(row);

                // A faded eye means the actor is hidden.
                ImGui.SetCursorScreenPos(origin + new Vector2(step * 2f, 0f));
                if (TemporaryIconToggle(
                        TablerIcon.Eye,
                        selected: false,
                        style: square,
                        help: row.ActorVisible ? "Hide" : "Show",
                        id: "##visible",
                        dimmed: !row.ActorVisible))
                    _vm.OnActorVisibility?.Invoke(row);

                // The glyph reports the current animation state.
                ImGui.SetCursorScreenPos(origin + new Vector2(step * 3f, 0f));
                if (TemporaryIconToggle(
                        row.ActorPaused
                            ? TablerIcon.PlayerPause
                            : TablerIcon.PlayerPlay,
                        selected: false,
                        style: square,
                        help: row.ActorPaused ? "Play" : "Pause",
                        id: "##pause"))
                    _vm.OnActorPause?.Invoke(row);
                return;
            }

            // Entity rows expose handle and visibility actions.
            if (row.LightActions)
            {
                bool handleShown = _vm.IsHandleShown?.Invoke(row) ?? true;
                ImGui.SetCursorScreenPos(origin);
                if (TemporaryIconToggle(
                        TablerIcon.ArrowsMove,
                        selected: false,
                        style: square,
                        help: handleShown ? "Hide handle" : "Show handle",
                        id: "##handle",
                        dimmed: !handleShown))
                    _vm.OnHandleToggle?.Invoke(row);

                if (row.ColliderActions)
                {
                    ImGui.SetCursorScreenPos(origin + new Vector2(step, 0f));
                    if (TemporaryIconToggle(TablerIcon.Cube, selected: false, style: square,
                            help: row.CollisionEnabled ? "Disable collision" : "Enable collision",
                            id: "##collider-collision", dimmed: !row.CollisionEnabled))
                        _vm.OnColliderCollision?.Invoke(row);
                    ImGui.SetCursorScreenPos(origin + new Vector2(step * 3f, 0f));
                    if (TemporaryIconToggle(row.ColliderLocked ? TablerIcon.Lock : TablerIcon.LockOpen,
                            selected: false, style: square,
                            help: row.ColliderLocked ? "Unlock transform" : "Lock transform",
                            id: "##collider-lock", dimmed: !row.ColliderLocked))
                        _vm.OnColliderLock?.Invoke(row);
                }
                ImGui.SetCursorScreenPos(origin + new Vector2(step * (row.ColliderActions ? 2f : 1f), 0f));
                if (TemporaryIconToggle(
                        TablerIcon.Eye,
                        selected: false,
                        style: square,
                        help: row.LightOn ? "Hide" : "Show",
                        id: "##light-on",
                        dimmed: !row.LightOn))
                    _vm.OnLightVisibility?.Invoke(row);

                // Scenery's third seat is its night state: the moon
                // means the lamps are lit, the sun means daytime dressing.
                if (row.NightAction)
                {
                    ImGui.SetCursorScreenPos(
                        origin + new Vector2(step * 2f, 0f));
                    if (TemporaryIconToggle(
                            row.Night ? TablerIcon.Moon : TablerIcon.Sun,
                            selected: false,
                            style: square,
                            help: row.Night ? "Day" : "Night",
                            id: "##night-seat"))
                        _vm.OnRowNight?.Invoke(row);
                }

                // An effect's third seat is the actor row's own
                // play/pause glyph.
                if (row.PauseAction)
                {
                    ImGui.SetCursorScreenPos(
                        origin + new Vector2(step * 2f, 0f));
                    if (TemporaryIconToggle(
                            row.Paused
                                ? TablerIcon.PlayerPause
                                : TablerIcon.PlayerPlay,
                            selected: false,
                            style: square,
                            help: row.Paused ? "Play" : "Pause",
                            id: "##pause-seat"))
                        _vm.OnRowPause?.Invoke(row);
                }
                return;
            }

            // Groups lead with the same per-item world handle toggle.
            if (row.GroupActions)
            {
                bool handleShown = _vm.IsHandleShown?.Invoke(row) ?? true;
                ImGui.SetCursorScreenPos(origin);
                if (TemporaryIconToggle(
                        TablerIcon.ArrowsMove,
                        selected: false,
                        style: square,
                        help: handleShown ? "Hide handle" : "Show handle",
                        id: "##handle",
                        dimmed: !handleShown))
                    _vm.OnHandleToggle?.Invoke(row);

                ImGui.SetCursorScreenPos(origin + new Vector2(step, 0f));
                if (TemporaryIconToggle(
                        row.GroupLocked
                            ? TablerIcon.Lock
                            : TablerIcon.LockOpen,
                        selected: false,
                        style: square,
                        help: row.GroupLocked ? "Unlock" : "Lock",
                        id: "##group-lock",
                        dimmed: !row.GroupLocked))
                    _vm.OnGroupLock?.Invoke(row);

                // The group's gates: closed hides or pauses everything
                // beneath; open gives each member its own flag back.
                ImGui.SetCursorScreenPos(origin + new Vector2(step * 2f, 0f));
                if (TemporaryIconToggle(
                        row.GroupHidden ? TablerIcon.EyeOff : TablerIcon.Eye,
                        selected: false,
                        style: square,
                        help: row.GroupHidden ? "Show" : "Hide",
                        id: "##group-visible",
                        dimmed: row.GroupHidden))
                    _vm.OnGroupVisibility?.Invoke(row);

                ImGui.SetCursorScreenPos(origin + new Vector2(step * 3f, 0f));
                if (TemporaryIconToggle(
                        row.GroupPaused ? TablerIcon.PlayerPause : TablerIcon.PlayerPlay,
                        selected: false,
                        style: square,
                        help: row.GroupPaused ? "Play" : "Pause",
                        id: "##group-play",
                        dimmed: row.GroupPaused))
                    _vm.OnGroupPause?.Invoke(row);
                return;
            }

            if (row.CameraActions)
            {
                // The recenter seat leads — Brio's Bullseye: retarget this
                // camera's tracking onto the SELECTED actor.
                ImGui.SetCursorScreenPos(origin);
                if (TemporaryIconToggle(
                        TablerIcon.Crosshair,
                        selected: false,
                        style: square,
                        help: "Recenter",
                        id: "##camera-recenter",
                        dimmed: !row.CameraCanRecenter))
                    _vm.OnCameraRecenter?.Invoke(row);

                ImGui.SetCursorScreenPos(origin + new Vector2(step, 0f));
                if (TemporaryIconToggle(
                        TablerIcon.Video,
                        selected: row.CameraLive,
                        style: square,
                        help: row.CameraLive ? "Main camera" : "Look through",
                        id: "##camera-live",
                        dimmed: !row.CameraLive))
                    _vm.OnCameraLive?.Invoke(row);

                // The kind letter sits BETWEEN the seats — M main, F free,
                // C camera. A marker, not a control: it explains the row,
                // takes no click, and replaced the Default badge.
                if (row.CameraMark.Length > 0)
                {
                    var markStyle = new TextStyle
                    {
                        Size = theme.Typography.LabelSize,
                        Color = theme.TextMuted,
                    };
                    var markSize = MeasureText(
                        row.CameraMark, markStyle);
                    TextAt(
                        origin + new Vector2(
                            step * 2f + (side * scale - markSize.X) * 0.5f,
                            (side * scale - markSize.Y) * 0.5f),
                        row.CameraMark,
                        markStyle);
                }

                ImGui.SetCursorScreenPos(origin + new Vector2(step * 3f, 0f));
                if (TemporaryIconToggle(
                        row.CameraLocked
                            ? TablerIcon.Lock
                            : TablerIcon.LockOpen,
                        selected: false,
                        style: square,
                        help: row.CameraLocked ? "Unlock" : "Lock",
                        id: "##camera-lock",
                        dimmed: !row.CameraLocked))
                    _vm.OnCameraLock?.Invoke(row);
                return;
            }

            if (row.OverlayBones is not { } bones)
                return;
            // A filled pupil marks visible descendants on the inactive eye.
            int state = _vm.OverlayVisibilityOf?.Invoke(bones) ?? 2;
            ImGui.SetCursorScreenPos(origin);
            if (row.DefaultBonePresetAction)
            {
                bool canApply = _vm.CanApplyDefaultBonePresets?.Invoke(bones) ?? false;
                if (IconButton(TablerIcon.Wand, style: square,
                        disabled: !canApply,
                        help: canApply ? "Apply default bone presets" : "Choose matching default bone presets in Settings → Skeleton",
                        id: "##default-bone-presets"))
                    _vm.OnDefaultBonePresets?.Invoke(row);
                ImGui.SetCursorScreenPos(origin + new Vector2(step, 0f));
            }
            string help = state switch
            {
                0 => "Show bones",
                1 => "Show all bones",
                _ => "Hide bones",
            };
            bool changed = state == 1
                ? SidebarMixedVisibilityToggle(
                    style: square,
                    help: state == 1 ? "Hide shown bones" : help,
                    id: "##overlay")
                : TemporaryIconToggle(
                    TablerIcon.Eye,
                    selected: false,
                    style: square,
                    help: help,
                    id: "##overlay",
                    dimmed: state == 0);
            if (changed)
                _vm.OnOverlayVisibility?.Invoke(row);
        }
        finally
        {
            ImGui.PopID();
        }
    }
}
