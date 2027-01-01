using System.Reflection;
using Dalamud.Plugin.Services;
using Poser.Application.Transforms;
using Poser.Domain.Companions;
using Poser.Domain.Integration;
using Poser.Game;
using Poser.Game.Integration;
using Poser.Domain.Actors;
using Poser.Domain.Identity;
using Poser.Application.Events;
using Poser.Application.Lifecycle;
using Poser.Game.Entities;
using Poser.Game.Services;
using Poser.Game.Core;
using NSubstitute;

namespace Poser.Game.Tests.Runtime;

public sealed class ActorSpawnServiceOwnershipTests
{
    [Fact]
    public void Fresh_spawn_clears_retained_appearance_inside_deferred_draw_window()
    {
        const int model = 4962;
        var actor = Actor(0x900);
        var native = new FakeNative(new(9, actor.Address, 900));
        var framework = NewFramework(out var tick);
        var appearance = Substitute.For<ISpawnAppearancePort>();
        var collections = Substitute.For<ISpawnCollectionPort>();
        collections.AssignPlayerCollection(actor.Address).Returns(IntegrationResult.Ok());
        var bus = new EventBus(null!);
        int requested = 0;
        using var service = NewService(native, Manager(actor), (_, _, id, _) => requested = id,
            framework, bus, appearance, collections);

        Assert.Same(actor, service.SpawnNewActor(false, model));
        Assert.Equal(model, requested);
        Assert.Empty(appearance.ReceivedCalls());
        tick();
        collections.Received().AssignPlayerCollection(actor.Address);
        appearance.Received().ResetSpawnAppearance(actor.Address);
        Assert.Null(native.DrawEnabled);
        tick();
        tick();
        Assert.True(native.DrawEnabled);
        Assert.Single(appearance.ReceivedCalls());

        native.Current = null;
        bus.Publish(new GPoseStateChangedEvent(false));
        Assert.Empty(service.OwnershipSnapshot);
        collections.Received().DiscardCollection(actor.Address);
    }

    [Fact]
    public void Duplicate_uses_only_the_original_source_and_target_through_both_providers()
    {
        var source = Actor(0x901);
        var actor = Actor(0x900);
        var original = new SpawnNativeDescriptor(5, source.Address, 901);
        foreach (var change in new[] { "none", "gone", "reused", "during collection", "target gone" })
        {
            var native = new FakeNative(new(9, actor.Address, 900)) { SourceDescriptor = original };
            var framework = NewFramework(out var tick);
            var appearance = Substitute.For<ISpawnAppearancePort>();
            var collections = Substitute.For<ISpawnCollectionPort>();
            collections.InheritCollection(source.Address, actor.Address).Returns(_ =>
            {
                if (change == "during collection") native.SourceDescriptor = null;
                return IntegrationResult.Ok();
            });

            using var service = NewService(native, Manager(actor),
                framework: framework, appearance: appearance, collections: collections);
            Assert.Same(actor, service.CloneActor(source));
            if (change == "gone") native.SourceDescriptor = null;
            if (change == "reused") native.SourceDescriptor = original with { LifetimeStamp = 1 };
            if (change == "target gone") native.Current = null;
            tick();
            Assert.Null(native.DrawEnabled);
            if (change == "none")
                appearance.Received(1).CopySpawnAppearance(source.Address, actor.Address);
            else
                Assert.Empty(appearance.ReceivedCalls());
            tick();
            tick();
            collections.Received(change is "none" or "during collection" ? 1 : 0)
                .InheritCollection(source.Address, actor.Address);
            if (change == "during collection") collections.Received().ReleaseCollection(actor.Address);
            Assert.Equal(change == "none", native.DrawEnabled == true);
            Assert.Equal(change == "none", native.Current.HasValue);
        }
    }

