using System.Numerics;
using Poser.Application.Integration;
using Poser.Application.Posing;
using Poser.Domain;
using Poser.Domain.Companions;
using Poser.Domain.Identity;
using Poser.Domain.Integration;
using Poser.Domain.Posing;
using Poser.Domain.Presentation;
using Poser.Domain.Scene;
using Poser.Game.Entities;
using Poser.Game.Posing;

namespace Poser.Game.Scene;

internal sealed record ActorRuntimeState(
    ActorId? OriginalId, ActorPropertiesSnapshot Properties, CompanionAttachment? Companion,
    ActorState? CompanionState,
    IReadOnlyList<LifecycleIk> Ik)
{
    public int ModelId => Properties.ModelId;
    public CompanionKind? SpawnedKind { get; init; }
    public Posing.AuthoredPoseState Pose { get; init; } = new([]);
    public SpawnCollectionSnapshot? InheritedCollection { get; init; }
    public bool Paused { get; init; }
}

internal sealed record LifecycleIk(PoseSlot Slot, int Partial, string Bone,
    IkChainConfig Config, BoneId? TargetBone, SelectionId? TargetEntity);

internal sealed partial class ActorRemoveRestore
{
    private readonly ActorStateSnapshots _actorStates;
    private readonly Integration.ISpawnCollectionPort _collections;

    public BodyProfileCopy? CaptureBodyProfile(IActor source)
    {
        if (_bindings.GetActorId(source) is not { } sourceId) return null;
        var captured = _integration.CaptureBodyProfile(sourceId);
        if (!captured.Success)
        {
            Note($"'{source.Name}': {captured.Detail}");
            return null;
        }
        if (captured.Value is not { } profile) return null;
        // ScheduleReady runs the body only once the actor has an id and a
        // posable skeleton, and runs gaveUp on every other way out, so a
        // restore waiting here is never left holding the action gate.
        return (target, readyToRestore, gaveUp) => ScheduleReady(target, ready =>
        {
            if (_bindings.GetActorId((IActor)ready) is not { } targetId) return;
            var result = _integration.ApplyBodyProfileJson(targetId, profile, "Copied profile");
            if (!result.Success)
            {
                Note($"'{target.Name}': {result.Detail}");
                readyToRestore();
                return;
            }
            var skeletons = _skeletons.GetSkeletons(target);
            if (skeletons.Count == 0)
            {
                readyToRestore();
                return;
            }
            var begun = _exports.Begin(skeletons, static _ => true, ok =>
            {
                if (!ok) Note($"'{target.Name}': the copied body profile did not reach a refreshed pose frame.");
                readyToRestore();
            });
            if (!begun.Success)
            {
                Note($"'{target.Name}': {begun.Detail}");
                readyToRestore();
            }
        }, ReadyAttempts, gaveUp);
    }

    public IActor? Recreate(ActorState state) => state.Runtime?.SpawnedKind is { } kind
        ? _spawns.SpawnCatalogActor(new(kind, 0, "", "", 0, state.Runtime.ModelId))
        : _spawns.SpawnNewActor(reserveCompanionSlot: true);

    private ActorRuntimeState CaptureRuntime(IActor actor)
    {
        var id = _bindings.GetActorId(actor);
        if (id is not { } bound) throw new InvalidOperationException("The actor has no stable identity.");
        // A duplicate's own collection is saved even with an MCDF applied: the
        // MCDF assigns its own collection only while its files load, so the
        // duplicate's collection is the effective one again afterwards. Undo
        // spawns a plain actor with the player's collection, and only this
        // saved collection puts the duplicate's back.
        var collection = _collections.CaptureInheritedCollection(actor.Address);
        if (!collection.Success) throw new InvalidOperationException(collection.Detail);
        // A look Glamourer cannot read, or a look or collection another plugin
        // holds, is left out of the copy, so the actor can still be removed,
        // reused by a load or handed back.
        var captured = _actorStates.CaptureProperties(bound, captureCollection: collection.Value == null,
            omitUnreadable: true);
        if (!captured.Success || captured.Value is not { } properties)
            throw new InvalidOperationException(captured.Detail ?? "Actor state capture failed.");
        var companion = actor.IsCompanion ? null : _spawns.GetCompanionInfo(actor);
        var child = companion is null ? null : _spawns.GetCompanionActor(actor);
        var chains = new List<LifecycleIk>();
        foreach (var skeleton in _skeletons.GetSkeletons(actor))
            foreach (var chain in _bonePosing.GetIkChains(skeleton))
                chains.Add(new(skeleton.Slot, chain.Endpoint.PartialId, chain.Endpoint.BoneName,
                    chain.Config.Fabrik != null ? _bonePosing.SnapshotFabrik(chain.Endpoint) ?? chain.Config : chain.Config,
                    _bonePosing.GetIkBoneTarget(chain.Endpoint) is { } bone
                        ? _bindings.GetBoneId(bone) : null,
                    _bonePosing.GetIkEntityTarget(chain.Endpoint)));
        return new ActorRuntimeState(id, properties, companion, child is null ? null : Read(child), chains)
        {
            SpawnedKind = _spawns.GetSpawnedKind(actor), InheritedCollection = collection.Value,
            Pose = Posing.AuthoredPoseState.Capture(_skeletons.GetSkeletons(actor), _bonePosing),
            Paused = _animation.IsPaused(bound),
        };
    }

