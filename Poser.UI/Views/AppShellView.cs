using Poser.Application.Input;
using Poser.Documents.Config;
using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Poser.UI.Widgets;
using static Poser.UI.Widgets.ActionBarWidgets;
using static Poser.UI.Widgets.ButtonWidgets;
using static Poser.UI.Widgets.PageForm;
using static Poser.UI.Widgets.ScrollRegionWidgets;
using static Poser.UI.Widgets.SegmentedControlWidgets;
using static Poser.UI.Widgets.TablerIconWidgets;
using static Poser.UI.Widgets.TextWidgets;
using static Poser.UI.Widgets.Themes;
using static Poser.UI.Widgets.WindowMovement;

namespace Poser.UI.Views;

/// <summary>Where a dragged row lands relative to its target.</summary>
public enum RowDropPosition
{
    /// <summary>Into the target group, appended.</summary>
    Into,
    /// <summary>Before the target row, inside its group.</summary>
    Before,
    /// <summary>After the target row, inside its group.</summary>
    After,
    /// <summary>Open space: the dragged rows leave their group.</summary>
    Out,
}

public sealed class ShellSidebarRow
{
    public string Label = "";
    /// <summary>Whether the row can be dragged (entities and group
    /// heads; never bones or categories).</summary>
    public bool Draggable;
    /// <summary>Whether a drag can drop INTO this row — group heads
    /// only. An actor's disclosure is not a container: nothing else
    /// may highlight as one.</summary>
    public bool DropContainer;
    /// <summary>Whether the row lives inside a named group's subtree —
    /// the head-vs-members highlight rule reads it.</summary>
    public bool GroupMember;
    /// <summary>Group-head rows: the lock action seat.</summary>
    public bool GroupActions;
    public bool GroupLocked;
    /// <summary>A group row's gates: closed hides / pauses everything beneath.</summary>
    public bool GroupHidden;
    public bool GroupPaused;
    /// <summary>Camera rows: the kind letter between the live and lock
    /// seats — M main, F free, C camera. A marker, not a control.</summary>
    public string CameraMark = "";
    /// <summary>Camera rows: whether the recenter-on-tracked-actor seat
    /// has anything to do right now.</summary>
    public bool CameraCanRecenter;
    public string Count = "";
    public TablerIcon Icon = TablerIcon.User;
    /// <summary>Named custom icon (PoserIconSources) — wins over Icon when set.</summary>
    public string? IconName;
    /// <summary>Nested rows normally draw no mark, because their guide column
    /// already spans the same distance the root's icon cell does. A nested row
    /// that is a thing rather than a grouping (the gaze anchor under an actor)
    /// opts the mark back in.</summary>
    public bool ForceIcon;
    public int Depth;              // 0 root, 1+ nested (20px indent per level)
    public bool HasChildren;
    /// <summary>Disclosure affordance shown but faded and inert — the row's
    /// children are temporarily unavailable (e.g. skeleton not yet resolved).
    /// The affordance is never erased once a row can disclose children.</summary>
    public bool ExpanderDisabled;
    /// <summary>Chevron key for this row.</summary>
    public string? ExpandKey;
    /// <summary>A whole skeleton/weapon-slot menu, independent of left-click selection.</summary>
    public Domain.Identity.SkeletonId? SkeletonContext;
    public bool DefaultBonePresetAction => SkeletonContext?.Slot == Domain.Identity.PoseSlot.Character;
    /// <summary>Key for this row's hidden bones.</summary>
    public string? OverlayMemoryKey;
    public bool Expanded;
    public bool Active;
    public object? Tag;
    /// <summary>The row's identity when its tag is not unique: a bone also
    /// listed under the category header that selects it.</summary>
    public string? Key;
    /// <summary>Bones selected when this group row is clicked.</summary>
    public IReadOnlyList<Domain.Identity.BoneId>? SelectionBones;
    public bool ActorActions;
    public bool ActorVisible = true;
    public bool ActorPaused;
    /// <summary>The game's current target: its crosshair stands at full
    /// opacity, every other actor's fades — the live camera's treatment.
    /// </summary>
    public bool ActorTargeted;
    /// <summary>A light row's action slot: one eye, the same affordance an
    /// actor row wears, switching the light off without losing a setting.
    /// </summary>
    public bool LightActions;
    public bool LightOn = true;
    public bool ColliderActions;
    public bool CollisionEnabled;
    public bool ColliderLocked;

