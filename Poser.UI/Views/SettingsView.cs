using Poser.Application.Settings;
using Poser.Domain.Scene;
using System;
using System.Collections.Generic;
using System.Linq;
using Poser.Application.Presentation;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

using Poser.Domain.Cameras;
using Poser.Domain.Library;
using Poser.Domain.Preferences;
using Poser.Documents.Config;
using Poser.Documents.Library;
using Poser.Application.Library;
using Poser.UI.Widgets;
using static Poser.UI.Widgets.FilterPillWidgets;
using static Poser.UI.Widgets.PageForm;
using static Poser.UI.Widgets.ScrollRegionWidgets;
using static Poser.UI.Widgets.TablerIconWidgets;
using static Poser.UI.Widgets.TextWidgets;
using static Poser.UI.Widgets.Themes;
using static Poser.UI.Widgets.WindowFrameWidgets;

namespace Poser.UI.Views;
public sealed record IntegrationStatusVm(
    string Name, bool Available, string Detail);

public sealed class SettingsViewModel
{
    public int Category = 1;
    /// <summary>The rail's search: while it holds text the body shows
    /// every matching row from every page.</summary>
    public string Search = "";
    public PoserConfiguration Draft = new();
    public ObjectPlacementMode InitialPlacement;
    public float AutoSaveIntervalSeconds;
    public float SceneSnapshotsMaxKept;
    public int BoneMapRace;
    public int BoneMapGender;
    public LibrarySettingsDraft Library = new(new LibraryConfiguration());
    public PoseLibrarySnapshot? SourceSnapshot;
    public bool SourceScanBusy;
    public bool ShowSourceIssues;
    public bool ResetPageScroll;
    public string LibraryStatus = "";
    public float LibraryContentWidth;
    public Action? OnRetrySources;
    public Action<LibrarySourceIssue>? OnRepairSource;

    public string LibraryNewName = "";
    public Dictionary<string, KeybindSlots> Bindings =
        KeybindRegistry.Bindings(KeybindPreset.Poser);
    public Poser.Application.Input.RadialMenu Wheel = new(new UIConfiguration());
    public string? RebindingAction;
    public int RebindingSlot;

    /// <summary>The game's key state, matching the runtime keybinding source.
    /// ImGui key events do not reach an unfocused widget.</summary>
    public Func<Dalamud.Game.ClientState.Keys.VirtualKey, bool> KeyDown =
        static _ => false;

    /// <summary>Keys already down when the capture armed (or held since):
    /// a chord is the FIRST key that goes down after arming, never one
    /// still travelling from before.</summary>
    public readonly HashSet<Dalamud.Game.ClientState.Keys.VirtualKey>
        RebindHeld = new();

    /// <summary>Per-frame key-source diagnostics shown on the page and written
    /// to a throttled log.</summary>
    public Action<string>? DebugLog;
    public string RebindProbe = string.Empty;
    /// <summary>Transient label feedback; never adds a form row.</summary>
    public string RebindRefusal = string.Empty;
    public string? RebindRefusalAction;
    public double RebindRefusalUntil;

    public int PresetIndex;
    public bool PresetArmed;
    public string PresetStatus = "";
    public int BindingRevision;
    private int _conflictRevision = -1;
    private Dictionary<KeybindRegistry.SlotRef, IReadOnlyList<string>>
        _conflicts = new();

    public IReadOnlyDictionary<KeybindRegistry.SlotRef, IReadOnlyList<string>>
        Conflicts
    {
        get
        {
            if (_conflictRevision == BindingRevision)
                return _conflicts;
            _conflicts = KeybindRegistry.Conflicts(Bindings);
            _conflictRevision = BindingRevision;
            return _conflicts;
        }
    }

    public string Version = "dev";
    public List<IntegrationStatusVm> Integrations = [];
    public string ConfigLoadFailure = "";
    public ConfigResetScope? ResetArmed;
    public string ResetStatus = "";

    public Action? OnSave;
    public Action? OnCancel;
    public Action? OnClose;
    public Action? OnOpenRepository;
    public Action? OnReportIssue;
    public Action? OnOpenReleaseNotes;
    public Action<string>? OnOpenUrl;
    public Action<LibrarySourceDraft>? OnOpenSource;
    /// <summary>Opens a folder picker seeded at the first argument and
    /// hands the chosen path to the second.</summary>
    public Action<string, Action<string>>? OnBrowseFolder;

    public Action<ConfigResetScope>? OnResetConfig;
    public Action? OnRefreshIntegrations;
}
public static partial class SettingsView
{
    public const int LibraryPage = 7;
    public const int SkeletonPage = 2;
    public static float DesignWidth =>
        ActiveTheme.Settings.Width;

    public static float DesignHeight =>
        ActiveTheme.Settings.Height;

    private static readonly (TablerIcon Icon, string Label)[] Nav =
    {
        (TablerIcon.Sliders, "General"),
        (TablerIcon.Monitor, "Display"),
        (TablerIcon.Bone, "Skeleton"),
        (TablerIcon.ArrowsMove, "Gizmo"),
        (TablerIcon.Video, "Camera"),
        (TablerIcon.LayoutPanel, "UI"),
        (TablerIcon.Keyboard, "Keybinds"),
        (TablerIcon.Folder, "Library"),
        (TablerIcon.Info, "About"),
    };

    private static readonly float[] UndoDepthMarks = [0f, 500f];

    /// <summary>Debounce filtering without replaying presentation animations
    /// on unchanged results as the user refines the query.</summary>
    private const double SearchSettleSeconds = 0.12;

    /// <summary>The search debounce's state, owned by the window that draws
    /// the view.</summary>
    public sealed class SearchSettle
    {
        internal string Last = string.Empty;
        internal double ChangedAt;
        internal string Settled = string.Empty;
    }

