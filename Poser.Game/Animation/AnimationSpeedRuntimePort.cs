using System;
using System.Collections.Generic;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using Poser.Application.Animation;
using Poser.Domain;
using Poser.Domain.Animation;
using Poser.Domain.Collections;
using Poser.Domain.Identity;
using Poser.Game.Bindings;

namespace Poser.Game.Animation;

/// <summary>
/// Animation speed and layer weight, for the whole actor and per layer. Each
/// change is stored first, with the value from before Poser's first change for
/// Reset, then written to the game; two hooks hold the stored values every frame.
/// </summary>
public sealed unsafe class AnimationSpeedRuntimePort : IDisposable
{
    private readonly IFramework _framework;
    private readonly IPluginLog _log;
    private readonly StableBindingRegistry _bindings;
    private readonly AnimationNativeState _native;
    // What Poser holds for each actor. The hooks read it every frame.
    private readonly AnimationOverrideStore _store;
    // Which actor is at which address, for the actors the store holds something
    // for. Rebuilt whenever the store or the scene changes.
    private readonly Dictionary<nint, ActorId> _byAddress = new();

    // Managed exceptions in Poser's override logic are logged once per hook.
    // The original native calls run outside these catch blocks.
    private bool _speedFaultLogged;
    private bool _slotSpeedFaultLogged;

    private delegate bool CalculateAndApplyOverallSpeedDelegate(TimelineContainer* container);
    private readonly Hook<CalculateAndApplyOverallSpeedDelegate>? _speedHook;

    private delegate void SetSlotSpeedDelegate(ActionTimelineSequencer* sequencer, uint slot, float speed);
    private readonly Hook<SetSlotSpeedDelegate>? _slotSpeedHook;

    private readonly TimelineSeekService _seek;

    public AnimationSpeedRuntimePort(
        IFramework framework,
        IGameInteropProvider hooking,
        IPluginLog log,
        StableBindingRegistry bindings,
        AnimationNativeState native,
        TimelineSeekService seek,
        AnimationOverrideStore store)
    {
        _seek = seek;
        _store = store;
        _framework = framework;
        _log = log;
        _bindings = bindings;
        _native = native;
        if (native.Available)
        {
            try
            {
                _speedHook = hooking.HookFromAddress<CalculateAndApplyOverallSpeedDelegate>(
                    native.OverallSpeedFunction, OverallSpeedDetour);
                _slotSpeedHook = hooking.HookFromAddress<SetSlotSpeedDelegate>(
                    native.SlotSpeedFunction, SlotSpeedDetour);
                _speedHook.Enable();
                _slotSpeedHook.Enable();
            }
            catch
            {
                ReleaseHooks();
                throw;
            }
        }
        _store.MembershipChanged += SyncEnforcementIndex;
#if DEBUG
        // Report the requested override; the native speed field may change between updates.
        native.ProbeEnforcedSpeeds = actor =>
        {
            if (!_store.TryGet(actor, out var held))
                return null;
            var slots = new Dictionary<int, float>();
            foreach (var (slot, speed) in held.SlotSpeeds)
                slots[(int)slot] = speed.Current;
            return (held.OverallSpeed, slots);
        };
#endif
    }

    // ── Actor index ───────────────────────────────────────────────────

    /// <summary>
    /// Rebuilds the address index from the stable-id table. Must run on the
    /// framework thread when an actor gains or loses its last override and on a structural
    /// scene change, which is what keeps a redrawn actor from inheriting the
    /// previous body's speeds.
    /// </summary>
    public void SyncEnforcementIndex()
    {
        if (!_framework.IsInFrameworkUpdateThread)
            return;
        _byAddress.Clear();
        foreach (var id in _store.Actors)
        {
            var resolved = _bindings.Resolve(id);
            if (resolved.Success && resolved.Value is { } legacy && legacy.Address != nint.Zero)
                _byAddress[legacy.Address] = id;
        }
    }

    private bool OverallSpeedDetour(TimelineContainer* container)
    {
        bool result = _speedHook!.Original(container);
        try
        {
            return EnforceSpeeds(container, result);
        }
        catch (Exception ex)
        {
            if (!_speedFaultLogged)
            {
                _speedFaultLogged = true;
                _log.Error($"Animation: overall-speed detour faulted (logged once): {ex}");
            }
            return result;
        }
    }

    private bool EnforceSpeeds(TimelineContainer* container, bool result)
    {
        var owner = (nint)container->OwnerObject;
        if (owner != nint.Zero &&
            _byAddress.TryGetValue(owner, out var actor) &&
            _store.TryGet(actor, out var held))
        {
            if (held.OverallSpeed is { } speed)
            {
                // Run after the game's calculation so the override wins
                // whatever the game just decided.
                container->OverallSpeed = speed;
                result = true;
                _seek.HoldActorSpeed((Character*)owner, speed, held.SlotSpeeds.ContainsKey(AnimationSlot.Base));
            }
            // Layer speeds go onto the slot timelines (and the layer's prop
            // controls) natively each tick; the props of an actor paused as a
            // whole follow the game's own per-frame push of the overall speed.
            if (held.SlotSpeeds.Count > 0)
            {
                _seek.HoldSlotSpeeds((Character*)owner, held);
                result = true;
            }
            // Layer weights: new holders start at 1, so this runs every tick.
            if (held.SlotWeights.Count > 0)
                foreach (var (layer, weight) in held.SlotWeights)
                    _seek.ApplySlotWeight((Character*)owner, layer, weight, held.EndedSlots);
        }
        return result;
    }