    /// <summary>Shows the optional play/pause action for this row.</summary>
    public bool PauseAction;
    public bool Paused;
    /// <summary>Scenery rows: the sun/moon seat over the object's night state.</summary>
    public bool NightAction;
    public bool Night;
    /// <summary>A camera row exposes its live and edit-lock states.</summary>
    public bool CameraActions;
    public bool CameraLive;
    public bool CameraLocked;

    public IReadOnlyList<Domain.Identity.BoneId>? OverlayBones;

    /// <summary>Last child of its parent → curved-L branch instead of T.</summary>
    public bool IsLastChild;
    /// <summary>Per ancestor depth: does a sibling line continue at that level?</summary>
    public bool[]? TreeLines;
}

/// <summary>One category in the World markers menu on the Scene sidebar.</summary>
public sealed class ShellWorldClass
{
    public TablerIcon Icon = TablerIcon.Circle;
    public bool On;
    public string ShowHelp = "";
    public string HideHelp = "";
    public string Label = "";
}

public sealed class AppShellViewModel
{
    /// <summary>The shell's retained draw state for this model. It rides the
    /// model rather than the view, so a split part draws with the same state
    /// it has inside the shell.</summary>
    internal readonly AppShellView.RetainedState Retained = new();

    public bool ShowTreeGuides = true;
    public string UndoShortcut = "";
    public string RedoShortcut = "";
    public bool GPoseActive = true;

    public readonly List<ShellSidebarRow> SidebarRows = new();
    public string SidebarSearch = "";
    public string StatusLeft = "2 actors";
    public string StatusRight = "142 bones · 60 fps";
    public string BranchLabel = "";

    /// <summary>The world-adoption classes, in the source's own order. Retained
    /// by the binder and restated in place, never rebuilt per frame.</summary>
    public List<ShellWorldClass> WorldClasses = new();


    public int GizmoOperation;        // 0 translate, 1 rotate, 2 scale, 3 universal
    public int GizmoSpace;            // 0 local, 1 world
    public int RotationPivot;         // 0 self, 1 parent
    public bool RotationPivotEnabled;
    public bool RotationPivotParentAvailable;
    public int SymmetryMode;          // 0 off, 1 link, 2 mirror
    /// <summary>Whether animation is enabled for the current actor.</summary>
    public bool AnimationOn;
    public bool AnimationAvailable;

    /// <summary>Physics has no availability twin: the freeze is one
    /// process-global patch, so its switch is live under every selection and
    /// under none.</summary>
    public bool PhysicsOn;

    public bool CanUndo = true;
    public bool CanRedo;

    /// <summary>Descriptions for the pending undo and redo actions.</summary>
    public string? UndoDescription;
    public string? RedoDescription;
    public bool ShowSpawn;
    public bool ShowProject;

    /// <summary>Changes when the composer replaces rows, including equal-sized search results.</summary>
    internal ulong SidebarRevision;

    public Action? OnLibrary;

    /// <summary>Inspector rail: drawn when set — 280px right column,
    /// continuous surface from the titlebar's tb-right cell to the window bottom.</summary>
    internal readonly InspectorGlass InspectorGlass = new();
    public Action<Vector2, Vector2>? DrawRail;  // (origin, size)

    public bool CanPopOut;
    public string InspectorSubject = "";

    public Action<int>? OnGizmoOperation;
    public Action<int>? OnGizmoSpace;
    public Action<int>? OnRotationPivot;
    public Action<int>? OnSymmetry;
    public Action<bool>? OnAnimation;
    public Action<bool>? OnPhysics;
    public Action? OnUndo, OnRedo, OnSettings, OnHideUi, OnProject, OnPopOut;
    public string OwnerId = "poser-main-shell";
    public Dictionary<string, bool>? SectionDisclosure;
    /// <summary>
    /// Button-opened surfaces use the button seat; context menus use the
    /// pointer because they have no button seat.
    /// </summary>
    public Action<Vector2>? OnBurger;
    public bool ShowLimbHandles;
    public Func<ActionContext?>? Tools;
    public Action<string>? OnTool;
    public Action? OnSearch;
    public Action? OnEnvironment;
    public Func<bool>? EnvironmentOpen;
    public Action? OnShowScene;
    public Action? OnShowInspector;
    public Func<ContextMenuItem[]>? OpenWindowChoices;

    /// <summary>The titlebar plus, anchored under itself exactly as
    /// <see cref="OnBurger"/> is.</summary>
    public Action<Vector2>? OnSpawn;
    public Action<ShellSidebarRow>? OnRowClicked;