    public static void Draw(SettingsViewModel vm, SearchSettle search, Vector2 origin)
    {
        using var style = UseInspectorLayout();
        var theme = ActiveTheme;
        float scale = ImGuiHelpers.GlobalScale;
        var size = new Vector2(
            theme.Settings.Width,
            theme.Settings.Height) * scale;

        var rects = WindowFrame(
            "settings",
            origin,
            size,
            new WindowFrameProps
            {
                Title = "Settings",
                OnClose = () => vm.OnClose?.Invoke(),
                CloseHelp = "Close settings without saving",
                RailWidth = theme.Settings.NavigationWidth,
                FooterRight = right =>
                {
                    right.Button(
                        "Cancel",
                        () => vm.OnCancel?.Invoke(),
                        style: ControlStyle.Workspace);
                    right.Button(
                        "Save",
                        () => vm.OnSave?.Invoke(),
                        style: ControlStyle.Workspace,
                        variant: ButtonVariant.Primary);
                },
            });

        DrawNavigation(vm, rects.Rail);
        DrawPage(vm, search, rects.Body);

        if (vm.RebindingAction != null)
            CaptureRebind(vm);
    }
    private static void DrawNavigation(
        SettingsViewModel vm,
        WindowFrameRect rail)
    {
        var theme = ActiveTheme;
        float scale = ImGuiHelpers.GlobalScale;
        float inset = theme.Page.Inset;
        // The search sits above the pages and reaches across every one of
        // them: while it holds text, the body shows what matches.
        float searchHeight = theme.Controls.SearchHeight;
        ImGui.SetCursorScreenPos(rail.Min + new Vector2(inset, inset) * scale);
        FilterPill(
            "##settings-search",
            vm.Search,
            next => vm.Search = next,
            "Search",
            ControlStyle.Workspace with
            {
                Width = UiWidth.Fixed(rail.Size.X / scale - inset * 2f),
            });
        float top = rail.Min.Y + (inset + searchHeight + theme.Page.ActionGap) * scale;
        float rowHeight = theme.Settings.NavigationRowHeight * scale;
        // The page glyphs stand in the search's own icon column.
        float glyphInset = (inset + theme.Controls.InputPaddingX) * scale;
        for (int i = 0; i < Nav.Length; i++)
        {
            ImGui.SetCursorScreenPos(new Vector2(rail.Min.X + inset * scale, top + rowHeight * i));
            if (NavigationRow(
                    $"##settings-nav-{i}",
                    Nav[i].Label,
                    Nav[i].Icon,
                    vm.Category == i && vm.Search.Length == 0,
                    rail.Size.X - inset * 2f * scale,
                    rowHeight,
                    glyphInset - inset * scale))
            {
                vm.Category = i;
                vm.Search = string.Empty;
                vm.ShowSourceIssues = false;
                vm.ResetPageScroll = true;
            }
        }
    }

    /// <summary>One page row: a rounded pill with the page inset on both
    /// sides; the glyph sits in the search's icon column.</summary>
    private static bool NavigationRow(
        string id,
        string label,
        TablerIcon icon,
        bool selected,
        float width,
        float height,
        float inset)
    {
        var theme = ActiveTheme;
        float scale = ImGuiHelpers.GlobalScale;
        var spacing = ImGui.GetStyle().ItemSpacing;
        ImGui.PushStyleVar(
            ImGuiStyleVar.ItemSpacing, new Vector2(spacing.X, 0f));
        var hit = Interactive.Reserve(
            id, new Vector2(width, height), disabled: false);
        ImGui.PopStyleVar();

        if (selected || hit.Hovered)
            TreeRowWidgets.DrawNavigationHighlight(hit.ScreenMin, hit.ScreenMax,
                selected ? theme.Chrome.SegmentSelected : theme.Chrome.SidebarHover, selected);

        float glyph = theme.Controls.SmallIconSize * scale;
        var slotMin = new Vector2(hit.ScreenMin.X + inset, hit.ScreenMin.Y);
        var glyphMin = slotMin + new Vector2(0f, (height - glyph) * 0.5f);
        IconIn(glyphMin, glyphMin + new Vector2(glyph), icon);
        float labelX = slotMin.X + glyph + theme.Controls.SearchIconGap * scale;
        TextInBand(
            new Vector2(labelX, hit.ScreenMin.Y),
            new Vector2(hit.ScreenMax.X - labelX - inset, height),
            label,
            new TextStyle
            {
                Size = theme.Typography.BodySize,
                Color = theme.Text,
            },
            besideIcon: true);
        return hit.Activated;
    }

    private static void DrawPage(
        SettingsViewModel vm, SearchSettle search, WindowFrameRect body)
    {
        float scale = ImGuiHelpers.GlobalScale;
        float height = body.Size.Y;
        ImGui.SetCursorScreenPos(body.Min);
        ScrollRegion(
            "##settings-page-scroll",
            body.Size.X / scale,
            height / scale,
            region =>
            {
                if (vm.ResetPageScroll)
                {
                    ImGui.SetScrollY(0f);
                    vm.ResetPageScroll = false;
                }
                float inset = ActiveTheme.Page.Inset;
                float width = region.ContentWidth - inset - ActiveTheme.Spacing.Three;
                vm.LibraryContentWidth = MathF.Min(
                    width,
                    ActiveTheme.Page.MaximumContentWidth);
                Page(
                    "settings-page",
                    ImGui.GetCursorScreenPos() + new Vector2(inset * scale, 0f),
                    new Vector2(width * scale, height),
                    page =>
                    {
                        if (vm.Search.Trim().Length == 0)
                            DrawCategory(vm, page);
                        else
                            DrawSearch(vm, search, page);
                    },
                    labelColumnWidth:
                        ActiveTheme.Settings.LabelColumnWidth);
            }, edgePadding: ActiveTheme.Spacing.Two);
    }

    /// <summary>Every page is probed for what it would draw; a section
    /// whose title matches shows whole, otherwise the rows whose label or
    /// hover matches. Section titles carry their page's name; refining the
    /// query does not fade the result page out and back in.</summary>
    private static void DrawSearch(
        SettingsViewModel vm, SearchSettle search, PageScope page)
    {
        double now = ImGui.GetTime();
        string typed = vm.Search.Trim();
        if (!string.Equals(typed, search.Last, StringComparison.Ordinal))
        {
            search.Last = typed;
            search.ChangedAt = now;
        }
        if (!string.Equals(search.Settled, search.Last, StringComparison.Ordinal)
            && now - search.ChangedAt >= SearchSettleSeconds)
        {
            search.Settled = search.Last;
        }
        string needle = search.Settled;
        if (needle.Length == 0)
        {
            // Nothing has settled yet: the page stays until it does.
            DrawCategory(vm, page);
            return;
        }
        bool Hit(string? text) =>
            text != null && text.Contains(needle, StringComparison.OrdinalIgnoreCase);
        int any = 0;
        for (int category = 0; category < Nav.Length; category++)
        {
            var sections = new HashSet<string>(StringComparer.Ordinal);
            var rows = new HashSet<(string Section, string Label)>();
            bool wholePage = Hit(Nav[category].Label);
            page.Probe = (section, label, help) =>
            {
                if (wholePage || Hit(section))
                    sections.Add(section);
                if (label.Length > 0 && (Hit(label) || Hit(help)))
                {
                    sections.Add(section);
                    rows.Add((section, label));
                }
            };
            int saved = vm.Category;
            vm.Category = category;
            DrawCategory(vm, page);
            page.Probe = null;
            if (sections.Count == 0)
            {
                vm.Category = saved;
                continue;
            }
            page.SectionPrefix = Nav[category].Label + " · ";
            page.SectionFilter = section => sections.Contains(section);
            page.RowFilter = (section, label, help) =>
                wholePage || Hit(section) || rows.Contains((section, label));
            DrawCategory(vm, page);
            page.SectionPrefix = null;
            page.SectionFilter = null;
            page.RowFilter = null;
            vm.Category = saved;
            any++;
        }
        if (any == 0)
            page.EmptyState($"Nothing matches \"{needle}\".");
    }