    private void PrepareRuntime(IActor actor, ActorState state, int attempts,
        Func<bool>? current, Action<string?> done)
    {
        if (actor.Address == 0 || current?.Invoke() == false) { done(Unavailable); return; }
        if (attempts <= 0) { done($"'{actor.Name}': its undo never became ready."); return; }
        var runtime = state.Runtime!;
        void Next() => _framework.RunOnTick(() =>
        {
            try { PrepareRuntime(actor, state, attempts - 1, current, done); }
            catch (Exception ex) { done(ex.Message); }
        }, delayTicks: 1);
        if (_bindings.GetActorId(actor) is not { } id || !_poses.HasPosableSkeleton(id)
            || _poses.IsImportBusy || _mcdf.Busy)
        { Next(); return; }
        // A redraw can publish a skeleton before its stable bone bindings.
        var skeletons = _skeletons.GetSkeletons(actor);
        if (!Poser.Game.Posing.ActorPoseReadiness.IsReady(skeletons, _bindings))
        { Next(); return; }
        if (runtime.InheritedCollection is { } collection)
        {
            var result = _collections.RestoreInheritedCollection(actor.Address, collection);
            if (!result.Success) { done($"'{actor.Name}': {result.Detail}"); return; }
        }
        _ = PrepareAppearance();

        async Task PrepareAppearance()
        {
            bool Current() => actor.Address != 0 && current?.Invoke() != false && _bindings.GetActorId(actor) == id;
            try
            {
                var ready = await _actorStates.RestoreAppearance(id, runtime.Properties, Current, CancellationToken.None);
                await _framework.RunOnFrameworkThread(() =>
                {
                    if (!Current()) { done(Unavailable); return; }
                    if (!ready.Success) { done($"'{actor.Name}': {ready.Detail}"); return; }
                    if (state.RestoresPaused)
                    {
                        // A posed duplicate's deltas were captured against the
                        // import's neutral frame, and a paused actor was read
                        // holding still: neither may come back running a new
                        // idle underneath the saved pose. The pause is part of
                        // the undo that brought the actor back, not a step of its own.
                        Outcome paused;
                        using (_animation.Untracked())
                            paused = _animation.Pause(id);
                        if (!paused.Success) { done($"'{actor.Name}': {paused.Detail}"); return; }
                    }
                    if (!actor.IsCompanion && _spawns.GetCompanionInfo(actor) != runtime.Companion
                        && !_spawns.SetCompanion(actor, runtime.Companion))
                    { done($"'{actor.Name}': companion attachment could not be restored."); return; }
                    // Same pause-settle-rewind ordering as PoseImportCoordinator.
                    Schedule(actor, state, ReadyAttempts, Current, done,
                        delayTicks: state.RestoresPaused ? 4 : 1);
                });
            }
            catch (Exception ex) { done($"Putting the appearance back failed: {ex.Message}"); }
        }
    }

    private void RestoreRuntime(IActor target, ActorRuntimeState state, Func<bool>? current, Action<string?> done)
    {
        if (target.Address == 0 || _bindings.GetActorId(target) is not { } id) { done(Unavailable); return; }
        var properties = state.Properties;
        if (properties.Gaze is { Target: { } gazeTarget } savedGaze && gazeTarget == state.OriginalId)
            properties = properties with { Gaze = savedGaze with { Target = id } };
        var restored = _actorStates.RestoreProperties(id, properties);
        string? failure = restored.Success ? null : restored.Detail ?? "The actor properties could not be restored.";
        IBone? LocalBone(PoseSlot slot, int partial, string name) => _skeletons.GetSkeletons(target)
            .Where(x => x.Slot == slot).SelectMany(x => x.Bones)
            .FirstOrDefault(x => x.PartialId == partial && x.BoneName == name);
        foreach (var saved in state.Ik)
        {
            if (LocalBone(saved.Slot, saved.Partial, saved.Bone) is not { } endpoint) continue;
            if (saved.Config is { Solver: Poser.Domain.Posing.IkSolver.Fabrik or Poser.Domain.Posing.IkSolver.Rope, Fabrik: { } control })
            {
                Poser.Domain.Posing.FabrikTarget Rebind(Poser.Domain.Posing.FabrikTarget point) =>
                    point.Bone is { } anchor && anchor.Skeleton.Actor == state.OriginalId
                    ? point with { Bone = LocalBone(anchor.Slot, anchor.PartialId, anchor.CanonicalName) is { } live
                        ? _bindings.GetBoneId(live) : null } : point;
                _bonePosing.RestoreFabrik(endpoint, saved.Config with { Fabrik = control with
                    { Handle = Rebind(control.Handle) } });
                continue;
            }
            _bonePosing.SetIkConfiguration(endpoint, saved.Config);
            if (saved.TargetBone is { } boneId)
            {
                var bone = boneId.Skeleton.Actor == state.OriginalId
                    ? LocalBone(boneId.Slot, boneId.PartialId, boneId.CanonicalName)
                    : _bindings.Resolve(boneId).Value;
                if (bone is not null) _bonePosing.SetIkBoneTarget(endpoint, bone);
            }
            if (saved.TargetEntity is { } entity)
                _bonePosing.SetIkEntityTarget(endpoint, state.OriginalId is { } original && entity.Actor == original
                    ? SelectionId.ForActor(id) : entity);
        }
        // Owner placement/pose comes first: mounting changes the child's reference frame.
        if (state.CompanionState is not { } childState) done(failure);
        else if (_spawns.GetCompanionActor(target) is { } child)
            Restore(child, childState, current, error => done(failure ?? error));
        else done("The companion is unavailable.");
    }
}