    /// <summary>A drag released: <c>dragged</c> lands relative to
    /// <c>target</c> (null target = open space, which un-groups).</summary>
    public Action<ShellSidebarRow, ShellSidebarRow?, RowDropPosition>? OnRowDrop;
    /// <summary>The tree level the pointer sat at when the drop landed
    /// (0 = root), read by the drop handler: dragging out to the left of a
    /// group's last row climbs out of it, dragging right under a group
    /// head goes into it. -1 when no row was under the pointer.</summary>
    public int DropLevel = -1;

    /// <summary>A click on the tree's open space below the last row — the
    /// "nothing" target: the shell clears the selection.</summary>
    public Action? OnEmptyClick;

    /// <summary>The drag ghost's text for a row — "N selected" when the
    /// dragged row carries the whole selection with it.</summary>
    public Func<ShellSidebarRow, string>? DragGhostText;
    public Action<ShellSidebarRow>? OnRowContextMenu;
    public Action<ShellSidebarRow>? OnRowExpandToggled;
    public Action<ShellSidebarRow>? OnGroupLock;
    public Action<ShellSidebarRow>? OnGroupVisibility;
    public Action<ShellSidebarRow>? OnGroupPause;
    public Action<ShellSidebarRow>? OnCameraRecenter;
    public Action<ShellSidebarRow>? OnActorTarget;
    public Action<ShellSidebarRow>? OnActorVisibility;
    public Action<ShellSidebarRow>? OnActorPause;
    public Action<ShellSidebarRow>? OnLightVisibility;
    public Action<ShellSidebarRow>? OnColliderCollision;
    public Action<ShellSidebarRow>? OnColliderLock;
    public Action<ShellSidebarRow>? OnRowPause;
    public Action<ShellSidebarRow>? OnRowNight;
    public Action<ShellSidebarRow>? OnCameraLive;
    public Action<ShellSidebarRow>? OnCameraLock;
    public Action<ShellSidebarRow>? OnOverlayVisibility;
    public Action<ShellSidebarRow>? OnDefaultBonePresets;
    public Func<IReadOnlyList<Domain.Identity.BoneId>, bool>? CanApplyDefaultBonePresets;
    /// <summary>Toggle the marker category at this index in WorldClasses.</summary>
    public Action<int>? OnWorldClassToggle;
    /// <summary>Returns overlay visibility as none, partial, or all.</summary>
    public Func<IReadOnlyList<Domain.Identity.BoneId>, int>?
        OverlayVisibilityOf;
    /// <summary>The world manip-handle toggle every entity row carries; the
    /// handle state is read live, like the overlay eyes.</summary>
    public Action<ShellSidebarRow>? OnHandleToggle;
    public Func<ShellSidebarRow, bool>? IsHandleShown;
    // Hoisted once per model (the PoseLibraryView convention): window chrome
    // must not allocate a closure each frame. Each delegate below captures
    // nothing but this model. AppShellView assigns them on first draw.
    internal Action<int>? GizmoOperationChosen;
    internal Action<int>? GizmoSpaceChosen;
    internal Action<int>? RotationPivotChosen;
    internal Func<int, bool>? RotationPivotDisabled;
    internal Action<int>? SymmetryChosen;
}

/// <summary>
/// Draws the window frame, toolbar, scene controls and Inspector. The
/// <see cref="ShellSidebar"/> draws the search field and scene tree.
/// </summary>
public static class AppShellView
{
    private static readonly TablerIcon[] ToolIcons =
        [TablerIcon.ArrowsMove, TablerIcon.Rotate, TablerIcon.ArrowsDiagonal, TablerIcon.ArrowsMaximize];
    private static readonly string[] SearchLabel = ["Actions"];
    private static readonly string[] WindowLabel = ["Windows"];
    private static readonly TablerIcon[] WindowIcon = [TablerIcon.ChevronDown];


    private static readonly string[] GizmoTools = ["Move", "Rotate", "Scale", "Omni"];
    private static readonly string[] SpaceItems = ["Local", "World"];
    private static readonly string[] PivotItems = ["Self", "Parent"];
    private static readonly string[] SymmetryItems = ["Off", "Link", "Mirror"];

    /// <summary>One shell model's retained draw state; see
    /// <see cref="AppShellViewModel.Retained"/>.</summary>
    internal sealed class RetainedState
    {
        /// <summary>The one sidebar, retained: its flat cache is what makes a
        /// warm frame cost the visible band instead of the whole tree.</summary>
        internal readonly ShellSidebar Sidebar = new();

        // Composing a keybind into a sentence is a string per frame, so the
        // four sentences are minted only when the binding itself changes.
        internal string UndoShortcut = string.Empty;
        internal string RedoShortcut = string.Empty;
        internal string UndoHelp = string.Empty;
        internal string UndoEmptyHelp = string.Empty;
        internal string RedoHelp = string.Empty;
        internal string RedoEmptyHelp = string.Empty;