    private static void DrawCategory(
        SettingsViewModel vm,
        PageScope page)
    {
        page.DisclosureScope = "settings/" + Nav[vm.Category].Label;
        switch (vm.Category)
        {
            case 0:
                DrawGeneral(vm, page);
                break;
            case 1:
                DrawDisplay(vm, page);
                break;
            case 2:
                DrawSkeleton(vm, page);
                break;
            case 3:
                DrawGizmo(vm, page);
                break;
            case 4:
                DrawCamera(vm, page);
                break;
            case 5:
                DrawUi(vm, page);
                break;
            case 6:
                DrawKeybinds(vm, page);
                break;
            case 7:
                DrawLibrary(vm, page);
                break;
            default:
                DrawAbout(vm, page);
                break;
        }
    }

    private static void DrawGeneral(
        SettingsViewModel vm,
        PageScope page)
    {
        page.Section("Behavior", form =>
        {
            form.Switch(
                "Open with GPose",
                vm.Draft.OpenOnGPoseEnter,
                next => vm.Draft.OpenOnGPoseEnter = next,
                "Poser's windows open by themselves when you enter GPose");
            form.Switch(
                "Close with GPose",
                vm.Draft.CloseWithGPose,
                next => vm.Draft.CloseWithGPose = next,
                "Poser's windows close by themselves when you leave GPose");
            form.Switch(
                "Start GPose without depth of field",
                vm.Draft.StartGPoseWithoutDepthOfField,
                next => vm.Draft.StartGPoseWithoutDepthOfField = next,
                "Entering GPose no longer switches depth of field on; GPose's own toggle still works");
            form.Switch(
                "Block game mouse targeting",
                vm.Draft.BlockGPoseMouseTargeting,
                next => vm.Draft.BlockGPoseMouseTargeting = next,
                "Prevent mouse clicks from changing the game's target in GPose; Poser selection is unaffected");
            form.Switch(
                "Selection follows the game target",
                vm.Draft.GPoseTargetChangesSelection,
                next => vm.Draft.GPoseTargetChangesSelection = next,
                "Targeting a character in GPose selects it in Poser's sidebar");
            form.Switch(
                "Game target follows selection",
                vm.Draft.SelectionChangesGPoseTarget,
                next => vm.Draft.SelectionChangesGPoseTarget = next,
                "Selecting an actor in the sidebar makes it GPose's target");
            form.Slider(
                "Undo steps",
                vm.Draft.UndoDepth,
                0f,
                500f,
                next => vm.Draft.UndoDepth = (int)MathF.Round(next),
                format: "0",
                marks: UndoDepthMarks,
                help: "How many edits you can undo; 0 turns undo off");
        }, divider: false);
        page.Section("Spawning", form =>
            form.Dropdown(
                "Placement",
                PlacementLabels.All,
                (int)vm.Draft.DefaultSpawnPlacement,
                next => vm.Draft.DefaultSpawnPlacement = (ObjectPlacementMode)next,
                help: "Where new entities and loaded files appear. New cameras start at your view. Scenes saved on this map default to As saved."));
        page.Section("Auto-save", form =>
        {
            bool saving = vm.Draft.AutoSave.Enabled;
            form.Switch(
                "Auto-save scenes",
                vm.Draft.AutoSave.Enabled,
                next => vm.Draft.AutoSave.Enabled = next,
                "While you are in GPose, saves actors, lights, cameras and the rest of the scene together");
            form.Slider(
                "Every",
                vm.AutoSaveIntervalSeconds,
                10f,
                600f,
                next => vm.AutoSaveIntervalSeconds = next,
                format: "0 s",
                help: "Seconds between backups",
                disabled: !saving);
            form.Slider(
                "Backups kept",
                vm.SceneSnapshotsMaxKept,
                1f,
                80f,
                next => vm.SceneSnapshotsMaxKept = next,
                format: "0",
                help: "Older backups are deleted once there are more than this",
                disabled: !saving);
            form.Switch(
                "Delete backups on exit",
                vm.Draft.AutoSave.CleanOnExit,
                next => vm.Draft.AutoSave.CleanOnExit = next,
                "Leaving GPose normally clears scene backups; after a crash they stay so you can recover",
                disabled: !saving);
        });
        // Expose the profiler on the settings page instead of only through a
        // debug command.
        page.Section("Diagnostics", form =>
        {
            form.Switch(
                "Show frame profiler",
                vm.Draft.UI.ShowFrameProfiler,
                next => vm.Draft.UI.ShowFrameProfiler = next,
                "A window listing what each part of Poser costs per frame, slowest first");
            form.Switch(
                "Show game function check",
                vm.Draft.UI.ShowNativeCheck,
                next => vm.Draft.UI.ShowNativeCheck = next,
                "A window listing every game function, hook and memory offset Poser relies on, and whether this game version still has each one");
        });
        page.Section("Reset", form =>
        {
            if (vm.ConfigLoadFailure.Length > 0)
                form.Status(vm.ConfigLoadFailure, warning: true);
            ResetRow(
                vm,
                form,
                ConfigResetScope.All,
                "Everything",
                "Put every Poser setting back to its shipped default");
        });
    }

    private static void ResetRow(
        SettingsViewModel vm,
        FormScope form,
        ConfigResetScope scope,
        string label,
        string help)
    {
        bool armed = vm.ResetArmed == scope;
        form.Actions(label, actions => actions.Button(
            armed ? "Confirm reset" : "Reset",
            () =>
            {
                if (!armed)
                {
                    vm.ResetArmed = scope;
                    vm.ResetStatus = scope == ConfigResetScope.All
                        ? "Every setting goes back to its default, discarding every "
                            + "unsaved change. Press Confirm reset to apply."
                        : $"{label} go back to defaults, discarding unsaved changes "
                            + "to them; other unsaved changes stay. Press Confirm reset to apply.";
                    return;
                }
                vm.ResetArmed = null;
                vm.OnResetConfig?.Invoke(scope);
            },
            variant: armed ? ButtonVariant.Danger : ButtonVariant.Secondary,
            help: help));
        if (vm.ResetStatus.Length > 0)
            form.Status(vm.ResetStatus, warning: armed);
    }

    private static void DrawDisplay(
        SettingsViewModel vm,
        PageScope page)
    {
        page.Section("Theme", form =>
        {
            form.ThemeSwatches(
                "Theme",
                ThemeSelection.VisibleChoices,
                ThemeSelection.VisibleIndex(vm.Draft.UI.Theme),
                next => vm.Draft.UI.Theme = next);
            form.Swatches(
                "Accent",
                Theme.AccentOptions,
                vm.Draft.UI.AccentIndex,
                next => vm.Draft.UI.AccentIndex = next);
            form.Slider(
                "Window opacity",
                vm.Draft.UI.FillOpacity,
                UIConfiguration.MinimumFillOpacity,
                1f,
                next => vm.Draft.UI.FillOpacity = next,
                format: "0 %",
                help: "How see-through Poser's windows are");
            form.Switch(
                "Blur behind windows",
                vm.Draft.UI.BackdropBlur,
                next => vm.Draft.UI.BackdropBlur = next,
                "The game behind a window is blurred instead of showing through sharp");
        }, divider: false);
        page.Section("Privacy", form =>
            form.Switch(
                "Anonymous mode",
                vm.Draft.Display.AnonymousMode,
                next => vm.Draft.Display.AnonymousMode = next,
                "Character names are replaced everywhere in Poser, for streaming and screenshots"));
        page.Section("Reset", form => ResetRow(
            vm,
            form,
            ConfigResetScope.Display,
            "Display settings",
            "Turns Anonymous mode off and NSFW bones (Skeleton page) on. The theme and window settings are reset on the UI page"));
    }

