using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using Poser.Domain.Animation;
using Poser.Domain.Identity;
using Poser.Game.Natives;
using CSGameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace Poser.Game.Animation;

/// <summary>Loops and owned layers: wraps with a crossfade, one-shots ended as the game would.</summary>
public sealed unsafe partial class TimelineSeekService
{
    // A layer can repeat without being selected, or be selected without repeating.
    // Keep its end timing until both uses have released the native timeline.
    private sealed class Layer
    {
        public ushort Loop;
        public int ReplayWait;
        public ushort? Owned; // Zero waits for the first live row after the intro.
        public float Duration;
        public (nint Root, (nint Node, uint Id) Identity, short Original) Lead;
        public (nint Root, float Value, float Clock) Remaining;
    }

    private readonly Dictionary<(ActorId Actor, int Slot), Layer> _layers = new();

    private Layer Track((ActorId Actor, int Slot) key)
    {
        if (!_layers.TryGetValue(key, out var layer))
            _layers.Add(key, layer = new Layer());
        return layer;
    }

    internal void SetLoop(ActorId actor, AnimationSlot slot, ushort timeline)
    {
        var layer = Track((actor, (int)slot));
        layer.Loop = timeline;
        layer.ReplayWait = ReplayWaitTicks;
    }

    internal void ClearLoop(ActorId actor, AnimationSlot slot)
    {
        if (_layers.TryGetValue((actor, (int)slot), out var layer))
            layer.Loop = 0;
    }

    internal void ClearLoops(ActorId actor)
    {
        foreach (var slot in AnimationSlots.All)
        {
            ClearLoop(actor, slot);
            _targets.Remove((actor, (int)slot));
        }
    }

    // Wait this many ticks after arming or replaying a loop, so the frame or two
    // the game takes to switch animations does not replay it again.
    private const int ReplayWaitTicks = 15;

    /// <summary>
    /// A looped layer the seek could not wrap (an integer-frame timeline, say)
    /// runs out and the game drops it; this plays it again. Full body loops are
    /// left to the game's own repeat.
    /// </summary>
    private void ReplayDroppedLoops()
    {
        if (LoopsSuspended || _layers.Count == 0)
            return;
        foreach (var (key, layer) in _layers)
        {
            ushort timeline = layer.Loop;
            if (timeline == 0 || key.Slot == (int)AnimationSlot.Base)
                continue;
            if (layer.ReplayWait > 0)
            {
                layer.ReplayWait--;
                continue;
            }
            var character = _native.Resolve(key.Actor, out _);
            if (character == null || character->Timeline.TimelineSequencer.TimelineIds[key.Slot] == timeline)
                continue;
            var replayed = _native.PlayTimeline(key.Actor, character, timeline);
            if (!replayed.Success)
                _log.Warning($"Animation: loop replay failed actor={key.Actor} slot={key.Slot} timeline={timeline}: {replayed.Detail}");
            layer.ReplayWait = ReplayWaitTicks;
        }
    }

    /// <summary>Loops are held while the session's commands are suspended.</summary>
    internal bool LoopsSuspended { get; set; }

    // The next frame's step is predicted from this frame's; a longer frame could
    // cross the end before the next check, so wrap one step early.
    private const float LoopLeadSteps = 2f;

    // A loop whose row has no pre-end lead, or a lead of 0 (a one-shot never made to loop), wraps this
    // many frames before its end with a crossfade of the same length, the game's seam
    // between emote rows: at the end itself its controls are already parked on the
    // last frame, and a cut snaps to the first. (The game's own length for a row pair
    // is its blend table, MotionTimelineBlendTable.)
    private const int NoLeadLoopBlendFrames = 12;

    /// <summary>Layers Poser applied. A looped one wraps; any other one-shot is
    /// ended by the game at its end as it would be, but never while it is held or
    /// scrubbed (LayerEnded once it is gone).</summary>
    internal void SetOwned(ActorId actor, AnimationSlot slot, bool owned)
    {
        // Replaying the same row can reuse the same native timeline.
        var key = (actor, (int)slot);
        _targets.Remove(key);
        if (!owned && !_layers.ContainsKey(key)) return;
        var layer = Track(key);
        layer.Owned = owned ? (ushort)0 : null;
        layer.Duration = 0;
    }

