using System;
using System.Collections.Generic;
using System.Linq;
using Poser.Domain;
using Poser.Domain.Animation;
using Poser.Domain.Collections;
using Poser.Domain.Identity;
using Poser.Domain.Scene;

using Poser.Application.Animation;
using Poser.Application.Posing;
using Poser.Application.Scene;
using Poser.Application.Transforms;

namespace Poser.Game.Animation;

/// <summary>
/// Handles each actor's animations: which one is chosen for each layer, playing,
/// resetting, and undo. LayerPlayback (choosing and playing each layer) and the
/// classes for speed, stance, scrubbing and expression share one store of choices
/// and of values to restore. Scene physics
/// is kept apart because it affects every actor.
/// </summary>
public sealed class AnimationSession : IAnimationPlayback
{
    private readonly AnimationOverrideStore _store;
    private readonly LayerPlayback _playback;
    private readonly Poser.Game.Environment.WorldRenderingService _rendering;
    private readonly AnimationSpeedRuntimePort _speed;
    private readonly StanceControl _stance;
    private readonly GPoseMotionRecords _motion;
    private readonly HashSet<ActorId> _advancedActors = new();
    public bool IsAdvanced(ActorId actor) => _advancedActors.Contains(actor);
    public void SetAdvancedState(ActorId actor, bool enabled)
    {
        if (enabled) _advancedActors.Add(actor);
        else _advancedActors.Remove(actor);
    }

    private readonly SceneSession _scene;
    private readonly ValueJournal _journal;
    private readonly IActorReplacements _replacements;

    public AnimationSession(
        SceneSession scene, ValueJournal journal, IActorReplacements replacements,
        AnimationOverrideStore store,
        LayerPlayback playback,
        AnimationSpeedRuntimePort speed,
        AnimationNativeState native,
        PosingService posing,
        Poser.Game.Environment.WorldRenderingService rendering)
    {
        _scene = scene;
        _journal = journal;
        _replacements = replacements;
        _store = store;
        _playback = playback;
        _speed = speed;
        _rendering = rendering;
        _motion = native.Motion;
        _stance = new StanceControl(_store, playback, native, posing);
        _playback.Seek.LayerEnded += OnLayerEnded;
    }

    /// <summary>
    /// A layer Poser played ran out (not looped) and the game ended it. Its row
    /// stays (selection, speed, weight); its play or scrub plays it again, and its
    /// held speed and weight stop acting on the slot until then.
    /// </summary>
    private void OnLayerEnded(ActorId actor, AnimationSlot slot, float seconds)
    {
        if (SelectedFor(actor, slot) == null)
            return;
        _store.Mutate(actor, o => o with { EndedSlots = o.EndedSlots.With(slot, seconds) });
    }

    /// <summary>The length in seconds of a layer the game ended, or null while it
    /// plays (or was never applied).</summary>
    public float? EndedLength(ActorId actor, AnimationSlot slot) =>
        _store.For(actor).EndedSlots.TryGetValue(slot, out var seconds) ? seconds : null;

    /// <summary>A layer the game ended plays its animation again from the start.</summary>
    private Outcome RestartIfEnded(ActorId actor, AnimationSlot slot)
    {
        if (!_store.For(actor).EndedSlots.ContainsKey(slot))
            return Outcome.Ok();
        var replayed = _playback.ApplySelectedSlotCore(actor, slot);
        if (!replayed.Success)
            return replayed;
        _playback.SetLayerOwned(actor, slot, true);
        return replayed;
    }

    public AnimationOverrides OverridesFor(ActorId actor) => _store.For(actor);

    // ── Actions that each make one undo step ────────────────────────────

    public Outcome SetSlotLoop(ActorId actor, AnimationSlot slot, ushort timeline, bool on) =>
        Tracked(actor, $"Loop {AnimationSlots.DisplayName(slot)}", () => _playback.SetSlotLoop(actor, slot, timeline, on));

    public Outcome SetSpeed(ActorId actor, float speed) =>
        Tracked(actor, "Animation speed", () => _speed.SetSpeed(actor, speed));

    public Outcome ClearSpeed(ActorId actor) =>
        Tracked(actor, "Animation speed", () => _speed.SetSpeed(actor, null));

    public Outcome Pause(ActorId actor) =>
        Tracked(actor, "Pause animation", () => _speed.SetSpeed(actor, 0f));

    public Outcome Resume(ActorId actor) =>
        Tracked(actor, "Play animation", () => ResumeUntracked(actor));

    public Outcome SetSlotSpeed(ActorId actor, AnimationSlot slot, float speed) =>
        Tracked(actor, $"{AnimationSlots.DisplayName(slot)} speed", () => _speed.SetSlotSpeed(actor, slot, speed));