    private static void DrawSkeleton(
        SettingsViewModel vm,
        PageScope page)
    {
        page.Section("Bones", form =>
        {
            form.Dropdown(
                "Draw bones as",
                SkeletonShapeLabels,
                (int)vm.Draft.Skeleton.SkeletonViewMode,
                next => vm.Draft.Skeleton.SkeletonViewMode = (SkeletonViewMode)next,
                "Dots, solids that point at the child bone, or joints");
            form.PairRows();
            form.Slider(
                "Dot size",
                vm.Draft.Skeleton.BoneDotRadius,
                2f,
                12f,
                next => vm.Draft.Skeleton.BoneDotRadius = next,
                format: "0 px",
                help: "The size of a bone dot on screen");
            form.Slider(
                "Map dot size",
                vm.Draft.Skeleton.MapDotRadius,
                3f,
                12f,
                next => vm.Draft.Skeleton.MapDotRadius = next,
                format: "0 px",
                help: "The size of a dot on the body and face maps");
            form.EndPair();
            form.Switch(
                "Only selected bones",
                vm.Draft.Skeleton.ShowSelectedBonesOnly,
                next => vm.Draft.Skeleton.ShowSelectedBonesOnly = next,
                "Only the bones you have selected are drawn; everything else waits for a hover");
            form.Switch(
                "Only the active actor's bones",
                vm.Draft.Skeleton.OnlyActiveActorBones,
                next => vm.Draft.Skeleton.OnlyActiveActorBones = next,
                "Bones draw for the actor you are working on and no other; with several actors selected none draw");
            form.Switch(
                "NSFW bones",
                vm.Draft.Display.ShowNsfwBones,
                next => vm.Draft.Display.ShowNsfwBones = next,
                "IVCS and other adult bone sets appear in the tree and the overlay");
            form.Switch(
                "All Viera ear sets",
                vm.Draft.Skeleton.ShowAllVieraEars,
                next => vm.Draft.Skeleton.ShowAllVieraEars = next,
                "Every Viera ear set is listed, not only the one the character wears");
            form.Switch(
                "Driven bones follow the pose",
                vm.Draft.Skeleton.DriversFollowPose,
                next => vm.Draft.Skeleton.DriversFollowPose = next,
                "Bones a mod or the game drives from other bones (hip and gear helpers) follow your pose instead of the animation");
        }, divider: false);
        page.Section("Default bone presets", form =>
        {
            foreach (var preset in vm.Draft.Skeleton.BoneVisibilityPresets)
                form.Checkboxes(preset.Name,
                    new CheckItem("Default", preset.ShowByDefault, next => preset.ShowByDefault = next));
        });
        page.Section("Bone map defaults", form =>
        {
            form.Status("Choose which actors these defaults apply to.");
            form.Status("Their Body and Face maps load the presets below.");
            form.Status("This does not change an actor's race or gender.");
            form.Dropdown("Race", ["Hyur", "Elezen", "Lalafell", "Miqo’te", "Roegadyn", "Au Ra", "Hrothgar", "Viera"],
                vm.BoneMapRace, value => vm.BoneMapRace = value);
            form.Dropdown("Gender", ["Male", "Female"], vm.BoneMapGender, value => vm.BoneMapGender = value);
            foreach (var kind in new[] { BoneMapKind.Body, BoneMapKind.Face })
            {
                byte race = (byte)(vm.BoneMapRace + 1), gender = (byte)vm.BoneMapGender;
                var choices = BoneMapTemplates.All.Where(item => item.Kind == kind)
                    .Select(item => (item.Id, item.Name))
                    .Concat(vm.Draft.Skeleton.BoneMapPresets.Where(item => item.Kind == kind).Select(item => (item.Id, item.Name))).ToArray();
                var rule = vm.Draft.Skeleton.BoneMapDefaults.LastOrDefault(item => item.Race == race && item.Gender == gender && item.Kind == kind);
                int selected = Array.FindIndex(choices, item => item.Id == rule?.PresetId);
                if (selected < 0)
                {
                    var section = kind == BoneMapKind.Body ? "body" : BoneMapTemplates.DefaultFaceSection(race);
                    selected = Array.FindIndex(choices, item => item.Id == BoneMapTemplates.All.First(template => template.Section == section).Id);
                }
                form.Dropdown(kind + " preset", choices.Select(item => item.Name).ToArray(),
                    selected, value =>
                    {
                        vm.Draft.Skeleton.BoneMapDefaults.RemoveAll(item => item.Race == race && item.Gender == gender && item.Kind == kind);
                        vm.Draft.Skeleton.BoneMapDefaults.Add(new(race, gender, kind, choices[value].Id));
                    }, "Default for this race and gender. Manual map selections remain local to their Properties window.");
            }
        });
        page.Section("Colors", form =>
            form.ColorWells("Bones", wells =>
            {
                wells.Well(
                    "Selected",
                    ImGui.ColorConvertU32ToFloat4(vm.Draft.Skeleton.SelectedBoneColor),
                    next => vm.Draft.Skeleton.SelectedBoneColor = ImGui.ColorConvertFloat4ToU32(next));
                wells.Well(
                    "Hovered",
                    ImGui.ColorConvertU32ToFloat4(vm.Draft.Skeleton.HoveredBoneColor),
                    next => vm.Draft.Skeleton.HoveredBoneColor = ImGui.ColorConvertFloat4ToU32(next));
                wells.Well(
                    "Inactive",
                    ImGui.ColorConvertU32ToFloat4(vm.Draft.Skeleton.BoneColor),
                    next => vm.Draft.Skeleton.BoneColor = ImGui.ColorConvertFloat4ToU32(next));
                wells.Well(
                    "IK chain",
                    ImGui.ColorConvertU32ToFloat4(vm.Draft.Skeleton.IkChainColor),
                    next => vm.Draft.Skeleton.IkChainColor = ImGui.ColorConvertFloat4ToU32(next));
                wells.Well(
                    "Mirrored",
                    ImGui.ColorConvertU32ToFloat4(vm.Draft.Skeleton.MirroredBoneColor),
                    next => vm.Draft.Skeleton.MirroredBoneColor = ImGui.ColorConvertFloat4ToU32(next));
            }));
        page.Section("Lines", form =>
        {
            bool lines = vm.Draft.Skeleton.ShowSkeletonLines;
            form.Switch(
                "Show lines",
                vm.Draft.Skeleton.ShowSkeletonLines,
                next => vm.Draft.Skeleton.ShowSkeletonLines = next,
                "A line joins each bone to its parent");
            form.PairRows();
            form.Slider(
                "Thickness",
                vm.Draft.Skeleton.BoneLineThickness,
                0.5f,
                4f,
                next => vm.Draft.Skeleton.BoneLineThickness = next,
                format: "0.0 px",
                disabled: !lines);
            form.Slider(
                "Opacity",
                vm.Draft.Skeleton.BoneLineOpacity,
                0f,
                1f,
                next => vm.Draft.Skeleton.BoneLineOpacity = next,
                format: "0%",
                disabled: !lines);
            form.EndPair();
            form.Switch(
                "Stop at the dot",
                vm.Draft.Skeleton.SkeletonLineToCircle,
                next => vm.Draft.Skeleton.SkeletonLineToCircle = next,
                "Lines end at the edge of a dot instead of running through it",
                disabled: !lines);
        });
        page.Section("Selecting", form =>
        {
            form.Switch(
                "Selecting an actor keeps bones hidden",
                vm.Draft.Skeleton.HideSkeletonOnActorSelection,
                next => vm.Draft.Skeleton.HideSkeletonOnActorSelection = next,
                "Clicking an actor does not draw its whole skeleton; bones appear once you select one");
            form.Dropdown(
                "Wheel over stacked bones",
                BonePickBehaviorLabels,
                (int)vm.Draft.Skeleton.BonePickBehavior,
                next => vm.Draft.Skeleton.BonePickBehavior = (BonePickBehavior)next,
                "Ktisis: the wheel moves the highlight and a click picks it. Brio: the wheel selects each bone as it reaches it");
            form.Switch(
                "Remember Link and Mirror per bone",
                vm.Draft.PerBoneSymmetry,
                next => vm.Draft.PerBoneSymmetry = next,
                "The toolbar's Link and Mirror modes are kept for each bone separately");
            form.Switch(
                "Eyes and ears move together",
                vm.Draft.AutoLinkPairedBones,
                next => vm.Draft.AutoLinkPairedBones = next,
                "Moving one eye or ear bone moves its pair");
            form.Switch(
                "Select left and right together",
                vm.Draft.LinkSiblingBones,
                next => vm.Draft.LinkSiblingBones = next,
                "Selecting a bone also selects its opposite side");
            form.Switch(
                "Keep relative angles",
                vm.Draft.RelativeSecondaryBones,
                next => vm.Draft.RelativeSecondaryBones = next,
                "With several bones selected, the others turn around the first one instead of each around itself");
        });
        page.Section("Inactive actors", form =>
        {
            bool dim = vm.Draft.Skeleton.DimInactiveActors;
            form.Switch(
                "Fade inactive actors",
                vm.Draft.Skeleton.DimInactiveActors,
                next => vm.Draft.Skeleton.DimInactiveActors = next,
                "Bones of every actor but the active one are drawn faded");
            form.Slider(
                "Faded opacity",
                vm.Draft.Skeleton.InactiveActorOpacity,
                0f,
                1f,
                next => vm.Draft.Skeleton.InactiveActorOpacity = next,
                format: "0%",
                disabled: !dim);
            form.Dropdown(
                "The active actor is",
                ActiveActorLabels,
                (int)vm.Draft.Skeleton.ActiveActorSource,
                next => vm.Draft.Skeleton.ActiveActorSource = (ActiveActorSource)next,
                "The one GPose targets, the one selected in Poser, or either",
                disabled: !dim);
        });
        page.Section("Names", form =>
            form.Switch(
                "Friendly bone names",
                vm.Draft.Skeleton.ShowFriendlyBoneNames,
                next => vm.Draft.Skeleton.ShowFriendlyBoneNames = next,
                "\"Jaw\" instead of the game's \"j_f_ago\""));
        page.Section("Reset", form => ResetRow(
            vm,
            form,
            ConfigResetScope.Skeleton,
            "Skeleton settings",
            "Puts the bone, line and colour settings back, and deletes your bone visibility and bone map presets"));
    }

