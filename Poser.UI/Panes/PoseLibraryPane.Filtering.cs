using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Poser.Application.Integration;
using Poser.Domain.Operations;
using Poser.Application.Posing;
using Poser.Application.Selection;
using Poser.Domain.Identity;
using Poser.Domain.Integration;
using Poser.UI.Views;
using Poser.Domain.Library;
using Poser.Domain.Scene;
using Poser.Documents.AutoSave;
using Poser.Application.AutoSave;
using Poser.Application.Library;

namespace Poser.UI;

/// <summary>Kind filters, the query, ordering and the status line.</summary>
public sealed partial class PoseLibraryPane
{
    private LibraryBrowseSort _sort;
    private LibraryBrowseSort _autoSort = LibraryBrowseSort.ModifiedNewest;

    private void SetSort(int selected)
    {
        if (!Enum.IsDefined((LibraryBrowseSort)selected) || selected == (int)_vm.Sort)
            return;
        _vm.Sort = (LibraryBrowseSort)selected;
        if (_type == LibraryType.AutoSaves)
            _autoSort = _vm.Sort;
        else
            _sort = _vm.Sort;
        _refilter = true;
    }

    // Sort the visible indices so selections and pending previews keep their file.
    private int CompareTiles(int x, int y)
    {
        var left = _vm.Tiles[x];
        var right = _vm.Tiles[y];
        if (_type == LibraryType.Scenes)
        {
            int day = right.SectionDay.CompareTo(left.SectionDay);
            if (day != 0)
                return day;
            int place = string.CompareOrdinal(left.SectionKey, right.SectionKey);
            if (place != 0)
                return place;
        }
        else if (_type != LibraryType.AutoSaves && left.Folder != right.Folder)
            return left.Folder.CompareTo(right.Folder);

        int order = LibraryBrowseOrdering.Compare(
            left.LabelLower, left.ModifiedAt, right.LabelLower, right.ModifiedAt, _vm.Sort);
        return order != 0 ? order : x.CompareTo(y);
    }

    private readonly HashSet<WorldAssetKind> _worldKindFilters =
        new(Enum.GetValues<WorldAssetKind>());
    public bool KindFilterContains(PoseLibraryEntryKind kind, WorldAssetKind? worldKind = null) =>
        _kindFilter.Contains(kind)
        && (worldKind is null || _worldKindFilters.Contains(worldKind.Value));

    public void ToggleKindFilter(PoseLibraryEntryKind kind, WorldAssetKind? worldKind = null)
    {
        if (worldKind is { } subtype)
        {
            if (_kindFilter.Add(kind))
                _worldKindFilters.Clear();
            if (!_worldKindFilters.Add(subtype))
                _worldKindFilters.Remove(subtype);
            if (_worldKindFilters.Count == 0)
                _kindFilter.Remove(kind);
        }
        else if (!_kindFilter.Add(kind))
            _kindFilter.Remove(kind);
        ApplyKindFilter();
    }

    /// <summary>The union toggle's off half: nothing admitted, so the
    /// tab shows nothing until a kind comes back.</summary>
    public void SetKindFilterNone()
    {
        _worldKindFilters.Clear();
        if (_kindFilter.Count == 0)
            return;
        _kindFilter.Clear();
        ApplyKindFilter();
    }

    /// <summary>The union toggle: every kind admitted again — this IS
    /// the neutral state, so there is no separate reset.</summary>
    public void SetKindFilterAll()
    {
        _worldKindFilters.UnionWith(Enum.GetValues<WorldAssetKind>());
        foreach (var kind in Enum.GetValues<PoseLibraryEntryKind>())
            _kindFilter.Add(kind);
        ApplyKindFilter();
    }

    /// <summary>Shows one kind, or all kinds when the argument is null.</summary>
    public void SetOnlyKindFilter(PoseLibraryEntryKind? kind, WorldAssetKind? worldKind = null)
    {
        _worldKindFilters.Clear();
        if (worldKind is { } subtype)
            _worldKindFilters.Add(subtype);
        else
            _worldKindFilters.UnionWith(Enum.GetValues<WorldAssetKind>());
        _kindFilter.Clear();
        if (kind is { } stated)
            _kindFilter.Add(stated);
        else
            foreach (var all in Enum.GetValues<PoseLibraryEntryKind>())
                _kindFilter.Add(all);
        ApplyKindFilter();
    }

    private void ApplyKindFilter()
    {
        ClearTileSelection();
        ResetFileViews();
        _refilter = true;
    }

    private void SyncQuery()
    {
        _vm.Sort = _type == LibraryType.AutoSaves ? _autoSort : _sort;
        _vm.OnSort ??= SetSort;
        if (string.Equals(_query, _vm.Query, StringComparison.Ordinal))
            return;
        _query = _vm.Query;
        // Lowercased ONCE per query change; the scan below compares ordinal
        // against names that were lowercased when the snapshot was built.
        _queryLower = _query.Trim().ToLowerInvariant();
        _refilter = true;
    }