    [Fact]
    public void Model_redraw_invalidates_cached_skeletons_while_draw_is_down_not_after_address_reuse()
    {
        var actor = Actor(0x850);
        var native = new FakeNative(new(850, actor.Address, 850));
        var bus = new EventBus(null!);
        var framework = NewFramework(out var tick);
        var invalidated = new List<(EntityId Actor, bool? DrawEnabled)>();
        bus.Subscribe<ActorDrawInvalidatedEvent>(e => invalidated.Add((e.Actor, native.DrawEnabled)));
        using var service = NewService(native, Manager(actor), bus: bus, framework: framework);

        native.IsLifetimeAuthoritative = false;
        Assert.False(service.SetModelCharaId(actor, 5));
        Assert.Null(native.DrawEnabled);
        Assert.Equal(0, native.ModelId);
        Assert.Empty(invalidated);
        native.IsLifetimeAuthoritative = true;
        Assert.True(service.SetModelCharaId(actor, 5));
        Assert.Equal((actor.Id, (bool?)false), Assert.Single(invalidated));
        tick();
        Assert.True(native.DrawEnabled);
        Assert.True(service.SetModelCharaId(actor, 5)); // No teardown for an unchanged model.
        Assert.Single(invalidated);
        Assert.True(service.SetModelCharaId(actor, 0));
        Assert.Equal(2, invalidated.Count);
        Assert.Equal((actor.Id, (bool?)false), invalidated[1]);
        tick();
        Assert.True(native.DrawEnabled);
    }

    [Fact]
    public void Spawn_replacement_and_dispose_retry_keep_exact_ownership()
    {
        var liveActor = Actor(0x820);
        var liveNative = new FakeNative(new(820, liveActor.Address, 820));
        var bus = new EventBus(null!);
        using var service = NewService(liveNative, Manager(liveActor), bus: bus);
        Assert.Same(liveActor, service.SpawnNewActor(reserveCompanionSlot: false));
        liveNative.DeleteResult = false;
        bus.Publish(new GPoseStateChangedEvent(false));
        Assert.Equal(SpawnOwnershipState.PendingDelete, Assert.Single(service.OwnershipSnapshot).State);
        liveNative.DeleteResult = true;
        bus.Publish(new GPoseStateChangedEvent(false));
        Assert.Empty(service.OwnershipSnapshot);
    }

    [Fact]
    public void Clone_and_visibility_refuse_stale_or_reused_native_identity()
    {
        var actor = Actor(0x900);
        var native = new FakeNative(new(900, actor.Address, 900));
        using var service = NewService(native, Manager(actor));
        Assert.Null(service.CloneActor(Actor(0x901)));
        Assert.Same(actor, service.SpawnNewActor(reserveCompanionSlot: false));
        native.ExternallyDestroyCurrent();
        Assert.False(service.DestroyActor(actor));
        Assert.False(service.IsSpawnedActor(actor));
        Assert.Single(service.OwnershipSnapshot);
        // A reused slot no longer identifies the original actor.
        Assert.False(service.IsVisible(actor));
    }

    [Fact]
    public void Companion_readiness_skips_first_update_then_enables_exact_requested_child()
    {
        var actor = Actor(0x840);
        var native = new FakeNative(new(840, actor.Address, 840))
        {
            CompanionReady = true,
        };
        var framework = NewFramework(out var tick);
        using var service = NewService(
            native, Manager(actor), framework: framework);
        var requested = new CompanionAttachment(CompanionKind.Mount, 42);

        Assert.True(service.SetCompanion(actor, requested));
        Assert.Equal(requested, native.Companion);

        tick();

        Assert.Equal(0, native.CompanionReadinessChecks);
        Assert.False(native.CompanionDrawEnabled);

        tick();

        Assert.Equal(1, native.CompanionReadinessChecks);
        Assert.True(native.CompanionDrawEnabled);
    }

    private static IActor Actor(nint address) =>
        new ActorBase(new EntityId($"test-{address}"), "Test", address);