    private static readonly string[] GroupScaleLabels =
        ["Sizes and spacing", "Spacing only"];
    private static readonly string[] SkeletonShapeLabels =
        ["Dots", "Octahedra", "Joints"];
    private static readonly string[] BonePickBehaviorLabels =
        ["Ktisis", "Brio"];
    private static readonly string[] ActiveActorLabels =
        ["GPose target", "Selection", "Either"];

    private static void DrawGizmo(
        SettingsViewModel vm,
        PageScope page)
    {
        page.Section("Size", form =>
            form.Slider(
                "Gizmo size",
                vm.Draft.Gizmo.GizmoScale,
                GizmoConfiguration.MinimumScale,
                GizmoConfiguration.MaximumScale,
                next => vm.Draft.Gizmo.GizmoScale = next,
                format: "0.00×",
                help: "How large the handles are on screen; they stay this size at any distance"),
            divider: false);
        page.Section("Drag speed", form =>
        {
            form.PairRows();
            form.Slider(
                "Actors and objects",
                vm.Draft.Transform.EntitySpeed,
                0.0005f,
                0.05f,
                next => vm.Draft.Transform.EntitySpeed = next,
                format: "0.0000",
                help: "How far one pixel of drag moves an actor, object, light or camera");
            form.Slider(
                "Bones",
                vm.Draft.Transform.BoneSpeed,
                0.0005f,
                0.05f,
                next => vm.Draft.Transform.BoneSpeed = next,
                format: "0.0000",
                help: "How far one pixel of drag moves a bone");
            form.EndPair();
        });
        page.Section("Snapping", form =>
        {
            bool snap = vm.Draft.Gizmo.AllowHoldSnap;
            form.Switch(
                "Hold Z to snap",
                vm.Draft.Gizmo.AllowHoldSnap,
                next => vm.Draft.Gizmo.AllowHoldSnap = next,
                "While Z is held a drag moves in steps; add Shift for a tenth of the step");
            form.PairRows();
            form.Slider(
                "Rotation step",
                vm.Draft.Gizmo.SnapRotationDegrees,
                0.5f,
                45f,
                next => vm.Draft.Gizmo.SnapRotationDegrees = next,
                format: "0.0°",
                disabled: !snap);
            form.Slider(
                "Move and scale step",
                vm.Draft.Gizmo.SnapLinearStep,
                0.01f,
                1f,
                next => vm.Draft.Gizmo.SnapLinearStep = next,
                format: "0.00",
                disabled: !snap);
            form.EndPair();
            form.Switch(
                "Hold X to snap to surfaces",
                vm.Draft.Gizmo.AllowRaySnap,
                next => vm.Draft.Gizmo.AllowRaySnap = next,
                "While X is held, what you move lands wherever the pointer touches the scene");
        });
        page.Section("Groups", form =>
            form.Dropdown(
                "Scaling a group",
                GroupScaleLabels,
                (int)vm.Draft.Gizmo.GroupScale,
                next => vm.Draft.Gizmo.GroupScale = (global::Poser.Domain.Transforms.GroupScaleMode)next,
                help: "Grow the members and the space between them, or only the space between them"));
        // Everything that happens for the length of a drag, world gizmo or
        // inspector ball alike, lives here and nowhere else.
        page.Section("While dragging", form =>
        {
            bool hideWindows = vm.Draft.UI.HideWhileManipulating;
            form.Switch(
                "Hide the windows",
                vm.Draft.UI.HideWhileManipulating,
                next => vm.Draft.UI.HideWhileManipulating = next,
                "Every Poser window fades out while you drag a handle, so you see the pose");
            form.Switch(
                "Hide while the camera moves",
                vm.Draft.UI.HideWhileMovingCamera,
                next => vm.Draft.UI.HideWhileMovingCamera = next,
                "The windows fade out while you fly or drag the camera");
            form.Switch(
                "Hide the gizmo too",
                vm.Draft.UI.HideGizmoWhileManipulating,
                next => vm.Draft.UI.HideGizmoWhileManipulating = next,
                "The gizmo fades with the windows; the drag and its readout stay",
                disabled: !hideWindows);
            form.Switch(
                "Keep IK gizmo visible",
                vm.Draft.UI.KeepIkGizmoVisibleWhileManipulating,
                next => vm.Draft.UI.KeepIkGizmoVisibleWhileManipulating = next,
                "Keep the gizmo visible while modifying a bone with IK enabled");
            form.Switch(
                "Hide the bones",
                vm.Draft.Skeleton.HideSkeletonWhileDragging,
                next => vm.Draft.Skeleton.HideSkeletonWhileDragging = next,
                "Dots and lines disappear while you drag");
            form.Switch(
                "Universal centre moves",
                vm.Draft.Gizmo.UniversalCenterTranslates,
                next => vm.Draft.Gizmo.UniversalCenterTranslates = next,
                "The centre handle moves; off, it scales");
            form.Slider(
                "Line opacity",
                vm.Draft.Skeleton.BoneLineOpacityWhileUsing,
                0f,
                1f,
                next => vm.Draft.Skeleton.BoneLineOpacityWhileUsing = next,
                format: "0%",
                help: "How visible the bone lines stay while you drag, when they are not hidden",
                disabled: !vm.Draft.Skeleton.ShowSkeletonLines || vm.Draft.Skeleton.HideSkeletonWhileDragging);
        });
        page.Section("Visibility", form =>
        {
            bool keep = vm.Draft.Gizmo.KeepGizmoWhenBonesHidden;
            form.Switch(
                "Keep the gizmo without bones",
                vm.Draft.Gizmo.KeepGizmoWhenBonesHidden,
                next => vm.Draft.Gizmo.KeepGizmoWhenBonesHidden = next,
                "A selected bone keeps its gizmo even when its bones are hidden from the overlay");
            form.Switch(
                "Hide the gizmo with the skeleton",
                vm.Draft.Gizmo.HideGizmoWithoutArmature,
                next => vm.Draft.Gizmo.HideGizmoWithoutArmature = next,
                "Turning the bone overlay off takes the gizmo with it",
                disabled: keep);
        });
    }

