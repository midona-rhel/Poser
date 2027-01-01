using NSubstitute;
using System.Numerics;
using Poser.Application.Scene;
using Poser.Application.Selection;
using Poser.Application.Transforms;
using Poser.Domain;
using Poser.Domain.Companions;
using Poser.Domain.Identity;
using Poser.Domain.Presentation;
using Poser.Domain.Scene;
using Poser.Domain.Transforms;
using Poser.Domain.Posing;
using Poser.Application.Presentation;
using Poser.Game.Journal;
using Poser.Game.Lighting;
using Poser.Game.Presentation;
using Poser.Game.Scene;
using Poser.Domain.Actors;
using Poser.Game.Entities;
using Poser.Game.Services;

namespace Poser.Game.Tests.Scene;

/// <summary>
/// Exercises creation and removal in the shared edit history. When undo
/// recreates an entity, earlier edits must resolve its replacement instance.
/// </summary>
public sealed class SceneLifecycleHistoryTests
{
    [Fact]
    public void Posed_copy_waits_for_the_profile_and_freezes_only_the_copy_on_spawn_and_redo()
    {
        foreach (var profile in new[] { "none", "immediate", "deferred" })
        {
            var world = new World();
            var actors = world.Actors;
            var source = actors.Spawn("Actor 1")!;
            actors.Edit(source, Posed(Vector3.One, visible: true));
            if (profile != "none") actors.SetBodyProfile(source, "original");
            if (profile == "deferred") actors.DeferredProfileApplications = new();

            var copy = world.Lifecycle.SpawnActor("Copy pose", () => actors.Spawn("Actor 2"), source, withPose: true)!;
            CheckCopy(copy);
            Assert.True(world.Undo());
            actors.SetBodyProfile(source, "later");
            actors.CopyOperations.Clear();
            Assert.True(world.Redo());
            CheckCopy(actors.Live.Single(a => !ReferenceEquals(a, source)));

            void CheckCopy(IActor actor)
            {
                if (actors.DeferredProfileApplications is { } pending)
                {
                    Assert.Equal(["profile"], actors.CopyOperations);
                    Assert.Single(pending)();
                    pending.Clear();
                }
                if (profile != "none")
                {
                    Assert.Equal("original", actors.BodyProfileOf(actor));
                    Assert.Equal(["profile", "pose"], actors.CopyOperations);
                }
                Assert.True(actors.StateOf(actor).FreezePoseOnRestore);
                Assert.False(actors.StateOf(source).FreezePoseOnRestore);
            }
        }
    }

    [Fact]
    public void Posed_duplicate_restores_when_the_deferred_capture_lands()
    {
        var world = new World();
        var source = world.Actors.Spawn("Source")!;
        var sourcePose = Posed(new Vector3(1, 2, 3), visible: true);
        world.Actors.Edit(source, sourcePose);
        world.Actors.DeferredCaptures = new();
        var copy = world.Lifecycle.SpawnActor("Copy pose",
            () => world.Actors.Spawn("Copy"), source, withPose: true)!;

        // The copy waits for the source pose before restoring it.
        Assert.False(world.Actors.StateOf(copy).FreezePoseOnRestore);
        var capture = Assert.Single(world.Actors.DeferredCaptures);
        capture(sourcePose);
        Assert.True(world.Actors.StateOf(copy).FreezePoseOnRestore);
        // The copy stands where its source stands.
        Assert.Equal(sourcePose.Placement, world.Actors.StateOf(copy).Placement);

        // A failed read leaves the copy as spawned and says so.
        world.Actors.DeferredCaptures.Clear();
        var second = world.Lifecycle.SpawnActor("Copy pose",
            () => world.Actors.Spawn("Copy"), source, withPose: true)!;
        Assert.Single(world.Actors.DeferredCaptures)(null);
        Assert.False(world.Actors.StateOf(second).FreezePoseOnRestore);
        Assert.Contains(world.Actors.Notes, note => note.Contains("could not be read"));
    }

