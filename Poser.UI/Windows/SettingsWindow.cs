using Poser.Application.Settings;
using Poser.Domain.Scene;
using System;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Poser.Application.Integration;
using Poser.UI.Views;

using Poser.Domain.Cameras;
using Poser.UI.Widgets;
using Poser.Domain;
using Poser.Domain.Preferences;
using Poser.Documents.Config;
using Poser.Documents.Library;
using Poser.Application.Library;

namespace Poser.UI;
public class SettingsWindow : Window
{
#if DEBUG
    /// <summary>Effective config and the Settings window's live preview value.
    /// They can differ until the preview frame applies or Cancel restores it.</summary>
    public (bool Effective, bool Preview) DebugFriendlyBoneNames() =>
        (_configuration.Visual.Skeleton.ShowFriendlyBoneNames,
            _vm.Draft.Skeleton.ShowFriendlyBoneNames);
#endif

    private SettingsViewModel _vm = new();
    private readonly SettingsView.SearchSettle _search = new();
    public bool IsRebindingShortcut => IsOpen && _vm.RebindingAction != null;
    private readonly IPenumbraPort _penumbra;
    private readonly IGlamourerPort _glamourer;
    private readonly ICustomizePlusPort _customizePlus;
    private readonly Controls.IssueReportModal _issueReport;
    private readonly Dalamud.Plugin.Services.IKeyState _keyState;
    private readonly Dalamud.Plugin.Services.IPluginLog _log;
    private readonly IPoseLibraryService _library;
    private readonly UserNotices _notices;
    private readonly ReleaseNotesState _releaseNotes;
    private bool _openLibrary;
    private bool _openSkeleton;

    private readonly ConfigurationService _configuration;

    public SettingsWindow(
        ConfigurationService configuration,
        Dalamud.Plugin.Services.IKeyState keyState,
        Dalamud.Plugin.Services.IPluginLog log,
        IPenumbraPort penumbra,
        IGlamourerPort glamourer,
        ICustomizePlusPort customizePlus,
        Controls.IssueReportModal issueReport,
        IPoseLibraryService library,
        UserNotices notices,
        ReleaseNotesState releaseNotes)
        : base($"Settings###{PluginConstants.PluginName}_settings",
            ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoBackground |
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse |
            ImGuiWindowFlags.NoResize)
    {
        _configuration = configuration;
        _penumbra = penumbra;
        _glamourer = glamourer;
        _customizePlus = customizePlus;
        _issueReport = issueReport;
        _keyState = keyState;
        _log = log;
        _library = library;
        _notices = notices;
        _releaseNotes = releaseNotes;
        WireRuntime();
        RespectCloseHotkey = false;
    }

    /// <summary>Connects shortcut capture to the game's key state and logger.
    /// These delegates belong to the current view model; replacing it drops them.</summary>
    private void WireRuntime()
    {
        // The indexer throws for untracked keys, including some punctuation
        // codes. Check validity before reading each key during capture.
        _vm.KeyDown = key =>
            _keyState.IsVirtualKeyValid(key) && _keyState[key];
        _vm.DebugLog = message => _log.Debug(message);
    }

    private readonly Dalamud.Interface.ImGuiFileDialog.FileDialogManager _folderDialog = new();

    public override void OnOpen()
    {
        _vm = BuildViewModel(_configuration.Draft());
        _configuration.Preview(_vm.Draft);
        WireRuntime();
        if (_openLibrary)
        {
            _vm.Category = SettingsView.LibraryPage;
            _vm.Search = string.Empty;
            _vm.ResetPageScroll = true;
            _openLibrary = false;
        }
        if (_openSkeleton)
        {
            _vm.Category = SettingsView.SkeletonPage;
            _vm.Search = string.Empty;
            _vm.ResetPageScroll = true;
            _openSkeleton = false;
        }
    }

    public void OpenSkeleton()
    {
        if (IsOpen)
        {
            _vm.Category = SettingsView.SkeletonPage;
            _vm.Search = string.Empty;
            _vm.ResetPageScroll = true;
        }
        else
        {
            _openSkeleton = true;
            IsOpen = true;
        }
    }

    public void OpenLibrary()
    {
        if (IsOpen)
        {
            _vm.Category = SettingsView.LibraryPage;
            _vm.Search = string.Empty;
            _vm.ShowSourceIssues = false;
            _vm.ResetPageScroll = true;
        }
        else
        {
            _openLibrary = true;
            IsOpen = true;
        }
    }

    public override void OnClose()
    {
        _configuration.Preview(null);
    }

    public override void PreDraw()
    {
        base.PreDraw();
        FloatingSurface.PushPanelStyle();
        Size = new Vector2(SettingsView.DesignWidth, SettingsView.DesignHeight);
        SizeCondition = ImGuiCond.Always;
    }

    public override void PostDraw()
    {
        FloatingSurface.PopPanelStyle();
        base.PostDraw();
    }

    public override void Draw()
    {
        var min = ImGui.GetWindowPos();
        var owner = Interactive.BeginOwner(
            "poser-settings",
            InteractionLayer.Window,
            min,
            min + ImGui.GetWindowSize());
        try
        {
            _vm.SourceSnapshot = _library.Snapshot;
            _vm.SourceScanBusy = _library.IsScanning;
            var before = Appearance(_vm.Draft);
            SettingsView.Draw(_vm, _search, min);
            _folderDialog.Draw();
            if (IsOpen && before != Appearance(_vm.Draft))
                _configuration.Preview(_vm.Draft);
        }
        finally
        {
            Interactive.EndOwner(owner);
        }
    }