    private static void DrawCamera(
        SettingsViewModel vm,
        PageScope page)
    {
        page.Section("New free cameras", form =>
        {
            form.PairRows();
            form.Slider(
                "Fly speed",
                vm.Draft.Camera.DefaultMovementSpeed,
                FreeCameraSpeed.Minimum,
                FreeCameraSpeed.Maximum,
                next => vm.Draft.Camera.DefaultMovementSpeed = next,
                format: "0.000",
                help: "The speed a new free camera flies at");
            form.Slider(
                "Mouse sensitivity",
                vm.Draft.Camera.DefaultMouseSensitivity,
                FreeCameraSensitivity.Minimum,
                FreeCameraSensitivity.Maximum,
                next => vm.Draft.Camera.DefaultMouseSensitivity = next,
                format: "0.000",
                help: "How far a right-drag turns a new free camera");
            form.EndPair();
        }, divider: false);
        page.Section("Selection", form =>
        {
            form.Switch(
                "Look through a selected camera",
                vm.Draft.Camera.LookThroughSelectedCamera,
                next => vm.Draft.Camera.LookThroughSelectedCamera = next,
                "Selecting a camera in the sidebar switches the view to it");
            form.Switch(
                "Update camera orbit with actor position",
                vm.Draft.Camera.UpdateOrbitWithActorPosition,
                next => vm.Draft.Camera.UpdateOrbitWithActorPosition = next,
                "The native GPose pivot follows a moved actor after release; locked cameras are unchanged");
        });
        page.Section("Speed keys", form =>
        {
            form.PairRows();
            form.Slider(
                "Shift",
                vm.Draft.Camera.FastMultiplier,
                1f,
                10f,
                next => vm.Draft.Camera.FastMultiplier = next,
                format: "0.0×",
                help: "Holding Shift multiplies the fly speed by this");
            form.Slider(
                "Ctrl",
                vm.Draft.Camera.SlowMultiplier,
                0.05f,
                1f,
                next => vm.Draft.Camera.SlowMultiplier = next,
                format: "0.00×",
                help: "Holding Ctrl multiplies the fly speed by this");
            form.EndPair();
        });
        page.Section("Game input", form =>
        {
            form.Switch(
                "Keep flight keys from the game",
                vm.Draft.Camera.ConsumeModifiersWhileFlying,
                next => vm.Draft.Camera.ConsumeModifiersWhileFlying = next,
                "Keep vertical movement keys, Shift and Ctrl from reaching the game while flying");
            form.Switch(
                "Keep bound keys from the game",
                vm.Draft.Camera.KeepBoundKeysFromGame,
                next => vm.Draft.Camera.KeepBoundKeysFromGame = next,
                "A key Poser binds never reaches the game's own keybind");
            form.Switch(
                "Flip fly keys past 90°",
                vm.Draft.Camera.FlipBindsPastNinety,
                next => vm.Draft.Camera.FlipBindsPastNinety = next,
                "Once the camera is rolled more than a quarter turn, sideways and up keys swap so they still move you the way the screen shows");
        });
    }