    private void SlotSpeedDetour(ActionTimelineSequencer* sequencer, uint slot, float speed)
    {
        float finalSpeed = speed;
        try
        {
            var owner = (nint)sequencer->Parent;
            if (owner != nint.Zero &&
                _byAddress.TryGetValue(owner, out var actor) &&
                _store.TryGet(actor, out var held) &&
                held.SlotSpeeds.TryGetValue((AnimationSlot)slot, out var overrideSpeed))
            {
                // A layer's speed scales with Poser's overall speed (the whole-
                // actor pause stops a layer that has its own speed too).
                finalSpeed = overrideSpeed.Current * (held.OverallSpeed ?? 1f);
            }
        }
        catch (Exception ex)
        {
            if (!_slotSpeedFaultLogged)
            {
                _slotSpeedFaultLogged = true;
                _log.Error($"Animation: slot-speed detour faulted (logged once): {ex}");
            }
        }
        _slotSpeedHook!.Original(sequencer, slot, finalSpeed);
    }

    // ── Whole actor ───────────────────────────────────────────────────

    public Outcome SetSpeed(ActorId actor, float? speed)
    {
        var character = _native.Resolve(actor, out var detail);
        if (character == null)
            return Outcome.Fail(detail!);
        if (speed == null && _store.For(actor).OverallSpeed == null)
            return Outcome.Ok();
        var held = _store.Mutate(actor, o => o with { OverallSpeed = speed });
        // On release the game updates the container, but the controls can stay paused.
        ApplySpeedNow(character, speed ?? 1f);
        ApplySameTickEdges(character, speed ?? 1f, held);
        return Outcome.Ok();
    }

    /// <summary>Resumes paused animation layers and clears the whole-actor speed override.
    /// A held facial expression stays in place until the Facial controls release it.</summary>
    public Outcome Resume(ActorId actor)
    {
        var current = _store.For(actor);
        foreach (var slot in current.SlotSpeeds.Keys)
        {
            if (slot == AnimationSlot.Facial && current.HeldExpression != null)
                continue;
            var resumed = ResumeSlotSpeedCore(actor, slot);
            if (!resumed.Success) return resumed;
        }
        return SetSpeed(actor, null);
    }

    /// <summary>True when a layer has an animation that Poser does not hold
    /// still and the whole actor is not paused. It reads what the game plays,
    /// not whether bones move.</summary>
    public bool AnyPlaying(ActorId actor)
    {
        var owned = _store.For(actor);
        if (owned.IsPaused)
            return false;
        var character = _native.Resolve(actor, out _);
        if (character == null)
            return false;
        foreach (var slot in AnimationSlots.All)
        {
            if (character->Timeline.TimelineSequencer.TimelineIds[(int)slot] != 0
                && owned.SpeedFor(slot) != 0f)
                return true;
        }
        return false;
    }

    /// <summary>Pauses the other live layers at their current frames, then
    /// clears the whole-actor speed override so the chosen layer can play.</summary>
    public Outcome ResumeLayer(ActorId actor, AnimationSlot playing)
    {
        var current = _store.For(actor);
        if (!current.IsPaused)
            return ResumeSlotSpeedCore(actor, playing);
        var character = _native.Resolve(actor, out var detail);
        if (character == null)
            return Outcome.Fail(detail!);
        foreach (var slot in AnimationSlots.All)
        {
            if (slot == playing || character->Timeline.TimelineSequencer.TimelineIds[(int)slot] == 0 ||
                current.SpeedFor(slot) == 0f)
                continue;
            var held = SetSlotSpeed(actor, slot, 0f);
            if (!held.Success)
                return held;
        }
        var lifted = SetSpeed(actor, null);
        return lifted.Success ? ResumeSlotSpeedCore(actor, playing) : lifted;
    }

    // ── One layer ─────────────────────────────────────────────────────

    /// <summary>Holds a layer at a speed. <paramref name="firstCapture"/> is the
    /// speed Reset puts back, when it is not the layer's current one.</summary>
    public Outcome SetSlotSpeed(
        ActorId actor, AnimationSlot slot, float speed, float? firstCapture = null)
    {
        var character = _native.Resolve(actor, out var detail);
        if (character == null)
            return Outcome.Fail(detail!);
        var current = _store.For(actor);
        if (!AnimationSlots.IsKnown((int)slot))
            return Outcome.Fail("Unknown animation layer.");
        if (!current.SlotSpeeds.TryGetValue(slot, out var previous))
        {
            float live = character->Timeline.TimelineSequencer.TimelineSpeeds[(int)slot];
            float original = firstCapture ?? live;
            previous = new LayerSpeed(live, original, live > 0f ? live : original > 0f ? original : 1f);
        }
        var changed = previous with { Current = speed, Resume = speed > 0f ? speed : previous.Resume };
        var held = _store.Mutate(actor, o => o with { SlotSpeeds = o.SlotSpeeds.With(slot, changed) });
        character->Timeline.TimelineSequencer.SetSlotSpeed((uint)slot, speed);
        _seek.HoldSlotSpeeds(character, held, (slot, speed));
        return Outcome.Ok();
    }

