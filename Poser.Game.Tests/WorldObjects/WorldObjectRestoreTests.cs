using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NSubstitute;
using Poser.Application.Scene;
using Poser.Application.Selection;
using Dalamud.Plugin.Services;
using Poser.Application.Transforms;
using Poser.Domain.Identity;
using Poser.Domain.Posing;
using Poser.Domain.Transforms;
using Poser.Application.Presentation;
using Poser.Game.Presentation;
using Poser.Game.Scene;
using Poser.Game.WorldObjects;
using Poser.Domain.Scene;
using Poser.Application.Events;
using Poser.Game.Core;
using Poser.Game.Services;

namespace Poser.Game.Tests.WorldObjects;

/// <summary>
/// Exercises borrowed-object restoration, replacement identity checks, and owned-object
/// respawn using a stand-in for game memory. These tests check service behavior without
/// proving the game-memory code or the game's teardown ordering.
/// </summary>
public sealed class WorldObjectRestoreTests
{
    [Fact]
    public void Edits_replay_after_acquisition_and_release_restore_new_wrappers()
    {
        var world = new HistoryWorld();
        var history = world.History;
        var lifecycle = world.Lifecycle;
        var objectId = WorldObjectId.New();
        AdoptedWorldObject? bound = null;
        var values = new EntityValues<WorldObjectId>(new ValueJournal(history), new HandleValuePort<WorldObjectId, IWorldObject>(
            exact => exact == objectId ? bound : null, SelectionId.ForWorldObject, o => o.IsValid, lifecycle,
            SceneObjectAccessors.WorldObjects(), "Gone"), "Gone");
        world.Events.Subscribe<SceneBindingsChangedEvent>(_ =>
            history.Reconcile(id => world.Ids.Any(pair => pair.Value == id && pair.Key.IsValid)));
        var original = (AdoptedWorldObject)lifecycle.AdoptWorldObject(world.Objects.Add("bg/tree.mdl", Placed))!;
        var target = world.Target(original)!.Value;
        original.Transform = Moved;
        TransformTargetState State(Transform value) =>
            new(target, new PoseTransform(value.Position, value.Rotation, value.Scale), new BonePose(), true);
        history.Append(new TransformPatch("Move object", [State(Placed)], [State(Moved)]));
        bound = original;
        Assert.True(values.Set(objectId, WorldObjectProperties.Visible, false).Success);

        for (int cycle = 0; cycle < 2; cycle++)
        {
            Assert.True(world.Journal.Undo().Success);
            Assert.True(Assert.Single(world.Service.Adopted).Visible);
            Assert.True(world.Journal.Undo().Success);
            Assert.Equal(Placed, Assert.Single(world.Service.Adopted).Transform);
            Assert.True(world.Journal.Undo().Success);
            Assert.Empty(world.Service.Adopted);
            Assert.True(world.Journal.Redo().Success);
            Assert.NotSame(original, Assert.Single(world.Service.Adopted));
            Assert.True(world.Journal.Redo().Success);
            Assert.Equal(Moved, Assert.Single(world.Service.Adopted).Transform);
            Assert.True(world.Journal.Redo().Success);
            Assert.False(Assert.Single(world.Service.Adopted).Visible);
        }

        Assert.True(lifecycle.ReleaseWorldObject(Assert.Single(world.Service.Adopted)));
        Assert.True(world.Journal.Undo().Success);
        Assert.Equal(Moved, Assert.Single(world.Service.Adopted).Transform);
        Assert.False(Assert.Single(world.Service.Adopted).Visible);
        Assert.True(world.Journal.Undo().Success);
        Assert.True(Assert.Single(world.Service.Adopted).Visible);
        Assert.True(world.Journal.Undo().Success);
        Assert.Equal(Placed, Assert.Single(world.Service.Adopted).Transform);
        Assert.True(world.Journal.Redo().Success);
        Assert.True(world.Journal.Redo().Success);
        Assert.True(world.Journal.Redo().Success);
        Assert.Empty(world.Service.Adopted);
        Assert.True(world.Journal.Undo().Success);
        Assert.Equal(Moved, Assert.Single(world.Service.Adopted).Transform);
        Assert.False(Assert.Single(world.Service.Adopted).Visible);
    }