    [Fact]
    public void Prop_transform_history_rebinds_after_removal()
    {
        var world = new World();
        var prop = (FakeProp)world.Lifecycle.SpawnProp(Apple)!;
        TransformTargetId Current() => TransformTargetId.ForProp(((FakeProp)Assert.Single(world.Props.Live)).StableId);
        var oldTarget = TransformTargetId.ForProp(prop.StableId);
        var state = new TransformTargetState(oldTarget, PoseTransform.Identity, new BonePose(), false);
        world.History.Append(new TransformPatch("Move entity", [state], [state]));
        world.Lifecycle.DestroyProp(prop);
        world.History.Reconcile(_ => false);
        Assert.True(world.Undo());
        var newTarget = Current();
        Assert.NotEqual(oldTarget, newTarget);
        var patch = Assert.IsType<TransformPatch>(world.History.PeekUndo());
        Assert.Equal(newTarget, Assert.Single(patch.Before).Target);
        world.History.CommitUndo(patch);
        Assert.True(world.Undo());
        world.History.Reconcile(_ => false);
        Assert.True(world.Redo());
        var thirdTarget = Current();
        Assert.NotEqual(newTarget, thirdTarget);
        Assert.Equal(thirdTarget, Assert.Single(Assert.IsType<TransformPatch>(world.History.PeekRedo()).After).Target);
    }

    [Fact]
    public void Borrowed_light_edits_survive_release_and_repeated_restoration()
    {
        var world = new World();
        var light = Borrow(world);
        var id = LightId.New();
        var values = new EntityValues<LightId>(new ValueJournal(world.History), new HandleValuePort<LightId, ILight>(
            exact => exact == id && world.Lighting.Lights.Contains(light) ? light : null, SelectionId.ForLight,
            l => l.IsValid, world.Lifecycle, LightAccessors.Create(world.Lighting), "Gone"), "Gone");
        Assert.True(values.Set(id, LightProperties.Intensity, 7f).Success);
        Assert.True(values.Set(id, LightProperties.IsOn, false).Success);
        world.Lifecycle.DestroyLight(light);
        for (int i = 0; i < 3; i++)
        {
            Assert.True(world.Undo()); // release
            var restored = Assert.Single(world.Lighting.Lights);
            Assert.NotSame(light, restored);
            Assert.Equal(LightOwnership.World, restored.Ownership);
            Assert.Equal(7, restored.Intensity);
            Assert.False(restored.IsOn);
            Assert.True(world.Undo()); // off
            Assert.True(restored.IsOn);
            Assert.True(world.Undo()); // intensity
            Assert.Equal(1, restored.Intensity);
            Assert.True(world.Undo()); // acquire
            Assert.Empty(world.Lighting.Lights);
            Assert.True(world.Redo());
            Assert.True(world.Redo());
            Assert.True(world.Redo());
            restored = Assert.Single(world.Lighting.Lights);
            Assert.Equal(7, restored.Intensity);
            Assert.False(restored.IsOn);
            Assert.True(world.Redo());
            Assert.Empty(world.Lighting.Lights);
        }
    }

    [Fact]
    public void Released_light_cannot_reclaim_a_different_incarnation_at_the_same_address()
    {
        var world = new World();
        var light = Borrow(world);
        world.Lifecycle.DestroyLight(light);
        world.Lighting.Source = world.Lighting.Source with { Generation = 2 };
        Assert.False(world.Undo());
        Assert.Empty(world.Lighting.Lights);
        Assert.StartsWith("Release light", world.History.UndoDescription);
    }

    [Fact]
    public void Owned_actor_removal_restores_latest_state_without_its_creation_entry()
    {
        var world = new World();
        int spawns = 0;
        var actor = world.Lifecycle.SpawnActor("Add", () =>
        {
            spawns++;
            return world.Actors.Spawn("Imported");
        })!;
        world.History.Clear();
        actor.Name = "Authored actor";
        var authored = Posed(new Vector3(12, 3, -4), visible: false);
        world.Actors.Edit(actor, authored);

        Assert.True(world.Lifecycle.DespawnActor(actor));
        Assert.Empty(world.Actors.Live);
        Assert.Empty(world.Actors.Notes);
        for (int i = 0; i < 2; i++)
        {
            Assert.True(world.Undo());
            var restored = Assert.Single(world.Actors.Live);
            Assert.Equal("Authored actor", restored.Name);
            Assert.Equal(authored, world.Actors.StateOf(restored));
            Assert.Same(restored, ((IEntityHistoryResolver<IActor>)world.Lifecycle).Resolve(actor));
            Assert.True(world.Redo());
            Assert.Empty(world.Actors.Live);
        }
        Assert.Equal(1, spawns); // Restore recreates the body, never replays the clone source.
    }

