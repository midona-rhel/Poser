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
using Poser.UI.Widgets;
using Poser.Domain.Library;
using Poser.Documents.Library;

namespace Poser.UI;

/// <summary>The tile context menu and what each of its verbs dispatches to.</summary>
public sealed partial class PoseLibraryPane
{
    /// <summary>The tile context menu: the apply/spawn/favorite verbs every
    /// tile always had, plus the authoring verbs (edit metadata, rename,
    /// move) and, for flagged entries, recovery actions. This controller
    /// chooses rows from the active tab and typed entry status.
    /// </summary>
    private void DrawTileMenu()
    {
        if (_vm.MenuRequested)
        {
            // The request is consumed whether or not it can still be served:
            // a stale target must not re-open the menu every frame.
            _vm.MenuRequested = false;
            if (_vm.MenuTile >= 0 && _vm.MenuTile < _vm.Tiles.Count)
            {
                BuildTileMenu(_vm.MenuTile);
                FloatingMenu.Dismiss(TileMenuId);
                FloatingMenu.Open(
                    TileMenuId, ImGui.GetMousePos(), _menuItems.ToArray(),
                    FloatingMenu.MeasureWidth(_menuItems.ToArray()));
            }
        }

        int clicked = FloatingMenu.Draw(TileMenuId);
        int moveClicked = FloatingMenu.ConsumeSubmenuClick();
        if (moveClicked >= 0 && moveClicked < _moveDestinations.Count
            && _movePath is { } movePath)
        {
            MoveToFolder(movePath, _moveDestinations[moveClicked]);
            return;
        }
        if (clicked < 0 || clicked >= _menuActionRows.Count
            || _vm.MenuTile < 0 || _vm.MenuTile >= _vm.Tiles.Count)
            return;
        if (VerbTargets(_vm.MenuTile).Count > 0)
            Dispatch(_menuActionRows[clicked], _vm.MenuTile);
    }

    private void BuildTileMenu(int index)
    {
        _menuItems.Clear();
        _menuActionRows.Clear();
        var tile = _vm.Tiles[index];
        bool scenes = IsSceneTile(index);
        bool objects = _type == LibraryType.Objects;
        int count = VerbTargets(index).Count;
        string many = count > 1 ? " " + count.ToString(CultureInfo.InvariantCulture) : string.Empty;
        // Scenes load, objects spawn, and poses or character files apply.
        if (count == 1)
        {
            Row(TileMenuAction.Apply, new ContextMenuItem(
                scenes ? "Load scene" : objects ? "Spawn" : "Apply",
                scenes ? TablerIcon.Movie : objects ? TablerIcon.Plus : TablerIcon.Check,
                disabled: !_vm.CanApply));
            if (!scenes && !objects)
                Row(TileMenuAction.Spawn, new ContextMenuItem(
                    "Spawn as new actor", TablerIcon.UserPlus,
                    disabled: !_vm.CanSpawn));
        }
        if (_vm.CanFavorite)
            Row(TileMenuAction.Favorite, new ContextMenuItem(
                (tile.Favorite ? "Unfavorite" : "Favorite") + many, TablerIcon.Star));

        bool poses = _type == LibraryType.Poses;
        var status = tile.Status;
        if (count == 1 && poses && status != PoseLibraryMetadataStatus.Valid)
        {
            Separator();
            Row(TileMenuAction.Retry, new ContextMenuItem(
                "Retry read", TablerIcon.Refresh,
                help: "Probe the file again — one that finished writing "
                    + "since the scan reads cleanly now."));
            Row(TileMenuAction.Quarantine, new ContextMenuItem(
                "Quarantine", TablerIcon.Shield,
                help: "Move the file into this folder's "
                    + PoseLibraryFileActions.QuarantineFolderName
                    + " folder: out of the library, kept as evidence."));
        }

        // The auto-save tab's files belong to retention — renaming or moving
        // one would break the save-event grouping it prunes by, so the
        // authoring verbs stay off that tab.
        if (_type != LibraryType.AutoSaves)
        {
            Separator();
            if (count == 1 && CanEditMetadata(index))
                Row(TileMenuAction.EditMetadata, new ContextMenuItem(
                    "Edit metadata…", TablerIcon.FileText,
                    help: "Author and tags, written back into the file."));
            if (count == 1)
                Row(TileMenuAction.Rename, new ContextMenuItem(
                    "Rename…", TablerIcon.Edit));
            _moveMore.Clear();
            foreach (var target in VerbTargets(index))
                if (target != index)
                    _moveMore.Add(_vm.Tiles[target].Id);
            Row(TileMenuAction.MoveTo, new ContextMenuItem(
                count > 1 ? $"Move{many} to folder…" : "Move to folder…", TablerIcon.Folder,
                submenuItems: BuildMoveSubmenu(tile.Id)));
        }
        Separator();
        if (count == 1)
            Row(TileMenuAction.Reveal, new ContextMenuItem(
                "Reveal in Explorer", TablerIcon.ExternalLink));
        Row(TileMenuAction.Delete, new ContextMenuItem(
            count > 1 ? $"Delete{many} files…" : "Delete…", TablerIcon.Trash, danger: true));

        void Row(TileMenuAction action, ContextMenuItem item)
        {
            _menuItems.Add(item);
            _menuActionRows.Add(action);
        }

        void Separator()
        {
            _menuItems.Add(ContextMenuItem.Separator);
            _menuActionRows.Add(TileMenuAction.None);
        }
    }

