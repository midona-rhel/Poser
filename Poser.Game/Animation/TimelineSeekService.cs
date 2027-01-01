using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using Poser.Domain.Animation;
using Poser.Domain.Identity;
using Poser.Game.Natives;

namespace Poser.Game.Animation;

/// <summary>
/// Runs native timeline seeks on the framework tick. The scrub UI calls
/// from the ImGui draw callback; it only records the latest target per
/// actor/slot, and the seek runs once on the next tick (coalesced), followed by
/// that seek's deferred frames. It also corrects newly born prop timelines and
/// attempts to restore selected animation clocks after an actor redraw.
/// </summary>
public sealed unsafe partial class TimelineSeekService : IDisposable
{
    private readonly IFramework _framework;
    private readonly IPluginLog _log;
    private readonly AnimationNativeState _native;
    private readonly TimelineSeekEngine _engine;
    private readonly Poser.Game.Services.IActorManager _actors;
    private readonly Poser.Application.Lifecycle.IGPoseService _gpose;
    // Everything here runs on the game's main thread: the interface, the frame
    // tick and every hook below. Nothing needs a lock.
    internal readonly record struct SeekTarget(nint Character, nint Root, (nint Node, uint Id) Identity,
        ushort Row, ushort Loop, float Seconds, int Tick)
    {
        // Only a loading intro can transfer its scrub to the loop the game already queued.
        public SeekTarget? Match(nint character, nint root, (nint Node, uint Id) identity, ushort row)
        {
            if (character != Character || root == 0)
                return null;
            if (Row == row && Root == root && Identity == identity)
                return this;
            if (Loop != 0 && row == Loop && (Root != root || Identity != identity))
                return this with { Root = root, Identity = identity, Row = row, Loop = 0 };
            return null;
        }
    }

    private readonly Dictionary<(ActorId Actor, int Slot), SeekTarget> _targets = new();
    private readonly HashSet<(ActorId Actor, int Slot)> _scrubbed = new();
    // Deferred work per (character address, slot); an address is only touched
    // while it is still one of Poser's actors this tick.
    private readonly Dictionary<(nint Character, int Slot), TimelineSeekWork> _work = new();
    private readonly HashSet<string> _logged = new();
    // Last seen current prop timeline per (character, weapon slot); a change is a birth.
    private readonly Dictionary<(nint Character, int Weapon), nint> _propTimelines = new();
    private readonly HashSet<nint> _managed = new();
    private readonly Dictionary<nint, Restore> _restores = new();
    private delegate void DisableDrawFn(nint character);
    private readonly Hook<DisableDrawFn>? _disableDrawHook;

    // FUN_1418CAB50(ActionTimelineManager*, Weapon* W, float speed): the container
    // update's per-frame push of the overall speed into W's prop group (every
    // drawn character, main thread; also its dirty and init paths).
    private const string ActionTimelineManager_SetWeaponSpeed =
        Poser.Game.Natives.NativeSignatures.ActionTimelineManager_SetPropSpeed;
    private delegate void WeaponSpeedFn(nint manager, nint weapon, float speed);
    private readonly Hook<WeaponSpeedFn>? _weaponSpeedHook;
    // Prop weapons whose current prop belongs to a layer with its own speed: the
    // layer's factor, stamped with the tick that wrote it (a stale entry is ignored).
    // Never mutated once published: each write builds a new map and swaps the
    // reference, so the detour can read it from any thread.
    private volatile Dictionary<nint, (float Speed, int Tick)> _layerPropSpeeds = new();
    private int _tick;

    // FUN_141900F50(actorControl): the single consumer of the actor control's
    // weapon-request cells (+0x6D0 state, +0x718 count, model per group at
    // +0xF8), run after the timeline step for every control with +0x6CC set.
    private const string ActorControl_ApplyWeaponRequests =
        Poser.Game.Natives.NativeSignatures.ActorControl_ApplyWeaponRequests;
    private delegate void ApplyWeaponRequestsFn(nint actorControl);
    private readonly Hook<ApplyWeaponRequestsFn>? _applyRequestsHook;
    // C094.ApplyMask 0x14191A260(clip, colourArg, float* values): the only writer
    // of the DrawData weapon-slot alphas (values[1..3]), slot s only while clip+0xD3
    // bit s+1 is set; also run by C094 Start (the first frame). Main thread, inside
    // the timeline step.
    private delegate void ApplyFadeMaskFn(nint clip, ulong colourArg, nint values);
    private readonly Hook<ApplyFadeMaskFn>? _fadeMaskHook;
    // Lower layers whose fades would hide a higher layer's group-0 prop.
    private readonly HashSet<nint> _lowerRoots = new();
    // Per Poser actor control: the prop model the highest layer requests, per
    // request group (0 = none). Rebuilt each tick and swapped whole.
    private volatile Dictionary<nint, (ulong Group0, ulong Group1)>? _layerProps;
    // Prop timelines a lower layer animates on a weapon a higher layer owns: held
    // at weight 0 so they can't move the higher layer's prop.
    private HashSet<nint> _suppressedProps = new();
    // Per weapon: the lower layer's prop timeline a higher layer's C031 was
    // re-fired over (once per such birth).
    private readonly Dictionary<nint, nint> _propRefired = new();

