using System.Reflection;
using Poser.Application.Appearance;
using Poser.Application.Integration;
using Poser.Application.Tests.Integration;
using Poser.Application.Lifecycle;
using Poser.Application.Posing;
using Poser.Domain.Presentation;
using Poser.Domain.Transforms;
using Poser.Application.Transforms;
using Poser.Domain.Identity;
using Poser.Domain.Integration;
using Poser.Domain.Operations;

namespace Poser.Application.Tests.Appearance;

public sealed class AppearanceControlTests
{
    [Fact]
    public void Only_successful_outfit_edits_are_owned_and_can_be_undone()
    {
        var f = new Fixture();
        var actor = f.Runtime.Actor;
        var before = f.Runtime.ReadWardrobe();
        f.Runtime.RefuseSlot = EquipSlot.Head;
        Assert.False(f.Wardrobe.SetItem(actor, EquipSlot.Head, 99, 3, 4, "Item").Success);
        Assert.True(f.Wardrobe.SetOutfit(actor, "Outfit", _ => null).Success);
        Assert.False(f.Integration.OverridesFor(actor).DesignOwned);
        Assert.False(f.History.CanUndo);
        f.Runtime.RefuseSlot = EquipSlot.Body;
        Assert.False(f.Wardrobe.SetOutfit(actor, "Outfit", _ => new(99, 3, 4)).Success);
        Assert.True(f.Integration.OverridesFor(actor).DesignOwned);
        Assert.Equal(before.Slot(EquipSlot.Body), f.Runtime.Slots[EquipSlot.Body]);
        var after = f.Runtime.ReadWardrobe();
        var step = Assert.IsType<JournalStep>(f.History.PeekUndo());
        f.Runtime.Refuse = true;
        Assert.False(step.Undo());
        // A plain write refusal is permanent: retried once, then dropped.
        Assert.Equal(RefusalAction.DropOnRepeat, RefusalPolicy.Decide(step));
        Assert.Equal("Write refused", step.FailureDetail!());
        EqualWardrobe(after, f.Runtime.ReadWardrobe());
        f.Runtime.Refuse = false;
        Assert.True(step.Undo());
        EqualWardrobe(before, f.Runtime.ReadWardrobe());
        Assert.True(step.Redo());
        EqualWardrobe(after, f.Runtime.ReadWardrobe());
    }

    [Fact]
    public void Body_change_captures_fresh_values_and_owns_its_redo_input()
    {
        var f = new Fixture();
        _ = f.Customize.Read(f.Runtime.Actor);
        f.Runtime.NormalizeBody = true;
        f.Runtime.Customize[CustomizeKey.Gender] = 1;
        f.Runtime.Customize[CustomizeKey.BustSize] = 100;
        var desired = new Dictionary<CustomizeKey, int> { [CustomizeKey.Gender] = 0 };
        Assert.True(f.Customize.SetBody(f.Runtime.Actor, desired, "Swap gender").Success);
        desired[CustomizeKey.Gender] = 7;
        var step = Assert.IsType<JournalStep>(f.History.PeekUndo());
        Assert.Equal(0, f.Runtime.Customize[CustomizeKey.BustSize]);
        // Undo restores the values the provider normalized, not only the requested key.
        Replay(step, true);
        Assert.Equal(1, f.Runtime.Customize[CustomizeKey.Gender]);
        Assert.Equal(100, f.Runtime.Customize[CustomizeKey.BustSize]);
        Replay(step, false);
        Assert.Equal(0, f.Runtime.Customize[CustomizeKey.Gender]);
    }

    [Fact]
    public void Pending_appearance_capture_refuses_undo_without_mutation_then_can_retry()
    {
        var f = new Fixture();
        Assert.True(f.Customize.SetBody(f.Runtime.Actor,
            new Dictionary<CustomizeKey, int> { [CustomizeKey.Gender] = 1 }, "Swap gender").Success);
        var step = Assert.IsType<JournalStep>(f.History.PeekUndo());
        f.CaptureFailure = true;
        Assert.False(step.Undo());
        Assert.Equal(1, f.Runtime.Customize[CustomizeKey.Gender]);
        Assert.Equal(RefusalAction.Keep, RefusalPolicy.Decide(step));
        Assert.Equal("State unavailable", step.FailureDetail!());
        f.CaptureFailure = false;
        Replay(step, true);
        Assert.Equal(0, f.Runtime.Customize[CustomizeKey.Gender]);
        Replay(step, false);
        Assert.Equal(1, f.Runtime.Customize[CustomizeKey.Gender]);
    }

    private static void Replay(JournalStep step, bool undo)
    {
        Assert.True(undo ? step.Undo() : step.Redo());
        GestureResult? result = null;
        step.CompleteReplay!(undo, () => true, TestContext.Current.CancellationToken, r => result = r);
        Assert.True(result?.Success);
    }

    private static void EqualWardrobe(WardrobeState expected, WardrobeState actual)
    {
        Assert.Equal(expected.Facewear, actual.Facewear);
        Assert.Equal(expected.HatVisible, actual.HatVisible);
        Assert.Equal(expected.Slots, actual.Slots);
    }