    public Outcome ClearSlotSpeed(ActorId actor, AnimationSlot slot) =>
        Tracked(actor, $"{AnimationSlots.DisplayName(slot)} speed", () => _speed.ClearSlotSpeed(actor, slot));

    public Outcome SetSlotWeight(ActorId actor, AnimationSlot slot, float weight) =>
        Tracked(actor, $"{AnimationSlots.DisplayName(slot)} weight", () => _speed.SetSlotWeight(actor, slot, weight));

    public Outcome PauseSlot(ActorId actor, AnimationSlot slot) =>
        Tracked(actor, $"Pause {AnimationSlots.DisplayName(slot)}", () => _speed.SetSlotSpeed(actor, slot, 0f));

    public Outcome ResumeSlot(ActorId actor, AnimationSlot slot) =>
        Tracked(actor, $"Play {AnimationSlots.DisplayName(slot)}", () => ResumeSlotUntracked(actor, slot));

    public Outcome ResetSlot(ActorId actor, AnimationSlot slot) =>
        Tracked(actor, $"Reset {AnimationSlots.DisplayName(slot)}", () => ResetSlotUntracked(actor, slot));

    public Outcome SetLips(ActorId actor, ushort timeline) =>
        Tracked(actor, "Lips", () => _playback.SetLips(actor, timeline));

    public Outcome SetStance(ActorId actor, AnimationStance stance, int pose) =>
        Tracked(actor, "Stance", () => SetStanceUntracked(actor, stance, pose));

    /// <summary>
    /// A stance plays the game's own Full body animation, so StanceControl drops
    /// the Full body animation Poser chose or played. Whenever it did, also when
    /// writing the stance then fails, Poser lets go of that layer entirely: the
    /// watch for its end, and its held speed and weight, which belonged to that
    /// animation and not to the stance.
    /// </summary>
    private Outcome SetStanceUntracked(ActorId actor, AnimationStance stance, int pose)
    {
        static bool HasFullBody(AnimationOverrides o) =>
            o.BaseTimeline != null || o.SelectedSlots.ContainsKey(AnimationSlot.Base);
        bool hadFullBody = HasFullBody(OverridesFor(actor));
        var result = _stance.SetStance(actor, stance, pose);
        if (!hadFullBody || HasFullBody(OverridesFor(actor)))
            return result;
        _playback.SetLayerOwned(actor, AnimationSlot.Base, false);
        _speed.SetSlotWeight(actor, AnimationSlot.Base, 1f);
        if (OverridesFor(actor).SlotSpeeds.ContainsKey(AnimationSlot.Base))
            _speed.ClearSlotSpeed(actor, AnimationSlot.Base);
        return result;
    }

    public Outcome SetWeaponDrawn(ActorId actor, bool drawn) =>
        Tracked(actor, "Weapon", () => _stance.SetWeaponDrawn(actor, drawn));

    public Outcome SetPositionLock(ActorId actor, bool locked) =>
        Tracked(actor, "Position lock", () => _stance.SetPositionLock(actor, locked));

    public Outcome HoldExpression(ActorId actor, ushort timeline) =>
        Tracked(actor, "Hold expression", () => HoldExpressionCore(actor, timeline));

    public Outcome ReleaseExpression(ActorId actor) =>
        Tracked(actor, "Release expression", () => RestoreFacialLayer(actor));

    public Outcome ResetActor(ActorId actor) =>
        Tracked(actor, "Reset animation", () => ResetActorUntracked(actor));

    // ── Undo / redo ───────────────────────────────────────────────────

    /// <summary>How many commands are running, one inside another.</summary>
    private int _commandDepth;
    private int _untracked;

    /// <summary>
    /// Runs one animation command. It becomes one undo step, unless an Untracked
    /// scope is open. A command that another command runs is
    /// part of that one: it is not checked again and makes no step of its own.
    /// </summary>
    public Outcome Tracked(ActorId actor, string description, Func<Outcome> action) =>
        Tracked(actor, description, action, null);

    private Outcome Tracked(ActorId actor, string description, Func<Outcome> action, AnimationSlot? scrub)
    {
        if (_commandDepth > 0)
            return action();
        bool record = _untracked == 0;
        _commandDepth++;
        try
        {
            if (!record || _scene.Snapshot.FindActor(actor) == null)
                return action();
            var current = _replacements.Track(actor);
            var before = Capture(actor, scrub);
            var choice = _general.GetValueOrDefault(actor);
            var result = action();
            var next = _general.GetValueOrDefault(actor);
            // Undo restores the General layer only when this command changed it.
            bool changed = choice != next;
            _journal.Record((actor, "Animation", description), description,
                (before, changed ? choice : null), (Capture(actor, scrub), changed ? next : null), state =>
                {
                    if (current() is not { } id) return Outcome.Fail("The actor is no longer available.");
                    var restored = Restore(id, state.Item1);
                    if (restored.Success && changed)
                    {
                        if (state.Item2 is { } saved) SetGeneral(id, saved);
                        else ForgetGeneral(id);
                    }
                    return restored;
                }, () => current() is not null);
            return result;
        }
        finally { _commandDepth--; }
    }