    /// <summary>An owned layer's animation is gone from its slot: the game ended
    /// it (or something outside Poser replaced it). Raised once, on the framework
    /// thread, with the animation's length in seconds.</summary>
    internal event Action<ActorId, AnimationSlot, float>? LayerEnded;

    /// <summary>The countdown's per-tick decrease, from a plain tick only: a scrub or
    /// wrap moves the clock by far more (or backward), and its jump is no rate.</summary>
    private static float MeasureStep(Layer layer, nint root, float remaining, float expected)
    {
        float clock = TimelineState.Of(root).Clock;
        var last = layer.Remaining;
        float step = last.Root == root
            && Math.Abs(clock - last.Clock - expected) <= Math.Max(1f, expected)
            ? last.Value - remaining
            : 0f;
        layer.Remaining = (root, remaining, clock);
        return step;
    }

    /// <summary>
    /// Every armed loop and owned layer, each tick. The sequencer ends a slot
    /// timeline (and moves on to the next row) by the first of: finalization (all
    /// clips done, checked at the start of Advance), its C009s having no more than
    /// +0x26E frames left (the pre-end notify, FUN_141BFF3A0, armed while the lead
    /// is >= 0 and the play info's +0x30 isn't -1; it runs every frame, paused or
    /// not, so a paused layer scrubbed into its last frames ended too), or
    /// completion. For these layers the notify is switched off (+0x26E = -1, the
    /// original kept and restored when Poser lets go) and Poser decides: a loop
    /// wraps just before the seam and blends back over the lead; any other
    /// one-shot gets its lead back only while it plays into it, so the game ends
    /// it there as it would, and a held or scrubbed one never ends. Remaining time
    /// counts in the clip's own units, so its decrease is measured per tick for
    /// the margin.
    /// </summary>
    private void PumpLoops()
    {
        if (_layers.Count == 0) return;
        nint schedule = _engine.ScheduleManagement;
        float frames = schedule != 0 ? *(float*)(schedule + NativeFields.ScheduleManagement_FrameDelta) : 1f;
        foreach (var (key, layer) in _layers)
        {
            ushort loop = layer.Loop;
            if (loop == 0 && layer.Owned == null)
            {
                RestoreLead(key, layer);
                _layers.Remove(key);
                continue;
            }
            if (LoopsSuspended || !(frames > 0f) || _scrubbed.Contains(key))
                continue;
            var character = _native.Resolve(key.Actor, out _);
            if (character == null || _restores.ContainsKey((nint)character))
                continue;
            var sequencer = &character->Timeline.TimelineSequencer;
            ushort live = AnimationNativeState.RequestedId(sequencer, key.Slot);
            if (layer.Owned == 0)
            {
                if (live == 0 || (key.Slot == 0 && IntroQueued(sequencer, live))) continue;
                layer.Owned = live;
            }
            if (layer.Owned is { } id && live != id)
            {
                layer.Owned = null;
                layer.Lead = default;
                layer.Remaining = default;
                if (loop == 0) _layers.Remove(key);
                LayerEnded?.Invoke(key.Actor, (AnimationSlot)key.Slot, layer.Duration);
                continue;
            }
            if (live == 0) continue;
            nint root = AnimationNativeState.SlotTimeline(sequencer, key.Slot);
            if (!Supports(character, TimelineState.Of(root))) continue;
            float begin = TimelineState.Of(root).Begin;
            float end = AnimationEnd(root, begin);
            if (layer.Owned != null)
            {
                float duration = TimelineState.Of(root).ClampedAtEnd
                    ? _engine.ClampedReading(root)?.Duration ?? 0f : (end - begin) / 30f;
                if (duration > 0f) layer.Duration = duration;
            }
            if (loop != 0 && live != loop) continue;
            short lead = HoldLead(layer, root);
            float speed = TimelineState.Of(root).Speed;
            if (loop == 0)
            {
                // A one-shot (+0x58 == 1; a looping row never ends), not an emote's
                // intro with its loop queued behind it, and only where the game
                // has a pre-end notify (otherwise it ends at finalization anyway).
                if (!TimelineState.Of(root).OneShot || (key.Slot == 0 && IntroQueued(sequencer, live)))
                    continue;
                nint info = TimelineSeekEngine.PlayInfo(root);
                if (lead < 0 || info == 0 || *(int*)(info + NativeFields.TimelinePlayInfo_NotifyEnable) == -1)
                    continue;
                bool release = false;
                if (speed > 0f)
                {
                    float left = _engine.Remaining(root);
                    float step = left >= 0f ? MeasureStep(layer, root, left, frames * speed) : 0f;
                    release = left >= 0f && left - LoopLeadSteps * Math.Max(step, 0f) <= lead;
                }
                *(short*)(root + NativeFields.SchedulerTimeline_PreEndLead) = release ? lead : (short)-1;
                continue;
            }
            if (!(speed > 0f))
                continue;
            nint playInfo = TimelineSeekEngine.PlayInfo(root);
            // A lead of 0 (the switch at the very end) is no seam either: the lead only
            // says when the game switches, not how long it blends.
            bool hasLead = lead > 0;
            bool armed = hasLead && playInfo != 0 && *(int*)(playInfo + NativeFields.TimelinePlayInfo_NotifyEnable) != -1;
            float remaining = armed ? _engine.Remaining(root) : -1f;
            int blend = hasLead ? lead : NoLeadLoopBlendFrames;
            // Nothing runs past its own end, and a timeline whose every clip is done
            // ends on its next Advance (finalization). Without a lead the seam is the
            // blend's length before the end.
            bool atEnd = TimelineState.Of(root).Clock + frames * speed * LoopLeadSteps >= end - (hasLead ? 1f : blend)
                || _engine.Finalized(root);
            if (!atEnd && remaining >= 0f)
            {
                float step = MeasureStep(layer, root, remaining, frames * speed);
                // A loop wraps at the seam the game would blend out at. No measured
                // step yet: only once it is reached.
                atEnd = remaining - LoopLeadSteps * Math.Max(step, 0f) <= lead;
            }
            if (!atEnd)
                continue;
            layer.Remaining = default;
            var work = new TimelineSeekWork();
            var refused = _engine.Seek((nint)character, root, begin, work, blendFrames: blend);
            if (refused != null)
            {
                LogOnce($"loop:{key}:{refused}", $"[TimelineSeek] loop of slot {key.Slot}: {refused}");
                continue;
            }
            _work[((nint)character, key.Slot)] = work;
            if (blend > 0)
                LogOnce($"loopblend:{loop}:{_engine.LastBlendPath}",
                    $"[TimelineSeek] loop of {loop}: {blend}-frame crossfade via {_engine.LastBlendPath}");
        }
    }