    [Fact]
    public void Scene_replay_rebinds_later_actor_removal_to_its_new_instance()
    {
        var world = new World();
        var original = world.Actors.Spawn("Imported")!;
        Assert.True(world.Lifecycle.DespawnActor(original));
        Assert.True(world.Undo());
        var restored = Assert.Single(world.Actors.Live);
        world.Actors.DestroyActor(restored);
        var replayed = world.Actors.Spawn("Reloaded")!;
        var bindings = (IEntityHistoryBinding<IActor>)world.Lifecycle;
        bindings.BindReplacement(original, replayed);

        Assert.Same(replayed, bindings.Resolve(original));
        Assert.Same(replayed, bindings.Resolve(restored));
        Assert.True(world.Redo());
        Assert.Empty(world.Actors.Live);
        Assert.True(world.Undo());
        Assert.Equal("Reloaded", Assert.Single(world.Actors.Live).Name);
    }

    [Fact]
    public void Refusals_do_not_add_history_or_discard_the_previous_entry()
    {
        var world = new World
        {
            Lighting = { RefuseSpawn = true },
            Props = { RefuseSpawn = true },
        };

        Assert.Null(world.Lifecycle.SpawnLight(LightKind.Spot));
        Assert.Null(world.Lifecycle.SpawnProp(Apple));
        Assert.False(world.History.CanUndo);

        var actor = world.Lifecycle.SpawnActor("Add actor", () => world.Actors.Spawn("Lead"))!;
        Assert.Equal("Add actor", world.History.UndoDescription);
        world.Actors.RefuseDestroy = true;
        world.Lifecycle.DespawnActor(actor);
        Assert.Single(world.Actors.Live);
        Assert.Equal("Add actor", world.History.UndoDescription);

        // A refused borrowed-light release keeps both the claim and its history.
        var light = Borrow(world);
        var acquisition = world.History.PeekUndo();
        world.Lighting.RefuseDestroy = true;
        world.Lifecycle.DestroyLight(light);
        Assert.Same(light, Assert.Single(world.Lighting.Lights));
        Assert.Same(acquisition, world.History.PeekUndo());
    }

    /// <summary>Borrows the fake's world light the way WorldBorrowing does:
    /// the lighting service captures it and the lifecycle records the claim.</summary>
    private static ILight Borrow(World world) =>
        world.Lifecycle.RecordSpawnedLight("Acquire world light",
            world.Lighting.CaptureWorldLight(world.Lighting.Source))!;

    private static ActorState Posed(Vector3 position, bool visible)
    {
        var placement = Transform.Identity;
        placement.Position = position;
        return new ActorState(placement, visible, new Poser.Documents.Files.PoseFile());
    }

    private static readonly PropModel Apple =
        new("Apple", 9001, 249, 1, "The default prop");

    private sealed class World
    {
        public EditHistory History { get; }
        public FakeLighting Lighting { get; } = new();
        public FakeActors Actors { get; } = new();
        public FakeProps Props { get; } = new();
        public SceneLifecycleHistory Lifecycle { get; }
        private readonly UndoJournal _journal;

        public World()
        {
            History = new EditHistory();
            var gestures = new TransformGestureService(
                new SceneSession(new CurrentSelection()), Substitute.For<ITransformRuntimePort>(), History);
            _journal = new UndoJournal(gestures, _ => true, Substitute.For<IUserNotices>());
            Lifecycle = new SceneLifecycleHistory(
                History, Lighting, null!, Actors, Props, null!,
                null!, Lighting.Target, _ => null,
                prop => prop is FakeProp { IsValid: true } fake ? TransformTargetId.ForProp(fake.StableId) : null,
                _ => null);
        }

        public bool Undo() => _journal.Undo().Success;
        public bool Redo() => _journal.Redo().Success;
    }

