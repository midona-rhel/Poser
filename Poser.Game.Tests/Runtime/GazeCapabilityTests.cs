using NSubstitute;
using Dalamud.Game;
using Dalamud.Game.ClientState.Objects;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using Poser.Game;
using Poser.Domain.Scene;
using Poser.Application.Viewport;
using Poser.Application.Events;
using Poser.Application.Lifecycle;
using Poser.Game.Entities;
using Poser.Game.Services;
using StableActorId = Poser.Domain.Identity.ActorId;
using Poser.Game.Core;

namespace Poser.Game.Tests.Runtime;

public sealed class GazeCapabilityTests
{
    [Fact]
    public void Character_target_writes_use_the_gpose_clone_not_the_overworld_original()
    {
        using var scene = new GazeScene();

        scene.Service.SetGazeTarget(scene.Actor, scene.Target);
        scene.Service.SetGazeParts(scene.Actor, GazeTargetType.None);
        scene.Service.SetGazeParts(scene.Actor, GazeTargetType.Head);

        // Untoggling every channel clears the imposed id; retoggling restores it.
        Assert.Equal(
            new ulong[] { GazeScene.TargetId, 0, GazeScene.TargetId },
            scene.Factory.WrittenTargetIds());
        Assert.All(
            scene.WrittenAddresses(),
            address => Assert.Equal(scene.Actor.Address, address));
    }

    [Fact]
    public void A_despawned_remembered_target_is_kept_by_id_and_stops_enforcing()
    {
        using var scene = new GazeScene();
        scene.Service.SetGazeTarget(scene.Actor, scene.Target);

        scene.DespawnTarget();

        var state = scene.Service.GetGazeState(scene.Actor);
        Assert.True(state.TargetStale);
        Assert.Equal(GazeScene.TargetId, state.TargetId);
        Assert.Equal(GazeTargetMode.Entity, state.Mode);
        Assert.False(state.Active);
        Assert.Equal(GazeTargetType.None, scene.Written());

        // A target returning under the same id does not resume by itself.
        scene.RespawnTargetUnderTheSameId();
        Assert.True(scene.Service.GetGazeState(scene.Actor).TargetStale);
        Assert.Equal(GazeTargetType.None, scene.Written());
        Assert.Equal(new ulong[] { GazeScene.TargetId, 0 }, scene.Factory.WrittenTargetIds());

        // Choosing a live target lifts the stale mark.
        Assert.True(scene.Service.SetGazeTarget(scene.Actor, scene.Second).Success);
        state = scene.Service.GetGazeState(scene.Actor);
        Assert.False(state.TargetStale);
        Assert.Equal(GazeScene.SecondId, state.TargetId);
        Assert.Equal(GazeTargetType.All, scene.Written());
    }

    [Fact]
    public void Two_clones_sharing_a_game_object_id_hold_independent_gaze()
    {
        using var scene = new GazeScene();

        // The twin shares the source's GameObjectId but has its own stable actor ID.
        // It must remain a valid target for the source actor.
        Assert.True(scene.Service.SetGazeTarget(scene.Actor, scene.Twin).Success);
        Assert.True(scene.Service.SetGazeMode(scene.Twin, GazeTargetMode.Camera).Success);

        var actor = scene.Service.GetGazeState(scene.Actor);
        var twin = scene.Service.GetGazeState(scene.Twin);
        Assert.Equal(GazeTargetMode.Entity, actor.Mode);
        Assert.Equal<StableActorId?>(scene.TwinKey, actor.TargetActor);
        Assert.Equal(GazeTargetMode.Camera, twin.Mode);
        Assert.Null(twin.TargetActor);
        Assert.Equal(GazeTargetType.All, scene.Written());
        Assert.Equal(GazeTargetType.All, scene.Service.WrittenParts(scene.TwinKey));
        Assert.False(scene.Service.SetGazeTarget(scene.Actor, scene.Actor).Success);
    }

    [Fact]
    public void Leaving_GPose_and_reset_then_dispose_release_everything_once()
    {
        using var scene = new GazeScene();
        scene.Service.SetGazeTarget(scene.Actor, scene.Target);
        scene.Factory.EventBus.Publish(new GPoseExitingEvent());
        scene.Factory.EventBus.Publish(new GPoseStateChangedEvent(false));

        // Leaving GPose (or Poser unloading inside it) takes back the target gaze set.
        Assert.Equal(new ulong[] { GazeScene.TargetId, 0 }, scene.Factory.WrittenTargetIds());
        Assert.Equal(GazeTargetType.None, scene.Released());

        scene.Service.ResetGaze(scene.Actor);
        Assert.Equal(GazeTargetMode.None, scene.Service.GetGazeState(scene.Actor).Mode);
        scene.Service.Dispose();
        scene.Service.Dispose();
        Assert.Equal(1, Assert.IsType<TestHook>(Assert.Single(scene.Factory.Hooks)).DisposeCount);
    }

