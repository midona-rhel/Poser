using System;
using Poser.Application.Integration;
using Poser.Application.Transforms;
using Poser.Domain.Actors;
using Poser.Domain.Identity;
using Poser.Domain.Presentation;
using Poser.Game.Scene;
using Poser.Game.WorldObjects;
using Poser.Game.Entities;
using Poser.Game.Services;
using Poser.Game.Presentation;

namespace Poser.Game.Journal;

/// <summary>World adoption history retains an observation, never an address-based command.</summary>
public sealed class WorldActorSession
{
    private readonly WorldActorDiscovery _discovery;
    private readonly EditHistory _history;
    private readonly Func<IActor, bool> _release;
    private readonly IActorRemoveRestore? _state;
    private readonly ActorPresentationSession? _presentation;
    private readonly Func<IActor, ActorId?>? _actorId;
    private readonly Func<IActor, bool> _rollback;
    private readonly IntegrationSelectors? _integration;

    public WorldActorSession(WorldActorDiscovery discovery, EditHistory history, IActorSpawnService spawns,
        SceneLifecycleHistory lifecycle, ActorPresentationSession presentation, IEntityBindings bindings, IActorManager actors, IntegrationSelectors integration)
        : this(discovery, history, spawns.RemoveActorFromScene, lifecycle.ActorStatePort, presentation, bindings.GetActorId,
            actor => !actors.IsAdopted(actor) || spawns.RemoveActorFromScene(actor)) => _integration = integration;

    internal WorldActorSession(WorldActorDiscovery discovery, EditHistory history, Func<IActor, bool> release,
        IActorRemoveRestore? state = null, ActorPresentationSession? presentation = null, Func<IActor, ActorId?>? actorId = null,
        Func<IActor, bool>? rollback = null)
    {
        _discovery = discovery;
        _history = history;
        _release = release;
        _state = state;
        _presentation = presentation;
        _actorId = actorId;
        _rollback = rollback ?? release;
    }

    internal WorldActorImportResult Adopt(WorldActorCandidateId id, out IActor? actor)
    {
        var result = BeginAdopt(id, out actor, out var binding);
        binding?.Commit();
        return result;
    }

    internal WorldActorImportResult BeginAdopt(WorldActorCandidateId id, out IActor? actor,
        out WorldAcquisitionBinding? binding)
    {
        actor = null;
        binding = null;
        if (!_discovery.TryRetainCandidate(id, out var observation))
            return WorldActorImportResult.Stale("That world actor is from an older listing.");
        var claim = new Claim(this, observation);
        var result = claim.Acquire();
        if (result.Success)
        {
            actor = claim.Actor;
            if (actor is { } acquired)
                binding = new(
                    () => _actorId?.Invoke(acquired) is { } current ? SelectionId.ForActor(current) : null,
                    () => _history.Append(new JournalStep("Add actor from the world",
                        claim.Release, () => claim.Acquire().Success)),
                    () => _discovery.ReleaseObservation(observation, acquired,
                        live => RestoreAppearance(_actorId?.Invoke(live)) && _rollback(live), requireGPose: false));
        }
        return result;
    }

    private bool RestoreAppearance(ActorId? actor)
    {
        if (_integration == null || actor is not { } id) return true;
        var reset = _integration.ResetActor(id, requireLive: true);
        if (!reset.Success) _state?.Note(reset.Detail ?? "Actor appearance reset failed.");
        return reset.Success;
    }

    internal bool Release(IActor actor)
    {
        if (!_discovery.TryObserveAdopted(actor, out var observation))
            return false;
        var claim = new Claim(this, observation, actor);
        if (!claim.Release())
            return false;
        _history.Append(new JournalStep("Release actor", () => claim.Acquire().Success, claim.Release));
        return true;
    }

    private sealed class Claim(
        WorldActorSession owner, WorldActorObservation observation,
        IActor? actor = null)
    {
        public IActor? Actor { get; private set; } = actor;
        private bool _captured;
        private ActorState? _savedState;
        private string? _savedName;
        private PresentationOverrides? _savedPresentation;

        public WorldActorImportResult Acquire()
        {
            var result = owner._discovery.AcquireObservation(observation, out var actor);
            if (result.Success)
            {
                Actor = actor;
                if (actor is not null && _captured)
                {
                    bool Current() => ReferenceEquals(Actor, actor)
                        && owner._discovery.CanRestoreObservation(observation, actor);
                    if (_savedState is { } state)
                        owner._state?.Restore(actor, state, Current);
                    owner._state?.WhenPosable(actor, _ =>
                    {
                        if (!Current()) return;
                        if (_savedName is { } name) owner._state.SetName(actor, name);
                        if (owner._actorId?.Invoke(actor) is { } id && owner._presentation is { } presentation)
                        {
                            var restored = presentation.RestoreOverrides(id, _savedPresentation);
                            if (!restored.Success) owner._state.Note(restored.Detail ?? "Actor presentation restore failed.");
                        }
                    });
                }
            }
            return result;
        }

        public bool Release()
        {
            if (Actor is null)
                return true;
            if (!owner._discovery.ReleaseObservation(observation, Actor, ReleaseCurrent))
                return false;
            Actor = null;
            return true;
        }

        private bool ReleaseCurrent(IActor live)
        {
            var id = owner._actorId?.Invoke(live);
            if (id == null && owner._integration != null) return false;
            var presentation = id is { } bound ? owner._presentation?.OverridesFor(bound) : null;
            // The entry keeps its authored snapshot, not a freshly reacquired
            // body's temporary animation while an undo restore is pending.
            if (!_captured)
            {
                _savedState = owner._state?.Read(live);
                _savedName = owner._state?.GetName(live);
                _savedPresentation = presentation;
                _captured = true;
            }
            if (id is { } current && owner._presentation?.ResetActor(current).Success == false)
                return false;
            if (owner.RestoreAppearance(id) && owner._release(live))
                return true;
            if (id is { } stillBound)
                owner._presentation?.RestoreOverrides(stillBound, presentation);
            return false;
        }
    }
}