    public TimelineSeekService(
        IFramework framework, ISigScanner scanner, IGameInteropProvider hooking, IPluginLog log,
        AnimationNativeState native, Poser.Game.Services.IActorManager actors,
        Poser.Application.Lifecycle.IGPoseService gpose)
    {
        _actors = actors;
        _gpose = gpose;
        _framework = framework;
        _log = log;
        _native = native;
        var natives = new TimelineSeekNatives(scanner, log);
        var layout = new TimelineSeekLayout(scanner, log);
        _engine = new TimelineSeekEngine(natives, layout);
        // Nothing here runs while animation control is off: the redraw restore plays
        // rows with its functions. Without the engine's layout, scrubbing writes the
        // clocks itself instead.
        Available = _engine.Ready && native.Available;
        if (Available)
        {
            try
            {
                if (scanner.TryScanText(NativeSignatures.Character_DisableDraw, out var disableDraw) && disableDraw != 0)
                {
                    _disableDrawHook = hooking.HookFromAddress<DisableDrawFn>(disableDraw, DisableDrawDetour);
                    _disableDrawHook.Enable();
                }
                else
                    log.Warning("Animation: Character.DisableDraw not found; a redraw restores the actor stopped.");
            }
            catch (Exception ex)
            {
                log.Warning($"Animation: DisableDraw hook failed ({ex.Message}); a redraw restores the actor stopped.");
            }
            try
            {
                if (scanner.TryScanText(Poser.Game.Natives.NativeSignatures.C094_ApplyMask, out var fadeMask) && fadeMask != 0)
                {
                    _fadeMaskHook = hooking.HookFromAddress<ApplyFadeMaskFn>(fadeMask, ApplyFadeMaskDetour);
                    _fadeMaskHook.Enable();
                }
                else
                    log.Warning("Animation: C094.ApplyMask not found; a lower layer's fade blinks a higher layer's prop for a frame.");
            }
            catch (Exception ex)
            {
                log.Warning($"Animation: C094.ApplyMask hook failed ({ex.Message}).");
            }
            try
            {
                if (scanner.TryScanText(ActorControl_ApplyWeaponRequests, out var applier) && applier != 0)
                {
                    _applyRequestsHook = hooking.HookFromAddress<ApplyWeaponRequestsFn>(applier, ApplyWeaponRequestsDetour);
                    _applyRequestsHook.Enable();
                }
                else
                    log.Warning("Animation: the prop request applier was not found; the most recent layer's prop wins.");
            }
            catch (Exception ex)
            {
                log.Warning($"Animation: prop request applier hook failed ({ex.Message}); the most recent layer's prop wins.");
            }
            try
            {
                if (scanner.TryScanText(ActionTimelineManager_SetWeaponSpeed, out var weaponSpeed) && weaponSpeed != 0)
                {
                    _weaponSpeedHook = hooking.HookFromAddress<WeaponSpeedFn>(weaponSpeed, WeaponSpeedDetour);
                    _weaponSpeedHook.Enable();
                }
                else
                    log.Warning("Animation: the prop group speed push was not found; a layer's props follow its speed on their controls only.");
            }
            catch (Exception ex)
            {
                log.Warning($"Animation: prop group speed hook failed ({ex.Message}); a layer's props follow its speed on their controls only.");
            }
            _framework.Update += OnUpdate;
        }
    }

    public bool Available { get; }