    public IDisposable Untracked()
    {
        _untracked++;
        return new UntrackedScope(this);
    }

    private sealed class UntrackedScope(AnimationSession owner) : IDisposable
    {
        public void Dispose() => owner._untracked--;
    }

    /// <summary>The actor's animation state as an undo step stores it.</summary>
    public AnimationSnapshot Capture(ActorId actor) => Capture(actor, null);

    public AnimationSnapshot CaptureForScene(ActorId actor) => Capture(actor, null, scene: true);

    // Scrub history follows only the edited clock. Restoring any other running
    // clock would rewind that layer whenever the user undoes an unrelated edit.
    private AnimationSnapshot Capture(ActorId actor, AnimationSlot? scrub, bool scene = false)
    {
        var owned = _store.For(actor);
        var reading = _playback.Read(actor) ?? ActorAnimationReading.Empty;
        LayerSnapshot Layer(AnimationSlot slot)
        {
            ushort? applied = slot switch
            {
                AnimationSlot.Base => owned.BaseTimeline,
                AnimationSlot.Lips => owned.Lips,
                _ => owned.AppliedSlots.TryGetValue(slot, out var a) ? a : null,
            };
            float? ended = owned.EndedSlots.TryGetValue(slot, out var e) ? e : null;
            float? speed = owned.SpeedFor(slot);
            bool held = owned.OverallSpeed == 0f || speed == 0f;
            ushort native = reading.TimelineFor(slot);
            bool live = applied == native && ended == null;
            bool loop = owned.LoopWantedSlots.Contains(slot);
            float? time = null;
            if (ended == null && (held || scrub == slot || (scene && live)) && (live || applied == null))
            {
                var control = FindSlotControl(actor, slot);
                live |= control != null;
                if (live)
                    time = _playback.Seek.PendingTime(actor, slot) is { } target
                        ? (control is { Duration: > 0f } c ? Math.Min(target, c.Duration) : target)
                        : control?.Time;
                // Save a paused game layer for replay without claiming it in undo history.
                if (scene && applied == null && native != 0 && control != null &&
                    !(slot == AnimationSlot.Facial && owned.HeldExpression != null))
                {
                    applied = native;
                    loop = slot != AnimationSlot.Lips;
                }
            }
            return new LayerSnapshot(applied, live, loop, speed, owned.WeightFor(slot),
                held ? time : null, ended, held ? null : time);
        }
        return new AnimationSnapshot(
            Layer(AnimationSlot.Base), Layer(AnimationSlot.UpperBody), Layer(AnimationSlot.Facial), Layer(AnimationSlot.Additive),
            Layer(AnimationSlot.Lips), owned.OverallSpeed, owned.HeldExpression,
            reading.Stance, reading.Pose, reading.WeaponDrawn, owned.PositionLock, IsAdvanced(actor));
    }

    /// <summary>
    /// Restores the saved layers and controls without recording another undo step.
    /// A saved position takes effect after the layer and its speed are restored.
    /// Failures are collected; successful changes are not rolled back.
    /// Undo, redo and scene loading call this.
    /// </summary>
    public Outcome Restore(ActorId actor, AnimationSnapshot target)
    {
        using var untracked = Untracked();
        return Tracked(actor, "Restore animation", () => RestoreUntracked(actor, target));
    }

    private Outcome RestoreUntracked(ActorId actor, AnimationSnapshot target)
    {
        var now = Capture(actor);
        if (now == target)
            return Outcome.Ok();
        var failures = new List<string>();
        void Note(Outcome result, string what)
        {
            if (!result.Success) failures.Add($"{what}: {result.Detail ?? "failed"}");
        }
        // Clear the overall speed override before replaying layers, then restore it.
        if (now.OverallSpeed is not null)
            Note(ClearSpeed(actor), "speed");
        // The stance first: it resets the Full body layer and plays its own
        // animation, so a layer restored before it would be lost.
        if (now.Stance != target.Stance || now.Pose != target.Pose)
        {
            Note(SetStance(actor, target.Stance, target.Pose), "stance");
            now = Capture(actor);
        }
        // Putting back a sitting or lying stance already sits the actor down.
        // The Full body animation is then played without standing it up again.
        bool keepPosture = target.Stance is AnimationStance.SitChair or AnimationStance.SitGround
                or AnimationStance.Sleeping
            && _playback.Read(actor)?.Stance == target.Stance;
        foreach (var slot in AnimationSlots.Selectable)
            RestoreLayer(actor, slot, now.For(slot), target.For(slot), Note,
                keepPosture && slot == AnimationSlot.Base);
        if (now.WeaponDrawn != target.WeaponDrawn)
            Note(SetWeaponDrawn(actor, target.WeaponDrawn), "weapon");
        if (now.PositionLock != target.PositionLock)
            Note(SetPositionLock(actor, target.PositionLock), "position lock");
        if (target.OverallSpeed is { } overall)
            Note(overall == 0f ? Pause(actor) : SetSpeed(actor, overall), "speed");
        foreach (var slot in AnimationSlots.Selectable)
        {
            var layer = target.For(slot);
            if (layer.Live && (layer.HeldSeconds ?? layer.PlayedSeconds) is { } time)
                Note(SeekLayer(actor, slot, time), $"{AnimationSlots.DisplayName(slot)} position");
        }
        if (now.HeldExpression != target.HeldExpression)
            Note(target.HeldExpression is { } expression ? HoldExpression(actor, expression) : ReleaseExpression(actor),
                "expression");
        if (now.Advanced != target.Advanced)
            SetAdvancedState(actor, target.Advanced);
        return failures.Count == 0 ? Outcome.Ok() : Outcome.Fail(string.Join("; ", failures));
    }