        /// <summary>The burger's press, reported by a hoisted callback and
        /// consumed inside the same seat.</summary>
        internal bool BurgerPressed;
        internal readonly Action PressBurger;

        /// <summary>The titlebar plus's press, read back the same way and for
        /// the same reason: the seat's anchor is a local, and a rendered titlebar
        /// frame must not allocate a closure to carry it.</summary>
        internal bool SpawnPressed;
        internal readonly Action PressSpawn;

        internal RetainedState()
        {
            PressBurger = () => BurgerPressed = true;
            PressSpawn = () => SpawnPressed = true;
        }
    }

    private static Vector4 BorderSecondary =>
        ActiveTheme.FormSeparator;

    public static float RailWidth => ActiveTheme.Shell.RailWidth;
    public const float MinimumWorkspaceWidth = 828f;
    public static float MinimumPropertiesWidth => MinimumWorkspaceWidth
        - ActiveTheme.Shell.SidebarDefaultWidth;

    /// <summary>Hoists the model-forwarding callbacks once per model, per the
    /// codebase's own idiom (PoseLibraryView, SpawnBrowserView, ShellSidebar):
    /// a rendered chrome frame must not allocate a closure. Each delegate captures nothing
    /// but the model and reads its state at invoke time.</summary>
    private static void EnsureHoisted(AppShellViewModel vm)
    {
        vm.GizmoOperationChosen ??= index => vm.OnGizmoOperation?.Invoke(index);
        vm.GizmoSpaceChosen ??= index => vm.OnGizmoSpace?.Invoke(index);
        vm.RotationPivotChosen ??= index => vm.OnRotationPivot?.Invoke(index);
        vm.RotationPivotDisabled ??= index => !vm.RotationPivotEnabled
            || (index == 1 && !vm.RotationPivotParentAvailable);
        vm.SymmetryChosen ??= index => vm.OnSymmetry?.Invoke(index);
    }

    internal static void DrawSceneHeading(AppShellViewModel vm, WindowFrameRect bar, bool folded)
    {
        var theme = ActiveTheme;
        float s = ImGuiHelpers.GlobalScale;
        float side = theme.Controls.ShellIconAction;
        var min = bar.Min;
        float height = bar.Size.Y;
        var separator = new Vector2(bar.Max.X, min.Y + height * 0.25f);
        ImGui.GetWindowDrawList().AddRectFilled(separator, separator + new Vector2(s, height * 0.5f),
            U32(theme.FormSeparator));
        var add = new Vector2(bar.Max.X - (theme.Page.ActionGap + side) * s, min.Y + (height - side * s) * 0.5f);
        float width = SurfaceTitle(min, new Vector2(add.X - min.X, height), "Scene");
        var titleEnd = min + new Vector2(width, height);
        if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(min, titleEnd))
        {
            string status = $"{vm.StatusLeft}   {vm.StatusRight}";
            if (vm.BranchLabel.Length > 0) status += "\n" + vm.BranchLabel;
            HoverHelp.Explain("scene-status", min, titleEnd, status);
        }
        ImGui.SetCursorScreenPos(add);
        if (IconButton(TablerIcon.Plus, style: ControlStyle.Square(side),
                help: "Add an actor or object to the scene", id: "##sidebar-spawn"))
            vm.OnSpawn?.Invoke(add + new Vector2(0, side * s));

