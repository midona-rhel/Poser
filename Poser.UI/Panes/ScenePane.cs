using Poser.Domain;
using Poser.Domain.Identity;
using Poser.Domain.Scene;
using Poser.Application.Scene;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Poser.Domain.Operations;
using Dalamud.Bindings.ImGui;
using Poser.UI.Widgets;
using Poser.Domain.Library;
using Poser.Documents.Files;
using Poser.Documents.Library;
using Poser.Application.Library;
using Poser.Application.Settings;
using Poser.Application.World;
using static Poser.UI.Widgets.ButtonWidgets;
using static Poser.UI.Widgets.DialogWidgets;
using static Poser.UI.Widgets.PageForm;
using static Poser.UI.Widgets.ScrollRegionWidgets;
using static Poser.UI.Widgets.TextInputWidgets;
using static Poser.UI.Widgets.TextWidgets;
using static Poser.UI.Widgets.Themes;

namespace Poser.UI;

/// <summary>
/// Draws the scene and item file dialogs and reports the result of each operation.
/// </summary>
public sealed class ScenePane
{
    private readonly ISceneWorkflow _workflow;
    private readonly LibrarySceneActions _libraryScene;
    private readonly ConfigurationService _config;
    private readonly LibrarySceneSave _librarySave;

    private readonly FileDialog _saveBrowser =
        new("Save Scene", new[] { SceneFile.Extension }, isSaveMode: true);
    private readonly FileDialog _loadBrowser =
        new("Load Scene", new[] { SceneFile.Extension });
    /// <summary>Shared file dialog for scene-entry imports. Entry kind is
    /// inferred from the extension.</summary>
    private readonly FileDialog _entryBrowser =
        new("Add from file", new[]
        {
            SceneFile.ActorEntryExtension,
            SceneFile.PropEntryExtension,
            SceneFile.WorldObjectEntryExtension,
            SceneFile.OverlayEntryExtension,
            SceneFile.GroupEntryExtension,
            SceneFile.LightEntryExtension,
            SceneFile.CameraEntryExtension,
            SceneFile.EnvironmentEntryExtension,
        });

    /// <summary>
    /// Starts the file dialogs in the Library scenes folder, then remembers
    /// the last chosen folder for this session.
    /// </summary>
    private readonly global::Poser.UI.Controls.RememberedFolder _folder;

    private string _description = string.Empty;

    private ProgressDelay _readDelay;
    private string? _verdictPath;
    private (long Length, DateTime Modified)? _version;
    // Revisiting a file uses its previous read only while its version still matches.
    private readonly Dictionary<string, ((long Length, DateTime Modified)? Version, Task<SceneMetadataReadOutcome> Read)>
        _previews = new(StringComparer.Ordinal);
    private SceneMetadataReadOutcome? _metadata;
    private IReadOnlyList<string> _counts = [];

    private readonly Controls.EntityNameModal _names;
    private readonly UserNotices _notices;

    /// <summary>Current place information used to warn when the highlighted
    /// scene was captured in a different territory.</summary>
    private readonly IPlaceService _place;

    /// <summary>Shared options for the next scene load, including loads
    /// initiated by library tiles.</summary>
    private readonly SceneLoadPreferences _preferences;

    private SceneLoadOptions Options
    {
        get => _preferences.Options;
        set => _preferences.Options = value;
    }

    /// <summary>Shared options for the next scene save.</summary>
    private SceneSaveOptions SaveOptions
    {
        get => _preferences.SaveOptions;
        set => _preferences.SaveOptions = value;
    }

    /// <summary>
    /// Both save dialogs use the same options.
    /// </summary>
    private const string AppearanceHelp = "Embeds appearance files";
    private const string AnimationHelp =
        "Saves what each actor (and its mount or minion) is playing and only your bone edits, so a load plays on from there instead of a baked pose";

    /// <summary>
    /// The last operation reported in a notification. The result remains
    /// available across frames, but its notification should appear only once.
    /// </summary>
    private Guid? _notifiedOperation;

    /// <summary>
    /// Height of the load options panel, updated after measuring its contents.
    /// </summary>
    private float _optionsBandHeight = 92f;

    public void AskSaveEntry(SelectionId target, string noun, string name) =>
        _names.Open($"Save {noun} to library", name, entry =>
            _notices.Report(_librarySave.SaveEntry(target, entry), "Save to library", refusal: true));