    [Fact]
    public void Furniture_lifecycle_restores_stain_tint_lights_placement_and_opacity()
    {
        var world = new World();
        var furniture = world.Service.Spawn(FurnitureCatalog.PathFor(1, true), Placed, true, out _)!;
        Assert.True(furniture.IsFurniture);
        furniture.Transform = Moved;
        furniture.Stain = 42;
        furniture.NightState = true;
        furniture.Tint = new Vector3(.1f, .2f, .3f);
        furniture.Visible = false;
        furniture.Opacity = .4f;
        FurnitureLightState[] lights = [new("/0", false), new("/1/0", true)];
        furniture.FurnitureLights = lights;
        Assert.Equal(.4f, world.Objects.OpacityOf(furniture.Address));
        var state = WorldObjectState.Read(furniture);
        for (int i = 0; i < 2; i++)
        {
            Assert.True(world.Service.Release(furniture));
            furniture = world.Service.Spawn(state.Path, state.Placement, state.Visible, out _)!;
            state.Apply(furniture);
            var read = WorldObjectState.Read(furniture);
            Assert.Equal(lights, read.FurnitureLights);
            Assert.Equal(state with { Address = furniture.Address, FurnitureLights = read.FurnitureLights }, read);
            Assert.Equal((byte)42, world.Objects.LastFurnitureStain);
            Assert.True(furniture.NightState);
            Assert.True(world.Objects.LastNightState);
            Assert.Equal(state.Tint, world.Objects.LastBgTint);
        }
    }

    private static readonly Transform Placed = new(
        new Vector3(10f, 2f, -4f),
        Quaternion.CreateFromYawPitchRoll(0.5f, 0f, 0f),
        new Vector3(1f, 1f, 1f));

    private static readonly Transform Moved = new(
        new Vector3(99f, 50f, 12f),
        Quaternion.CreateFromYawPitchRoll(1.5f, 0.25f, 0f),
        new Vector3(2f, 2f, 2f));