    private void RestoreLayer(ActorId actor, AnimationSlot slot, LayerSnapshot now, LayerSnapshot target,
        Action<Outcome, string> note, bool keepPosture)
    {
        string name = AnimationSlots.DisplayName(slot);
        ushort timeline = target.Applied ?? 0;
        bool sameAnimation = now.Applied == target.Applied;
        if (slot == AnimationSlot.Lips)
        {
            if (!sameAnimation)
                note(SetLips(actor, timeline), name);
        }
        else if (target.Applied is null)
        {
            // Back to the game's own animation. Its speed and weight are put
            // back below, like for an animation Poser chose.
            if (now.Applied is not null)
                note(ResetSlot(actor, slot), $"reset {name}");
        }
        else if (target.EndedSeconds is { } length)
        {
            // Ended: its row names it, nothing plays.
            note(_playback.ChooseSlot(actor, slot, timeline), name);
            if (now.Live)
                note(_playback.ClearSlotTimeline(actor, slot), $"end {name}");
            _playback.SetLayerOwned(actor, slot, false);
            _store.Mutate(actor, o => o with { EndedSlots = o.EndedSlots.With(slot, length) });
        }
        else if (!now.Live || !sameAnimation)
        {
            note(_playback.ChooseSlot(actor, slot, timeline), name);
            note(keepPosture
                ? _playback.ReplayBaseInPosture(actor, timeline)
                : PlaySelectedSlot(actor, slot, null, false), $"play {name}");
        }
        var after = _store.For(actor);
        if (after.LoopWantedSlots.Contains(slot) != target.Loop)
            note(_playback.SetSlotLoop(actor, slot, timeline, target.Loop), $"{name} loop");
        RestoreControls(actor, slot, target.Speed, target.Weight, note);
    }

    private void RestoreControls(ActorId actor, AnimationSlot slot, float? desiredSpeed, float weight, Action<Outcome, string> note)
    {
        var after = _store.For(actor);
        string name = AnimationSlots.DisplayName(slot);
        if (after.WeightFor(slot) != weight)
            note(SetSlotWeight(actor, slot, weight), $"{name} weight");
        float? speed = after.SpeedFor(slot);
        if (speed != desiredSpeed)
            note(desiredSpeed is { } wanted ? SetSlotSpeed(actor, slot, wanted) : ClearSlotSpeed(actor, slot), $"{name} speed");
    }

    public bool LoopWantedFor(ActorId actor, AnimationSlot slot) =>
        OverridesFor(actor).LoopWantedSlots.Contains(slot);

    public ActorAnimationReading? Read(ActorId actor) => _playback.Read(actor);

    /// <summary>Holds back animations that are set to repeat, for as long as a face capture
    /// runs: a repeat starting again would play into the face while it settles.</summary>
    public void HoldLoops(bool hold) => _playback.Seek.LoopsSuspended = hold;

    public bool IsSupported(ActorId actor) => _playback.IsSupported(actor);

    public bool IsPhysicsFrozen => _rendering.IsPhysicsFrozen;
    public Outcome SetScenePhysicsFrozen(bool frozen) => _rendering.SetPhysicsFrozen(frozen);

    // ── Base and blend ────────────────────────────────────────────────

    public ushort? SelectedFor(ActorId actor, AnimationSlot slot) =>
        _playback.SelectedFor(actor, slot);