    /// <summary>Lets the game drive the layer's speed again, from the speed it
    /// had before Poser's first change.</summary>
    public Outcome ClearSlotSpeed(ActorId actor, AnimationSlot slot)
    {
        var character = _native.Resolve(actor, out var detail);
        if (character == null)
            return Outcome.Fail(detail!);
        var held = _store.For(actor);
        if (!held.SlotSpeeds.TryGetValue(slot, out var speed))
            return Outcome.Ok();
        _store.Mutate(actor, o => o.WithoutSlotSpeed(slot));
        float overall = held.OverallSpeed ?? 1f;
        character->Timeline.TimelineSequencer.SetSlotSpeed((uint)slot, speed.Original * overall);
        _seek.HoldSlotSpeeds(character, held, (slot, speed.Original));
        _seek.ApplyVfxSpeed(character, overall);
        return Outcome.Ok();
    }

    private Outcome ResumeSlotSpeedCore(ActorId actor, AnimationSlot slot) =>
        _store.For(actor).SlotSpeeds.TryGetValue(slot, out var speed) && speed.Current == 0f
            ? SetSlotSpeed(actor, slot, speed.Resume)
            : Outcome.Ok();

    /// <summary>Holds a layer's blend weight in [0, 1]; 1 lets the game's 1 back.</summary>
    public Outcome SetSlotWeight(ActorId actor, AnimationSlot slot, float weight)
    {
        if (weight >= 1f && !_store.For(actor).SlotWeights.ContainsKey(slot))
            return Outcome.Ok();
        var character = _native.Resolve(actor, out var detail);
        if (character == null)
            return Outcome.Fail(detail!);
        if (weight < 1f && !_seek.Available)
            return Outcome.Fail("Layer weight is unavailable because the native timeline layout is unresolved.");
        float held = Math.Clamp(weight, 0f, 1f);
        var stored = _store.Mutate(actor, o => o with
        {
            SlotWeights = held == 1f ? o.SlotWeights.Without(slot) : o.SlotWeights.With(slot, held),
        });
        _seek.ApplySlotWeight(character, slot, held, stored.EndedSlots);
        return Outcome.Ok();
    }

    /// <summary>Apply a speed change to every slot, prop and effect on this tick.
    /// The game's next update would skip some slots, including Lips.</summary>
    private void ApplySameTickEdges(Character* character, float overall, AnimationOverrides held)
    {
        if (!_seek.Available || character->GameObject.DrawObject == null)
            return;
        var slotSpeeds = held.SlotSpeeds;
        var sequencer = &character->Timeline.TimelineSequencer;
        for (int slot = 0; slot < sequencer->TimelineIds.Length; slot++)
        {
            float value = slotSpeeds.TryGetValue((AnimationSlot)slot, out var layer) ? layer.Current * overall : overall;
            _slotSpeedHook!.Original(sequencer, (uint)slot, value);
            _seek.ApplySlotSpeed(sequencer, slot, value);
        }
        _seek.ApplyPropSpeed(character, overall);
        _seek.ApplyVfxSpeed(character, overall);
        // A layer with its own speed keeps it on its props and effects (the two
        // lines above give every prop the plain overall).
        if (slotSpeeds.Count > 0)
            _seek.HoldSlotSpeeds(character, held);
    }

    /// <summary>Writes the container speed and every Havok control's
    /// playback speed — the controls are what keep breathing and facial
    /// motion running when only the container is set.</summary>
    private static void ApplySpeedNow(Character* character, float speed)
    {
        character->Timeline.OverallSpeed = speed;
        AnimationNativeState.ForEachControl(character, (_, _, control) => control->PlaybackSpeed = speed);
    }

    /// <summary>Rewinds paused controls.</summary>
    public Outcome RewindPausedControls(ActorId actor)
    {
        var character = _native.Resolve(actor, out var detail);
        if (character == null)
            return Outcome.Fail(detail!);
        AnimationNativeState.ForEachControl(character, (_, _, control) =>
        {
            var binding = control->hkaAnimationControl.Binding;
            if (binding.ptr != null && binding.ptr->Animation.ptr != null && control->PlaybackSpeed == 0)
                control->hkaAnimationControl.LocalTime = 0;
        });
        return Outcome.Ok();
    }

    private void ReleaseHooks()
    {
        try { _slotSpeedHook?.Dispose(); }
        finally { _speedHook?.Dispose(); }
    }

    private bool _disposed;

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
#if DEBUG
        _native.ProbeEnforcedSpeeds = null;
#endif
        _store.MembershipChanged -= SyncEnforcementIndex;
        _byAddress.Clear();
        ReleaseHooks();
    }
}
