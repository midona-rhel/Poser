using Poser.Domain;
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
using Poser.Documents.Library;

namespace Poser.UI;

/// <summary>File verbs: retry, quarantine, move, reveal, rename, favourites.</summary>
public sealed partial class PoseLibraryPane
{
    private void RetryProbe(string path)
    {
        var result = _fileOperations.Probe(path);
        if (!result.Succeeded)
        {
            _notices.Report(new Outcome(false, result.Detail), "Retry read");
            return;
        }
        // A successful retry clears the tile's error badge after rescanning.
        // Show a separate notice only if the file is still invalid.
        if (result.ProbeStatus != PoseLibraryMetadataStatus.Valid)
            _notices.Report(Outcome.Fail(StatusText(result.ProbeStatus!.Value, result.Detail)), "Retry read");
    }

    private void QuarantineFile(string path)
    {
        var result = _fileOperations.Quarantine(path);
        if (!result.Succeeded)
        {
            _notices.Report(new Outcome(false, result.Detail), "Quarantine");
            return;
        }
        if (result.Warning != null) _notices.Note(result.Warning);
        _notices.Done("Moved into "
            + PoseLibraryFileActions.QuarantineFolderName + ".");
    }

    private ContextMenuItem[] BuildMoveSubmenu(string path)
    {
        _moveDestinations.Clear();
        _movePath = path;
        var items = new List<ContextMenuItem>();
        string current = System.IO.Path.GetDirectoryName(path) ?? string.Empty;
        var snapshot = _library.Snapshot;
        var sources = snapshot.Sources;
        foreach (var folder in snapshot.Folders)
        {
            int bar = folder.Key.IndexOf('|');
            if (bar < 0
                || !int.TryParse(folder.Key.AsSpan(0, bar), out int source)
                || source < 0 || source >= sources.Count)
                continue;
            var relative = folder.Key[(bar + 1)..];
            var directory = relative.Length == 0
                ? sources[source].Path
                : System.IO.Path.Combine(sources[source].Path, relative);
            if (string.Equals(directory, current, StringComparison.OrdinalIgnoreCase))
                continue;
            string root = string.IsNullOrWhiteSpace(sources[source].Name)
                ? $"Source {source + 1}"
                : sources[source].Name;
            _moveDestinations.Add(directory);
            items.Add(new ContextMenuItem(
                relative.Length == 0 ? root : root + "\\" + relative,
                TablerIcon.Folder));
        }
        if (items.Count == 0)
            items.Add(new ContextMenuItem(
                "No other folder", TablerIcon.Folder, disabled: true));
        return items.ToArray();
    }

    private readonly List<string> _moveMore = new();

    private void MoveToFolder(string path, string destination)
    {
        _movePath = null;
        if (TargetsStillVisible(_moveMore.Append(path)))
            foreach (var target in _moveMore.Append(path).Distinct(StringComparer.OrdinalIgnoreCase))
                ReportChange(_fileOperations.Move(target, destination), "Move to folder");
        _moveMore.Clear();
    }

    private void ReportChange(PoseLibraryFileActionResult result, string action)
    {
        if (!result.Succeeded) _notices.Report(Outcome.Fail(result.Detail), action);
        if (result.Warning != null) _notices.Note(result.Warning);
    }

    /// <summary>Opens Explorer with the file selected. A refusal is stated,
    /// never swallowed — the shell can decline.</summary>
    private void RevealFile(string path)
    {
        try
        {
            if (!System.IO.File.Exists(path))
            {
                _notices.Report(Outcome.Fail("The file no longer exists."), "Reveal in Explorer", refusal: true);
                return;
            }
            System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(
                    "explorer.exe", $"/select,\"{path}\"")
                {
                    UseShellExecute = true,
                });
        }
        catch (Exception ex)
        {
            _notices.Report(Outcome.Fail(ex.Message), "Reveal in Explorer");
        }
    }

    // ── the file modals ──────────────────────────────────────────────────

    /// <summary>The file rename: the shared name prompt with the library's
    /// rules — a name is required, an existing sibling is never overwritten,
    /// the extension is kept. A success rescans.</summary>
    private void OpenRename(string path)
    {
        string folder = System.IO.Path.GetDirectoryName(path) ?? string.Empty;
        string extension = System.IO.Path.GetExtension(path);
        string checkedCandidate = string.Empty;
        bool taken = false;
        _renameModal.Open(
            "Rename file",
            System.IO.Path.GetFileNameWithoutExtension(path),
            name =>
            {
                var result = _fileOperations.Rename(path, name);
                ReportChange(result, "Rename");
            },
            confirm: "Rename",
            validate: name =>
            {
                string trimmed = name.Trim();
                if (trimmed.Length == 0)
                    return "A name is required.";
                string candidate = System.IO.Path.Combine(folder, trimmed + extension);
                // The disk is asked once per candidate, not once per frame.
                if (!string.Equals(candidate, checkedCandidate, StringComparison.OrdinalIgnoreCase))
                {
                    checkedCandidate = candidate;
                    taken = !string.Equals(candidate, path, StringComparison.OrdinalIgnoreCase)
                        && System.IO.File.Exists(candidate);
                }
                return taken ? "That name already exists here." : null;
            },
            sanitize: Poser.Documents.Files.FileNamePolicy.FilterInput,
            placeholder: "File name");
    }

    private void ToggleFavorite(int index)
    {
        if (index < 0 || index >= _vm.Tiles.Count)
            return;
        SetFavorite(index, !_vm.Tiles[index].Favorite);
    }

    private void SetFavorite(int index, bool favorite)
    {
        if (_type != LibraryType.Poses)
            return;
        if (index < 0 || index >= _vm.Tiles.Count)
            return;
        var tile = _vm.Tiles[index];
        if (tile.Favorite == favorite)
            return;
        var result = _fileOperations.SetFavorite(tile.Id, favorite);
        if (!result.Success)
        {
            _notices.Report(result, favorite ? "Favorite" : "Unfavorite");
            return;
        }
        tile.Favorite = favorite;


        // Only the scanned rails carry the synthetic Favorites head; the
        // auto-save tab's row 1 is a day.
        var row = _vm.RailHeads > 1 && _vm.Folders.Count > 1
            ? _vm.Folders[1]
            : null;
        if (row is not null)
        {
            row.Count += favorite ? 1 : -1;
            row.CountText = Count(row.Count);
        }
        if (_vm.SelectedFolder == 1)
            _refilter = true;
    }
}