    /// <summary>
    /// Selects the standing emote's variant for the actor's current posture.
    /// Other entries are unchanged. Returns null with a reason if the game reports
    /// that the emote has no variant for this posture.
    /// </summary>
    public TimelineEntry? PostureEntry(ActorId actor, TimelineEntry entry, out string? refusal)
    {
        refusal = null;
        if (entry.Kind != AnimationKind.Emote || entry.EmoteId == 0 || entry.EmoteIndex != 0)
            return entry;
        if (_playback.EmotePostureRow(actor, entry.EmoteId) is not { } row || row == entry.TimelineId)
            return entry;
        if (row == 0)
        {
            refusal = $"{entry.Name} has no version the game plays for how the actor is now (sitting, dozing, mounted, swimming or diving).";
            return null;
        }
        return entry with { TimelineId = row, Slot = _playback.TimelineSlot(row) ?? AnimationSlot.Base };
    }

    /// <summary>Remembers the chosen animation for a layer without playing it.
    /// Not an undo step.</summary>
    public Outcome ChooseSlot(ActorId actor, AnimationSlot slot, ushort timeline) =>
        _playback.ChooseSlot(actor, slot, timeline);

    // ── The General section ───────────────────────────────────────────

    private readonly Dictionary<ActorId, GeneralChoice> _general = new();

    /// <summary>The actor's General choice, or null when there is none or the
    /// layer it played has been reset since.</summary>
    public GeneralChoice? GeneralFor(ActorId actor)
    {
        if (!_general.TryGetValue(actor, out var choice))
            return null;
        if (choice.Played is { } played && SelectedFor(actor, played.Slot) == null)
        {
            _general.Remove(actor);
            return null;
        }
        return choice;
    }

    /// <summary>Remembers the animation chosen in the General section without
    /// playing it. What was played before is kept, so Apply can clear its layer.</summary>
    public void ChooseGeneral(ActorId actor, TimelineEntry entry) =>
        _general[actor] = new GeneralChoice(entry, GeneralFor(actor)?.Played);

    public void SetGeneral(ActorId actor, GeneralChoice choice) => _general[actor] = choice;

    public void ForgetGeneral(ActorId actor) => _general.Remove(actor);

    /// <summary>False when the game functions that change stance were not
    /// found; the stance controls are then disabled.</summary>
    public bool SupportsStance => _stance.SupportsStance;

    /// <summary>The stance's pose count from the game's pose table.</summary>
    public int PoseCount(AnimationStance stance, bool weaponDrawn) => _stance.PoseCount(stance, weaponDrawn);

    // ── Speed ─────────────────────────────────────────────────────────

    public bool IsPaused(ActorId actor) => _store.For(actor).IsPaused;

    /// <summary>
    /// Tries to restart ended layers, then resumes paused layers except a held expression.
    /// </summary>
    private Outcome ResumeUntracked(ActorId actor)
    {
        foreach (var slot in _store.For(actor).EndedSlots.Keys.ToList())
        {
            var restarted = RestartIfEnded(actor, slot);
            if (!restarted.Success)
                return restarted;
        }
        return _speed.Resume(actor);
    }

    /// <summary>
    /// True when the actor has a layer that Poser has not paused.
    /// </summary>
    public bool AnyPlaying(ActorId actor) => _speed.AnyPlaying(actor);

    /// <summary>Moves every paused animation back to its first frame. Not an undo step.</summary>
    public Outcome RewindPausedControls(ActorId actor) =>
        _speed.RewindPausedControls(actor);

    /// <summary>
    /// Resumes this layer, restarting it if it ended. When the whole actor was
    /// paused, the other playing layers are first paused one by one, so only
    /// this layer resumes.
    /// </summary>
    private Outcome ResumeSlotUntracked(ActorId actor, AnimationSlot slot)
    {
        var restarted = RestartIfEnded(actor, slot);
        if (!restarted.Success)
            return restarted;
        var resumed = _speed.ResumeLayer(actor, slot);
        // Playing the Facial layer turns a held expression into that layer.
        if (resumed.Success && slot == AnimationSlot.Facial)
            _store.Mutate(actor, o => o with { HeldExpression = null });
        return resumed;
    }

    /// <summary>
    /// Applies the selected animation if it is not already playing on this layer.
    /// When resume is false, layers Poser paused stay paused. Only the Base layer
    /// can use an emote's introduction through playFromStart.
    /// </summary>
    public Outcome PlaySelectedSlot(
        ActorId actor, AnimationSlot slot, TimelineEntry? entry,
        bool playFromStart, bool resume = true) =>
        Tracked(actor, $"Play {AnimationSlots.DisplayName(slot)}",
            () => PlaySelectedSlotUntracked(actor, slot, entry, playFromStart, resume));