    private static void DrawUi(
        SettingsViewModel vm,
        PageScope page)
    {
        page.Section("Layout", form =>
        {
            form.Switch(
                "Tree guide lines",
                vm.Draft.UI.ShowTreeGuides,
                next => vm.Draft.UI.ShowTreeGuides = next,
                "Lines in the sidebar show what belongs under what");
            form.Switch(
                "Swap rotation X and Y",
                vm.Draft.UI.SwapRotationXY,
                next => vm.Draft.UI.SwapRotationXY = next,
                "The rotation row shows its first two columns the other way round; the pose itself is unchanged");
        }, divider: false);
        page.Section("Visibility", form =>
        {
            form.Switch(
                "Hide handles by default",
                vm.Draft.UI.HideHandlesByDefault,
                next => vm.Draft.UI.HideHandlesByDefault = next,
                "Hide world handles and their gizmos unless you explicitly show them. Inspector controls and bone visibility are unchanged.");
            form.Switch(
                "Show while the game UI is hidden",
                vm.Draft.UI.ShowInGPose,
                next => vm.Draft.UI.ShowInGPose = next,
                "Poser stays on screen when GPose hides the game's own interface");
            form.Switch(
                "Show in cutscenes",
                vm.Draft.UI.ShowInCutscene,
                next => vm.Draft.UI.ShowInCutscene = next,
                "Poser stays on screen during cutscenes");
            form.Switch(
                "Show after you hide the HUD",
                vm.Draft.UI.ShowWhenGameUiHidden,
                next => vm.Draft.UI.ShowWhenGameUiHidden = next,
                "Poser stays on screen after Scroll Lock hides the HUD, or the game hides it for you");
        });
        page.Section("Reset", form => ResetRow(
            vm,
            form,
            ConfigResetScope.UI,
            "UI settings",
            "Puts the layout, visibility, key bindings, theme, accent, window opacity and blur, the gizmo hiding and diagnostics switches, and remembered window positions back"));
    }

    private static readonly string[] PresetLabels =
        ["Poser", "Brio", "Ktisis"];
    private const float KeybindSlotWidth = 132f;
    private const string UnboundCaption = "Unbound";

    private static readonly string[] Directions =
        ["Up", "Up right", "Right", "Down right", "Down", "Down left", "Left", "Up left"];
    private static readonly string[] WheelChoices =
        ["Unassigned", .. KeybindRegistry.Commands.Select(action => action.Id)];

    private static void DrawKeybinds(
        SettingsViewModel vm,
        PageScope page)
    {
        page.Section("Preset", form =>
        {
            form.Segmented(
                "Chords from",
                PresetLabels,
                vm.PresetIndex,
                next =>
                {
                    vm.PresetIndex = next;
                    vm.PresetArmed = false;
                    vm.PresetStatus = string.Empty;
                },
                help: "Which tool's keyboard layout to take");
            form.Actions(
                string.Empty,
                actions => actions.Button(
                    vm.PresetArmed ? "Confirm preset" : "Apply preset",
                    () => ApplyPreset(vm),
                    variant: vm.PresetArmed
                        ? ButtonVariant.Primary
                        : ButtonVariant.Secondary));
            form.Status(
                vm.RebindingAction != null
                    ? vm.RebindProbe
                    : vm.PresetStatus.Length > 0
                        ? vm.PresetStatus
                        : "Click a slot below to rebind it. Escape cancels, "
                            + "Backspace clears it.",
                warning: vm.PresetArmed);
        }, divider: false);

        page.Section("Radial menu", form =>
        {
            var menu = vm.Wheel;
            if (menu.Path.Length > 0)
                form.Actions(menu.Title, actions => actions.Button("Back", menu.Back));
            for (int i = 0; i < Directions.Length; i++)
            {
                int slot = i;
                string item = menu.Items[i];
                form.Dropdown(Directions[i], WheelChoices, Math.Max(0, Array.IndexOf(WheelChoices, item)),
                    index => menu.Assign(slot, index == 0 ? "" : WheelChoices[index]),
                    actions: actions => actions.Button(menu.HasChildren(slot) ? "Edit submenu" : "Add submenu",
                        () => menu.EditChildren(slot), disabled: item.Length == 0,
                        help: "Adding actions turns this direction into a submenu. Clear its eight directions to restore the single action."));
            }
            form.Actions(string.Empty, actions => actions.Button("Reset menu",
                () => vm.Wheel = new(new UIConfiguration())));
        });

        foreach (var (group, start, count) in KeybindGroups)
            page.Section(group, form =>
            {
                for (int i = start; i < start + count; i++)
                    DrawKeybindRow(vm, form, KeybindRegistry.Actions[i]);
                form.Gap();
                form.Actions(
                    string.Empty,
                    actions => actions.Button(
                        "Reset group",
                        () => ResetKeybindGroup(vm, group, start, count),
                        variant: ButtonVariant.Danger,
                        help: "Put this group's chords back to Poser's defaults"),
                    alignRight: true);
            });
    }
    private static void ResetKeybindGroup(
        SettingsViewModel vm, string group, int start, int count)
    {
        for (int i = start; i < start + count; i++)
            vm.Bindings[KeybindRegistry.Actions[i].Id] =
                KeybindRegistry.Default(KeybindRegistry.Actions[i].Id);
        vm.RebindingAction = null;
        vm.PresetArmed = false;
        vm.BindingRevision++;
        vm.PresetStatus =
            $"{group} chords are back to Poser's defaults. Save to keep them.";
    }
    private static readonly (string Group, int Start, int Count)[]
        KeybindGroups = BuildKeybindGroups();

    private static (string, int, int)[] BuildKeybindGroups()
    {
        var groups = new List<(string Group, int Start, int Count)>();
        var actions = KeybindRegistry.Actions;
        for (int i = 0; i < actions.Count; i++)
        {
            if (groups.Count > 0
                && string.Equals(
                    groups[^1].Group, actions[i].Group, StringComparison.Ordinal))
            {
                groups[^1] = groups[^1] with { Count = groups[^1].Count + 1 };
                continue;
            }
            groups.Add((actions[i].Group, i, 1));
        }
        return groups.ConvertAll(
            entry => (entry.Group, entry.Start, entry.Count)).ToArray();
    }

    private static void DrawKeybindRow(
        SettingsViewModel vm,
        FormScope form,
        KeybindAction action)
    {
        var slots = vm.Bindings[action.Id];
        form.Actions(
            action.Id,
            actions =>
            {
                DrawKeybindSlot(vm, actions, action, slots, 0);
                DrawKeybindSlot(vm, actions, action, slots, 1);
            },
            help: action.Help,
            labelContent: row => DrawKeybindLabel(vm, action.Id, row));
        var conflicts = vm.Conflicts;
        var others = conflicts.TryGetValue(
                new KeybindRegistry.SlotRef(action.Id, 0), out var primary)
            ? primary
            : conflicts.TryGetValue(
                new KeybindRegistry.SlotRef(action.Id, 1), out var secondary)
                ? secondary
                : null;
        if (others is { Count: > 0 })
            form.Status(
                "Also bound to " + string.Join(", ", others) + ".",
                warning: true);
    }

    private static void DrawKeybindLabel(
        SettingsViewModel vm, string action, FormRowScope row)
    {
        bool ownsFeedback = vm.RebindRefusalAction == action;
        float progress = Motion.Progress(
            ImGui.GetID($"##keybind-feedback-{action}"),
            ownsFeedback && vm.RebindingAction == action
                && ImGui.GetTime() < vm.RebindRefusalUntil,
            ActiveTheme.Motion.Slow);
        float opacity = new Transition(0f, Easing.EaseInOut).Evaluate(progress);
        var size = new Vector2(row.LabelWidth, row.RowHeight * row.Scale);
        if (size.X <= 0f) return;
        var style = new TextStyle { Size = ActiveTheme.Typography.LabelSize };
        var normal = ActiveTheme.FormLabel;
        normal.W *= 1f - opacity;
        TextInBand(row.Origin, size, action,
            style with { Color = normal }, TextConstraint.Truncate(size.X));
        if (ownsFeedback && opacity > 0f)
        {
            var warning = ActiveTheme.Warning;
            warning.W *= opacity;
            TextInBand(row.Origin, size, vm.RebindRefusal,
                style with { Color = warning }, TextConstraint.Truncate(size.X));
        }
    }

