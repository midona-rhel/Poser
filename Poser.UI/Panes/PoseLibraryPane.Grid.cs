using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Poser.UI.Views;
using Poser.UI.Widgets;
using Poser.Domain.Library;
using Poser.Documents.Files;
using Poser.Documents.Library;

namespace Poser.UI;

/// <summary>Selecting tiles in the grid, by clicking or by dragging a box, and
/// reading a file's details once its tile is selected.</summary>
public sealed partial class PoseLibraryPane
{
    private void Select(int index)
    {
        if (index < 0 || index >= _vm.Tiles.Count)
            return;
        _vm.SelectedSet.Clear();
        _vm.SelectedSet.Add(index);
        _vm.Selected = index;
        EnrichTile(index);
    }

    private void ClearTileSelection()
    {
        _vm.Selected = -1;
        _vm.SelectedSet.Clear();
        _details.Invalidate();
    }

    /// <summary>Ctrl-click adds or removes one tile. Shift-click selects every
    /// tile from the main selected tile to this one. A plain click selects the
    /// tile alone. The main selected tile is the one whose details are shown.</summary>
    private void SelectWith(int index, bool ctrl, bool shift)
    {
        if (index < 0 || index >= _vm.Tiles.Count)
            return;
        if (shift && _vm.Selected >= 0)
        {
            if (!ctrl) _vm.SelectedSet.Clear();
            _vm.SelectedSet.UnionWith(Application.Library.LibrarySelection.Range(
                DisplayOrder(), _vm.Selected, index));
            EnrichTile(index);
            return;
        }
        if (ctrl)
        {
            if (!_vm.SelectedSet.Remove(index))
            {
                _vm.SelectedSet.Add(index);
                _vm.Selected = index;
                EnrichTile(index);
            }
            else if (_vm.Selected == index)
            {
                _vm.Selected = _vm.SelectedSet.Count > 0 ? _vm.SelectedSet.Max() : -1;
                if (_vm.Selected >= 0) EnrichTile(_vm.Selected);
            }
            return;
        }
        Select(index);
    }

    private void MarqueeSelect(IReadOnlyList<int> caught, bool additive)
    {
        if (caught.Count == 0)
            return;
        if (!additive)
            _vm.SelectedSet.Clear();
        foreach (var index in caught)
            _vm.SelectedSet.Add(index);
        _vm.Selected = caught[caught.Count - 1];
        EnrichTile(_vm.Selected);
    }

    private IEnumerable<int> DisplayOrder()
    {
        if (!_vm.Grouped) return _vm.Visible;
        return ExpandedTiles();
    }

    private IEnumerable<int> ExpandedTiles()
    {
        foreach (var group in _vm.Groups)
            if (!group.Collapsed)
                for (int i = group.Start; i < group.Start + group.Count; i++)
                    yield return _vm.Visible[i];
    }

    private void KeepVisibleSelection()
    {
        if (_vm.SelectedSet.Count == 0) return;
        _vm.SelectedSet.IntersectWith(DisplayOrder());
        if (!_vm.SelectedSet.Contains(_vm.Selected)) ClearTileSelection();
    }

    private List<int> VerbTargets(int index) =>
        Application.Library.LibrarySelection.Targets(DisplayOrder(), _vm.SelectedSet, index);

    private bool TargetsStillVisible(IEnumerable<string> paths)
    {
        var visible = DisplayOrder().Select(i => _vm.Tiles[i].Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (paths.All(visible.Contains)) return true;
        _notices.Report(Domain.Outcome.Fail("The list changed. Select the files again."), "Library");
        return false;
    }

    private void ResetFileViews()
    {
        _deleteOpen = false;
        _movePath = null;
        _previewBinder.InvalidateFile();
        _details.Invalidate();
        FloatingMenu.Dismiss(TileMenuId);
        FloatingMenu.Dismiss("##library-apply-target");
    }

    private readonly System.Collections.Concurrent.ConcurrentQueue<(int Index, PoseLibraryTileRow Tile,
        LibraryDetails? Details, long Length)> _enrichments = new();

    private int _pendingDetails;

    private void EnrichTile(int index)
    {
        var tile = _vm.Tiles[index];
        if (tile.Enriched || tile.Kind is PoseLibraryEntryKind.Mcdf or PoseLibraryEntryKind.Chara
            || (_type == LibraryType.Poses && !tile.HasThumbnail))
            return;
        tile.Enriched = true;
        if (tile.Scanned?.Details is { } pose && tile.Kind == PoseLibraryEntryKind.Pose)
        {
            if (!string.IsNullOrEmpty(pose.PosePlace)) tile.Sub = tile.Modified + PlaceSeparator + pose.PosePlace;
            return;
        }
        tile.DetailsPending = true;
        _pendingDetails++;
        _ = Task.Run(() =>
        {
            LibraryDetails? details = null;
            long length = 0;
            try
            {
                var version = FileLocation.Version(tile.Id);
                if (tile.Scanned is { Details: { } cached } entry && version != null && version == entry.FileVersion)
                    details = cached;
                else
                {
                    var read = LibraryScanner.ReadDetails(tile.Id, tile.Kind);
                    if (version == FileLocation.Version(tile.Id)) details = read;
                }
                length = version?.Length ?? 0;
            }
            catch (Exception)
            {
                details = new LibraryDetails(null, [], PoseLibraryMetadataStatus.Corrupt,
                    "File details could not be read.");
            }
            _enrichments.Enqueue((index, tile, details, length));
        });
    }

    private void PumpEnrichments()
    {
        while (_enrichments.TryDequeue(out var result))
        {
            _pendingDetails--;
            var (index, tile, details, length) = result;
            // A changed listing replaces its rows. Ignore details meant for another row.
            if (index >= _vm.Tiles.Count || !ReferenceEquals(tile, _vm.Tiles[index]))
            {
                tile.DetailsPending = false;
                tile.Enriched = false;
                continue;
            }
            if (details == null)
            {
                Refresh();
                continue;
            }
            tile.DetailsPending = false;
            tile.Author = details.Author;
            tile.SceneMetadata = details.Scene;
            tile.FileLength = length;
            tile.Tags = details.Tags;
            tile.Status = details.Status;
            tile.StatusText = StatusText(details.Status, details.Detail);
            if (details.Scene != null && tile.Kind == PoseLibraryEntryKind.Scene)
                tile.Sub = LibraryScanner.DescribeScene(details.Scene);
            else if (!string.IsNullOrEmpty(details.PosePlace))
                tile.Sub = tile.Modified + PlaceSeparator + details.PosePlace;
            if (_queryLower.Length != 0 || _tagLower != null) _refilter = true;
        }
    }
}