    /// <summary>A pane's "Save to file…": the same entry save, written to
    /// the path the dialog chose.</summary>
    public bool SaveEntryTo(SelectionId target, string path, bool createOnly) =>
        _notices.Report(_librarySave.SaveEntryTo(target, path, createOnly), "Save to file", refusal: true);

    public void AskSaveGroup(IReadOnlyList<SelectionId> members, string name) =>
        _names.Open("Save group to library", name, entry =>
            _notices.Report(_librarySave.SaveGroup(members, entry), "Save to library", refusal: true));

    /// <summary>Opens an entry file using the configured spawn placement.
    /// <paramref name="control"/> is the name of the button or row that
    /// opened the dialog; a failure is reported under it.</summary>
    public void OpenEntryLoad(string control) =>
        _folder.Open(_entryBrowser,
            path => LoadEntry(path, _config.Config.DefaultSpawnPlacement, control));

    /// <summary>Uses the Library's placement and entry loader, reporting failures in this pane.</summary>
    public void LoadEntry(string path, global::Poser.Domain.Scene.ObjectPlacementMode mode, string control) =>
        _notices.Report(_libraryScene.SpawnEntry(path,
            Poser.Documents.Library.LibraryScanner.KindOf(path), mode), control, refusal: true);

    public ScenePane(
        ISceneWorkflow workflow,
        LibrarySceneActions libraryScene,
        ConfigurationService config,
        IPlaceService place,
        SceneLoadPreferences preferences,
        UserNotices notices,
        LibrarySceneSave librarySave,
        Controls.EntityNameModal names)
    {
        _config = config;
        _preferences = preferences;
        _workflow = workflow;
        _libraryScene = libraryScene;
        _place = place;
        _notices = notices;
        _names = names;
        _librarySave = librarySave;
        _folder = new(config.Config.Library.EnsureSceneRootExists());

        // The verdict column shows metadata for the highlighted file or a
        // centered empty state when none is highlighted.
        var verdict = new FileSidePanel(220f, DrawVerdictPanel);
        _loadBrowser.SidePanels.Add(verdict);
        // The highlighted path decides whether the restore options can be edited.
        var band = new FileSidePanel(_optionsBandHeight, DrawLoadOptionsBand);
        _loadBrowser.BottomPanel = band;
        // Keep content options beside the save destination.
        _saveBrowser.BottomPanel =
            new FileSidePanel(SaveBandHeight, DrawSaveOptionsBand);
    }

    private bool _librarySaveOpen;
    private string _librarySaveName = string.Empty;

    /// <summary>
    /// Dialog identity for saving a named scene directly into the Library.
    /// </summary>
    private readonly string _librarySaveWindowId = $"##scene-library-save-{Guid.NewGuid():N}";

    public void RequestLibrarySave()
    {
        _librarySaveName = string.Empty;
        _librarySaveOpen = true;
    }

    private void DrawLibrarySaveModal()
    {
        if (!_librarySaveOpen)
            return;
        Dialog(
            _librarySaveWindowId,
            _librarySaveOpen,
            next => _librarySaveOpen = next,
            "Save scene to library",
            height: ActiveTheme.Floating.BarHeight * 2 + ActiveTheme.Controls.FormRowHeight * 2 + ActiveTheme.Page.Inset * 3,
            body: () =>
        {
            TextInput(
                "##scene-library-save-name", _librarySaveName,
                next => _librarySaveName = next,
                placeholder: "Scene name");
            PageForm.Section("##scene-library-options", string.Empty, ImGui.GetCursorScreenPos(),
                ImGui.GetContentRegionAvail().X, true, null, DrawSaveOptions, divider: false);
        },
            footer: () =>
        {
            bool submit = DialogHasKeyboardFocus() && (
                ImGui.IsKeyPressed(ImGuiKey.Enter, repeat: false) ||
                ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, repeat: false));
            if (Button("Cancel", id: "scene-library-save-cancel"))
                _librarySaveOpen = false;
            ImGui.SameLine(0f, 8f *
                Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
            if (Button(
                    "Save",
                    variant: ButtonVariant.Primary,
                    id: "scene-library-save-confirm") || submit)
            {
                var name = _librarySaveName.Trim();
                if (name.Length == 0)
                    name = "Scene";
                _notices.Report(_librarySave.SaveScene(name, SaveOptions), "Save to library", refusal: true);
                _librarySaveOpen = false;
            }
        });
    }