    private sealed class FakeLighting : ILightingService
    {
        private readonly List<ILight> _lights = new();
        private readonly Dictionary<ILight, LightId> _ids = new();
        private readonly Dictionary<ILight, WorldLightCandidate> _sources = new();
        public WorldLightCandidate Source = new(0x1234, Generation: 1);
        public TransformTargetId? Target(ILight light)
        {
            if (!light.IsValid || !_lights.Contains(light)) return null;
            if (!_ids.TryGetValue(light, out var id)) _ids[light] = id = LightId.New();
            return TransformTargetId.ForLight(id);
        }

        public bool RefuseSpawn { get; set; }
        public IReadOnlyList<ILight> Live => _lights;
        public bool RefuseDestroy { get; set; }

        public bool IsAvailable => true;
        public IReadOnlyList<ILight> Lights => _lights;
        public IReadOnlyList<LightGobo> Gobos => Array.Empty<LightGobo>();
        public void Dispose() { }

        public ILight? SpawnLight(LightKind kind)
        {
            if (RefuseSpawn)
                return null;
            var light = NewLight(LightOwnership.Spawned);
            light.Kind = kind;
            _lights.Add(light);
            return light;
        }

        public ILight? CloneLight(ILight source) => SpawnLight(source.Kind);

        public void DestroyLight(ILight light)
        {
            if (RefuseDestroy) return;
            _lights.Remove(light);
            light.IsValid.Returns(false);
        }

        public ILight AddBorrowed()
        {
            var light = NewLight(LightOwnership.World);
            _lights.Add(light);
            return light;
        }

        public void DestroyAllLights() => _lights.Clear();

        public bool IsSpawnedLight(ILight light) =>
            light.Ownership == LightOwnership.Spawned;

        public void ReleaseLight(ILight light) => _lights.Remove(light);
        public Outcome ApplyGobo(ILight light, string? path, bool catalogOnly = false) => new(string.IsNullOrEmpty(path));
        public IReadOnlyList<WorldLightCandidate> GetWorldLightCandidates() =>
            Array.Empty<WorldLightCandidate>();
        public ILight? CaptureWorldLight(WorldLightCandidate candidate)
        {
            if (candidate != Source || _lights.Any(l => l.Ownership == LightOwnership.World)) return null;
            var light = AddBorrowed();
            _sources[light] = candidate;
            return light;
        }
        public WorldLightCandidate? GetWorldSource(ILight light) =>
            _sources.TryGetValue(light, out var source) ? source : null;
    }

    private static ILight NewLight(LightOwnership ownership)
    {
        var light = Substitute.For<ILight>();
        light.Ownership.Returns(ownership);
        light.IsValid.Returns(true);
        light.Name = "Light";
        light.IsOn = true;
        light.Transform = Transform.Identity;
        light.Intensity = 1f;
        return light;
    }

    private sealed class FakeProps : IPropRemoveRestore
    {
        private readonly List<object> _props = new();

        public bool RefuseSpawn { get; set; }
        public IReadOnlyList<object> Live => _props;
        public IReadOnlyList<object> Props => _props.ToList();

        public object? Spawn(PropModel model)
        {
            if (RefuseSpawn)
                return null;
            var prop = new FakeProp
            {
                State = new PropState(model.Name, model, Transform.Identity, true, Vector4.One),
            };
            _props.Add(prop);
            return prop;
        }

        public bool IsLive(object prop) => ((FakeProp)prop).IsValid;

        public void Destroy(object prop)
        {
            _props.Remove(prop);
            ((FakeProp)prop).IsValid = false;
        }

        public PropState Read(object prop) => ((FakeProp)prop).State;

        public void Apply(object prop, PropState state) =>
            ((FakeProp)prop).State = ((FakeProp)prop).State with
            {
                Name = state.Name,
                Transform = state.Transform,
                Visible = state.Visible,
            };
    }

    private sealed class FakeProp : IPropHandle
    {
        public PropId StableId { get; } = new(Guid.NewGuid(), 1);
        public bool IsValid { get; set; } = true;
        public PropState State { get; set; }
        public int Id => 0;
        public nint Address => 0;
        public string Name { get => State.Name; set => State = State with { Name = value }; }
        public PropModel Model => State.Model;
        public bool Visible { get => State.Visible; set => State = State with { Visible = value }; }
        public Vector4 Tint { get => State.Tint; set => State = State with { Tint = value }; }
        public Transform Transform { get => State.Transform; set => State = State with { Transform = value }; }
        public Vector3 Position { get => Transform.Position; set { var t = Transform; t.Position = value; Transform = t; } }
        public Quaternion Rotation { get => Transform.Rotation; set { var t = Transform; t.Rotation = value; Transform = t; } }
        public Vector3 Scale { get => Transform.Scale; set { var t = Transform; t.Scale = value; Transform = t; } }
        public bool Respawn(PropModel model, out string? detail)
        {
            State = State with { Model = model };
            detail = null;
            return IsValid;
        }
        public void Destroy() => IsValid = false;
    }