    private static void DrawKeybindSlot(
        SettingsViewModel vm,
        ActionScope actions,
        KeybindAction action,
        KeybindSlots slots,
        int slot)
    {
        bool capturing = vm.RebindingSlot == slot
            && string.Equals(vm.RebindingAction, action.Id, StringComparison.Ordinal);
        string chord = slots[slot];
        actions.Button(
            capturing
                ? "Press a key"
                : chord.Length > 0 ? chord : UnboundCaption,
            () =>
            {
                vm.RebindingAction = capturing ? null : action.Id;
                vm.RebindingSlot = slot;
                vm.PresetArmed = false;
                vm.RebindRefusalUntil = 0;
                vm.RebindHeld.Clear();
                foreach (var (key, imguiKey) in KeyChordInput.CapturableTokens())
                    if (vm.KeyDown(key) || ImGui.IsKeyDown(imguiKey))
                        vm.RebindHeld.Add(key);
            },
            style: ControlStyle.Workspace with
            {
                Width = UiWidth.Fixed(KeybindSlotWidth),
            },
            help: slot == 0
                ? "Primary chord — click to rebind"
                : "Secondary chord — click to rebind",
            id: slot == 0 ? "primary" : "secondary");
    }
    private static void ApplyPreset(SettingsViewModel vm)
    {
        string name = PresetLabels[vm.PresetIndex];
        if (!vm.PresetArmed)
        {
            vm.PresetArmed = true;
            vm.PresetStatus = $"{name} chords replace every binding below, "
                + "both slots. Press Confirm preset to apply.";
            return;
        }
        vm.PresetArmed = false;
        vm.RebindingAction = null;
        vm.Bindings = KeybindRegistry.Bindings((KeybindPreset)vm.PresetIndex);
        vm.BindingRevision++;
        vm.PresetStatus = $"{name} chords loaded. Save to keep them.";
    }

    private static void DrawAbout(
        SettingsViewModel vm,
        PageScope page)
    {
        page.Section("About", form =>
        {
            form.ReadOnly("Poser", vm.Version);
            form.Actions("Updates", actions => actions.Button(
                "Release notes",
                () => vm.OnOpenReleaseNotes?.Invoke(),
                help: "Browse all release notes through your installed version"));
            form.Actions("Source", actions => actions.Button(
                "Open repository",
                () => vm.OnOpenRepository?.Invoke()));
            form.Actions("Issue", actions => actions.Button(
                "Report an issue",
                () => vm.OnReportIssue?.Invoke(),
                help: "Save a report to attach"));
            form.Status(
                "Coded with the use of AI.");
        }, divider: false);
        page.Section("Derived from", form =>
        {
            form.Actions("Repositories", actions =>
            {
                foreach (var project in Documents.Config.FirstRunNotice.Upstream)
                    actions.Button(
                        project.Name,
                        () => vm.OnOpenUrl?.Invoke(project.Url),
                        help: project.Url);
            });
            foreach (var project in Documents.Config.FirstRunNotice.Upstream)
                form.ReadOnly(project.Name, project.Credit);
            form.Status(
                "Poser is derivative of and heavily inspired by these projects.");
        });
        page.Section("Integrations", form =>
        {
            foreach (var integration in vm.Integrations)
                form.ReadOnly(
                    integration.Name,
                    integration.Available ? "Available" : integration.Detail,
                    unavailable: !integration.Available,
                    help: integration.Available
                        ? $"Poser can talk to {integration.Name}"
                        : $"Poser cannot talk to {integration.Name}; the "
                            + "features that need it are unavailable");
            if (vm.Integrations.Count == 0)
                form.Status("No integrations have been probed yet.");
            form.Actions(string.Empty, actions => actions.Button(
                "Refresh",
                () => vm.OnRefreshIntegrations?.Invoke(),
                help: "Ask each plugin again whether it is there"));
        });
    }
    private static void CaptureRebind(SettingsViewModel vm)
    {
        if (vm.RebindingAction is not { } action
            || !vm.Bindings.TryGetValue(action, out var slots))
        {
            vm.RebindingAction = null;
            vm.RebindHeld.Clear();
            return;
        }

        // The capture reads the GAME's key state — the same source the
        // runtime matcher fires from — because ImGui key events never
        // reach an unfocused widget. Edge detection is manual: a key
        // already down when the capture armed stays ignored until it has
        // been released once.
        var io = ImGui.GetIO();

        vm.RebindProbe =
            "Press a chord. Escape cancels, Backspace clears the slot.";

        if (vm.KeyDown(Dalamud.Game.ClientState.Keys.VirtualKey.ESCAPE)
            || ImGui.IsKeyDown(ImGuiKey.Escape))
        {
            vm.RebindingAction = null;
            vm.RebindHeld.Clear();
            return;
        }

        if (vm.KeyDown(Dalamud.Game.ClientState.Keys.VirtualKey.BACK)
            || ImGui.IsKeyDown(ImGuiKey.Backspace))
        {
            slots[vm.RebindingSlot] = string.Empty;
            vm.BindingRevision++;
            vm.RebindingAction = null;
            vm.RebindHeld.Clear();
            return;
        }

        foreach (var (key, imguiKey) in KeyChordInput.CapturableTokens())
        {
            bool down = vm.KeyDown(key) || ImGui.IsKeyDown(imguiKey);
            if (!down)
            {
                vm.RebindHeld.Remove(key);
                continue;
            }
            if (vm.RebindHeld.Contains(key))
                continue;
            var chord = new KeyChord(
                io.KeyCtrl || vm.KeyDown(
                    Dalamud.Game.ClientState.Keys.VirtualKey.CONTROL),
                io.KeyShift || vm.KeyDown(
                    Dalamud.Game.ClientState.Keys.VirtualKey.SHIFT),
                io.KeyAlt || vm.KeyDown(
                    Dalamud.Game.ClientState.Keys.VirtualKey.MENU),
                (KeyCode)(int)key);
            var holder = KeybindRegistry.Holder(vm.Bindings, new(action, vm.RebindingSlot), chord);
            if (holder != null)
            {
                vm.RebindRefusal = $"Already bound to {holder}";
                vm.RebindRefusalAction = action;
                vm.RebindRefusalUntil = ImGui.GetTime() + 2.5;
                vm.RebindHeld.Add(key);
                return;
            }
            slots[vm.RebindingSlot] = chord.ToString();
            vm.BindingRevision++;
            vm.RebindingAction = null;
            vm.RebindHeld.Clear();
            vm.RebindRefusalUntil = 0;
            return;
        }
    }
}
