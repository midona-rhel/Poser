using Poser.Application.Animation;
using Poser.Application.Transforms;
using Poser.Domain;
using Poser.Application.Presentation;
using Poser.Domain.Identity;

namespace Poser.Application.Scene;

/// <summary>Playing, pausing and night mode for one actor or world object, as
/// the group gates use them.</summary>
public interface IScenePlaybackControl
{
    bool? ReadPlaying(SelectionId id);
    void SetPlaying(SelectionId id, bool playing);
    Outcome SetActorsPlaying(bool playing);
    bool? ReadNight(SelectionId id);
    void SetNight(SelectionId id, bool night);
}

public sealed class ScenePlaybackControl(
    IAnimationPlayback animation, ISceneObjectControl objectControl, SceneSession scene, ValueJournal journal) : IScenePlaybackControl
{
    private readonly IAnimationPlayback _animation = animation;
    private readonly ISceneObjectControl _objectControl = objectControl;
    public bool? ReadPlaying(SelectionId id)
    {
        switch (id)
        {
            case { Kind: SceneEntityKind.Actor, Actor: { } actorId }:
                return _animation.AnyPlaying(actorId);
            case { Kind: SceneEntityKind.WorldObject, WorldObject: { } objectId }:
                if (_objectControl.Read(objectId) is not { } handle)
                    return null;
                if (handle.IsVfx)
                    return !handle.VfxPaused;
                return handle.Spawned ? null : !handle.AnimationPaused;
            default:
                return null;
        }
    }

    public void SetPlaying(SelectionId id, bool playing)
    {
        switch (id)
        {
            case { Kind: SceneEntityKind.Actor, Actor: { } actorId }:
                _animation.SetPlaying(actorId, playing);
                break;
            case { Kind: SceneEntityKind.WorldObject, WorldObject: { } objectId }:
                if (_objectControl.Read(objectId) is not { } handle)
                    return;
                if (handle.IsVfx)
                    _objectControl.Set(objectId, WorldObjectProperties.VfxPaused, !playing);
                else if (!handle.Spawned)
                    _objectControl.Set(objectId, WorldObjectProperties.AnimationPaused, !playing);
                break;
        }
    }

    /// <summary>Freeze or resume the current actors as one undo step.</summary>
    public Outcome SetActorsPlaying(bool playing)
    {
        bool supported = false;
        var failures = new List<string>();
        var token = new object();
        journal.BeginEdit(token);
        try
        {
            foreach (var actor in scene.Snapshot.Actors)
            {
                if (!_animation.IsSupported(actor.Id))
                    continue;
                supported = true;
                var result = _animation.SetPlaying(actor.Id, playing);
                if (!result.Success)
                    failures.Add(result.Detail ?? "Playback failed.");
            }
        }
        finally
        {
            journal.EndEdit();
            journal.CommitEdit(token);
        }
        if (!supported) return Outcome.Fail("No actor supports animation playback.");
        return failures.Count == 0 ? Outcome.Ok() : Outcome.Fail(string.Join(" ", failures));
    }

    /// <summary>Scenery's night state; null for everything else.</summary>
    public bool? ReadNight(SelectionId id) =>
        id is { Kind: SceneEntityKind.WorldObject, WorldObject: { } objectId }
        && _objectControl.Read(objectId) is { IsVfx: false } handle
            ? handle.NightState
            : null;

    public void SetNight(SelectionId id, bool night)
    {
        if (id is { Kind: SceneEntityKind.WorldObject, WorldObject: { } objectId }
            && _objectControl.Read(objectId) is { IsVfx: false })
            _objectControl.Set(objectId, WorldObjectProperties.NightState, night);
    }

}
