using System;
using System.Collections.Generic;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using Poser.Domain;
using Poser.Domain.Animation;
using Poser.Domain.Identity;
using Poser.Game.Natives;

namespace Poser.Game.Animation;

/// <summary>Reads and moves the control that drives each animation layer.</summary>
public sealed unsafe partial class TimelineSeekService
{
#if DEBUG
    /// <summary>Debug bridge: scrub Base and Upper Body through the clock-writing
    /// fallback even where the native seek could move them.</summary>
    public static bool ForceFallback;
    private static bool SeekAllowed => !ForceFallback;
#else
    private const bool SeekAllowed = true;
#endif

    /// <summary>
    /// A slot's scrub reading: its timeline clock where the native seek can move it;
    /// otherwise (an integer-frame clock, a scheduler-driven actor) its own C009
    /// controls, found through the slot timeline's tree, whatever their array order.
    /// Only without the seek's layout are Base and Upper Body read by control index.
    /// </summary>
    internal ScrubControlReading? FindSlotControl(
        ActorId actor, AnimationSlot slot, out ulong token)
    {
        token = 0;
        var character = _native.Resolve(actor, out _);
        if (character == null)
            return null;
        if (Available)
        {
            if (SeekAllowed && TimelineReading(character, slot) is { } timeline)
                return timeline;
            return SlotControlReading(_engine, character, slot);
        }
        if (slot is not (AnimationSlot.Base or AnimationSlot.UpperBody))
            return null;
        int index = (int)slot;
        if (character->Timeline.TimelineSequencer.TimelineIds[index] == 0)
            return null;
        token = AnimationNativeState.ControlToken(character);
        ScrubControlReading? found = null;
        AnimationNativeState.ForEachControl(character, (p, c, control) =>
        {
            var binding = control->hkaAnimationControl.Binding;
            if (found == null && c == index && binding.ptr != null && binding.ptr->Animation.ptr != null
                && binding.ptr->Animation.ptr->Duration > 0f)
                found = new ScrubControlReading(new ScrubControlId(p, index),
                    control->hkaAnimationControl.LocalTime, binding.ptr->Animation.ptr->Duration,
                    control->PlaybackSpeed);
        });
        return found;
    }

    /// <summary>The slot's main animation control: its longest C009 control (the body
    /// animation; a slot's tree also carries short clips).</summary>
    private static nint MainControl(List<nint> controls)
    {
        nint main = 0;
        float longest = 0f;
        foreach (nint control in controls)
            if (TimelineSeekEngine.ControlLength(control) is var length && length > longest)
                (main, longest) = (control, length);
        return main;
    }

    /// <summary>The slot's main control, as a reading of the slot.</summary>
    private static ScrubControlReading? SlotControlReading(TimelineSeekEngine engine, Character* character, AnimationSlot slot)
    {
        nint root = AnimationNativeState.SlotTimeline(&character->Timeline.TimelineSequencer, (int)slot);
        if (root == 0 || !TimelineState.Of(root).Loaded)
            return null;
        nint control = MainControl(engine.SlotControls(root));
        return control == 0 ? null : new ScrubControlReading(ScrubControlId.Timeline(slot),
            *(float*)(control + NativeFields.hkaDefaultAnimationControl_LocalTime), TimelineSeekEngine.ControlLength(control), *(float*)(control + NativeFields.hkaDefaultAnimationControl_PlaybackSpeed));
    }

    /// <summary>
    /// Fallback for layers the native seek cannot move. Clamp the requested time
    /// one frame before the main control's end, set the layer's controls, move its
    /// props by the same time difference, and update its timeline clocks. Avoiding
    /// the main timeline's exact end prevents its end events from getting stuck.
    /// </summary>
    private static Outcome ScrubSlotFallback(TimelineSeekEngine engine, Character* character, AnimationSlot slot, float time)
    {
        nint root = AnimationNativeState.SlotTimeline(&character->Timeline.TimelineSequencer, (int)slot);
        var controls = root != 0 ? engine.SlotControls(root) : new List<nint>();
        nint main = MainControl(controls);
        if (main == 0)
            return Outcome.Fail("This layer's animation can no longer be scrubbed.");
        float duration = TimelineSeekEngine.ControlLength(main);
        time = Math.Clamp(time, 0f, Math.Max(0f, duration - 1f / 30f));
        float before = *(float*)(main + NativeFields.hkaDefaultAnimationControl_LocalTime);
        foreach (nint control in controls)
            *(float*)(control + NativeFields.hkaDefaultAnimationControl_LocalTime) = Math.Clamp(time, 0f, Math.Max(0f, TimelineSeekEngine.ControlLength(control)));
        engine.ShiftPropControls((nint)character, root, time - before);
        engine.WriteClocks(root, time * 30f);
        return Outcome.Ok();
    }

    // Until the framework tick applies the request, history needs its target time.
    internal float? PendingTime(ActorId actor, AnimationSlot slot) =>
        _targets.TryGetValue((actor, (int)slot), out var target) ? target.Seconds : null;

    internal Outcome SetControlTime(
        ActorId actor, ScrubControlId control, float time, ulong token)
    {
        var character = _native.Resolve(actor, out var detail);
        if (character == null)
            return Outcome.Fail(detail!);
        if (control.IsTimeline)
        {
            var slot = (AnimationSlot)control.Control;
            if (SeekAllowed && Request(actor, character, slot, time))
                return Outcome.Ok();
            return Available
                ? ScrubSlotFallback(_engine, character, slot, time)
                : Outcome.Fail("This layer's animation can no longer be scrubbed.");
        }

        // A control by its index. Without the seek's layout: the Base or Upper Body
        // control, the same index on every partial (body, face, hair each run their
        // own), and the slot timeline's own clock.
        if (token != 0 && token != AnimationNativeState.ControlToken(character))
            return Outcome.Fail("Skeleton changed; scrub cancelled.");
        float duration = -1f;
        AnimationNativeState.ForEachControl(character, (p, c, target) =>
        {
            var binding = target->hkaAnimationControl.Binding;
            if (p == control.Partial && c == control.Control && binding.ptr != null && binding.ptr->Animation.ptr != null)
                duration = binding.ptr->Animation.ptr->Duration;
        });
        if (!(duration >= 0f))
            return Outcome.Fail("Scrub target no longer exists.");
        time = Math.Clamp(time, 0f, Math.Max(0f, duration - 1f / 30f));
        AnimationNativeState.ForEachControl(character, (_, c, each) =>
        {
            if (c != control.Control)
                return;
            var binding = each->hkaAnimationControl.Binding;
            float clip = binding.ptr != null && binding.ptr->Animation.ptr != null ? binding.ptr->Animation.ptr->Duration : duration;
            each->hkaAnimationControl.LocalTime = Math.Clamp(time, 0f, clip);
        });
        if (AnimationNativeState.SchedulerTimestamp(&character->Timeline.TimelineSequencer, control.Control)
            is var timestamp && timestamp != null)
        {
            *timestamp = time * 30f;
            *(timestamp + 1) = time * 30f;
        }
        return Outcome.Ok();
    }
}
