using System.Collections.Generic;
using Poser.Game.Natives;

namespace Poser.Game.Animation;

/// <summary>
/// Finishes work that cannot complete during a seek: retries newly started clips,
/// waits for prop timelines to load, and then releases effects left behind by the
/// seek. Tick advances this work once per framework update.
/// </summary>
internal sealed unsafe class TimelineSeekWork
{
    private const int ResyncFrames = 20;
    private const int PropWaitFrames = 300;

    internal sealed class Prop
    {
        public readonly nint Clip;
        public readonly float Start;
        public nint Timeline;
        public bool Seeked;
        public bool Fired;
        public readonly HashSet<nint> Synced = new();
        public Prop(nint clip, float start) { Clip = clip; Start = start; }
    }

    public nint Character { get; private set; }
    public nint Root { get; private set; }
    private (nint Node, uint Id) _rootIdentity;
    public int Frame { get; private set; }
    /// <summary>The body's speed before the seek's window: what Poser's pause
    /// (0) or the game left it at, and the speed restored on a restarted prop.</summary>
    public float OwnerSpeed;
    public readonly HashSet<nint> PendingHavok = new();
    public readonly List<Prop> Props = new();
    private readonly HashSet<ulong> _priorEffects = new();
    /// <summary>A seek can reach a prop before the game finishes loading it. Loop transitions
    /// leave the next prop start to the game.</summary>
    public bool AllowFire;
    public string? Log;

    public void Begin(nint character, nint root, HashSet<ulong> vfxBefore)
    {
        Character = character;
        Root = root;
        _rootIdentity = TimelineState.Of(root).Identity;
        _priorEffects.UnionWith(vfxBefore);
        Frame = 0;
        PendingHavok.Clear();
        Props.Clear();
    }

    /// <summary>Seeks each prop timeline that exists and is loaded to
    /// root clock − absolute C031 start; one still loading waits for a later frame.</summary>
    public void PumpProps(TimelineSeekEngine engine)
    {
        float body = TimelineState.Of(Root).Clock;
        foreach (var prop in Props)
        {
            if (prop.Seeked)
            {
                if (Live(engine, prop) is var live and not 0 && engine.PropControl(live) is var control and not 0)
                    engine.SyncPropControls(live, control, prop.Synced);
                continue;
            }
            float target = body - prop.Start;
            if (target < 0f || Superseded(prop, body))
            {
                prop.Seeked = true;
                continue;
            }
            nint weapon = TimelineSeekEngine.PropWeapon(Character, prop.Clip);
            nint timeline = TimelineSeekEngine.CurrentPropTimeline(
                engine.PropGroup(weapon), TimelineSeekEngine.PropTimelineId(prop.Clip));
            if (timeline == 0 && AllowFire && !prop.Fired && engine.FireProp(Character, prop.Clip))
                prop.Fired = true;
            if (timeline == 0 || !TimelineState.Of(timeline).Loaded)
                continue;
            prop.Timeline = timeline;
            prop.Seeked = true;
            if (*(float*)(timeline + NativeFields.TimelineController_CurrentTimestamp) > target + 0.5f)
                continue; // ahead: never step a prop backward
            engine.SeekProp(timeline, target, OwnerSpeed, prop.Synced);
        }
    }

    // A later summon on the same weapon slot replaces the earlier one.
    private bool Superseded(Prop prop, float body)
    {
        foreach (var other in Props)
            if (other.Start > prop.Start && other.Start <= body
                && TimelineSeekEngine.PropWeaponSlot(other.Clip) == TimelineSeekEngine.PropWeaponSlot(prop.Clip))
                return true;
        return false;
    }

    /// <summary>
    /// A seeked prop's timeline while it is still its group's current one; 0 once the
    /// game replaced or released it (an actor reset stops props while the body's
    /// timeline stays), which leaves the stored pointer dangling.
    /// </summary>
    private nint Live(TimelineSeekEngine engine, Prop prop)
    {
        if (prop.Timeline == 0)
            return 0;
        nint current = TimelineSeekEngine.CurrentPropTimeline(
            engine.PropGroup(TimelineSeekEngine.PropWeapon(Character, prop.Clip)),
            TimelineSeekEngine.PropTimelineId(prop.Clip));
        if (current != prop.Timeline || TimelineState.Of(current).TornDown)
            prop.Timeline = 0;
        return prop.Timeline;
    }

    /// <summary>Paused owner: the body tree's and the seeked props' effects go
    /// back to 0 after every speed window (see TimelineSeekEngine.SetVfxSpeeds).</summary>
    public void FreezeVfx(TimelineSeekEngine engine)
    {
        engine.SetVfxSpeeds(Root, 0f);
        foreach (var prop in Props)
            if (Live(engine, prop) is var live and not 0)
                engine.SetVfxSpeeds(live, 0f);
    }

    /// <summary>One deferred frame; false once finished. Stops early if the slot
    /// timeline was replaced (another play, a redraw).</summary>
    public bool Tick(TimelineSeekEngine engine, nint currentRoot)
    {
        Frame++;
        // The address alone can be a new timeline's: its clips are not this tree's.
        if (currentRoot != Root || TimelineState.Of(Root).Identity != _rootIdentity)
            return false;
        var tree = engine.Collect(Root);
        if (Frame <= ResyncFrames && PendingHavok.Count > 0)
        {
            PendingHavok.IntersectWith(tree.Havok.Keys);
            if (PendingHavok.Count > 0)
                engine.SyncHavok(Root, new List<nint>(PendingHavok), PendingHavok);
        }
        // A nested timeline can retire while its root survives. Both PumpProps
        // and FreezeVfx read the summon clip before resolving its weapon.
        for (int i = Props.Count - 1; i >= 0; --i)
            if (!tree.Summons.Contains((Props[i].Clip, Props[i].Start)))
                Props.RemoveAt(i);
        PumpProps(engine);
        if (OwnerSpeed == 0f)
            FreezeVfx(engine);
        if (Frame < ResyncFrames)
            return true;
        bool waiting = AllowFire && Props.Exists(p => !p.Seeked);
        if (waiting && Frame < PropWaitFrames)
            return true;
        // Effects created before a late prop attached have the wrong origin.
        // At the end of the normal resync window the game has placed the prop.
        // Rebuild the held frame once, keeping both sets of handles for cleanup.
        if (AllowFire && !waiting && OwnerSpeed == 0f && TimelineState.Of(Root).Speed == 0f
            && (tree.Vfx.Count != 0 || tree.AsyncVfx.Count != 0)
            && Props.Exists(p => p.Fired && p.Timeline != 0 && p.Synced.Count != 0))
        {
            AllowFire = false;
            if (engine.Seek(Character, Root, TimelineState.Of(Root).Clock, this, restart: true) == null)
                return true;
        }
        int released = engine.ReleaseOrphans(_priorEffects, engine.VfxHandles(tree));
        if (released > 0)
            Log = $"released {released} orphaned VFX instance(s)";
        return false;
    }
}