    private Outcome PlaySelectedSlotUntracked(
        ActorId actor, AnimationSlot slot, TimelineEntry? entry,
        bool playFromStart, bool resume)
    {
        var selected = SelectedFor(actor, slot);
        bool facial = slot == AnimationSlot.Facial;
        if (facial && _store.For(actor).HeldExpression != null)
        {
            var released = FreeFace(actor);
            if (!released.Success) return released;
        }

        // Do not restart a live blend when Play only needs to resume it.
        if (selected != null && (Read(actor)?.TimelineFor(slot) != selected ||
            (resume && EndedLength(actor, slot) != null)))
        {
            var played = _playback.ApplySelectedSlotCore(actor, slot, playFromStart ? entry : null);
            if (!played.Success) return played;
        }
        var owned = _store.For(actor);
        if (selected == null && !owned.IsPaused && owned.SpeedFor(slot) != 0f)
            return Outcome.Fail("Choose an animation first.");
        if (resume)
        {
            var resumed = _speed.ResumeLayer(actor, slot);
            if (!resumed.Success) return resumed;
        }
        if (facial && !owned.LoopWantedSlots.Contains(slot))
        {
            var loop = _playback.SetSlotLoop(actor, slot, 0, true);
            if (!loop.Success) return loop;
        }
        // A new play cancels a prior scrub. Lips do not need an end notification.
        _playback.SetLayerOwned(actor, slot, slot != AnimationSlot.Lips);
        return Outcome.Ok();
    }

    public bool OwnsSlot(ActorId actor, AnimationSlot slot)
    {
        var owned = OverridesFor(actor);
        return SelectedFor(actor, slot) != null ||
            owned.SlotSpeeds.ContainsKey(slot) || owned.SlotWeights.ContainsKey(slot) ||
            owned.LoopWantedSlots.Contains(slot);
    }

    /// <summary>Restores one selectable layer and clears its selection.</summary>
    private Outcome ResetSlotUntracked(ActorId actor, AnimationSlot slot)
    {
        var reset = ResetSlotCore(actor, slot);
        if (reset.Success)
        {
            _playback.SetLayerOwned(actor, slot, false);
        }
        return reset;
    }

    private Outcome ResetSlotCore(ActorId actor, AnimationSlot slot)
    {
        var beforeReset = OverridesFor(actor);
        if (beforeReset.LoopWantedSlots.Contains(slot))
        {
            var cleared = _playback.SetSlotLoop(actor, slot, 0, false);
            if (!cleared.Success) return cleared;
        }
        if (beforeReset.SlotWeights.ContainsKey(slot))
        {
            var weight = _speed.SetSlotWeight(actor, slot, 1f);
            if (!weight.Success) return weight;
        }
        if (slot == AnimationSlot.Facial && (beforeReset.HeldExpression != null || beforeReset.SelectedSlots.ContainsKey(slot)))
            return RestoreFacialLayer(actor);

        // Resetting one layer keeps it paused.
        if (beforeReset.SpeedFor(slot) is { } speedBefore && speedBefore != 0f)
        {
            var speed = _speed.ClearSlotSpeed(actor, slot);
            if (!speed.Success)
                return speed;
        }
        return slot switch
        {
            AnimationSlot.Base => _playback.ResetBaseSelection(actor),
            AnimationSlot.Lips => SelectedFor(actor, slot) != null
                ? _playback.ResetLipsSelection(actor)
                : Outcome.Ok(),
            _ => _playback.ResetBlendSelection(actor, slot),
        };
    }

    // ── Scrubbing ─────────────────────────────────────────────────────

    private readonly record struct Drag(Guid Owner, ActorId Actor, AnimationSlot Slot, ScrubControlReading Control, ulong Token);
    private Drag? _drag;

    public ScrubControlReading? FindSlotControl(ActorId actor, AnimationSlot slot) =>
        _playback.Seek.FindSlotControl(actor, slot, out _);

    public ScrubControlReading? ScrubReading(ActorId actor, AnimationSlot slot, Guid owner)
    {
        if (_drag is { } drag && drag.Owner == owner && drag.Actor == actor && drag.Slot == slot)
            return drag.Control;
        // The live control may already be playing the idle while the selected clip is at its end.
        return ScrubTarget(actor, slot, out _);
    }

    private ScrubControlReading? ScrubTarget(ActorId actor, AnimationSlot slot, out ulong token)
    {
        token = 0;
        return EndedLength(actor, slot) is { } end
            ? new ScrubControlReading(ScrubControlId.Timeline(slot), end, end, 0)
            : _playback.Seek.FindSlotControl(actor, slot, out token);
    }

    public Outcome ScrubTo(ActorId actor, AnimationSlot slot, Guid owner, float seconds) =>
        Tracked(actor, $"Scrub {AnimationSlots.DisplayName(slot)}", () =>
        {
            if (_drag is { } current && (current.Owner != owner || current.Actor != actor || current.Slot != slot))
                return Outcome.Fail("Another animation layer is being scrubbed.");
            if (_drag == null)
            {
                if (ScrubTarget(actor, slot, out var token) is not { Duration: > 0f } control)
                    return Outcome.Fail("That animation control is no longer present.");
                var replay = RestartIfEnded(actor, slot);
                if (!replay.Success) return replay;
                if (!IsPaused(actor) && _store.For(actor).SpeedFor(slot) != 0f)
                {
                    var paused = _speed.SetSlotSpeed(actor, slot, 0f);
                    if (!paused.Success) return paused;
                }
                _drag = new Drag(owner, actor, slot, control, token);
            }
            var drag = _drag.Value;
            float time = Math.Clamp(seconds, 0f, drag.Control.Duration);
            var result = _playback.Seek.SetControlTime(actor, drag.Control.Id, time, drag.Token);
            _drag = result.Success ? drag with { Control = drag.Control with { Time = time } } : null;
            return result;
        }, slot);