    private SettingsViewModel BuildViewModel(PoserConfiguration c)
    {
        var vm = new SettingsViewModel
        {
            Category = 0,
            ResetPageScroll = true,
            Draft = c,
            InitialPlacement = c.DefaultSpawnPlacement,
            AutoSaveIntervalSeconds = c.AutoSave.IntervalSeconds,
            SceneSnapshotsMaxKept = c.AutoSave.MaxSceneSnapshots,
            Library = new LibrarySettingsDraft(c.Library),

            ConfigLoadFailure = _configuration.LoadFailure,

            Version = System.Version.Parse(_releaseNotes.Version).ToString(3),
            OnSave = SaveToConfig,
            OnResetConfig = ResetConfig,
            OnCancel = () => IsOpen = false,
            OnClose = () => IsOpen = false,
        };
        vm.OnRefreshIntegrations = () => ReadIntegrations(vm);
        vm.OnBrowseFolder = (start, chosen) =>
            _folderDialog.OpenFolderDialog(
                "Choose folder",
                (ok, path) =>
                {
                    if (ok && !string.IsNullOrWhiteSpace(path))
                        chosen(path);
                },
                string.IsNullOrWhiteSpace(start) ? null : start);
        vm.OnReportIssue = _issueReport.Open;
        vm.OnOpenReleaseNotes = _releaseNotes.Open;
        vm.OnOpenRepository = () =>
            Process.Start(new ProcessStartInfo("https://github.com/midona-rhel/Poser") { UseShellExecute = true });
        vm.OnOpenUrl = url => Dalamud.Utility.Util.OpenLink(url);
        // The open button is only enabled for a saved row whose folder the
        // last scan found, but the folder can be removed after that scan.
        vm.OnOpenSource = source =>
        {
            var path = source.Path;
            try
            {
                if (!System.IO.Directory.Exists(path))
                {
                    _notices.Report(Outcome.Fail($"Folder '{path}' is missing or inaccessible. No folder was created."), "Source folders ▸ Open folder");
                    return;
                }
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _notices.Report(Outcome.Fail($"Could not open '{path}': {ex.Message}"), "Source folders ▸ Open folder");
            }
        };
        vm.OnRetrySources = () =>
        {
            vm.LibraryStatus = string.Empty;
            _library.RequestScan();
        };
        vm.OnRepairSource = issue =>
        {
            if (LibrarySettingsDraft.TryRepair(issue, out var detail))
                _notices.Done("Folder created. Retrying saved sources.");
            else
                _notices.Report(Outcome.Fail(detail), "Create folder");
            _library.RequestScan();
        };

        ReadIntegrations(vm);
        vm.Bindings = KeybindRegistry.Resolve(c.UI.Bindings);
        vm.Wheel = new(c.UI);
        vm.BindingRevision++;
        return vm;
    }
    private void ReadIntegrations(SettingsViewModel vm)
    {
        vm.Integrations.Clear();
        vm.Integrations.Add(new IntegrationStatusVm(
            "Penumbra",
            _penumbra.Penumbra.Available,
            _penumbra.Penumbra.Detail));
        vm.Integrations.Add(new IntegrationStatusVm(
            "Glamourer",
            _glamourer.Glamourer.Available,
            _glamourer.Glamourer.Detail));
        vm.Integrations.Add(new IntegrationStatusVm(
            "Customize+",
            _customizePlus.CustomizePlus.Available,
            _customizePlus.CustomizePlus.Detail));
    }
    private void ResetConfig(ConfigResetScope scope)
    {
        if (!_configuration.Reset(scope))
        {
            _notices.Report(Outcome.Fail(_configuration.SaveFailure), "Reset");
            return;
        }

        // A confirmed reset leaves edits to the other pages in the form.
        var previous = _vm;
        if (scope == ConfigResetScope.All)
            _vm = BuildViewModel(_configuration.Draft());
        else
        {
            ConfigurationService.ResetSection(_vm.Draft, scope);
            if (scope == ConfigResetScope.UI)
            {
                _vm.Bindings = KeybindRegistry.Resolve(_vm.Draft.UI.Bindings);
                _vm.Wheel = new(_vm.Draft.UI);
                _vm.BindingRevision++;
            }
        }
        _vm.Category = previous.Category;
        _vm.Search = previous.Search;
        _vm.ResetStatus = "Defaults restored.";
        _configuration.Preview(_vm.Draft);
        WireRuntime();
    }

    private void SaveToConfig()
    {
        var next = _vm.Draft;
        var current = _configuration.Draft();
        if (!_vm.Library.TryApply(current.Library, out var detail))
        {
            _vm.LibraryStatus = detail;
            _notices.Report(Outcome.Fail(detail), "Settings ▸ Save", refusal: true);
            _vm.Category = SettingsView.LibraryPage;
            return;
        }
        next.AutoSave.IntervalSeconds = (int)MathF.Round(_vm.AutoSaveIntervalSeconds);
        next.AutoSave.MaxSceneSnapshots = (int)MathF.Round(_vm.SceneSnapshotsMaxKept);
        next.UI.RadialActions = [.. _vm.Wheel.Root];
        next.UI.RadialSubmenus = _vm.Wheel.Submenus();
        next.UI.Bindings = _vm.Bindings;
        if (_configuration.SaveSettings(current, next, _vm.InitialPlacement))
            IsOpen = false;
        else
            _notices.Report(Outcome.Fail(_configuration.SaveFailure), "Settings ▸ Save");
    }

    // Only the theme and bone labels need a notification. The overlays read their sizes and colors directly.
    private static (int, int, float, bool, bool) Appearance(PoserConfiguration c) =>
        ((int)c.UI.Theme, c.UI.AccentIndex, c.UI.FillOpacity, c.UI.BackdropBlur, c.Skeleton.ShowFriendlyBoneNames);
}