    /// <summary>
    /// Whether the native seek can move this actor's slot right now (a live,
    /// loaded, float-frame timeline). False keeps the caller on its fallback.
    /// </summary>
    private bool Supports(Character* character, TimelineState state)
    {
        if (!Available)
            return false;
        // Scheduler-driven actors (event/cutscene: +0x1CE8 bit 4) run their
        // timelines from a scheduler instance; leave them to the clock writes.
        if ((*(byte*)((nint)character + NativeFields.Character_TimelineFlags1CE8) & 0x10) != 0)
            return false;
        // Any pause bit besides the game's own bit 2 freezes Advance; the seek
        // refuses it, so the caller takes its fallback instead.
        return state.Seekable && !state.IntegerFrame && (state.PauseMask & ~4u) == 0;
    }

    // A timeline can include padding after the last animation clip.
    private float AnimationEnd(nint root, float begin)
    {
        float end = TimelineState.Of(root).End;
        if (!(end > begin)) end = begin + TimelineState.Of(root).Length;
        var tree = _engine.Collect(root);
        return tree.PoseEnd > begin + 1f && !tree.PoseEndPending ? Math.Min(end, tree.PoseEnd) : end;
    }

    /// <summary>A layer's scrub reading from its slot timeline clock, in seconds
    /// from the timeline's begin, or null when the native seek can't move it.</summary>
    private ScrubControlReading? TimelineReading(Character* character, AnimationSlot slot)
    {
        nint root = AnimationNativeState.SlotTimeline(&character->Timeline.TimelineSequencer, (int)slot);
        if (!Supports(character, TimelineState.Of(root))) return null;
        // Clamped at its end, the clock stands still while the controls loop: the
        // layer's time is its controls'.
        if (TimelineState.Of(root).ClampedAtEnd)
            return _engine.ClampedReading(root) is { } clamped
                ? new(Poser.Domain.Animation.ScrubControlId.Timeline(slot), clamped.Time, clamped.Duration, TimelineState.Of(root).Speed)
                : null;
        float begin = TimelineState.Of(root).Begin;
        float end = AnimationEnd(root, begin);
        if (!(end > begin))
            return null;
        return new(Poser.Domain.Animation.ScrubControlId.Timeline(slot),
            (TimelineState.Of(root).Clock - begin) / 30f, (end - begin) / 30f, TimelineState.Of(root).Speed);
    }

    /// <summary>Queues the latest scrub for this playback. The clock of a layer
    /// that just started may still be loading when the user drags the slider.</summary>
    private bool Request(ActorId actor, Character* character, AnimationSlot slot, float seconds)
    {
        int index = (int)slot;
        var key = (actor, index);
        var sequencer = &character->Timeline.TimelineSequencer;
        nint root = AnimationNativeState.SlotTimeline(sequencer, index);
        // The game applies a new Lips override on its next update. Bind the seek
        // to that override once its timeline exists, never to the outgoing clip.
        ushort lips = character->Timeline.LipsOverride;
        if (Available && slot == AnimationSlot.Lips && lips != 0 &&
            (root == 0 || AnimationNativeState.RequestedId(sequencer, index) != lips))
        {
            _targets[key] = new((nint)character, 0, default, lips, 0, seconds, _tick);
            return true;
        }
        var state = TimelineState.Of(root);
        if (!Available || root == 0 || state.TornDown || (state.Loaded && !Supports(character, state)))
        {
            _targets.Remove(key);
            return false;
        }
        ushort loop = index == 0 && !state.Loaded ? AnimationNativeState.QueuedLoopBehindIntro(sequencer) : (ushort)0;
        _targets[key] = new((nint)character, root, state.Identity, AnimationNativeState.RequestedId(sequencer, index),
            loop, seconds, _tick);
        return true;
    }

    private void RunTargets()
    {
        _scrubbed.Clear();
        if (_targets.Count == 0)
            return;
        foreach (var (key, request) in _targets.ToArray())
        {
            if (!_targets.TryGetValue(key, out var current) || current != request)
                continue;
            _targets.Remove(key);
            var character = _native.Resolve(key.Actor, out _);
            if (character == null)
                continue;
            var sequencer = &character->Timeline.TimelineSequencer;
            nint root = AnimationNativeState.SlotTimeline(sequencer, key.Slot);
            if (request.Root == 0)
            {
                if ((nint)character != request.Character || character->Timeline.LipsOverride != request.Row)
                    continue;
                if (root == 0 || AnimationNativeState.RequestedId(sequencer, key.Slot) != request.Row)
                {
                    if (_tick - request.Tick < 300) _targets[key] = request;
                    continue;
                }
                SetControlTime(key.Actor, ScrubControlId.Timeline(AnimationSlot.Lips), request.Seconds, 0);
                continue;
            }
            var state = TimelineState.Of(root);
            if (state.TornDown || request.Match((nint)character, root, state.Identity,
                    AnimationNativeState.RequestedId(sequencer, key.Slot)) is not { } target)
                continue;
            if (!state.Loaded)
            {
                if (_tick - target.Tick < 300)
                    _targets[key] = target;
                continue;
            }
            if (!Supports(character, state))
                continue;
            if (state.ClampedAtEnd)
                _engine.SeekClampedControls(root, target.Seconds);
            else
            {
                _scrubbed.Add(key);
                RunSeek((nint)character, key.Slot, root, state.Begin + target.Seconds * 30f);
            }
        }
    }