    public void EndScrub(Guid owner)
    {
        if (_drag?.Owner == owner) _drag = null;
    }

    // Restoring an animation can seek a running layer without pausing it.
    public Outcome SeekLayer(ActorId actor, AnimationSlot slot, float seconds) =>
        Tracked(actor, $"Scrub {AnimationSlots.DisplayName(slot)}", () =>
        {
            var seek = _playback.Seek;
            if (seek.Available)
                return seek.SetControlTime(actor, ScrubControlId.Timeline(slot), Math.Max(seconds, 0f), 0);
            return seek.FindSlotControl(actor, slot, out var token) is { } control
                ? seek.SetControlTime(actor, control.Id, seconds, token)
                : Outcome.Fail("That animation control is no longer present.");
        }, slot);

    // ── Held expression ──────────────────────────────────────────────────

    private Outcome HoldExpressionCore(ActorId actor, ushort timeline)
    {
        const AnimationSlot face = AnimationSlot.Facial;
        var current = _store.For(actor);
        if (current.LoopWantedSlots.Contains(face))
            _playback.SetSlotLoop(actor, face, 0, false);
        var chosen = _playback.ChooseSlot(actor, face, timeline);
        if (!chosen.Success) return chosen;

        // A new expression has to start moving before it can be held.
        float? original = current.SlotSpeeds.TryGetValue(face, out var speed)
            ? speed.Original : Read(actor)?.SpeedFor(face);
        var released = FreeFace(actor);
        if (!released.Success) return released;
        var played = _playback.ApplySelectedSlotCore(actor, face);
        if (!played.Success) return played;
        var held = _speed.SetSlotSpeed(actor, face, 0f, original);
        if (held.Success)
            _store.Mutate(actor, o => o with { HeldExpression = timeline });
        return held;
    }

    private Outcome FreeFace(ActorId actor)
    {
        var current = _store.For(actor);
        if (current.SlotSpeeds.ContainsKey(AnimationSlot.Facial))
        {
            var released = _speed.ClearSlotSpeed(actor, AnimationSlot.Facial);
            if (!released.Success) return released;
        }
        if (current.HeldExpression != null)
            _store.Mutate(actor, o => o with { HeldExpression = null });
        return Outcome.Ok();
    }

    /// <summary>Releases the held expression without recording a separate edit.</summary>
    public Outcome RestoreFacialLayer(ActorId actor)
    {
        const AnimationSlot face = AnimationSlot.Facial;
        var current = _store.For(actor);
        if (current.HeldExpression == null && !current.SelectedSlots.ContainsKey(face))
            return FreeFace(actor);
        if (!current.SlotCaptures.ContainsKey(face))
            return _playback.ResetBlendSelection(actor, face);
        var released = FreeFace(actor);
        if (!released.Success) return released;
        var straight = _playback.BlendCore(actor, AnimationTimelines.StraightFace, face);
        return straight.Success ? _playback.ResetBlendSelection(actor, face) : straight;
    }

    /// <summary>The expression currently held on the face, if any.</summary>
    public ushort? HeldExpressionFor(ActorId actor) => _store.For(actor).HeldExpression;

    // ── Restoration ───────────────────────────────────────────────────

    /// <summary>
    /// Attempts to restore the actor's saved animation values. Failed restorations
    /// remain recorded for a later retry; unavailable actors are forgotten.
    /// </summary>
    private Outcome ResetActorUntracked(ActorId actor)
    {
        var reset = ResetActorCore(actor);
        if (reset.Success)
        {
            if (_drag?.Actor == actor) _drag = null;
            _motion.Forget(actor);
            foreach (var slot in AnimationSlots.Selectable)
                _playback.SetLayerOwned(actor, slot, false);
        }
        return reset;
    }

