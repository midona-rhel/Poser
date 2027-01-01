using Dalamud.Bindings.ImGui;
using Poser.Application.Posing;
using Poser.Domain.Identity;

namespace Poser.UI;

/// <summary>The Library's pose preview.</summary>
public sealed partial class PoseLibraryPane
{
    /// <summary>
    /// Chooses the pose and source actor for the inspector's preview.
    /// The preview service manages the hidden actor, camera, and rendered image.
    /// </summary>
    private void SyncPreview(ActorId? target)
    {
        // Only pose files can be applied to the preview actor. Check supported
        // tabs explicitly so a new library type does not accidentally enter this path.
        _vm.PreviewAvailable = (_type is LibraryType.Poses or LibraryType.AutoSaves) && !IsSceneTile(_vm.Selected);
        // Preview follows the selected tile automatically on supported tabs.
        bool wanted = _vm.PreviewAvailable
            && _vm.Selected >= 0
            && _vm.Selected < _vm.Tiles.Count;
        var source = wanted ? PreviewSource(target) : null;

        // Tell the import dialog whether the library still needs the shared
        // preview, so closing the dialog can return control to the library.
        _files.LibraryPreview = source is null ? null : _previewBinder;
        if (_files.IsImportPreviewActive)
        {
            // The import dialog takes ownership when it has a pose to show.
            if (source is null) _previewBinder.Close();
            _files.SetPreviewVisible(_vm.PreviewAvailable);
            return;
        }

        if (source is null)
        {
            // Keep the empty preview area visible on supported tabs and explain
            // whether the user needs to select a pose or provide a target actor.
            _previewBinder.Close();
            _files.SetPreviewVisible(
                _vm.PreviewAvailable,
                wanted
                    ? "No actor to preview on."
                    : "Select a pose to preview.");
            return;
        }

        // The rail's own option menus can pose the target under the preview
        // (a rest preset, "From clipboard"), and so can this pane's applies:
        // either way the stance the binder rebases onto has moved and has to
        // be read again. One pull per frame, no wiring between the surfaces.
        if (_files.TargetPoseRevision != _seenPoseRevision)
        {
            _seenPoseRevision = _files.TargetPoseRevision;
            _previewBinder.InvalidateBaseline();
        }

        var path = _vm.Tiles[_vm.Selected].Id;
        if (_previewBinder.ReadPreview(source.Value, path) is { } read
            && _previewBinder.Begin(source.Value, path,
                PosePreviewController.Trim(BuildImportOptionsCore()), ImGui.GetFrameCount()))
        {
            var options = read.Pose is { } pose
                ? BuildImportOptions(path, pose)
                : BuildImportOptionsCore();
            _previewBinder.Pose(path, read, PosePreviewController.Trim(options));
        }

        // The inspector reads the rendered image and status from the preview service.
        _files.SetPreviewVisible(true, _previewBinder.ReadError);
    }

    /// <summary>The actor the preview borrows an appearance from: the
    /// same resolved target used by Apply and the import options.</summary>
    private ActorId? PreviewSource(ActorId? target) =>
        target is { } actor && _imports.HasPosableSkeleton(actor)
            ? actor
            : null;

    /// <summary>Closes the library preview and hides its inspector section.
    /// Safe to call again when the preview is already closed.</summary>
    internal void ClosePreview(bool allWindowsHidden = false)
    {
        if (allWindowsHidden) _previewBinder.CloseActive();
        if (!_files.PreviewVisible && _files.LibraryPreview == null) return;
        _files.LibraryPreview = null;
        _previewBinder.Close();
        _files.SetPreviewVisible(false);
    }
}