    /// <summary>The selected rail row's descendant span. Depth-first flattening
    /// makes a subtree contiguous, so a folder test is a range test rather than
    /// a walk. A synthetic head has no span — it is not a filter — and how many
    /// heads there are is the rail's own, per-tab, count.</summary>
    private void SyncFolderRange()
    {
        int selected = _vm.SelectedFolder;
        var folders = _vm.Folders;
        if (selected < _vm.RailHeads || selected >= folders.Count)
        {
            _rangeStart = -1;
            _rangeEnd = -1;
            return;
        }
        int depth = folders[selected].Depth;
        int end = folders.Count;
        for (int i = selected + 1; i < folders.Count; i++)
        {
            if (folders[i].Depth > depth)
                continue;
            end = i;
            break;
        }
        _rangeStart = selected;
        _rangeEnd = end;
    }

    /// <summary>
    /// Rebuilds visible tiles and their groups. Search ignores folder selection
    /// in scanned libraries, but autosaves remain limited to the selected range.
    /// Favorites and tag filters apply alongside the query.
    /// </summary>
    private void Refilter()
    {
        if (!_searchPoses && _type == LibraryType.Poses && (_queryLower.Length > 0 || _tagLower != null))
        {
            _searchPoses = true;
            _library.IndexMode = LibraryIndexMode.SearchPoses;
            _library.RequestScan();
        }

        _refilter = false;
        var visible = _vm.Visible;
        var tiles = _vm.Tiles;
        var groups = _vm.Groups;
        visible.Clear();

        bool query = _queryLower.Length > 0;
        int folder = _vm.SelectedFolder;
        int groupCount = 0;
        int openFolder = -1;
        string openSection = string.Empty;
        PoseLibraryGroupRow? open = null;
        // Scenes section by where and when they were captured, not by the
        // directory they happen to sit in; the rail still filters by folder,
        // so the two structures coexist rather than replace each other.
        bool sectioned = _type == LibraryType.Scenes;
        // Only a rail that HAS a favourites head can be standing on it; the
        // auto-save rail's row 1 is a day.
        int heads = _vm.RailHeads;
        int total = 0;
        int favored = 0;

        for (int i = 0; i < tiles.Count; i++)
        {
            var tile = tiles[i];
            if (_type == LibraryType.Objects && !KindFilterContains(tile.Kind, tile.WorldKind))
                continue;
            total++;
            if (tile.Favorite) favored++;
            if (_type == LibraryType.AutoSaves &&
                (tile.Folder < _rangeStart || tile.Folder >= _rangeEnd))
                continue;
            if (heads > 1 && folder == 1 && !tile.Favorite)
                continue;
            if (query)
            {
                if (!tile.LabelLower.Contains(_queryLower, StringComparison.Ordinal)
                    && tile.Author?.Contains(_queryLower, StringComparison.OrdinalIgnoreCase) != true
                    && !AnyTagContains(tile.Tags, _queryLower))
                    continue;
            }
            else if (folder >= heads)
            {
                int row = tile.Folder;
                if (row < _rangeStart || row >= _rangeEnd)
                    continue;
            }
            if (_tagLower is { Length: > 0 } tag
                && !HasTag(tile.Tags, tag))
                continue;

            visible.Add(i);
        }

        if (heads > 1)
        {
            _vm.Folders[0].Count = total;
            _vm.Folders[0].CountText = Count(total);
            _vm.Folders[1].Count = favored;
            _vm.Folders[1].CountText = Count(favored);
            _vm.EmptyText = total == 0 ? EmptyTabText() : "No matches.";
        }

        // The scanner already returns each folder in name order.
        if (sectioned || _type == LibraryType.AutoSaves || _vm.Sort != LibraryBrowseSort.NameAscending)
            visible.Sort(CompareTiles);
        for (int position = 0; position < visible.Count && _type != LibraryType.AutoSaves; position++)
        {
            var tile = tiles[visible[position]];
            if (sectioned)
            {
                if (open is null || !string.Equals(
                        tile.SectionKey, openSection, StringComparison.Ordinal))
                {
                    openSection = tile.SectionKey;
                    open = GroupSlot(groups, groupCount++);
                    open.Key = tile.SectionKey;
                    open.Label = tile.SectionLabel;
                    open.Collapsed =
                        _collapsed.TryGetValue(tile.SectionKey, out var held)
                        && held;
                    open.Start = position;
                    open.Count = 0;
                }
            }
            else if (open is null || tile.Folder != openFolder)
            {
                openFolder = tile.Folder;
                var source = _vm.Folders[openFolder];
                open = GroupSlot(groups, groupCount++);
                open.Key = source.Key;
                open.Label = source.Label;
                open.Collapsed = _collapsed.TryGetValue(source.Key, out var set)
                    && set;
                open.Start = position;
                open.Count = 0;
            }
            open.Count++;
        }

        if (groups.Count > groupCount)
            groups.RemoveRange(groupCount, groups.Count - groupCount);
        for (int g = 0; g < groupCount; g++)
            groups[g].CountText = Count(groups[g].Count);

        // One group states nothing the rail has not already said — and the
        // auto-save tab now says ALL of it in its rail, so its grid keeps
        // tiles only. A scene's place-and-day section is the one header no
        // rail states, since the scene rail is still the directory tree.
        _vm.Grouped = _type != LibraryType.AutoSaves
            && (groupCount > 1 || sectioned);
        _vm.LayoutRevision++;

        KeepVisibleSelection();
    }