    private static ActorSpawnService NewService(
        FakeNative native,
        IActorManager manager,
        Action<SpawnOwnershipRecord, nint, int, string?>? mutate = null,
        IFramework? framework = null,
        EventBus? bus = null,
        ISpawnAppearancePort? appearance = null,
        ISpawnCollectionPort? collections = null) =>
        new(
            Substitute.For<IGPoseService>(),
            manager,
            bus ?? new EventBus(null!),
            native,
            () => (nint)0x100,
            null,
            framework,
            mutate ?? ((_, _, _, _) => { }),
            address => new EntityId($"test-{address}"),
            spawnAppearance: appearance, collections: collections);

    /// <summary>
    /// Gives each client-object slot a different object-table index (slot + 200).
    /// Production identity code must keep these two indices separate.
    /// </summary>
    private sealed class FakeClientObjectManager : IClientObjectManagerNative
    {
        public FakeClientObjectManager(SpawnNativeDescriptor occupant) =>
            Current = occupant;

        /// <summary>The single occupied slot, or null for an empty manager.
        /// Its <c>Index</c> is the slot; its object-table index is derived.</summary>
        public SpawnNativeDescriptor? Current { get; set; }

        /// <summary>Simulates the destruction notification observed by the adapter.</summary>
        public Action<nint, ushort?>? OnDestroyed { get; set; }

        public uint CreateBattleCharacter(uint index, byte param)
        {
            // Treat uint.MaxValue as a request for the seeded available slot.
            var slot = index == uint.MaxValue ? Current?.Index : (ushort)index;
            if (slot is not { } created || Current is not { } occupant
                || occupant.Index != created)
                return SpawnClientObjects.NoIndex;
            return created;
        }

        public ClientObjectSnapshot? GetObjectByIndex(ushort index)
        {
            if (Current is not { } current || current.Index != index)
                return null;
            return new ClientObjectSnapshot(
                current.Address,
                current.EntityId,
                (ushort)(current.Index + 200));
        }

        public uint GetIndexByObject(nint address) =>
            Current is { } current && current.Address == address
                ? current.Index
                : SpawnClientObjects.NoIndex;

        public void DeleteObjectByIndex(ushort index, byte param)
        {
            if (Current is not { } current || current.Index != index)
                return;
            Current = null;
            OnDestroyed?.Invoke(current.Address, index);
        }
    }

    /// <summary>
    /// Uses production SpawnClientObjects for creation, lookup, deletion, and
    /// destruction stamps. Drawing, companions, and model changes are simulated.
    /// </summary>
    private sealed class FakeNative : IActorSpawnNativeAdapter
    {
        public FakeNative(SpawnNativeDescriptor descriptor)
        {
            Com = new FakeClientObjectManager(descriptor);
            Objects = new SpawnClientObjects(Com);
            Com.OnDestroyed = Objects.Stamps.NoteDestroyed;
        }

        public FakeClientObjectManager Com { get; }
        public SpawnClientObjects Objects { get; }
        public SpawnLifetimeStamps Stamps => Objects.Stamps;
        public bool DeleteResult { get; set; } = true;

        public SpawnNativeDescriptor? Current
        {
            get => Com.Current;
            set => Com.Current = value;
        }

        public SpawnNativeDescriptor? SourceDescriptor { get; set; }
        public CompanionAttachment? Companion { get; set; }
        public bool CompanionReady { get; set; }
        public int CompanionReadinessChecks { get; private set; }
        public bool CompanionDrawEnabled { get; private set; }
        public int ModelId { get; set; }
        public bool? DrawEnabled { get; private set; }

        public bool IsAvailable => true;
        public bool IsLifetimeAuthoritative { get; set; } = true;
        public string? LifetimeAuthorityDetail => null;

        /// <summary>Records destruction while retaining the descriptor, simulating
        /// a replacement with the same slot, address, and entity ID.</summary>
        public void ExternallyDestroyCurrent()
        {
            if (Current is { } current)
                Stamps.NoteDestroyed(current.Address, current.Index);
        }

        public uint CreateBattleCharacter(byte reserveCompanionSlot) =>
            Objects.CreateBattleCharacter(reserveCompanionSlot);

        public ulong IndexDestructionStamp(ushort index) =>
            Objects.IndexDestructionStamp(index);