    [Fact]
    public void Adoption_captures_without_writing_and_duplicate_adoption_reuses_the_claim()
    {
        var world = new World();
        var address = world.Objects.Add("bg/tree.mdl", Placed, flags: 0x21, visible: true);
        var first = world.Service.Adopt(address);
        var second = world.Service.Adopt(address);

        Assert.Same(first, second);
        Assert.Equal(Placed, first!.InitialPlacement);
        Assert.Equal((byte)0x21, first.InitialFlags);

        var dead = world.Objects.Add("bg/tree.mdl", Placed);
        world.Objects.Kill(dead);
        Assert.Null(world.Service.Adopt(dead));
        Assert.Equal(0, world.Objects.Writes);

        var elsewhere = world.Objects.Add("bg/tree.mdl", Moved);
        for (int load = 0; load < 2; load++)
        {
            var restored = world.Service.BorrowForLoad("bg/tree.mdl", Placed.Position, out bool reused, out var detail);
            Assert.Equal(load == 0, reused);
            Assert.Null(detail);
            Assert.Equal(address, restored!.Address);
            Assert.False(restored.Spawned);
            restored.Transform = Moved;
            restored.Visible = false;
            Assert.False(world.Objects.VisibleOf(address));
            Assert.True(world.Objects.VisibleOf(elsewhere));
            Assert.Same(restored, world.Service.BorrowForLoad("bg/tree.mdl", Placed.Position, out reused, out _));
            Assert.True(reused);
            var neighbour = Placed;
            neighbour.Position += Vector3.UnitX;
            var near = world.Objects.Add("bg/tree.mdl", neighbour);
            var other = world.Service.BorrowForLoad("bg/tree.mdl", neighbour.Position, out reused, out _);
            Assert.False(reused);
            Assert.Equal(near, other!.Address);
            Assert.True(world.Service.Release(other));
            world.Objects.Kill(near);
            Assert.True(world.Service.Release(restored));
            Assert.Equal(Placed, world.Objects.PlacementOf(address));
            Assert.True(world.Objects.VisibleOf(address));
        }
        Assert.Null(world.Service.BorrowForLoad("bg/missing.mdl", Placed.Position, out _, out var missing));
        Assert.NotNull(missing);
        Assert.Empty(world.Service.Adopted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Every_end_path_restores_map_state_once_without_destroying_the_object(bool gposeExit)
    {
        var world = new World();
        var address = world.Objects.Add("bg/tree.mdl", Placed, flags: 0x21, visible: true);
        world.Objects.WriteOpacity(address, .65f);
        var adopted = world.Service.Adopt(address)!;
        adopted.Transform = Moved;
        adopted.Visible = false;
        adopted.Opacity = .276f;
        adopted.Tint = Vector3.UnitX;
        Assert.Equal(Vector3.UnitX, world.Objects.LastBgTint);

        if (gposeExit) world.Events.Publish(new GPoseStateChangedEvent(false));
        else Assert.True(world.Service.Release(adopted));
        Assert.Equal(Placed, world.Objects.PlacementOf(address));
        Assert.Equal((byte)0x21, world.Objects.FlagsOf(address));
        Assert.True(world.Objects.VisibleOf(address));
        Assert.True(world.Objects.TryReadOpacity(address, out var opacity));
        Assert.Equal(.65f, opacity);
        Assert.Null(world.Objects.LastBgTint);
        Assert.True(world.Objects.IsAlive(address));
        Assert.False(adopted.IsValid);
        Assert.False(world.Service.Release(adopted));
        world.Service.Dispose();
        Assert.Equal(0, world.Service.Count);
    }

    [Fact]
    public void Vfx_release_restores_the_exact_original_playback_state_and_retries_a_failed_restore()
    {
        var world = new World();
        var address = world.Objects.Add("vfx/fire.avfx", Placed, isVfx: true);
        world.Objects.SetVfxPlayback(address, VfxPlaybackState.Inactive);
        world.Objects.SetVfxColor(address, new Vector4(1f, 1f, 1f, 0.35f));
        var effect = world.Service.Adopt(address)!;
        effect.VfxPaused = true;
        effect.Transform = Moved;

        world.Objects.NoOpRestore = true;
        Assert.False(world.Service.Release(effect));
        Assert.True(effect.IsValid);
        world.Objects.NoOpRestore = false;
        Assert.True(world.Service.Release(effect));
        Assert.Equal(VfxPlaybackState.Inactive, world.Objects.PlaybackOf(address));
        Assert.Equal(0.35f, world.Objects.ColorOf(address).W);
        Assert.Equal(Placed, world.Objects.PlacementOf(address));
    }

    [Fact]
    public void Reused_address_generation_refuses_stale_write_and_teardown()
    {
        var world = new World();
        var address = world.Objects.Add("vfx/fire.avfx", Placed, isVfx: true);
        var adopted = world.Service.Adopt(address)!;
        world.Objects.Replace(address, "vfx/new-fire.avfx", Moved, isVfx: true);
        world.Objects.GraphComplete = false;
        Assert.False(world.Service.Release(adopted));
        Assert.Same(adopted, Assert.Single(world.Service.Adopted));
        world.Objects.GraphComplete = true;

        adopted.Transform = Placed;
        Assert.Equal(Moved, world.Objects.PlacementOf(address));
        Assert.True(world.Service.Release(adopted));
        Assert.Equal(Moved, world.Objects.PlacementOf(address));
    }

    [Fact]
    public async System.Threading.Tasks.Task Respawn_waits_for_model_and_stain_before_committing_latest_settings()
    {
        var world = new World();
        var spawned = world.Service.Spawn("bg/old.mdl", Placed, true, out _)!;
        var original = spawned.Address;
        world.Objects.BgReady = false;
        var operation = spawned.Respawn("bg/new.mdl");
        var fresh = world.Objects.LastSpawned;
        Assert.False(operation.IsCompleted);
        Assert.Equal(original, spawned.Address);
        Assert.False(world.Objects.VisibleOf(fresh));
        Assert.False((await spawned.Respawn("bg/third.mdl")).Success);

        spawned.Transform = Moved;
        spawned.Tint = new System.Numerics.Vector3(.2f, .4f, .6f);
        spawned.NightState = true;
        world.Objects.BgReady = true;
        world.Objects.FailBgTint = true;
        world.Service.PumpRespawns(DateTime.UtcNow);
        Assert.False(operation.IsCompleted);
        Assert.DoesNotContain(original, world.Objects.Destroyed);

        world.Objects.FailBgTint = false;
        world.Service.PumpRespawns(DateTime.UtcNow);
        Assert.True((await operation).Success);
        Assert.Equal(fresh, spawned.Address);
        Assert.Equal(Moved, spawned.Transform);
        Assert.True(world.Objects.VisibleOf(fresh));
        Assert.Equal(spawned.Tint, world.Objects.LastBgTint);
        Assert.True(world.Objects.LastNightState);
        Assert.Contains(original, world.Objects.Destroyed);
        world.Service.PumpRespawns(DateTime.UtcNow);
        Assert.Equal(new[] { fresh }, world.Objects.LiveAddresses);
    }

    [Fact]
    public async Task Interrupted_respawn_keeps_the_original_and_only_discards_its_own_replacement()
    {
        foreach (var reason in new[] { "cancel", "stale", "before commit", "timeout", "replaced" })
        {
            var world = new World();
            var spawned = world.Service.Spawn("bg/old.mdl", Placed, true, out _)!;
            var original = spawned.Address;
            using var cancellation = new CancellationTokenSource();
            bool current = true;
            world.Objects.BgReady = false;
            var operation = spawned.Respawn("bg/new.mdl", () => current, cancellation.Token);
            var fresh = world.Objects.LastSpawned;
            Assert.False(operation.IsCompleted);
            switch (reason)
            {
                case "cancel": cancellation.Cancel(); break;
                case "stale": current = false; break;
                case "before commit": world.Objects.OnPlacement = () => current = false; break;
                case "timeout": world.Objects.FailFreshDestroy = true; break;
                case "replaced": world.Objects.Replace(fresh, "bg/unrelated.mdl", Moved); break;
            }
            world.Objects.BgReady = true;
            world.Service.PumpRespawns(DateTime.UtcNow.AddSeconds(reason == "timeout" ? 16 : 0));
            Assert.False((await operation).Success);
            Assert.Equal(original, spawned.Address);
            Assert.Equal("bg/old.mdl", spawned.Path);
            Assert.DoesNotContain(original, world.Objects.Destroyed);
            if (reason == "replaced")
            {
                Assert.Equal(Moved, world.Objects.PlacementOf(fresh));
                Assert.DoesNotContain(fresh, world.Objects.Destroyed);
            }
            else if (reason == "timeout")
            {
                world.Objects.FailFreshDestroy = false;
                world.Service.ReleaseAll();
                Assert.Empty(world.Objects.LiveAddresses);
            }
            else
            {
                Assert.Contains(fresh, world.Objects.Destroyed);
                Assert.Equal(new[] { original }, world.Objects.LiveAddresses);
                Assert.True((await spawned.Respawn("bg/next.mdl")).Success);
            }
        }
    }

    [Fact]
    public void Scenery_does_not_reinterpret_its_own_output_as_native_motion()
    {
        var world = new World();
        var address = world.Objects.Add("bg/animated.mdl", Transform.Identity);
        var obj = world.Service.Adopt(address)!;
        var placement = new Transform(new Vector3(10, 20, 30),
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2), Vector3.One);
        obj.Transform = placement;
        world.Service.HoldPausedAnimations();
        world.Objects.Write(address, new Transform(Vector3.UnitX, Quaternion.Identity, Vector3.One));
        world.Service.HoldPausedAnimations();
        world.Objects.Write(address, new Transform(Vector3.UnitX * 2, Quaternion.Identity, Vector3.One));
        world.Service.HoldPausedAnimations();
        var solved = world.Objects.PlacementOf(address);

        // Multiple camera/render callbacks need not contain a native animation update.
        for (int i = 0; i < 4; i++)
        {
            world.Service.HoldPausedAnimations();
            Assert.Equal(solved, world.Objects.PlacementOf(address));
        }

        obj.AnimationPaused = true;
        obj.AnimationPaused = false;
        world.Service.HoldPausedAnimations(); // The native fields still contain our held placement.
        world.Objects.Write(address, new Transform(Vector3.UnitX * 5, Quaternion.Identity, Vector3.One));
        world.Service.HoldPausedAnimations();
        Assert.Equal(solved, world.Objects.PlacementOf(address));
        world.Objects.Write(address, new Transform(Vector3.UnitX * 6, Quaternion.Identity, Vector3.One));
        world.Service.HoldPausedAnimations();
        Assert.True(Vector3.Distance(solved.Position + Vector3.UnitY,
            world.Objects.PlacementOf(address).Position) < 0.0001f);
        world.Service.Dispose();
    }

    [Fact]
    public void Undoing_acquisition_restores_map_placement_and_redo_restores_the_authored_object()
    {
        var world = new HistoryWorld();
        var address = world.Objects.Add("bg/tree.mdl", Placed);
        var claim = (AdoptedWorldObject)world.Lifecycle.AdoptWorldObject(address)!;
        claim.Transform = Moved;
        claim.Visible = false;

        Assert.True(world.Lifecycle.ReleaseWorldObject(claim));
        Assert.Empty(world.Service.Adopted);
        Assert.Equal(Placed, world.Objects.PlacementOf(address));
        var release = world.History.PeekUndo();
        world.Objects.OpacityReadable = false;
        Assert.False(world.Journal.Undo().Success);
        Assert.Same(release, world.History.PeekUndo());
        world.Objects.OpacityReadable = true;
        Assert.True(world.Journal.Undo().Success);
        var restored = Assert.Single(world.Service.Adopted);
        Assert.Equal(Moved, restored.Transform);
        Assert.False(restored.Visible);
        Assert.True(world.Journal.Undo().Success);
        Assert.Empty(world.Service.Adopted);
        Assert.Equal(Placed, world.Objects.PlacementOf(address));
        Assert.True(world.Journal.Redo().Success);
        Assert.Equal(Moved, Assert.Single(world.Service.Adopted).Transform);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Missing_or_replaced_scenery_drops_its_history_and_keeps_unrelated_undo(bool reused)
    {
        var world = new HistoryWorld();
        var earlier = new JournalStep("Earlier edit", () => true, () => true);
        world.History.Append(earlier);
        var address = world.Objects.Add("bg/tree.mdl", Placed);
        var claim = world.Lifecycle.AdoptWorldObject(address)!;
        var state = new TransformTargetState(world.Target(claim)!.Value, PoseTransform.Identity, new BonePose(), false);
        world.History.Append(new TransformPatch("Move object", [state], [state]));
        Assert.True(world.Lifecycle.ReleaseWorldObject(claim));
        if (reused) world.Objects.Replace(address, "bg/tree.mdl", Moved);
        else world.Objects.Kill(address);

        var release = world.History.PeekUndo();
        world.Objects.GraphComplete = false;
        Assert.False(world.Journal.Undo().Success);
        Assert.Same(release, world.History.PeekUndo());
        world.Objects.GraphComplete = true;
        Assert.False(world.Journal.Undo().Success);
        Assert.Empty(world.Service.Adopted);
        if (reused) Assert.Equal(Moved, world.Objects.PlacementOf(address));
        Assert.Same(earlier, world.History.PeekUndo());
        Assert.True(world.Journal.Undo().Success);
        Assert.False(world.History.CanUndo);
    }

    private class World
    {
        public FakeWorldObjects Objects { get; } = new();
        public EventBus Events { get; } = new(null!);
        public WorldObjectService Service { get; }


        public World() => Service = new WorldObjectService(Objects, Events, Substitute.For<IPluginLog>());
    }

    private sealed class HistoryWorld : World
    {
        public EditHistory History { get; } = new();
        public Dictionary<AdoptedWorldObject, TransformTargetId> Ids { get; } = new();
        public SceneLifecycleHistory Lifecycle { get; }
        public UndoJournal Journal { get; }

        public TransformTargetId? Target(object instance)
        {
            var handle = (AdoptedWorldObject)instance;
            if (!handle.IsValid) return null;
            if (!Ids.TryGetValue(handle, out var id))
                Ids[handle] = id = TransformTargetId.ForWorldObject(WorldObjectId.New());
            return id;
        }

        public HistoryWorld()
        {
            Lifecycle = new SceneLifecycleHistory(History, null!, null!, null!, null!, null!,
                Service, worldObjectTarget: Target);
            var runtime = Substitute.For<ITransformRuntimePort>();
            runtime.Restore(Arg.Any<TransformTargetState>()).Returns(call =>
            {
                var state = call.Arg<TransformTargetState>();
                var current = Ids.Single(pair => pair.Value == state.Target && pair.Key.IsValid).Key;
                current.Transform = Transform.FromPose(state.Transform);
                return TransformPortResult.Ok(state);
            });
            var gestures = new TransformGestureService(new SceneSession(new CurrentSelection()), runtime, History);
            Journal = new UndoJournal(gestures, _ => true, Substitute.For<IUserNotices>());
        }
    }

    /// <summary>
    /// Stores simulated world objects by address and generation. Tests can replace
    /// or remove a row and inject loading, restoration, and destruction failures.
    /// </summary>
    private sealed class FakeWorldObjects : IWorldObjectAccess
    {
        private readonly Dictionary<nint, Node> _nodes = new();
        private readonly Dictionary<nint, long> _generations = new();
        private nint _next = 0x1000;

        public int Writes { get; private set; }
        public bool BgReady { get; set; } = true;
        public bool FailBgTint { get; set; }
        public System.Numerics.Vector3? LastBgTint { get; private set; }
        public byte LastFurnitureStain { get; private set; }
        private readonly Dictionary<nint, FurnitureLightState[]> _furnitureLights = new();
        public IReadOnlyList<FurnitureLightState> ReadFurnitureLights(nint address) =>
            _furnitureLights.TryGetValue(address, out var lights) ? lights : [];
        public void WriteFurnitureLights(nint address, IReadOnlyList<FurnitureLightState> lights) =>
            _furnitureLights[address] = System.Linq.Enumerable.ToArray(lights);
        public float OpacityOf(nint address) => _nodes[address].Opacity;
        public bool WriteFurnitureColor(nint address, byte stain, Vector3? tint)
        {
            LastFurnitureStain = stain;
            LastBgTint = tint;
            return BgReady;
        }
        public bool LastNightState { get; private set; }
        public bool NoOpRestore { get; set; }
        public bool FailFreshDestroy { get; set; }
        public readonly List<nint> Destroyed = new();
        public IReadOnlyCollection<nint> LiveAddresses => _nodes.Keys;
        public nint LastSpawned { get; private set; }

        public bool GraphComplete { get; set; } = true;
        public bool IsAvailable => true;

        public bool TryReadIncarnation(
            nint address, out WorldObjectIncarnation incarnation)
        {
            if (!GraphComplete || !_nodes.ContainsKey(address))
            {
                incarnation = default;
                return false;
            }
            if (!_generations.TryGetValue(address, out var generation))
                _generations[address] = generation = address.ToInt64();
            incarnation = new WorldObjectIncarnation(
                address, generation, _nodes[address].ResourceIdentity,
                _nodes[address].IsVfx);
            return true;
        }

        public void SetVfxSpeed(nint address, float speed)
        {
            if (_nodes.TryGetValue(address, out var node))
                node.Speed = speed;
        }

        public void WriteVfxTint(
            nint address, System.Numerics.Vector3 tint) { }
        public bool WriteBgTint(nint address, Vector3? tint, ref uint? initialStain)
        {
            if (FailBgTint) return false;
            if (tint == null) Assert.Equal(0x1080ff00u, initialStain);
            initialStain ??= 0x1080ff00u;
            LastBgTint = tint;
            return true;
        }
        public bool IsBgReady(nint address) => BgReady;
        public bool? CanDyeBg(nint address) => BgReady ? true : null;
        public bool? ReadBgNightState(nint address) => null;
        public bool WriteBgAnimationSpeed(nint address, float speed) =>
            true;
        public bool TryReadBgTail(nint address, byte[] into) => true;
        public void WriteBgTailHeld(nint address, byte[] values) { }
        public void WriteBgNightState(nint address, bool night) => LastNightState = night;
        public void SetVfxIntensity(nint address, float intensity) { }
        public void PauseVfx(nint address)
        {
            if (_nodes.TryGetValue(address, out var node))
                node.Playback = VfxPlaybackState.Paused;
        }
        public void ResumeVfx(nint address, float speed)
        {
            if (_nodes.TryGetValue(address, out var node))
                node.Playback = VfxPlaybackState.Playing;
            SetVfxSpeed(address, speed);
        }
        public bool IsVfxActive(nint address) => true;
        public bool TryReadVfxPlayback(
            nint address, out VfxPlaybackState playback)
        {
            if (_nodes.TryGetValue(address, out var node) && node.IsVfx
                && node.Playback != VfxPlaybackState.Unavailable)
            {
                playback = node.Playback;
                return true;
            }
            playback = VfxPlaybackState.Unavailable;
            return false;
        }
        public bool TryReadVfxState(
            nint address,
            out System.Numerics.Vector4 color,
            out System.Numerics.Vector3 intensity,
            out float speed)
        {
            color = _nodes.TryGetValue(address, out var node)
                ? node.Color
                : System.Numerics.Vector4.One;
            intensity = System.Numerics.Vector3.One;
            speed = 1f;
            return _nodes.TryGetValue(address, out var statedNode)
                && statedNode.IsVfx;
        }
        public void RestoreVfxState(
            nint address,
            System.Numerics.Vector4 color,
            System.Numerics.Vector3 intensity,
            float speed,
            bool resume) { }

        public bool TryRestoreVfxState(
            nint address, VfxStateSnapshot snapshot)
        {
            if (NoOpRestore)
                return false;
            if (!_nodes.TryGetValue(address, out var node) || !node.IsVfx)
                return false;
            node.Color = snapshot.Color;
            if (snapshot.Playback == VfxPlaybackState.Playing)
                ResumeVfx(address, snapshot.Speed);
            else
            {
                PauseVfx(address);
                SetVfxSpeed(address, snapshot.Speed);
                if (snapshot.Playback == VfxPlaybackState.Inactive)
                    node.Playback = VfxPlaybackState.Inactive;
            }
            return true;
        }

        public void WriteOpacity(nint address, float opacity)
        {
            if (_nodes.TryGetValue(address, out var node)) node.Opacity = opacity;
        }

        public bool OpacityReadable = true;
        public bool TryReadOpacity(nint address, out float opacity)
        {
            opacity = _nodes.TryGetValue(address, out var node) ? node.Opacity : 1f;
            return node != null && OpacityReadable;
        }

        private nint SpawnNode(string path, in Transform placement)
        {
            var address = _next++;
            LastSpawned = address;
            _nodes[address] = new Node
            {
                Placement = placement,
                Flags = 0,
                Visible = true,
                IsVfx = path.EndsWith(".avfx", StringComparison.OrdinalIgnoreCase),
                ResourceIdentity = path.EndsWith(".avfx", StringComparison.OrdinalIgnoreCase)
                    ? address
                    : nint.Zero,
                Playback = path.EndsWith(".avfx", StringComparison.OrdinalIgnoreCase)
                    ? VfxPlaybackState.Playing
                    : VfxPlaybackState.Unavailable,
            };
            return address;
        }

        public nint Spawn(string path, in Transform placement, out WorldObjectIncarnation identity)
        {
            var address = SpawnNode(path, placement);
            identity = address == nint.Zero ? default : new(address, address.ToInt64(),
                _nodes[address].ResourceIdentity, _nodes[address].IsVfx);
            return address;
        }

        public void Destroy(nint address)
        {
            Destroyed.Add(address);
            _nodes.Remove(address);
        }

        public bool TryDestroy(nint address)
        {
            if (FailFreshDestroy && address == LastSpawned)
                return false;
            Destroy(address);
            return true;
        }

        public nint Add(
            string path, Transform placement, byte flags = 0, bool visible = true,
            bool isVfx = false)
        {
            var address = _next;
            _next += 0x100;
            _nodes[address] = new Node
            {
                Path = path,
                Placement = placement,
                Flags = flags,
                Visible = visible,
                IsVfx = isVfx,
                ResourceIdentity = isVfx ? address : nint.Zero,
                Playback = isVfx ? VfxPlaybackState.Playing : VfxPlaybackState.Unavailable,
            };
            return address;
        }

        /// <summary>The address stops being a BG object — a zone streaming
        /// event, or the object simply going away under the claim.</summary>
        public void Kill(nint address) => _nodes.Remove(address);

        public void Replace(
            nint address, string path, Transform placement, bool isVfx = false)
        {
            _nodes[address] = new Node
            {
                Path = path,
                Placement = placement,
                Visible = true,
                IsVfx = isVfx,
                ResourceIdentity = isVfx ? address : nint.Zero,
                Playback = isVfx
                    ? VfxPlaybackState.Playing
                    : VfxPlaybackState.Unavailable,
            };
            _generations[address] = _generations.TryGetValue(address, out var prior)
                ? prior + 1
                : address.ToInt64() + 1;
        }

        public Transform PlacementOf(nint address) => _nodes[address].Placement;

        public void SetVfxPlayback(nint address, VfxPlaybackState state) =>
            _nodes[address].Playback = state;

        public VfxPlaybackState PlaybackOf(nint address) =>
            _nodes[address].Playback;

        public void SetVfxColor(nint address, Vector4 color) =>
            _nodes[address].Color = color;

        public Vector4 ColorOf(nint address) => _nodes[address].Color;

        public byte FlagsOf(nint address) => _nodes[address].Flags;

        public bool VisibleOf(nint address) => _nodes[address].Visible;

        public IReadOnlyList<WorldObjectRow> Enumerate()
        {
            var rows = new List<WorldObjectRow>(_nodes.Count);
            foreach (var (address, node) in _nodes)
                rows.Add(new WorldObjectRow(
                    address, node.Path, node.Placement, node.Flags, node.IsVfx));
            return rows;
        }

        public IReadOnlyList<nint> EnumerateLights() => [];

        public bool TryReadOutline(nint address, out byte outline)
        {
            if (_nodes.TryGetValue(address, out var node))
            {
                outline = node.Outline;
                return true;
            }
            outline = WorldObjectOutline.None;
            return false;
        }

        public void WriteOutline(nint address, byte outline)
        {
            if (_nodes.TryGetValue(address, out var node))
                node.Outline = outline;
        }

        public bool IsAlive(nint address) => _nodes.ContainsKey(address);

        public bool TryReleaseVfxClaim(WorldObjectIncarnation incarnation) =>
            true;

        public bool TryRead(nint address, out Transform placement)
        {
            if (_nodes.TryGetValue(address, out var node))
            {
                placement = node.Placement;
                return true;
            }
            placement = Transform.Identity;
            return false;
        }

        public Action? OnPlacement;
        public void Write(nint address, in Transform placement)
        {
            if (!_nodes.TryGetValue(address, out var node))
                return;
            node.Placement = placement;
            Writes++;
            OnPlacement?.Invoke();
        }

        public bool TryReadFlags(nint address, out byte flags)
        {
            if (_nodes.TryGetValue(address, out var node))
            {
                flags = node.Flags;
                return true;
            }
            flags = 0;
            return false;
        }

        public void WriteFlags(nint address, byte flags)
        {
            if (_nodes.TryGetValue(address, out var node))
                node.Flags = flags;
        }

        public bool TryReadVisible(nint address, out bool visible)
        {
            if (_nodes.TryGetValue(address, out var node))
            {
                visible = node.Visible;
                return true;
            }
            visible = false;
            return false;
        }

        public void WriteVisible(nint address, bool visible)
        {
            if (_nodes.TryGetValue(address, out var node))
                node.Visible = visible;
        }

        private sealed class Node
        {
            public string Path = string.Empty;
            public Transform Placement;
            public byte Flags;
            public bool Visible;
            public bool IsVfx;
            public nint ResourceIdentity;
            public Vector4 Color = Vector4.One;
            public VfxPlaybackState Playback = VfxPlaybackState.Unavailable;
            public float Speed = 1f;
            public float Opacity = 1f;
            public byte Outline = WorldObjectOutline.None;
        }
    }
}