    public void DrawBrowsers()
    {
        _saveBrowser.Draw();
        DrawLibrarySaveModal();
        _loadBrowser.Draw();
        if (!_loadBrowser.IsOpen)
            SelectPreview(null);
        _entryBrowser.Draw();

        // Loads can finish while another tab is selected.
        if (!_workflow.Busy &&
            _workflow.Progress is { Outcome: { } outcome } progress &&
            _workflow.Receipt is { } receipt)
            NotifyTerminal(progress, outcome, receipt);
    }

    private void NotifyTerminal(
        SceneProgress progress,
        SceneOutcome outcome,
        OperationReceipt receipt)
    {
        if (_notifiedOperation == receipt.OperationId)
            return;
        _notifiedOperation = receipt.OperationId;

        string action = progress.Kind == SceneOperationKind.Save
            ? "Saved" : "Loaded";
        if (outcome.State == OperationReceiptState.Applied)
        {
            string caveat = outcome.Entities.Any(entity =>
                entity.Kind == SceneOutcomeKind.Collection && entity.Degraded)
                ? " Some saved collections weren't available; those actors use your local appearance settings."
                : string.Empty;
            _notices.Done($"{action} {progress.FileName}.{caveat}");
            return;
        }

        _notices.Failed(outcome.Detail);
    }

    /// <summary>
    /// Label width in logical pixels for the compact option forms.
    /// </summary>
    private const float OptionsLabelColumn = 64f;

    /// <summary>
    /// Maximum load options height in logical pixels; larger contents scroll.
    /// </summary>
    private const float OptionsBandMaxHeight = 160f;

    private const string OptionsBandId = "##scene-load-options";

    /// <summary>
    /// Draws placement and session options beside category filters.
    /// Both columns scroll, and the panel grows only up to OptionsBandMaxHeight.
    /// </summary>
    private void DrawLoadOptionsBand(Vector2 origin, Vector2 size, string? path)
    {
        var forced = _libraryScene.ForcedOptions(path);
        float scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var theme = ActiveTheme;
        float inset = theme.Page.Inset;
        float regionWidth = (size.X / scale - inset) / 2f;
        float regionHeight = size.Y / scale - inset;
        float tallest = 0f;
        for (int column = 0; column < 2; column++)
        {
            int mount = column;
            ImGui.SetCursorScreenPos(new Vector2(
                origin.X + (inset + regionWidth * column) * scale,
                origin.Y + inset * scale));
            ScrollRegion(
                $"{OptionsBandId}-{column}",
                regionWidth,
                regionHeight,
                region =>
                {
                    var top = ImGui.GetCursorScreenPos();
                    float width = region.ContentWidth * scale;
                    float height = mount == 0
                        ? Section($"{OptionsBandId}-scene", top, width,
                            form => DrawSessionOptions(form, path, forced))
                        : Section($"{OptionsBandId}-include", top, width,
                            form => DrawIncludeOptions(form, forced));
                    ImGui.SetCursorScreenPos(new Vector2(top.X, top.Y + height));
                    ImGui.Dummy(new Vector2(1f, 1f));
                    tallest = MathF.Max(tallest, height / scale);
                });
        }

        float fitted = MathF.Min(OptionsBandMaxHeight, tallest + inset * 2f);
        if (MathF.Abs(fitted - _optionsBandHeight) > 0.5f)
        {
            _optionsBandHeight = fitted;
            var band = new FileSidePanel(fitted, DrawLoadOptionsBand);
            _loadBrowser.BottomPanel = band;
        }
    }