    /// <summary>Reuses an existing group row or creates one when the list grows.</summary>
    private static PoseLibraryGroupRow GroupSlot(
        List<PoseLibraryGroupRow> groups, int index)
    {
        if (index < groups.Count)
            return groups[index];
        var row = new PoseLibraryGroupRow();
        groups.Add(row);
        return row;
    }

    private void ToggleGroup(int index)
    {
        if (index < 0 || index >= _vm.Groups.Count)
            return;
        var group = _vm.Groups[index];
        bool collapsed = !group.Collapsed;
        group.Collapsed = collapsed;
        _collapsed[group.Key] = collapsed;
        KeepVisibleSelection();
        _vm.LayoutRevision++;
    }

    private static bool HasTag(IReadOnlyList<string> tags, string tag)
    {
        for (int i = 0; i < tags.Count; i++)
            if (string.Equals(tags[i], tag, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static bool AnyTagContains(IReadOnlyList<string> tags, string query)
    {
        for (int i = 0; i < tags.Count; i++)
            if (tags[i].Contains(query, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static string StatusText(
        PoseLibraryMetadataStatus status, string detail)
    {
        var word = status switch
        {
            PoseLibraryMetadataStatus.Corrupt => "Unreadable",
            PoseLibraryMetadataStatus.Future => "Unsupported version",
            PoseLibraryMetadataStatus.Oversized => "Too large",
            _ => string.Empty,
        };
        return detail.Length == 0
            ? word
            : word.Length == 0
                ? detail
                : word + ": " + detail;
    }

    /// <summary>
    /// Shows import progress only on the character-file tab, while an import
    /// is busy and its operation receipt is still pending.
    /// </summary>
    internal static bool ShowsImportCancel(
        LibraryType type,
        bool busy,
        McdfProgress? progress,
        OperationReceipt? receipt) =>
        type == LibraryType.Mcdf
        && busy
        && progress is { Kind: McdfOperationKind.Import }

        && receipt is { State: OperationReceiptState.Pending };

    private void SyncStatus()
    {
        // Each tab states its OWN enumeration. The auto-save tab browses no
        // scanned source, so the library scan is neither its state nor a
        // reason to refuse its rescan — its own worker is both.
        bool scanning = _type == LibraryType.AutoSaves
            ? _autoPending
            : _library.IsScanning || _library.Snapshot.Revision != _seenRevision;
        _vm.IsScanning = scanning;
        bool showScan = _scanDelay.Show(scanning);

        // A character file applied from HERE runs as a long transaction, and
        // the appearance pane's progress row is a pane away. State the live
        // phase and offer the stop on the surface that started it. The MCDF
        // TAB is the only surface that can start one, so it is the only one
        // that may claim the footer: without that conjunct this hijacks the
        // Poses and Auto-saves captions and buries the auto-save health line.
        var running = _mcdf.Progress;
        bool importing = ShowsImportCancel(
            _type, _mcdf.Busy, running, _mcdf.Receipt);
        _vm.ShowCancelImport = importing;
        // The stop greys — never vanishes — through Committing and Rolling
        // back, matching the appearance pane's progress row.
        _vm.CanCancelImport = importing && running!.Cancellable;
        if (importing)
        {
            _vm.Status = $"{AppearancePane.PhaseLabel(running!.Phase)} {running.FileName}";
            return;
        }

        // Show failures from the current scene-autosave service.
        if (_type == LibraryType.AutoSaves)
        {
            var result = _sceneAutoSave.LastResult;
            if (result.Status is SceneAutoSaveStatus.Failed or SceneAutoSaveStatus.RecoveryRequired)
            {
                _vm.Status = result.Detail;
                return;
            }
        }

        _vm.Status = showScan ? ScanningText : string.Empty;
    }

    // ── the target actor ─────────────────────────────────────────────────

    private void SelectFolder(int index)
    {
        if (index < 0 || index >= _vm.Folders.Count
            || index == _vm.SelectedFolder)
            return;
        _vm.SelectedFolder = index;
        SyncFolderRange();
        if (_type == LibraryType.AutoSaves)
        {
            // The grid and footer draw after the folder list in this frame.
            // Legacy poses and scene backups have different actions.
            ClearTileSelection();
            Refilter();
            SyncTarget(CurrentApplyTarget());
            SyncTabActions();
        }
        else
            _refilter = true;
    }

    private void TagFilter(string? tag)
    {
        _vm.ActiveTag = tag;
        // Lowercased ONCE per change; the scan compares ordinal against tags
        // the snapshot already lowercased.
        _tagLower = tag?.ToLowerInvariant();
        _refilter = true;
    }

    private void SetIconSize(float size)
    {
        _vm.IconSize = size;
        int rounded = (int)MathF.Round(size);
        if (_config.Config.Library.IconSize == rounded)
            return;
        _config.Config.Library.IconSize = rounded;
        _iconSizeDirty = true;
    }
}