    private sealed class GazeScene : IDisposable
    {
        public const ulong TargetId = 0x1002;
        public const ulong SecondId = 0x1003;
        private const ulong SharedId = 0x1001;
        private readonly IEntityBindings _bindings = Substitute.For<IEntityBindings>();
        private readonly IObjectTable _table = Substitute.For<IObjectTable>();
        private readonly List<IGameObject> _bodies = [];
        private readonly StableActorId _targetKey = StableActorId.New();
        private readonly StableActorId _actorKey = StableActorId.New();
        public StableActorId TwinKey { get; } = StableActorId.New();
        public TestNativeFactory Factory { get; } = new();
        public GazeService Service { get; }
        public IActor Actor { get; }
        public IActor Target { get; }
        public IActor Second { get; }
        public IActor Twin { get; }

        public GazeScene()
        {
            // Searching by game ID would find the original outside GPose.
            var original = Body(SharedId, 3);
            _table.SearchById(SharedId).Returns(original);
            _table.GetEnumerator().Returns(_ => _bodies.GetEnumerator());
            Actor = Bind(_actorKey, Body(SharedId, 201));
            Target = Bind(_targetKey, Body(TargetId, 202));
            Second = Bind(StableActorId.New(), Body(SecondId, 203));
            Twin = Bind(TwinKey, Body(SharedId, 204));
            Service = new GazeService(
                Substitute.For<IGPoseService>(), Substitute.For<ICameraProjection>(), _table,
                Factory.EventBus, Substitute.For<ISigScanner>(), Substitute.For<IGameInteropProvider>(),
                Substitute.For<IPluginLog>(), null, Factory, _bindings,
                new Poser.Game.Posing.GazePoseFrames(Substitute.For<ISkeletonService>()));
        }

        // Gaze reads position and rotation directly from the character address.
        private readonly List<byte[]> _storage = [];

        private unsafe IGameObject Body(ulong id, ushort index)
        {
            var bytes = GC.AllocateArray<byte>(0x2000, pinned: true);
            _storage.Add(bytes);
            var body = Substitute.For<IGameObject>();
            fixed (byte* address = bytes)
                body.Address.Returns((nint)address);
            body.IsValid().Returns(true);
            body.GameObjectId.Returns(id);
            body.ObjectIndex.Returns(index);
            _bodies.Add(body);
            _table.CreateObjectReference(body.Address).Returns(body);
            return body;
        }

        private IActor Bind(StableActorId key, IGameObject body)
        {
            var actor = Substitute.For<IActor>();
            var address = body.Address;
            actor.Address.Returns(address);
            _bindings.GetActorId(actor).Returns(key);
            _bindings.Resolve(key).Returns(new BindingResult<IActor>(BindingStatus.Success, actor));
            return actor;
        }

        public GazeTargetType Written() => Service.WrittenParts(_actorKey);
        public GazeTargetType Released() => Service.PendingRelease(_actorKey);
        public IEnumerable<nint> WrittenAddresses() => Factory.TargetWrites.Select(write => write.Address);

        public void DespawnTarget()
        {
            _bodies.RemoveAll(body => body.Address == Target.Address);
            _bindings.Resolve(_targetKey).Returns(new BindingResult<IActor>(BindingStatus.Missing));
            Service.Reconcile();
        }

        public void RespawnTargetUnderTheSameId()
        {
            Bind(StableActorId.New(), Body(TargetId, 202));
            Service.Reconcile();
        }

        public void Dispose()
        {
            Service.Dispose();
            GC.KeepAlive(_storage);
        }
    }

    internal sealed class TestNativeFactory : IGazeNativeFactory
    {
        public EventBus EventBus { get; } = new(null!);
        public List<IGazeHook> Hooks { get; } = new();

        /// <summary>Character-target ID writes in call order, including zero to clear.</summary>
        public List<(nint Address, ulong TargetId)> TargetWrites { get; } = new();

        public ulong[] WrittenTargetIds() =>
            TargetWrites.ConvertAll(write => write.TargetId).ToArray();

        public void SetCharacterTargetId(nint characterAddress, ulong targetId) =>
            TargetWrites.Add((characterAddress, targetId));

        public nint ScanUpdateLookAt(ISigScanner scanner) => 1;

        public nint ScanActorLookAtLoop(ISigScanner scanner) => 2;

        public IGazeHook CreateActorLookAtHook(
            IGameInteropProvider hooks,
            nint address,
            GazeLoopDelegate detour)
        {
            var hook = new TestHook();
            Hooks.Add(hook);
            return hook;
        }
    }

    internal sealed class TestHook : IGazeHook
    {
        public int DisposeCount { get; private set; }

        public void Enable() { }

        public unsafe nint Original(ContainerInterface* args) => 0;

        public void Dispose() => DisposeCount++;
    }
}
