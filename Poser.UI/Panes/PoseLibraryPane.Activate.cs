using Poser.Domain;
using Poser.Domain.Identity;
using Poser.Documents.Files;
using System.IO;

namespace Poser.UI;

/// <summary>Activating a tile: apply, spawn, load a scene, apply a character file.</summary>
public sealed partial class PoseLibraryPane
{
    private void ActivateObject(int index)
    {
        if (index < 0 || index >= _vm.Tiles.Count) return;
        var result = _libraryScene.SpawnEntry(_vm.Tiles[index].Id, _vm.Tiles[index].Kind, EffectiveMode());
        _notices.Report(result, "Spawn");
    }

    private void LoadScene(int index)
    {
        if (index < 0 || index >= _vm.Tiles.Count) return;
        var result = _libraryScene.LoadScene(_vm.Tiles[index].Id, EffectiveMode(index));
        _notices.Report(result, "Load scene");
    }

    /// <summary>Applies a tile to the actor chosen by the picker or supplied
    /// by the activation path.</summary>
    private void ApplyTo(int index, ActorId actor)
    {
        if (index < 0 || index >= _vm.Tiles.Count)
            return;
        if (_type == LibraryType.Mcdf)
        {
            _notices.Report(_characterFiles.Import(actor, _vm.Tiles[index].Id).Outcome, "Apply");
            return;
        }
        if (!_imports.HasPosableSkeleton(actor))
        {
            _notices.Report(Outcome.Fail("That actor has no skeleton to pose."), "Apply", refusal: true);
            return;
        }
        var path = _vm.Tiles[index].Id;
        // Expression-only CMP imports are refused before dispatch.
        _files.CmpImportOverride(path, out bool blocked, out var cmpNote);
        if (blocked)
        {
            _notices.Report(Outcome.Fail(cmpNote!), "Apply", refusal: true);
            return;
        }
        var read = PoseFile.Read(path);
        if (read.Pose is not { } pose)
        {
            _notices.Report(Outcome.Fail(read.Failure!.Detail), "Apply");
            return;
        }
        // The next preview needs the pose after this import.
        _previewBinder.InvalidateBaseline();
        var result = _imports.ImportPose(
            actor,
            pose,
            BuildImportOptions(path, pose),
            $"Import {Path.GetFileName(path)}",
            _files.TrackImport(actor, "Apply"));
        if (_notices.Report(result.Outcome, "Apply") && cmpNote is { Length: > 0 })
            _notices.Report(Outcome.Fail(cmpNote), "Apply", refusal: true);
    }

    private void Spawn(int index)
    {
        if (index < 0 || index >= _vm.Tiles.Count)
            return;

        var path = _vm.Tiles[index].Id;
        if (_type == LibraryType.Mcdf)
        {
            var spawned = _characterFiles.Spawn(path);
            if (spawned.Handle is null)
                _notices.Report(new Outcome(false, spawned.Detail), "Spawn as new actor");
            return;
        }

        // Check the pose before creating an actor.
        _files.CmpImportOverride(path, out bool blocked, out var cmpNote);
        if (blocked)
        {
            _notices.Report(Outcome.Fail(cmpNote!), "Spawn as new actor", refusal: true);
            return;
        }

        var read = PoseFile.Read(path);
        if (read.Pose is not { } pose)
        {
            _notices.Report(Outcome.Fail(read.Failure!.Detail), "Spawn as new actor");
            return;
        }
        var result = _libraryScene.SpawnPose(
            pose, BuildImportOptions(path, pose), $"Import {Path.GetFileName(path)}");
        if (_notices.Report(result, "Spawn as new actor") && cmpNote is { Length: > 0 })
            _notices.Report(Outcome.Fail(cmpNote), "Spawn as new actor", refusal: true);
    }
}