    private Outcome ResetActorCore(ActorId actor)
    {
        if (!_store.TryGet(actor, out var owned))
        {
            // Poser holds nothing for this actor. Physics is never held per
            // actor: the scene holds the freeze, so resetting an actor cannot
            // end it.
            _playback.Seek.ClearLoops(actor);
            return Outcome.Ok();
        }

        // If the game side cannot find a supported, readable actor, discard its
        // saved values. Leaving GPose may already have removed the actor.
        if (!_playback.IsSupported(actor) && _playback.Read(actor) == null)
        {
            _playback.Seek.ClearLoops(actor);
            _store.Remove(actor);
            return Outcome.Ok();
        }

        // The actor was found just above. Releases that can only fail when the
        // actor is missing (loops, speeds, weights, position lock) are not
        // checked. Anything else is forgotten only when its restore worked; what
        // fails stays recorded, so a later Reset tries it again.
        var failures = new List<string>();
        bool Try(Outcome result)
        {
            if (!result.Success && result.Detail is { } detail)
                failures.Add(detail);
            return result.Success;
        }

        // Loops first: a still-armed loop would replay the animation the
        // very restore below is removing.
        if (owned.LoopedSlots.Count > 0 || owned.LoopWantedSlots.Count > 0)
        {
            if (owned.LoopedSlots.ContainsKey(AnimationSlot.Base))
                _playback.SetForceLoop(actor, 0);
            _playback.Seek.ClearLoops(actor);
            _store.Mutate(actor, o => o with
            {
                LoopedSlots = new Dictionary<AnimationSlot, ushort>(),
                LoopWantedSlots = new HashSet<AnimationSlot>(),
            });
        }
        if (owned.OverallSpeed != null)
            _speed.SetSpeed(actor, null);

        // Each layer as its own Reset puts it back. The Full body goes last:
        // putting back another layer can change it.
        foreach (var slot in ResetOrder)
            Try(ResetSlotCore(actor, slot));
        // A layer that stopped when another layer was put back, and could not
        // be started again, keeps its saved animation. Put those back too.
        foreach (var slot in _store.For(actor).SlotCaptures.Keys.Except(ResetOrder).ToList())
            Try(_playback.ResetBlendSelection(actor, slot));
        // A layer's own Reset keeps it paused; resetting the whole actor does not.
        var held = _store.For(actor);
        foreach (var slot in held.SlotSpeeds.Keys)
            _speed.ClearSlotSpeed(actor, slot);

        if (owned.StanceCaptureValue is { } stance &&
            Try(_stance.WriteStance(actor, stance.Stance, stance.Pose, restoring: true)))
            _store.Mutate(actor, o => o with { StanceCaptureValue = null });
        if (owned.WeaponCapture is { } weapon &&
            Try(_stance.WriteWeaponDrawn(actor, weapon)))
            _store.Mutate(actor, o => o with { WeaponCapture = null });
        if (owned.PositionLock)
            Try(_stance.SetPositionLock(actor, false));

        return failures.Count == 0
            ? Outcome.Ok()
            : Outcome.Fail(string.Join("; ", failures));
    }

    private static readonly AnimationSlot[] ResetOrder =
    [
        AnimationSlot.UpperBody, AnimationSlot.Facial, AnimationSlot.Additive,
        AnimationSlot.Lips, AnimationSlot.Base,
    ];

    /// <summary>Puts back every actor's animation when leaving GPose or unloading
    /// the plugin. Cleanup, not a command: it runs during a face capture too and
    /// makes no undo step.</summary>
    public Outcome ResetAll()
    {
        var failures = new List<string>();
        foreach (var actor in _store.Actors.ToArray())
        {
            var result = ResetActorUntracked(actor);
            if (!result.Success && result.Detail is { } detail)
                failures.Add($"{actor}: {detail}");
        }
        // Physics affects the whole scene, including scenes without actors.
        var scene = SetScenePhysicsFrozen(false);
        if (!scene.Success && scene.Detail is { } sceneDetail)
            failures.Add($"scene: {sceneDetail}");
        _general.Clear();
        _drag = null;
        _playback.Seek.EndSession();
        return failures.Count == 0
            ? Outcome.Ok()
            : Outcome.Fail(string.Join("; ", failures));
    }

    /// <summary>
    /// Releases the animation of actors that left the scene (despawned or
    /// redrawn as a new actor). Cleanup, not a command: it runs during a face
    /// capture too and makes no undo step.
    /// </summary>
    public void Reconcile(SceneSnapshot snapshot)
    {
        var present = new HashSet<ActorId>(snapshot.Actors.Select(a => a.Id));
        _advancedActors.RemoveWhere(actor => !present.Contains(actor));
        foreach (var gone in _general.Keys.Where(id => !present.Contains(id)).ToList())
            _general.Remove(gone);
        if (_drag is { } drag && !present.Contains(drag.Actor)) _drag = null;
        // Physics is left out on purpose: the scene holds the freeze, and the
        // scene cannot leave, so no actor leaving can end it.
        var departed = _store.Actors.Where(id => !present.Contains(id)).ToList();
        // An actor the game no longer has is forgotten; a restore that fails stays
        // recorded for a later reset.
        foreach (var id in departed)
            ResetActorUntracked(id);
    }
}