    /// <summary>Author and tags for one tile. Reached from the context menu
    /// AND from the action row, because a verb that exists only under a
    /// right-click is a verb most users never find.</summary>
    private void OpenMetadataEditor(int index)
    {
        if (index < 0 || index >= _vm.Tiles.Count)
            return;
        _metadataEditor.Open(_vm.Tiles[index]);
    }

    /// <summary>Whether the highlighted tile is editable. The context menu
    /// and action row share this gate.</summary>
    private bool CanEditMetadata(int index) =>
        _type == LibraryType.Poses
        && index >= 0
        && index < _vm.Tiles.Count
        && _vm.Tiles[index].Status == PoseLibraryMetadataStatus.Valid
        && !_vm.Tiles[index].Id.EndsWith(
            ".cmp", StringComparison.OrdinalIgnoreCase);

    private void ActivateTile(int index)
    {
        Select(index);
        RunTileAction(index);
    }

    private void RunTileAction(int index)
    {
        if ((uint)index >= (uint)_vm.Tiles.Count) return;
        if (IsSceneTile(index))
        {
            LoadScene(index);
            return;
        }
        if (_type == LibraryType.Objects)
        {
            ActivateObject(index);
            return;
        }
        ApplyToChosen(index);
    }

    private void Dispatch(TileMenuAction action, int index)
    {
        var tile = _vm.Tiles[index];
        var path = tile.Id;
        switch (action)
        {
            case TileMenuAction.Apply:
                ActivateTile(index);
                break;
            case TileMenuAction.Spawn:
                Spawn(index);
                break;
            case TileMenuAction.Favorite:
            {
                // The set follows the clicked tile: all on, or all off.
                bool favorite = !tile.Favorite;
                foreach (var target in VerbTargets(index))
                    SetFavorite(target, favorite);
                break;
            }
            case TileMenuAction.Retry:
                RetryProbe(path);
                break;
            case TileMenuAction.Quarantine:
                QuarantineFile(path);
                break;
            case TileMenuAction.EditMetadata:
                OpenMetadataEditor(index);
                break;
            case TileMenuAction.Rename:
                OpenRename(path);
                break;
            case TileMenuAction.Reveal:
                RevealFile(path);
                break;
            case TileMenuAction.Delete:
            {
                var targets = VerbTargets(index);
                var prepared = _fileOperations.PrepareDelete(targets.Select(i => _vm.Tiles[i].Id), out _deleteFiles);
                if (!prepared.Success)
                {
                    _notices.Report(prepared, "Delete");
                    break;
                }
                _deleteName = _deleteFiles.Count > 1
                    ? $"{_deleteFiles.Count} files"
                    : System.IO.Path.GetFileName(path);
                _deleteOpen = true;
                break;
            }
        }
    }
}
