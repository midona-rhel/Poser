using System.Numerics;
using Poser.Application.Gaze;
using Poser.Application.Posing;
using Poser.Application.Transforms;
using Poser.Domain;
using Poser.Domain.Identity;
using Poser.Domain.Scene;
using Poser.Game.Entities;
using Poser.Game.Services;

namespace Poser.Game.Posing;

/// <summary>
/// The gaze commands behind the Gaze controls in the inspector and the gaze
/// point on the gizmo. Each command finds the actor again by its id, so a
/// command meant for a removed actor never changes the actor that took its
/// place. Each change is one undo step, and dragging a gaze point is one step
/// for the whole drag. Undo puts back the gaze settings and points, not the
/// actor being looked at, also after the actor was removed and brought back
/// by undo.
/// </summary>
public sealed class GazeSession(GazeService gaze, IEntityBindings bindings, ValueJournal journal,
    IActorReplacements replacements) : IGazeControl
{
    public bool IsAvailable => gaze.IsAvailable;
    public string? UnavailableDetail => gaze.UnavailableDetail;
    public void Seal() => journal.Seal();

    public GazeReading? Read(ActorId id)
    {
        if (bindings.Resolve(id) is not { Success: true, Value: { } actor }) return null;
        var state = gaze.GetGazeState(actor);
        var target = state.TargetStale ? null : state.TargetActor;
        return new(new(state.Mode, state.TargetType, state.Position,
            state.EyesPosition, state.HeadPosition, state.BodyPosition,
            gaze.IsPartLocked(actor, GazeTargetType.Eyes),
            gaze.IsPartLocked(actor, GazeTargetType.Head),
            gaze.IsPartLocked(actor, GazeTargetType.Body)), target, state.Active, state.TargetStale);
    }

    public Outcome SetMode(ActorId actor, GazeTargetMode mode) =>
        Step(actor, "Set gaze mode", () => Change(actor, live => gaze.SetGazeMode(live, mode)));
    public Outcome SetParts(ActorId actor, GazeTargetType parts) =>
        Step(actor, "Set gaze parts", () => Change(actor, live => gaze.SetGazeParts(live, parts)));
    public Outcome SetTarget(ActorId actor, ActorId target) =>
        Step(actor, "Set gaze target", () => LookAt(actor, target));
    public Outcome SetPartLock(ActorId actor, GazeTargetType part, bool locked) =>
        Step(actor, locked ? "Lock gaze part" : "Unlock gaze part",
            () => Write(actor, live => gaze.SetPartLock(live, part, locked)));
    public Outcome SnapPartToCamera(ActorId actor, GazeTargetType part) =>
        Step(actor, "Snap gaze to camera", () => Write(actor, live => gaze.SnapPartToCamera(live, part)));
    public Outcome Reset(ActorId actor) =>
        Step(actor, "Reset gaze", () => ResetWithoutUndoStep(actor));

    public Outcome SetGazePosition(ActorId actor, Vector3 position) =>
        Adjust(actor, GazeTargetType.None, position);
    public Outcome SetPartPosition(ActorId actor, GazeTargetType part, Vector3 position) =>
        Adjust(actor, part, position);

    /// <summary>Puts back a whole saved gaze, including the actor being looked
    /// at, without adding an undo step. Undo of an actor's whole state uses this.</summary>
    public Outcome RestoreState(ActorId actor, GazeReading reading)
    {
        if (reading.Target is { } target)
        {
            var targetResult = LookAt(actor, target);
            if (!targetResult.Success) return targetResult;
        }
        return RestoreSettings(actor, reading.Settings);
    }

    /// <summary>Resets the gaze without adding an undo step. Reset → All uses
    /// this because it records the whole actor reset as one step of its own.</summary>
    public Outcome ResetWithoutUndoStep(ActorId actor) => Write(actor, gaze.ResetGaze);

    private Outcome RestoreSettings(ActorId actor, GazeSettings settings) =>
        Change(actor, live => gaze.RestoreSettings(live, settings));

    private Outcome LookAt(ActorId actor, ActorId target) =>
        Change(actor, live => bindings.Resolve(target) is { Success: true, Value: { } other }
            ? gaze.SetGazeTarget(live, other) : Outcome.Fail("The gaze target is no longer available."));

    private static Outcome Missing() => Outcome.Fail("This actor is no longer available.");

    private Outcome Change(ActorId id, Func<IActor, Outcome> change)
    {
        if (!IsAvailable) return Outcome.Fail(UnavailableDetail ?? "Gaze unavailable.");
        return bindings.Resolve(id) is { Success: true, Value: { } actor } ? change(actor) : Missing();
    }

    public GameTargetReading? ReadGameTarget(ActorId actor, IReadOnlyList<ActorId> candidates)
    {
        if (bindings.Resolve(actor) is not { Success: true, Value: { } live }
            || gaze.GameTargetOf(live) is not { } target)
            return null;
        foreach (var candidate in candidates)
            if (bindings.Resolve(candidate) is { Success: true, Value: { } other }
                && gaze.GameObjectIdOf(other) == target)
                return new(candidate);
        return new(null);
    }

    public Outcome ClearGameTarget(ActorId actor)
    {
        if (bindings.Resolve(actor) is not { Success: true, Value: { } live })
            return Missing();
        if (gaze.GameTargetOf(live) is not { } before)
            return Outcome.Ok();
        var now = replacements.Track(actor);
        var result = gaze.SetGameTarget(live, 0);
        if (result.Success)
            journal.Record(SelectionId.ForActor(actor), "Clear game target", before, 0ul,
                target => now() is { } id ? Change(id, body => gaze.SetGameTarget(body, target)) : Missing(),
                () => now() is not null);
        return result;
    }

    private Outcome Write(ActorId id, Action<IActor> change) =>
        Change(id, actor => { change(actor); return Outcome.Ok(); });

    private Outcome Step(ActorId actor, string description, Func<Outcome> change)
    {
        if (Read(actor) is not { } before) return Missing();
        var now = replacements.Track(actor);
        var result = change();
        if (result.Success && Read(actor) is { } after)
            journal.Record(SelectionId.ForActor(actor), description, before.Settings, after.Settings,
                settings => now() is { } id ? RestoreSettings(id, settings) : Missing(),
                () => now() is not null);
        return result;
    }

    private Outcome Adjust(ActorId actor, GazeTargetType part, Vector3 position)
    {
        if (Read(actor) is not { Settings.Mode: GazeTargetMode.Position })
            return Outcome.Fail("A live Point-mode gaze target is required.");
        var now = replacements.Track(actor);
        return journal.Adjust((actor, part), "Move gaze point",
            () => Read(actor)!.Settings.PartPosition(part),
            next => now() is not { } id ? Missing()
                : part == GazeTargetType.None
                    ? Write(id, live => gaze.SetGazePosition(live, next))
                    : Write(id, live => gaze.SetPartPosition(live, part, next)),
            position, () => now() is not null);
    }
}