    private void DrawSessionOptions(FormScope form, string? path, SceneLoadOptions? forced)
    {
        form.Checkboxes(
            "Session",
            forced != null,
            fullWidth: false,
            new CheckItem(
                "Clear the session first",
                (forced ?? Options).ClearExistingScene,
                next => Options = Options with { ClearExistingScene = next },
                forced == null ? "Removes everything first" : "Snapshots replace the scene and restore all categories."));
        uint savedTerritory = path == _verdictPath ? _metadata?.TerritoryId ?? 0 : 0;
        var mode = _preferences.PlacementFor(path ?? string.Empty, savedTerritory,
            _place.Current.TerritoryId, _config.Config.DefaultSpawnPlacement);
        form.Dropdown("Placement", PlacementLabels.All, (int)mode,
            next =>
            {
                if (path is { } selected) _preferences.SetPlacement(selected, (ObjectPlacementMode)next);
                _config.Config.DefaultSpawnPlacement = (ObjectPlacementMode)next;
                _config.Save();
            },
            help: "Defaults to As saved when this scene was saved on the current map",
            disabled: path is null);
    }

    /// <summary>
    /// Snapshots always restore all categories.
    /// </summary>
    private void DrawIncludeOptions(FormScope form, SceneLoadOptions? forced) =>
        form.Checkboxes(
            "Include",
            forced != null,
            fullWidth: false,
            new CheckItem(
                "Actors", (forced ?? Options).IncludeActors,
                next => Options = Options with { IncludeActors = next },
                "Poses, companions and gaze"),
            new CheckItem(
                "Objects", (forced ?? Options).IncludeProps,
                next => Options = Options with { IncludeProps = next }),
            new CheckItem(
                "Lights", (forced ?? Options).IncludeLights,
                next => Options = Options with { IncludeLights = next }),
            new CheckItem(
                "Cameras", (forced ?? Options).IncludeCameras,
                next => Options = Options with { IncludeCameras = next }),
            new CheckItem(
                "Environment", (forced ?? Options).IncludeEnvironment,
                next => Options = Options with { IncludeEnvironment = next },
                "Time, weather and sky"),
            new CheckItem(
                "Overlays", (forced ?? Options).IncludeOverlays,
                next => Options = Options with { IncludeOverlays = next },
                "Dialogue and status nodes"),
            new CheckItem(
                "World objects", (forced ?? Options).IncludeWorldObjects,
                next => Options = Options with { IncludeWorldObjects = next }));

    // ── the save dialog's options band ───────────────────────────────────

    private static float SaveBandHeight => ActiveTheme.Controls.FormRowHeight * 2 + ActiveTheme.Page.Inset * 2;

    private void DrawSaveOptions(FormScope form)
    {
        form.PairRows(minimumColumnWidth: ActiveTheme.Form.LabelColumnWidth * 2);
        form.Switch("Include appearance files", SaveOptions.IncludeModdedAppearance,
            next => SaveOptions = SaveOptions with { IncludeModdedAppearance = next },
            help: AppearanceHelp);
        form.Switch("Include animation", SaveOptions.IncludeAnimation,
            next => SaveOptions = SaveOptions with { IncludeAnimation = next },
            help: AnimationHelp);
        form.EndPair();
    }

    private void DrawSaveOptionsBand(Vector2 origin, Vector2 size, string? path)
    {
        float inset = ActiveTheme.Page.Inset * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        PageForm.Section("##scene-save-options", string.Empty, origin + new Vector2(inset),
            MathF.Max(1f, size.X - inset * 2f), true, null, form =>
            {
                form.TextInput("Description", _description, value => _description = value,
                    placeholder: "Optional description");
                DrawSaveOptions(form);
            }, divider: false);
    }

    /// <summary>
    /// Draws a compact option form without a section heading.
    /// </summary>
    private static float Section(
        string id, Vector2 origin, float width, Action<FormScope> rows) =>
        PageForm.Section(
            id,
            string.Empty,
            origin,
            width,
            true,
            null,
            rows,
            divider: false,
            labelColumnWidth: OptionsLabelColumn,
            dense: true);

    // ── the load dialog's verdict column ─────────────────────────────────