        float edge = add.X - theme.Spacing.Two * s;
        float physicsWidth = SwitchWidth("Physics", s);
        if (!folded && edge - physicsWidth > titleEnd.X + theme.Page.ActionGap * s)
        {
            ActionBar("scene-physics", new Vector2(edge - physicsWidth, min.Y),
                new Vector2(physicsWidth, height), static _ => { },
                right => right.Switch("Physics", vm.PhysicsOn, vm.OnPhysics!, "Toggle physics for the whole scene"),
                ActionBarSeparator.None);
        }
        if (folded && vm.OnLibrary is { } openLibrary)
        {
            NamedIconAt(new Vector2(edge - side * s, add.Y), "layout-grid", side,
                openLibrary, "##sidebar-library", "Open the library");
        }
    }

    /// <summary>The actor name fits between the Inspector title and the window buttons.</summary>
    internal static void DrawInspectorTitle(AppShellViewModel vm, Vector2 origin, float width, float height)
    {
        var theme = ActiveTheme;
        float s = ImGuiHelpers.GlobalScale;
        float offset = SurfaceTitle(origin, new Vector2(width, height), "Inspector") + theme.Page.Inset * s;
        float remaining = width - offset - theme.Page.Inset * s;
        if (vm.InspectorSubject.Length == 0 || remaining <= 0f) return;
        var line = origin + new Vector2(offset, height * 0.25f);
        ImGui.GetWindowDrawList().AddRectFilled(line, line + new Vector2(s, height * 0.5f),
            U32(theme.FormSeparator));
        TextInBand(origin + new Vector2(width - remaining, 0), new Vector2(remaining, height),
            vm.InspectorSubject, new TextStyle { Size = theme.Typography.LabelSize, Color = theme.TextMuted },
            TextConstraint.Truncate(remaining));
    }

    /// <summary>Draws the Inspector controls in a detached window or the main viewport.</summary>
    internal static void DrawRailContent(
        AppShellViewModel vm, Vector2 min, Vector2 max)
    {
        using var disclosure = UseSectionDisclosure(vm.SectionDisclosure);
        InspectorLayout.Draw(min, max, vm.InspectorGlass, vm.DrawRail!);
    }

    /// <summary>Search and Library stay in place while the scene tree scrolls.</summary>
    internal static void DrawSidebarContent(AppShellViewModel vm, Vector2 min, Vector2 max)
    {
        float s = ImGuiHelpers.GlobalScale;
        float inset = ActiveTheme.Page.Inset;
        var dl = ImGui.GetWindowDrawList();
        var theme = ActiveTheme;
        float height = SidebarStyle.LibraryHeight;
        float gap = theme.Page.ActionGap;
        float top = max.Y - (height + theme.Controls.WorkspaceHeight + 3f * gap) * s;
        vm.Retained.Sidebar.Draw(vm, min, new Vector2(max.X - min.X, top - min.Y));
        dl.AddRectFilled(new Vector2(min.X, top), new Vector2(max.X, top + s), U32(BorderSecondary));

        float x = min.X + inset * s;
        float y = top + gap * s;
        float side = theme.Controls.WorkspaceHeight;
        const string menu = "##scene-world-markers";
        int active = 0;
        foreach (var category in vm.WorldClasses)
            if (category.On) active++;
        string label = active == 0 ? "World markers" : $"World markers ({active})";
        float buttonWidth = MeasureButton("World markers (4)", ControlStyle.Workspace).X / s
            + theme.Controls.SmallIconSize + gap;
        if (vm.BranchLabel.Length == 0) buttonWidth = (max.X - min.X) / s - 2f * inset;
        ImGui.SetCursorScreenPos(new Vector2(x, y));
        bool pressed = IconTextButton("##marker-toggle", active == 0 ? "eye-off" : "eye", label,
            new Vector2(buttonWidth, side), null, "Choose which objects to mark in the game view.");
        if (pressed || FloatingMenu.IsOpen(menu))
        {
            var items = new ContextMenuItem[vm.WorldClasses.Count];
            for (int i = 0; i < items.Length; i++)
            {
                var category = vm.WorldClasses[i];
                items[i] = new ContextMenuItem(category.Label, category.Icon,
                    shortcut: category.On ? "On" : "Off", keepOpen: true,
                    help: category.On ? category.HideHelp : category.ShowHelp);
            }
            if (pressed)
                FloatingMenu.Open(menu, new Vector2(x, y + side * s), items, FloatingMenu.MeasureWidth(items));
            else FloatingMenu.Refresh(menu, items);
            int clicked = FloatingMenu.Draw(menu);
            if (clicked >= 0) vm.OnWorldClassToggle?.Invoke(clicked);
        }
        x += buttonWidth * s;
        float remaining = max.X - inset * s - x - gap * s;
        if (remaining > 0 && vm.BranchLabel.Length > 0)
            TextInBand(new Vector2(x + gap * s, y), new Vector2(remaining, side * s),
                vm.BranchLabel, new TextStyle { Size = theme.Typography.CaptionSize, Color = theme.TextMuted },
                TextConstraint.Truncate(remaining));

        float width = ((max.X - min.X) / s - 2f * inset - gap) * 0.5f;
        var at = new Vector2(min.X + inset * s, y + (side + gap) * s);
        if (vm.OnLibrary is { } openLibrary)
        {
            ImGui.SetCursorScreenPos(at);
            IconTextButton("##sidebar-library", "layout-grid", "Library",
                new Vector2(width, height), openLibrary, "Open the library");
        }
        if (vm.OnSettings is { } openSettings)
        {
            ImGui.SetCursorScreenPos(at + new Vector2((width + gap) * s, 0));
            IconTextButton("##sidebar-settings", "settings", "Settings",
                new Vector2(width, height), openSettings, "Open Poser settings");
        }
    }

    private static void IconAt(
        Vector2 position,
        TablerIcon icon,
        float side,
        Action? onClick,
        string id,
        bool disabled = false,
        bool flipX = false,
        string? help = null)
    {
        ImGui.SetCursorScreenPos(position);
        IconButton(
            icon, onClick, ControlStyle.Square(side), disabled, help, id, flipX);
    }

    private static void NamedIconAt(
        Vector2 position,
        string icon,
        float side,
        Action? onClick,
        string id,
        string? help = null)
    {
        ImGui.SetCursorScreenPos(position);
        IconButton(
            icon, onClick, ControlStyle.Square(side), help: help, id: id);
    }

    private static uint U32(Vector4 color) =>
        ImGui.ColorConvertFloat4ToU32(ColorEx.ApplyAlpha(color));

    private static void SyncKeybindHelp(AppShellViewModel vm)
    {
        string undo = vm.UndoShortcut;
        if (!string.Equals(undo, vm.Retained.UndoShortcut, StringComparison.Ordinal))
        {
            vm.Retained.UndoShortcut = undo;
            vm.Retained.UndoHelp = $"Undo the last move, rotation or scale · {undo}";
            vm.Retained.UndoEmptyHelp = $"Nothing to undo · {undo}";
        }

        string redo = vm.RedoShortcut;
        if (!string.Equals(redo, vm.Retained.RedoShortcut, StringComparison.Ordinal))
        {
            vm.Retained.RedoShortcut = redo;
            vm.Retained.RedoHelp = $"Reapply the change you undid · {redo}";
            vm.Retained.RedoEmptyHelp = $"Nothing to redo · {redo}";
        }
    }

    /// <summary>
    /// The tooltip for one history button. The generic line is the fallback,
    /// not the answer: when the stack knows what its top entry is, the button
    /// says so, because "the last move, rotation or scale" is simply untrue of
    /// a pose import or a spawn.
    ///
    /// <para>Descriptions are authored as sentence openers ("Transform 2
    /// bones", "Mirror edits"), so the leading capital is dropped to let them
    /// sit inside the verb rather than after it.</para>
    /// </summary>
    private static string HistoryHelp(
        bool available,
        string? description,
        string verb,
        string shortcut,
        string generic,
        string empty)
    {
        if (!available)
            return empty;
        if (string.IsNullOrWhiteSpace(description))
            return generic;
        string named = char.IsUpper(description[0])
            ? char.ToLowerInvariant(description[0]) + description[1..]
            : description;
        return $"{verb} {named} · {shortcut}";
    }

    /// <summary>Cancels an in-progress numeric axis edit, for example when selection changes.</summary>
    public static void CancelAxisEdit()
    {
        AxisWellWidgets.CancelAxisEdit();
    }

    // ── the split shell's standalone parts ───────────────────────────────
    // Each part draws with the same retained state and ids it has inside the
    // shell — the sidebar cache, the segment motion channels, the keybind
    // help — so splitting a part moves it without resetting it. Exactly one
    // host draws a part per frame; the split flags are that gate.

    private static readonly Dictionary<string, string> ToolHelp = System.Linq.Enumerable.ToDictionary(
        KeybindRegistry.Commands, item => item.Id, item => item.Id + "\n" + item.Help);

    private static readonly (string Label, string[] Actions)[] ToolGroups =
    [
        ("Camera", [KeybindRegistry.Dolly, KeybindRegistry.Portrait, KeybindRegistry.Center]),
        ("Actor", [KeybindRegistry.Playback, KeybindRegistry.GeneratePhysics]),
        ("IK", [KeybindRegistry.IkHandles, KeybindRegistry.Plant, KeybindRegistry.EnableIk, KeybindRegistry.BakeIk]),
        ("Light", [KeybindRegistry.Light, KeybindRegistry.Shadows, KeybindRegistry.Reflections]),
        ("Scene", [KeybindRegistry.Physics]),
    ];

    /// <summary>Measure and draw the same groups, wrapping whole groups to the next line.</summary>
    internal static Vector2 Toolbar(AppShellViewModel vm, bool compact, Vector2? origin = null)
    {
        EnsureHoisted(vm);
        var theme = ActiveTheme;
        float s = ImGuiHelpers.GlobalScale;
        float inset = theme.Floating.HeaderInset * s;
        float gap = theme.Spacing.Eight * s;
        float row = theme.Floating.BarHeight * s;
        float side = theme.Controls.ShellIconAction;
        float step = (side + theme.Spacing.Two) * s;
        float limit = ImGui.GetMainViewport().WorkSize.X - 2f * inset;
        float left = 0, top = 0, widest = 0;
        var start = origin.GetValueOrDefault() + new Vector2(inset, 0);
        bool draw = origin.HasValue;
        Vector2 Place(float width)
        {
            if (left > 0 && left + gap + width > limit)
            {
                left = 0;
                top += row;
            }
            if (left > 0)
            {
                left += gap;
                var line = start + new Vector2(left - gap / 2f, top + theme.Spacing.Four * s);
                if (draw) ImGui.GetWindowDrawList().AddRectFilled(line,
                    line + new Vector2(s, row - 2f * theme.Spacing.Four * s), U32(theme.FormSeparator));
            }
            var at = start + new Vector2(left, top);
            left += width;
            widest = MathF.Max(widest, left);
            return at;
        }

        void Segments(string id, string[] labels, int selected, Action<int> choose,
            TablerIcon[]? icons = null, Func<int, bool>? itemDisabled = null, Func<int, string?>? itemHelp = null)
        {
            float width = ToolbarGroup(id, labels, null, selected, choose, icons);
            var at = Place(width) + new Vector2(0, (row - theme.Controls.WorkspaceHeight * s) / 2f);
            if (draw) ToolbarGroup(id, labels, at, selected, choose, icons, itemDisabled, itemHelp);
        }

        float brand = MeasureText("Poser", SurfaceTitleStyle).X;
        var grip = Place(brand + gap);
        if (draw)
        {
            SyncKeybindHelp(vm);
            for (int i = 0; i < 6; i++)
                ImGui.GetWindowDrawList().AddCircleFilled(grip + new Vector2(i % 2 * theme.Spacing.Two * s,
                    row / 2f + (i / 2 - 1) * theme.Spacing.Two * s), s, U32(theme.TextMuted));
            SurfaceTitle(grip + new Vector2(gap, 0), new Vector2(brand, row), "Poser");
            if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(grip, grip + new Vector2(brand + gap, row)))
                HoverHelp.Explain("toolbar-grip", grip, grip + new Vector2(brand + gap, row),
                    vm.GPoseActive ? "GPose is active. Double-click to resize the toolbar." : "Double-click to resize the toolbar.");
        }
        if (compact) return new Vector2(widest + 2f * inset, row);

        var at = Place(step * (3 + (vm.ShowSpawn ? 1 : 0) + (vm.ShowProject ? 1 : 0)) - theme.Spacing.Two * s);
        if (draw)
        {
            float x = at.X;
            float y = at.Y + (row - side * s) / 2f;
            IconAt(
                new Vector2(x, y), TablerIcon.ArrowBackUp, side, vm.OnUndo,
                "##shell-undo",
                disabled: !vm.CanUndo,
                help: HistoryHelp(
                    vm.CanUndo, vm.UndoDescription, "Undo", vm.Retained.UndoShortcut,
                    vm.Retained.UndoHelp, vm.Retained.UndoEmptyHelp));
            x += step;
            IconAt(
                new Vector2(x, y), TablerIcon.ArrowBackUp, side, vm.OnRedo,
                "##shell-redo",
                disabled: !vm.CanRedo,
                flipX: true,
                help: HistoryHelp(
                    vm.CanRedo, vm.RedoDescription, "Redo", vm.Retained.RedoShortcut,
                    vm.Retained.RedoHelp, vm.Retained.RedoEmptyHelp));
            x += step;
            if (vm.ShowSpawn)
            {
                IconAt(
                    new Vector2(x, y), TablerIcon.Plus, side, vm.Retained.PressSpawn,
                    "##shell-spawn",
                    help: "Add an actor or object to the scene");
                if (vm.Retained.SpawnPressed)
                {
                    vm.Retained.SpawnPressed = false;
                    vm.OnSpawn?.Invoke(new Vector2(x, y + side * s));
                }
                x += step;
            }
            if (vm.ShowProject)
            {
                IconAt(
                    new Vector2(x, y), TablerIcon.Folder, side, vm.OnProject,
                    "##shell-project",
                    help: "Open the scene project browser");
                x += step;
            }
            IconAt(new Vector2(x, y), TablerIcon.Menu2, side, vm.Retained.PressBurger,
                "##shell-burger", help: "Open the Poser menu for files, layout and settings");
            if (vm.Retained.BurgerPressed)
            {
                vm.Retained.BurgerPressed = false;
                vm.OnBurger?.Invoke(new Vector2(x, y + side * s));
            }
        }

        Segments(
            "##shell-gizmo-operation",
            GizmoTools,
            vm.GizmoOperation,
            vm.GizmoOperationChosen!, icons: ToolIcons,
            itemHelp: static index => index switch
            {
                0 => "Use the gizmo to move the selection",
                1 => "Use the gizmo to rotate the selection",
                2 => "Use the gizmo to scale the selection",
                _ => "Use one gizmo to move, rotate and scale",
            });
        Segments(
            "##shell-gizmo-space",
            SpaceItems,
            vm.GizmoSpace,
            vm.GizmoSpaceChosen!,
            itemHelp: static index => index == 0
                ? "Use the selection's own axes"
                : "Use the world axes");
        // Pivot keeps a permanent slot so tool/selection changes cannot move the
        // rest of the toolbar. Both choices refuse when pivot is inapplicable;
        // Parent additionally needs a live parent bone.
        Segments(
            "##shell-rotation-pivot",
            PivotItems,
            vm.RotationPivot,
            vm.RotationPivotChosen!,
            itemDisabled: vm.RotationPivotDisabled,
            itemHelp: static index => index == 0
                ? "Rotate each selected bone in place"
                : "Rotate the selected bone around its parent bone");
        Segments(
            "##shell-symmetry",
            SymmetryItems,
            vm.SymmetryMode,
            vm.SymmetryChosen!,
            itemHelp: static index => index switch
            {
                0 => "Edit only the current selection",
                1 => "Also apply the same edit to the opposite-side bone",
                _ => "Also apply a mirrored edit to the opposite-side bone",
            });
        Segments("##toolbar-search", SearchLabel, -1, _ => vm.OnSearch?.Invoke());
        const string menu = "##toolbar-open-windows";
        Segments("##toolbar-windows", WindowLabel, -1, _ =>
        {
            if (vm.OpenWindowChoices == null) return;
            var choices = vm.OpenWindowChoices();
            FloatingMenu.Open(menu, new Vector2(ImGui.GetItemRectMin().X, ImGui.GetItemRectMax().Y),
                choices, FloatingMenu.MeasureWidth(choices));
        }, WindowIcon);
        if (draw && FloatingMenu.IsOpen(menu) && vm.OpenWindowChoices != null)
        {
            var choices = vm.OpenWindowChoices();
            FloatingMenu.Refresh(menu, choices);
            int clicked = FloatingMenu.Draw(menu);
            if (clicked >= 0 && clicked < choices.Length) choices[clicked].OnInvoke?.Invoke();
        }
        // Measure the same groups when the window asks for its size and when drawing it.
        left = 0;
        top += row;
        var tools = draw ? vm.Tools?.Invoke() : null;
        if (draw)
        {
            var line = start + new Vector2(0, top);
            ImGui.GetWindowDrawList().AddLine(line, line + new Vector2(widest, 0), U32(theme.FormSeparator), s);
        }
        var labelStyle = new TextStyle { Size = theme.Typography.LabelSize, Color = theme.TextMuted };
        foreach (var (label, group) in ToolGroups)
        {
            float width = MeasureText(label, labelStyle).X + gap;
            var pos = Place(width + step * group.Length - theme.Spacing.Two * s);
            if (!draw) continue;
            TextInBand(pos, new Vector2(width, row), label, labelStyle);
            pos += new Vector2(width, (row - side * s) / 2);
            foreach (var id in group)
            {
                var (_, glyph) = QuickActions.Presentation(id);
                bool enabled = tools?.Allows(id) == true;
                bool selected = tools?.Active(id) == true;
                var icon = id == KeybindRegistry.IkHandles && vm.ShowLimbHandles ? TablerIcon.IkHandlesOn
                    : id == KeybindRegistry.Playback && selected ? TablerIcon.PlayerPause : glyph!.Value;
                var size = new Vector2(side * s);
                var dl = ImGui.GetWindowDrawList();
                dl.AddRectFilled(pos, pos + size, U32(theme.Chrome.WeakOverlay), theme.Radii.Control * s);
                dl.AddRect(pos, pos + size, U32(selected ? theme.Accent : theme.Glass.BorderSide), theme.Radii.Control * s);
                ImGui.SetCursorScreenPos(pos);
                if (IconButton(icon, style: ControlStyle.Square(side) with { Selected = selected },
                    disabled: !enabled, help: ToolHelp[id], id: "##tool-" + id, iconSize: theme.Controls.SmallIconSize))
                    vm.OnTool?.Invoke(id);
                pos.X += step;
            }
        }
        return new Vector2(widest + 2f * inset, top + row);
    }
}