        public SpawnNativeDescriptor? ResolveByIndex(ushort index) =>
            SourceDescriptor is { } source && source.Index == index ? source : Objects.ResolveByIndex(index);

        public SpawnNativeDescriptor? ResolveActor(nint address) =>
            SourceDescriptor is { } source && source.Address == address ? source : Objects.ResolveActor(address);

        // Returning false injects a failed deletion without calling the object manager.
        public bool DeleteExact(SpawnNativeDescriptor descriptor) =>
            DeleteResult && Objects.DeleteExact(descriptor);

        private bool Gate(SpawnNativeDescriptor descriptor) => ResolveByIndex(descriptor.Index) == descriptor;

        public bool EnableDraw(SpawnNativeDescriptor descriptor)
        {
            if (!Gate(descriptor))
                return false;
            DrawEnabled = true;
            return true;
        }

        public bool SetAlpha(SpawnNativeDescriptor descriptor, float alpha) => Gate(descriptor);
        public float? ReadAlpha(SpawnNativeDescriptor descriptor) => Gate(descriptor) ? 1f : null;

        public bool CopyEquipmentVisibility(SpawnNativeDescriptor source, SpawnNativeDescriptor target) => true;
        public bool CopyDrawnAppearance(SpawnNativeDescriptor source, SpawnNativeDescriptor target) => true;

        public bool? IsReadyToDraw(SpawnNativeDescriptor descriptor) =>
            Gate(descriptor) ? true : null;

        public bool HasCompanionSlot(SpawnNativeDescriptor descriptor) =>
            descriptor != SourceDescriptor && Gate(descriptor);

        public bool TryReadCompanion(
            SpawnNativeDescriptor descriptor,
            out CompanionAttachment? attachment)
        {
            bool readable = Gate(descriptor);
            attachment = readable ? Companion : null;
            return readable;
        }

        public bool WriteCompanion(SpawnNativeDescriptor descriptor, CompanionKind kind, short id)
        {
            if (!Gate(descriptor))
                return false;
            Companion = id == 0
                ? null
                : new CompanionAttachment(kind, (ushort)id);
            return true;
        }

        public bool IsCompanionReady(SpawnNativeDescriptor descriptor, CompanionAttachment want)
        {
            CompanionReadinessChecks++;
            return Gate(descriptor) && Companion == want && CompanionReady;
        }

        public nint ReadCompanionAddress(SpawnNativeDescriptor descriptor) =>
            Gate(descriptor) && Companion is not null ? 0x5000 : nint.Zero;

        public bool EnableCompanionDraw(SpawnNativeDescriptor descriptor)
        {
            if (!Gate(descriptor))
                return false;
            CompanionDrawEnabled = true;
            return true;
        }

        public int? ReadModelCharaId(SpawnNativeDescriptor descriptor) =>
            Gate(descriptor) ? ModelId : null;

        public bool WriteModelCharaIdAndBeginRedraw(SpawnNativeDescriptor descriptor, int modelCharaId)
        {
            if (!Gate(descriptor))
                return false;
            ModelId = modelCharaId;
            DrawEnabled = false;
            return true;
        }
    }

    private static IActorManager Manager(IActor actor)
    {
        var manager = Substitute.For<IActorManager>();
        manager.Actors.Returns([actor]);
        manager.IsAvailable(actor).Returns(true);
        return manager;
    }

    private static IFramework NewFramework(out Action tick)
    {
        var framework = Substitute.For<IFramework>();
        framework.IsInFrameworkUpdateThread.Returns(true);
        var pending = new Queue<Action>();
        framework.RunOnTick(Arg.Any<Action>(), delayTicks: 1)
            .Returns(call =>
            {
                pending.Enqueue(call.Arg<Action>());
                return Task.CompletedTask;
            });
        tick = () =>
        {
            for (int count = pending.Count; count > 0; count--)
                pending.Dequeue()();
            framework.Update += Raise.Event<IFramework.OnUpdateDelegate>(framework);
        };
        return framework;
    }
}
