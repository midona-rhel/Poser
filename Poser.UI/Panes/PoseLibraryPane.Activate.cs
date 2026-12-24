using System.IO;
using Dalamud.Bindings.ImGui;
using Poser.Documents.Files;
using Poser.Domain;
using Poser.Domain.Identity;

namespace Poser.UI;

/// <summary>Activating a tile: apply, spawn, load a scene, apply a character file.</summary>
public sealed partial class PoseLibraryPane
{
    private void ActivateObject(int index)
    {
        if (index < 0 || index >= _vm.Tiles.Count || index >= _tileKinds.Count) return;
        var result = _libraryScene.SpawnEntry(_vm.Tiles[index].ThumbKey, _tileKinds[index], EffectiveMode());
        _notices.Report(result, "Spawn");
    }

    private void LoadScene(int index)
    {
        if (index < 0 || index >= _vm.Tiles.Count) return;
        var result = _libraryScene.LoadScene(_vm.Tiles[index].ThumbKey, EffectiveMode(index));
        _notices.Report(result, "Load scene");
    }

    private void Apply(int index)
    {
        if (index < 0 || index >= _vm.Tiles.Count)
            return;
        double now = ImGui.GetTime();
        if (index == _lastAppliedTile && now - _lastAppliedAt < ReactivationSwallow)
            return;
        _lastAppliedTile = index;
        _lastAppliedAt = now;

        if (_type == LibraryType.Mcdf)
        {
            ApplyCharacterFile(index);
            return;
        }

        if (TargetActor() is not { } actor || !_imports.HasPosableSkeleton(actor))
        {
            _notices.Report(Outcome.Fail("Select an actor to apply a pose to."), "Apply", refusal: true);
            return;
        }
        ApplyTo(index, actor);
    }

    /// <summary>Applies a tile to the actor chosen by the picker or supplied
    /// by the activation path.</summary>
    private void ApplyTo(int index, ActorId actor)
    {
        if (index < 0 || index >= _vm.Tiles.Count)
            return;
        if (_type == LibraryType.Mcdf)
        {
            ApplyCharacterFile(index, actor);
            return;
        }
        if (!_imports.HasPosableSkeleton(actor))
        {
            _notices.Report(Outcome.Fail("That actor has no skeleton to pose."), "Apply", refusal: true);
            return;
        }
        var path = _vm.Tiles[index].ThumbKey;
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
        // The target's stance is about to change, so the preview's rebase
        // baseline is stale from this call on — the NEXT tile has to be shown
        // landing on this one, not on what stood before it.
        _previewBinder.InvalidateBaseline();
        var result = _imports.ImportPose(
            actor,
            pose,
            BuildImportOptions(path, pose),
            $"Import {Path.GetFileName(path)}",
            TrackImport(actor));
        if (_notices.Report(result.Outcome, "Apply") && cmpNote is { Length: > 0 })
            _notices.Report(Outcome.Fail(cmpNote), "Apply", refusal: true);
    }

    /// <summary>
    /// Applies an MCDF through the same character-file session used by the
    /// appearance pane. A refusal to start is reported here; a failure while it
    /// runs is reported by CharacterFileNotices.
    /// </summary>
    private void ApplyCharacterFile(int index, ActorId? requestedTarget = null)
    {
        if ((requestedTarget ?? TargetActor()) is not { } id)
        {
            _notices.Report(Outcome.Fail("Select an actor to apply a character file to."), "Apply", refusal: true);
            return;
        }
        string path = _vm.Tiles[index].ThumbKey;
        var begun = _characterFiles.Import(id, path);
        _notices.Report(begun.Outcome, "Apply");
    }

    /// <summary>Adds a new actor and puts the tile's pose or character file on it.</summary>
    private void Spawn(int index)
    {
        if (index < 0 || index >= _vm.Tiles.Count)
            return;
        var path = _vm.Tiles[index].ThumbKey;

        // The character file goes on the new actor a few frames later, once the
        // actor is ready. A failure at that point gets its own notice then.
        if (_type == LibraryType.Mcdf)
        {
            var spawned = _characterFiles.Spawn(path);
            if (spawned.Handle is null)
                _notices.Report(new Outcome(false, spawned.Detail), "Spawn as new actor");
            return;
        }

        // The .cmp verdict is taken BEFORE the spawn: an import Brio would
        // refuse must not leave a spare actor standing in the scene.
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