    /// <summary>
    /// Shows the highlighted file's metadata and validation result.
    /// </summary>
    private void DrawVerdictPanel(Vector2 origin, Vector2 size, string? path)
    {
        var theme = ActiveTheme;
        float scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        float inset = theme.Spacing.Four * scale;
        float width = size.X - inset * 2f;
        if (!(width > 0f))
            return;

        SelectPreview(path);

        // Centre the prompt when no file is selected.
        if (path is null)
        {
            TextInBand(
                new Vector2(origin.X + inset, origin.Y),
                new Vector2(width, size.Y),
                "Choose a scene to see what is in it.",
                new TextStyle
                {
                    Size = theme.Typography.CaptionSize,
                    Color = theme.FormHint,
                },
                TextConstraint.Wrap(width, alignment: TextAlign.Center),
                TextAlign.Center);
            return;
        }

        var cursor = new Vector2(origin.X + inset, origin.Y + inset);
        float line = theme.Controls.FormRowHeight * scale;

        void Line(string text, Vector4 color, float size)
        {
            TextInBand(
                cursor,
                new Vector2(width, line),
                text,
                new TextStyle { Size = size, Color = color },
                TextConstraint.Truncate(width),
                TextAlign.Start,
                besideIcon: true);
            cursor.Y += line;
        }

        if (_metadata is not { } metadata)
        {
            if (_readDelay.Show(true))
                Line("Reading…", theme.TextDim, theme.Typography.LabelSize);
            return;
        }

        _readDelay = default;
        bool valid = metadata.Status == SceneEntryStatus.Valid;
        Line(
            valid ? "Valid scene" : StatusWordFor(metadata.Status),
            valid ? theme.Text : theme.TextDim,
            theme.Typography.LabelSize);

        if (!valid)
        {
            Line(
                metadata.Failure?.Detail ?? "The scene could not be read.",
                theme.FormHint,
                theme.Typography.CaptionSize);
            return;
        }

        if (!string.IsNullOrWhiteSpace(metadata.Description))
            Line(metadata.Description!, theme.FormHint, theme.Typography.CaptionSize);

        // A different map is a warning, not a reason to block loading.
        if (metadata.TerritoryId != 0)
        {
            bool elsewhere = metadata.TerritoryId != _place.Current.TerritoryId;
            string place = string.IsNullOrWhiteSpace(metadata.PlaceName)
                ? $"territory {metadata.TerritoryId}"
                : metadata.PlaceName!;
            Line(
                elsewhere ? $"Taken in {place} — you are somewhere else" : place,
                elsewhere ? theme.Warning : theme.FormHint,
                theme.Typography.CaptionSize);
        }

        foreach (var count in _counts)
            Line(count, theme.FormHint, theme.Typography.CaptionSize);

        // Show the stored format version and the file size.
        Line(
            $"{metadata.TypeName ?? "Scene"} v{metadata.FileVersion} · " +
            FormatBytes(_version?.Length ?? 0),
            theme.FormHint,
            theme.Typography.CaptionSize);

        if (metadata.SavedAt is { } saved)
        {
            Line(
                saved.ToLocalTime().ToString(
                    LibraryStamp.DateTimeFormat,
                    System.Globalization.CultureInfo.InvariantCulture),
                theme.FormHint,
                theme.Typography.CaptionSize);
        }
    }

    // The side panel draws before the placement controls. Both use the same result.
    private void SelectPreview(string? path)
    {
        var version = path == null ? null : FileLocation.Version(path);
        if (_verdictPath != path || _version != version)
        {
            _verdictPath = path;
            _version = version;
            _readDelay = default;
            _metadata = null;
        }
        if (path == null) return;
        if (!_previews.TryGetValue(path, out var preview) || preview.Version != version)
        {
            if (_previews.Count >= 64) _previews.Remove(_previews.Keys.First());
            preview = (version, Task.Run(() => SceneFileStore.ReadMetadata(path)));
            _previews[path] = preview;
        }
        if (_metadata == null && preview.Read.IsCompletedSuccessfully)
        {
            _metadata = preview.Read.Result;
            _counts = LibraryScanner.SceneCounts(_metadata);
        }
    }

    private static string StatusWordFor(SceneEntryStatus status) => status switch
    {
        SceneEntryStatus.Future => "Saved by a newer Poser",
        SceneEntryStatus.Oversized => "Too large to read",
        _ => "Cannot be read",
    };

    // ── actions ──────────────────────────────────────────────────────────

    public void OpenSave() => _folder.Open(_saveBrowser, path =>
        _notices.Report(_librarySave.SaveSceneTo(path, _description, SaveOptions, _saveBrowser.CreateOnly), "Save to file"));

    public void OpenLoad() => _folder.Open(_loadBrowser, path =>
        _notices.Report(_libraryScene.LoadScene(path, _config.Config.DefaultSpawnPlacement), "Load from file"));
}
