using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Poser.UI.Views;
using Poser.UI.Widgets;
using Poser.Domain.Library;
using Poser.Documents.Library;

namespace Poser.UI;

/// <summary>The auto-saves tab: scanning its folder and building a tile for each file.</summary>
public sealed partial class PoseLibraryPane
{
    private readonly List<PoseLibraryFolderRow> _autoFolders = [];
    private readonly List<PoseLibraryTileRow> _autoTiles = [];
    private int _legacyAutoSavesStart;
    private bool _autoPending;

    private void ClearAutoSaves()
    {
        _autoFolders.Clear();
        _autoTiles.Clear();
    }

    private void RequestAutoSaves()
    {
        _autoPending = true;
        _autoLibrary.RequestScan();
    }

    private void SyncAutoSaves()
    {
        if (_vm.Folders != _autoFolders || _autoFolders.Count == 0)
        {
            if (_autoFolders.Count > 0) ResetFileViews();
            ClearTileSelection();
            _vm.Folders = _autoFolders;
            _vm.Tiles = _autoTiles;
            _vm.SelectedFolder = 0;
            _vm.RailHeads = 0;
            _vm.ShowNoSources = false;
            _vm.EmptyText = NoAutoSavesText;
            _builtExtensions = _config.Config.Library.ShowFileExtensions;
            if (!_autoPending) RequestAutoSaves();
            SyncFolderRange();
            _refilter = true;
        }

        if (!_autoPending) return;
        var scan = _autoLibrary.TakeLatest();
        if (scan == null && _autoFolders.Count != 0) return;

        // Both roots are available immediately. Leave their counts blank
        // until the worker has finished listing the files.
        _autoPending = scan == null;
        BuildAutoSaveRows(scan ?? []);
    }

    /// <summary>Group scenes and legacy poses by day, keeping the scan's newest-first order.</summary>
    private void BuildAutoSaveRows(List<AutoSaveFolder> scan)
    {
        // Remember the selected folder row by its key. The rows are rebuilt
        // from scratch every time, so an index could point at a different day
        // after old auto-saves are removed.
        string? held = _vm.SelectedFolder > 0 && _vm.SelectedFolder < _vm.Folders.Count
            ? _vm.Folders[_vm.SelectedFolder].Key
            : null;

        var favorites = _config.Config.Library.Favorites;
        var folders = _vm.Folders;
        var tiles = _vm.Tiles;
        ResetFileViews();
        ClearAutoSaves();

        // One folder row per day, found for this pass only. This runs when the
        // tab opens and on a rescan, never every frame. The listing opens no
        // file, so the place a save was taken at shows once it is selected.
        var rows = new Dictionary<string, int>(StringComparer.Ordinal);

        // Two top rows. The tab opens on scene auto-saves; old pose auto-saves
        // can still be reached, but do not show in the default list or its search.
        for (int section = 0; section < 2; section++)
        {
            bool legacy = section == 1;
            int root = folders.Count;
            if (legacy) _legacyAutoSavesStart = root;
            string rootKey = legacy ? "autosaves-legacy" : "autosaves-scenes";
            rows.Add(rootKey, root);
            folders.Add(new PoseLibraryFolderRow
            {
                Key = rootKey,
                Label = legacy ? "Legacy poses" : "Scene autosaves",
                LabelLower = legacy ? "legacy poses" : "scene autosaves",
                Depth = 0,
            });
            for (int s = 0; s < scan.Count; s++)
            {
                var snapshot = scan[s];
                var entries = snapshot.Entries;
                for (int e = 0; e < entries.Count; e++)
                {
                    var entry = entries[e];
                    bool isScene = entry.FilePath.EndsWith(Poser.Documents.Files.SceneFile.Extension, StringComparison.OrdinalIgnoreCase);
                    if (isScene == legacy) continue;
                    folders[root].Count++;
                    string key = rootKey + KeySeparator + snapshot.Day;
                    if (!rows.TryGetValue(key, out int group))
                    {
                        group = folders.Count;
                        rows.Add(key, group);
                        folders.Add(new PoseLibraryFolderRow
                        {
                            Key = key,
                            Label = snapshot.Day,
                            LabelLower = string.Empty,
                            Depth = 1,
                        });
                    }

                    folders[group].Count++;
                    tiles.Add(new PoseLibraryTileRow
                    {
                        Id = entry.FilePath,
                        Kind = isScene ? PoseLibraryEntryKind.Scene : PoseLibraryEntryKind.Pose,
                        Fallback = isScene ? TablerIcon.Movie : TablerIcon.Armature,
                        Label = _builtExtensions
                            ? entry.Name + Path.GetExtension(entry.FilePath)
                            : entry.Name,
                        LabelLower = entry.NameLower,
                        Sub = entry.Stamp,
                        ModifiedAt = entry.Modified,
                        Modified = entry.Stamp,
                        // Autosaves are written without a picture, and asking the
                        // thumbnail cache would open every file on screen.
                        Favorite = favorites.Contains(entry.FilePath),
                        Folder = group,
                    });
                }
            }
        }

        // A row's total is only known once every file is in it, so the counts
        // are written here.
        if (!_autoPending)
            foreach (var folder in folders)
                folder.CountText = Count(folder.Count);

        ClearTileSelection();
        _vm.SelectedFolder =
            held is not null && rows.TryGetValue(held, out int standing)
                ? standing
                : 0;
        SyncFolderRange();
        _refilter = true;
    }

    private static string Count(int value) =>
        value.ToString(CultureInfo.InvariantCulture);

    /// <summary>Whether an entry kind belongs to the current tab. The
    /// Objects tab shows many kinds, and MCDFs share a tab with Chara files;
    /// every other tab shows one kind.
    /// </summary>
    private static bool InTab(
        PoseLibraryEntryKind entryKind, PoseLibraryEntryKind primary) =>
        primary == PoseLibraryEntryKind.Actor
            ? entryKind is PoseLibraryEntryKind.Actor
                or PoseLibraryEntryKind.Light
                or PoseLibraryEntryKind.Camera
                or PoseLibraryEntryKind.Environment
                or PoseLibraryEntryKind.Overlay
                or PoseLibraryEntryKind.Group
                or PoseLibraryEntryKind.WorldObject
                or PoseLibraryEntryKind.Prop
            : primary == PoseLibraryEntryKind.Mcdf
                ? entryKind is PoseLibraryEntryKind.Mcdf or PoseLibraryEntryKind.Chara
                : entryKind == primary;

    /// <summary>A scene section's heading: where the scene was taken and on
    /// which day. A scene that records no place gets the day alone. The place is
    /// not guessed, so such files gather under a heading that says nothing about
    /// where they were taken.</summary>
    private static string SceneSectionLabel(PoseLibraryEntry entry)
    {
        string day = SceneDay(entry).ToString(DayFormat, CultureInfo.InvariantCulture);
        return entry.Details?.Scene?.PlaceName is { Length: > 0 } place
            ? place + PlaceSeparator + day
            : day;
    }

    /// <summary>The day the scene says it was taken. The heading pairs the place
    /// recorded in the scene file with a day, so the day comes from the file too
    /// when it has one. A file's modified time is when the file last changed,
    /// which copying or syncing moves, so it is only used when the scene records
    /// no time. The grid's sorting reads this same day, so the heading and the
    /// order always agree.</summary>
    private static DateTime SceneDay(PoseLibraryEntry entry) =>
        entry.Details?.Scene?.SavedAt?.ToLocalTime().DateTime ?? entry.Modified;
}