    private void RefreshManaged()
    {
        _managed.Clear();
        var actors = _actors.Actors;
        for (int i = 0; i < actors.Count; ++i)
            if (_actors.IsAvailable(actors[i]))
                _managed.Add(actors[i].Address);
    }

    private void OnUpdate(IFramework framework)
    {
        if (!_gpose.IsGPosing) return;
        _tick++;
        _engine.BeginFrameTrees();
        try
        {
            RefreshManaged();
            PumpRestores();
            CorrectPropBirths();
            UpdateLayerProps();
            ReleaseActorSpeeds();
            RunTargets();
            PumpLoops();
            ReplayDroppedLoops();

            foreach (var (key, work) in _work)
            {
                nint current = _managed.Contains(key.Character)
                    ? AnimationNativeState.SlotTimeline(&((Character*)key.Character)->Timeline.TimelineSequencer, key.Slot)
                    : 0;
                if (work.Tick(_engine, current))
                    continue;
                if (work.Log != null)
                    _log.Information($"[TimelineSeek] slot {key.Slot}: {work.Log}");
                _work.Remove(key);
            }
        }
        catch (Exception ex)
        {
            _log.Error($"[TimelineSeek] tick faulted: {ex}");
            _targets.Clear();
            _work.Clear();
            _restores.Clear();
        }
        finally
        {
            _engine.EndFrameTrees();
        }
    }

    // ── Scrub ─────────────────────────────────────────────────────────

    private void RunSeek(nint character, int slot, nint root, float target)
    {
        var work = new TimelineSeekWork { AllowFire = true };
        var refused = _engine.Seek(character, root, target, work);
        if (refused != null)
        {
            LogOnce($"refused:{slot}:{refused}", $"[TimelineSeek] slot {slot}: {refused}");
            return;
        }
        _work[(character, slot)] = work;
    }

    private void LogOnce(string key, string message)
    {
        if (_logged.Add(key))
            _log.Information(message);
    }

    private void ReleaseLayerProps()
    {
        if (_maskedFades.Count == 0 && _suppressedProps.Count == 0)
            return;
        try
        {
            RefreshManaged();
            UpdateLayerProps(releasing: true);
        }
        catch (Exception ex) { _log.Warning($"Could not release animation props ({ex.GetType().Name})."); }
    }

    // A redraw can span several frames. Never replay it against an address
    // reused by another GPose session, even if the actor and slot numbers match.
    internal void EndSession()
    {
        ReleaseLayerProps();
        _lowerRoots.Clear();
        _maskWanted.Clear();
        _maskedFades.Clear();
        _suppressedProps.Clear();
        _managed.Clear();
        _restores.Clear();
        _targets.Clear();
        _work.Clear();
        _propTimelines.Clear();
        _heldSpeeds.Clear();
        _actorHeld.Clear();
        _layerPropSpeeds = new();
        _layerProps = null;
        _propRefired.Clear();
        try
        {
            foreach (var (key, layer) in _layers)
                RestoreLead(key, layer);
        }
        catch (Exception ex) { _log.Warning(ex, "Could not restore animation timing on exit."); }
        _layers.Clear();
    }

    private bool _disposed;

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _framework.Update -= OnUpdate;
        EndSession();
        // Disable hooks before disposing them. The delay gives in-flight calls time
        // to return but does not establish that all detours have completed.
        _weaponSpeedHook?.Disable();
        _applyRequestsHook?.Disable();
        _fadeMaskHook?.Disable();
        _disableDrawHook?.Disable();
        if (_disableDrawHook != null || _weaponSpeedHook != null || _applyRequestsHook != null || _fadeMaskHook != null)
            System.Threading.Thread.Sleep(100);
        _disableDrawHook?.Dispose();
        _weaponSpeedHook?.Dispose();
        _applyRequestsHook?.Dispose();
        _fadeMaskHook?.Dispose();
    }
}
