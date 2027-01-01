using Poser.Application.Library;
using Poser.Domain;
using Poser.Domain.Identity;

namespace Poser.UI;

/// <summary>The target actor and the apply targets.</summary>
public sealed partial class PoseLibraryPane
{
    private ActorId? CurrentApplyTarget() => LibrarySelection.ApplyTarget(
        _scene.Snapshot, _applyChoice, _selection.PrimaryActor, _type == LibraryType.Mcdf);

    /// <summary>Updates action availability and labels using the resolved target.
    /// An explicit dropdown choice can differ from the sidebar selection.</summary>
    private void SyncTarget(ActorId? host)
    {
        _vm.CanApply = host != null;

        _vm.CanSpawn = _type != LibraryType.Mcdf && !IsSceneTile(_vm.Selected);

        // A scene load needs no actor target.
        _vm.ApplyDisruptive = false;
        if (IsSceneTile(_vm.Selected))
        {
            _vm.CanApply = true;
            _vm.ApplyLabel = "Load scene";
            return;
        }

        // Object entries use one Spawn action instead of an actor-targeted Apply action.
        if (_type == LibraryType.Objects)
        {
            _vm.CanApply = true;
            _vm.ApplyLabel = "Spawn";
            return;
        }

        // Character-file imports redraw the target actor, so use the disruptive action style.
        _vm.ApplyLabel = "Apply";
        _vm.ApplyDisruptive = _type == LibraryType.Mcdf;
    }

    /// <summary>An explicit dropdown target. If it leaves the scene, keep the
    /// choice unavailable until the user chooses another actor.</summary>
    private ActorId? _applyChoice;

    public void SetApplyTarget(ActorId? actor) => _applyChoice = actor;
#if DEBUG
    public object DebugTargetState => new
    {
        chosen = _applyChoice?.ToString(),
        resolved = CurrentApplyTarget()?.ToString(),
        previewSource = PreviewSource(CurrentApplyTarget())?.ToString(),
        selected = _selection.PrimaryActor?.ToString(),
    };
#endif

    private void SyncApplyTargets(ActorId? resolved)
    {
        bool shows = _type is LibraryType.Poses or LibraryType.Mcdf;
        _vm.ShowApplyTarget = shows;
        if (!shows)
            return;
        _applyTargets.Clear();
        foreach (var actor in _scene.Snapshot.Actors)
            if (LibrarySelection.CanApply(actor, _type == LibraryType.Mcdf))
                _applyTargets.Add(actor.Id);
        // Keep an explicit vanished target visible instead of silently selecting
        // someone else. Choosing a different dropdown entry is the retarget action.
        if (_applyChoice is { } explicitTarget && !_applyTargets.Contains(explicitTarget))
            _applyTargets.Add(explicitTarget);
        if (_vm.ApplyTargetNames.Length != _applyTargets.Count)
            _vm.ApplyTargetNames = new string[_applyTargets.Count];
        for (int i = 0; i < _applyTargets.Count; i++)
        {
            var actor = _applyTargets[i];
            var described = _scene.Snapshot.FindActor(actor);
            _vm.ApplyTargetNames[i] = LibrarySelection.CanApply(described, _type == LibraryType.Mcdf)
                ? ActorNames.Display(_config, described!) : "Actor unavailable";
        }
        var shown = _applyChoice ?? resolved;
        _vm.ApplyTargetIndex = shown is { } target ? _applyTargets.IndexOf(target) : -1;
    }

    private void ApplyToChosen(int index)
    {
        if (CurrentApplyTarget() is not { } actor)
        {
            _notices.Report(Outcome.Fail("No actor to apply to."), "Apply", refusal: true);
            return;
        }
        ApplyTo(index, actor);
    }
}