    private sealed class Fixture : ISessionGenerationSource, IActorStateSnapshots, IActorReplacements
    {
        // Nothing in these tests removes an actor.
        public Func<ActorId?> Track(ActorId actor) => () => actor;
        public SessionGeneration? ActiveSessionGeneration { get; } = SessionGeneration.New();
        public EditHistory History { get; } = new();
        public RuntimeProxy Runtime { get; }
        public bool CaptureFailure;
        public IWardrobeControl Wardrobe { get; }
        public ICustomizeControl Customize { get; }
        public IntegrationSelectors Integration { get; }

        public Fixture()
        {
            var port = DispatchProxy.Create<IIntegrationRuntimeFake, RuntimeProxy>();
            Runtime = (RuntimeProxy)(object)port;
            Integration = new IntegrationGraph(port, null!, this).Selectors;
            var disruptive = new DisruptiveSteps(History, this, new ValueJournal(History), this);
            var journal = new ValueJournal(History);
            Wardrobe = new WardrobeSession(journal, Integration, disruptive, this);
            Customize = new CustomizeSession(journal, Integration, disruptive, this);
        }

        public IntegrationValue<ActorStateSnapshot> Capture(ActorId actor) =>
            CaptureFailure ? IntegrationValue<ActorStateSnapshot>.Fail("State unavailable") :
            IntegrationValue<ActorStateSnapshot>.Ok(new(actor, ActiveSessionGeneration!.Value,
                new(actor.LogicalId, new Dictionary<CustomizeKey, int>(Runtime.Customize), []),
                new(0, new(null, null, null, null, null), PresentationOverrides.None, null, null)));
        public void Restore(ActorStateSnapshot snapshot, Func<bool> current, CancellationToken cancellation,
            Action<GestureResult> completed)
        {
            if (!current() || cancellation.IsCancellationRequested) { completed(GestureResult.Fail("Cancelled")); return; }
            Runtime.Customize.Clear();
            foreach (var pair in (Dictionary<CustomizeKey, int>)snapshot.Pose.Pose)
                Runtime.Customize[pair.Key] = pair.Value;
            completed(GestureResult.Ok());
        }
        public void WaitForReset(ActorId actor, Func<bool> current, CancellationToken cancellation,
            Action<GestureResult> completed) => throw new NotSupportedException();
    }

    public class RuntimeProxy : DispatchProxy
    {
        public ActorId Actor = ActorId.New();
        public bool Refuse;
        public bool NormalizeBody;
        public EquipSlot? RefuseSlot;
        public Dictionary<EquipSlot, WardrobeSlot> Slots { get; } = new()
        {
            [EquipSlot.Head] = new(10, 1, 2), [EquipSlot.Body] = new(20, 0, 0),
        };
        public Dictionary<CustomizeKey, int> Customize { get; } = new() { [CustomizeKey.Gender] = 0 };
        private ulong _facewear = 3;
        private bool _hatVisible = true;
        public WardrobeState ReadWardrobe() => new(new Dictionary<EquipSlot, WardrobeSlot>(Slots),
            _facewear, _hatVisible, false, true, true);

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case nameof(IIntegrationRuntimeFake.IsResolvable): return (ActorId)args![0]! == Actor;
                case nameof(IIntegrationRuntimeFake.ProbeGlamourerAccess): return GlamourerAccess.Editable;
                case nameof(IIntegrationRuntimeFake.CaptureGlamourerState): return IntegrationValue<string>.Ok("baseline");
                case nameof(IIntegrationRuntimeFake.GetActorName): return IntegrationValue<string>.Ok("Actor");
                case nameof(IIntegrationRuntimeFake.GetWardrobeState): return IntegrationValue<WardrobeState>.Ok(ReadWardrobe());
                case nameof(IIntegrationRuntimeFake.GetCustomizeState):
                    return IntegrationValue<CustomizeState>.Ok(new(new Dictionary<CustomizeKey, int>(Customize), 0));
                case nameof(IIntegrationRuntimeFake.GetGlamourerStateJson):
                    return IntegrationValue<string>.Fail("State unavailable");
            }
            if (Refuse || method.Name == nameof(IIntegrationRuntimeFake.SetItem) && (EquipSlot)args![1]! == RefuseSlot)
                return IntegrationResult.Fail("Write refused");
            switch (method.Name)
            {
                case nameof(IIntegrationRuntimeFake.SetItem):
                    Slots[(EquipSlot)args![1]!] = new((ulong)args[2]!, (byte)args[3]!, (byte)args[4]!);
                    break;
                case nameof(IIntegrationRuntimeFake.SetFacewear): _facewear = (ulong)args![1]!; break;
                case nameof(IIntegrationRuntimeFake.SetMetaSwitch): _hatVisible = (bool)args![2]!; break;
                case nameof(IIntegrationRuntimeFake.SetCustomize):
                    foreach (var (key, value) in (IReadOnlyDictionary<CustomizeKey, int>)args![1]!) Customize[key] = value;
                    if (NormalizeBody && Customize[CustomizeKey.Gender] == 0)
                        Customize[CustomizeKey.BustSize] = 0;
                    break;
                default: throw new NotSupportedException(method.Name);
            }
            return IntegrationResult.Ok();
        }
    }
}