    private sealed class FakeActors : IActorRemoveRestore
    {
        public string GetName(object actor) => ((IActor)actor).Name;
        public void SetName(object actor, string name) => ((IActor)actor).Name = name;
        public void NameCreated(object actor, string seed) => SetName(actor,
            EntityNames.Next(seed, _actors.Where(x => !ReferenceEquals(x, actor)).Select(x => x.Name)));

        private readonly List<IActor> _actors = new();

        /// <summary>Actor state used to check capture and restoration without native actors.</summary>
        private readonly Dictionary<IActor, ActorState> _states =
            new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<IActor, string> _bodyProfiles =
            new(ReferenceEqualityComparer.Instance);

        private int _next;

        public IReadOnlyList<IActor> Live => _actors;
        public bool RefuseDestroy { get; set; }

        /// <summary>Messages reported through the lifecycle port.</summary>
        public List<string> Notes { get; } = new();
        public List<string> CopyOperations { get; } = new();
        public List<Action>? DeferredProfileApplications { get; set; }

        public IActor? Spawn(string name)
        {
            var actor = new ActorBase(
                new EntityId($"{name}-{_next++}"),
                name,
                (nint)(_next + 1),
                ActorKind.Player);
            _actors.Add(actor);
            _states[actor] = new ActorState(Transform.Identity, true, null);
            return actor;
        }

        /// <summary>What the user made of a live actor after it was spawned.
        /// </summary>
        public void Edit(IActor actor, ActorState state) => _states[actor] = state;

        public void SetBodyProfile(IActor actor, string profile) => _bodyProfiles[actor] = profile;

        public string? BodyProfileOf(IActor actor) =>
            _bodyProfiles.TryGetValue(actor, out var profile) ? profile : null;

        public ActorState StateOf(IActor actor) => _states[actor];

        /// <summary>Removes the actor without recording a lifecycle history entry.</summary>
        public void DestroyActor(IActor actor) => Destroy(actor);

        public bool IsSpawned(object actor) => _actors.Contains((IActor)actor);

        public bool Destroy(object actor)
        {
            if (RefuseDestroy)
                return false;
            _states.Remove((IActor)actor);
            _bodyProfiles.Remove((IActor)actor);
            return _actors.Remove((IActor)actor);
        }

        public void WhenPosable(object actor, Action<object> act) => act(actor);

        public bool IsRestoring => false;
        public Action HoldRestore() => static () => { };
        public void ForgetRestores() { }

        public BodyProfileCopy? CaptureBodyProfile(IActor source)
        {
            if (!_bodyProfiles.TryGetValue(source, out var profile))
                return null;
            return (target, applied, _) =>
            {
                _bodyProfiles[target] = profile;
                CopyOperations.Add("profile");
                if (DeferredProfileApplications is { } deferred)
                    deferred.Add(applied);
                else
                    applied();
            };
        }

        /// <summary>When set, stores pose-capture callbacks until the test completes them.</summary>
        public List<Action<ActorState?>>? DeferredCaptures { get; set; }

        public void CapturePoseForCopy(object actor, Action<ActorState?> done)
        {
            if (DeferredCaptures is { } waiting) waiting.Add(done);
            else done(Read(actor) with { Runtime = null });
        }

        public ActorState Read(object actor) => _states[(IActor)actor];

        public IActor? Recreate(ActorState state) => Spawn("Fresh body");

        public void Restore(object actor, ActorState state, Func<bool>? stillCurrent = null, Action<string?>? completed = null)
        {
            if (stillCurrent?.Invoke() != false)
            {
                CopyOperations.Add("pose");
                _states[(IActor)actor] = state;
            }
            completed?.Invoke(null);
        }

        public void Note(string detail) => Notes.Add(detail);
    }
}