    /// <summary>The layer's own lead, with the game's pre-end notify switched off
    /// on its timeline (once per slot timeline: a replay is a new one).</summary>
    private static short HoldLead(Layer layer, nint root)
    {
        var held = layer.Lead;
        if (held.Root == root
            && held.Identity == TimelineState.Of(root).Identity)
            return held.Original;
        short original = *(short*)(root + NativeFields.SchedulerTimeline_PreEndLead);
        layer.Lead = (root, TimelineState.Of(root).Identity, original);
        if (original >= 0)
            *(short*)(root + NativeFields.SchedulerTimeline_PreEndLead) = -1;
        return original;
    }

    /// <summary>Released layers get their timeline's own lead back, so it ends as
    /// the game would. Skipped once the slot runs another timeline.</summary>
    private void RestoreLead((ActorId Actor, int Slot) key, Layer layer)
    {
        var held = layer.Lead;
        if (held.Root == 0) return;
        var character = _native.Resolve(key.Actor, out _);
        if (character != null &&
            AnimationNativeState.SlotTimeline(&character->Timeline.TimelineSequencer, key.Slot) == held.Root &&
            TimelineState.Of(held.Root).Identity == held.Identity)
            *(short*)(held.Root + NativeFields.SchedulerTimeline_PreEndLead) = held.Original;
    }

    /// <summary>Slot 0 is still in an emote's intro: PlayActionTimeline queued its
    /// loop (seq+0x152) and the live row isn't it yet.</summary>
    private static bool IntroQueued(
        FFXIVClientStructs.FFXIV.Client.Game.Control.ActionTimelineSequencer* sequencer, ushort live)
    {
        ushort queued = AnimationNativeState.QueuedId(sequencer);
        return queued != 0 && queued != live;
    }
}
