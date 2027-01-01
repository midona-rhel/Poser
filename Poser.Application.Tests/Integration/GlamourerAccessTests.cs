using Poser.Application.Appearance;
using Poser.Application.Posing;
using Poser.Application.Transforms;
using System.Reflection;
using Poser.Application.Integration;
using Poser.Application.Lifecycle;
using Poser.Domain.Identity;
using Poser.Domain.Integration;
using Poser.Domain.Operations;

namespace Poser.Application.Tests.Integration;

public sealed class GlamourerAccessTests
{
    [Fact]
    public async Task History_restores_captured_appearance_and_collection_after_source_changes()
    {
        var (session, port) = Create();
        var actor = ActorId.New();
        const string authored = "{\"Customize\":{\"Hair\":17},\"Equipment\":{\"Head\":{\"ItemId\":42,\"Stain\":3}}}";
        port.StateResult = IntegrationValue<string>.Ok(authored);
        var saved = session.TryCaptureHistory(actor).Value!;
        port.StateResult = IntegrationValue<string>.Ok("{}");
        var replacement = ActorId.New();
        Assert.True((await session.RestoreHistoryAndWait(replacement, saved, () => true, CancellationToken.None)).Success);
        Assert.Equal(authored, port.AppliedState);
        Assert.Equal(replacement, port.AppliedActor);
        Assert.Contains(nameof(IIntegrationRuntimeFake.SetIndividualCollection), port.Calls);
        Assert.DoesNotContain(nameof(IIntegrationRuntimeFake.RevertGlamourerState), port.Calls);
        Assert.True(session.OverridesFor(replacement).DesignOwned);
        Assert.True(session.ResetDesign(replacement).Success);
        Assert.Contains(nameof(IIntegrationRuntimeFake.RestoreGlamourerState), port.Calls);
    }

    [Fact]
    public async Task Removal_capture_omits_a_look_Glamourer_cannot_read_or_another_plugin_holds()
    {
        var (session, port) = Create();
        var actor = ActorId.New();
        port.Access = _ => new(GlamourerAccessKind.Unavailable, "unreadable");
        Assert.False(session.TryCaptureHistory(actor).Success);
        var removal = session.TryCaptureHistory(actor, omitUnreadable: true);
        Assert.True(removal.Success);
        Assert.True(removal.Value!.LookOmitted);
        Assert.Null(removal.Value.StateJson);
        port.Access = _ => GlamourerAccess.Editable;
        Assert.True((await session.RestoreHistoryAndWait(ActorId.New(), removal.Value, () => true, CancellationToken.None)).Success);
        Assert.DoesNotContain(nameof(IIntegrationRuntimeFake.ApplyGlamourerStateJson), port.Calls);
        port.Access = _ => GlamourerAccess.ForeignHeld;
        Assert.False(session.TryCaptureHistory(actor).Success);
        Assert.True(session.TryCaptureHistory(actor, omitUnreadable: true).Value!.LookOmitted);
    }

    [Fact]
    public void Foreign_hold_refuses_ordinary_commands_and_reads_without_mutation_or_unlock()
    {
        var (session, port) = Create();
        var actor = ActorId.New();
        port.Access = _ => GlamourerAccess.ForeignHeld;
        AssertRefused(session.SetItem(actor, EquipSlot.Head, 1, 0, 0));
        AssertRefused(session.SetFacewear(actor, 1));
        AssertRefused(session.SetMetaSwitch(actor, MetaSwitch.HatVisible, true));
        AssertRefused(session.SetCustomize(actor, new Dictionary<CustomizeKey, int>()));
        AssertRefused(session.ApplyStateJson(actor, "{}"));
        AssertRefused(session.RevertState(actor));
        AssertRefused(session.ApplyDesign(actor, Guid.NewGuid(), "design"));
        Assert.Equal(GlamourerAccessKind.ForeignHeld, session.SaveActorDesign(actor, "design").AppearanceRefusal);
        Assert.Equal(GlamourerAccessKind.ForeignHeld, session.GetStateJson(actor).AppearanceRefusal);
        Assert.Equal(GlamourerAccessKind.ForeignHeld, session.ReadWardrobe(actor).AppearanceRefusal);
        Assert.Equal(GlamourerAccessKind.ForeignHeld, session.ReadCustomize(actor).AppearanceRefusal);
        Assert.All(port.Calls, call => Assert.Equal(nameof(IIntegrationRuntimeFake.ProbeGlamourerAccess), call));
        Assert.True(session.OpenGlamourer(actor).Success);
        Assert.False(session.OverridesFor(actor).HasAny);

        port.Access = _ => GlamourerAccess.Editable;
        port.StateResult = IntegrationValue<string>.Fail("Appearance unavailable");
        Assert.False(session.SaveActorDesign(actor, "My design").Success);
        Assert.Null(port.SavedDesign);
        const string appearance = "{\"Customize\":{\"Hair\":17}}";
        port.StateResult = IntegrationValue<string>.Ok(appearance);
        Assert.True(session.SaveActorDesign(actor, "My design").Success);
        Assert.Equal((appearance, "My design"), port.SavedDesign);

    }

    [Fact]
    public void Foreign_acquisition_after_capture_preserves_baseline_until_release()
    {
        var (session, port) = Create();
        var actor = ActorId.New();
        // Keep another appearance component alive so design reset cannot hide
        // stale fields by removing the whole actor record.
        Assert.True(session.ApplyBodyProfileJson(actor, "{}", "Body").Success);
        Assert.True(session.ApplyStateJson(actor, "{}").Success);
        Assert.Equal("Actor", session.OverridesFor(actor).DesignActorName);
        port.Access = _ => GlamourerAccess.ForeignHeld;
        AssertRefused(session.ResetDesign(actor));
        Assert.Equal("baseline", session.OverridesFor(actor).Baseline.GlamourerState);
        Assert.DoesNotContain(nameof(IIntegrationRuntimeFake.RestoreGlamourerState), port.Calls);
        port.Access = _ => GlamourerAccess.Editable;
        Assert.True(session.ResetDesign(actor).Success);
        Assert.False(session.OverridesFor(actor).DesignOwned);
        Assert.NotNull(session.OverridesFor(actor).TemporaryBodyProfile);
        Assert.Null(session.OverridesFor(actor).DesignActorName);
        port.ActorName = "Renamed actor";
        Assert.True(session.ApplyStateJson(actor, "{}").Success);
        Assert.Equal("Renamed actor", session.OverridesFor(actor).DesignActorName);
        Assert.Contains(nameof(IIntegrationRuntimeFake.RestoreGlamourerState), port.Calls);
    }

    [Fact]
    public void Refused_reads_and_writes_leave_no_reset_or_undo_work()
    {
        var (session, port) = Create();
        var history = new EditHistory();
        var journal = new ValueJournal(history);
        var wardrobe = new WardrobeSession(journal, session, null!, new SameActor());
        var customize = new CustomizeSession(journal, session, null!, new SameActor());
        var actor = ActorId.New();
        port.RefuseRead = true;
        IntegrationResult[] results =
        [
            wardrobe.SetItem(actor, EquipSlot.Head, 1, 0, 0, "item"),
            wardrobe.SetDye(actor, EquipSlot.Head, 0, 1, "dye"),
            wardrobe.SetFacewear(actor, 1, "facewear"),
            wardrobe.SetSwitch(actor, MetaSwitch.HatVisible, true),
            wardrobe.SetOutfit(actor, "outfit", _ => new WardrobeSlot(1, 0, 0)),
            customize.Set(actor, CustomizeKey.Height, 50, "height"),
#if DEBUG
            customize.SetMany(actor, new Dictionary<CustomizeKey, int>(), "look"),
#endif
        ];
        Assert.All(results, AssertRefused);
        port.RefuseRead = false;
        AssertRefused(customize.Set(actor, CustomizeKey.SkinColor, 8, "Skin"));
#if DEBUG
        AssertRefused(customize.SetMany(actor, new Dictionary<CustomizeKey, int> { [CustomizeKey.SkinColor] = 9 }, "Skin"));
#endif
        AssertRefused(session.SetItem(actor, EquipSlot.Head, 1, 0, 0));
        Assert.False(session.OverridesFor(actor).HasAny);
        Assert.False(history.CanUndo);
    }

    private sealed class SameActor : IActorReplacements
    {
        public Func<ActorId?> Track(ActorId actor) => () => actor;
    }

    private static void AssertRefused(IntegrationResult result)
    {
        Assert.False(result.Success);
        Assert.Equal(GlamourerAccessKind.ForeignHeld, result.AppearanceRefusal);
    }

    private static (IntegrationSelectors, RuntimeProxy) Create()
    {
        var port = DispatchProxy.Create<IIntegrationRuntimeFake, RuntimeProxy>();
        return (new IntegrationGraph(port, null!, new SessionSource()).Selectors, (RuntimeProxy)(object)port);
    }

    private sealed class SessionSource : ISessionGenerationSource
    {
        public SessionGeneration? ActiveSessionGeneration { get; } = SessionGeneration.New();
    }

    public class RuntimeProxy : DispatchProxy
    {
        public Func<ActorId, GlamourerAccess> Access = _ => GlamourerAccess.Editable;
        public IntegrationValue<string> StateResult = IntegrationValue<string>.Ok("{}");
        public bool RefuseRead;
        public string ActorName = "Actor";
        public string? AppliedState;
        public (string State, string Name)? SavedDesign;
        public ActorId? AppliedActor;
        public List<string> Calls { get; } = new();

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IIntegrationRuntimeFake.OnFrameworkThread))
            {
                var value = ((Delegate)args![0]!).DynamicInvoke();
                return typeof(Task).GetMethod(nameof(Task.FromResult))!
                    .MakeGenericMethod(method.GetGenericArguments()[0]).Invoke(null, [value]);
            }
            string name = method!.Name;
            Calls.Add(name);
            if (name is "get_CustomizePlus" or "get_Penumbra" or "get_Glamourer")
                return new IntegrationAvailability(true, "Available");
            if (name == nameof(IIntegrationRuntimeFake.ApplyTemporaryBodyProfile))
                return IntegrationValue<Guid>.Ok(Guid.NewGuid());
            if (name == nameof(IIntegrationRuntimeFake.GetActiveSavedBodyProfile))
                return IntegrationValue<Guid?>.Ok(null);
            if (name == nameof(IIntegrationRuntimeFake.ProbeGlamourerAccess))
                return Access((ActorId)args![0]!);
            if (name == nameof(IIntegrationRuntimeFake.IsResolvable))
                return false;
            if (name == nameof(IIntegrationRuntimeFake.GetWardrobeState))
                return IntegrationValue<WardrobeState>.Refused(GlamourerAccess.ForeignHeld);
            if (name == nameof(IIntegrationRuntimeFake.GetCustomizeState))
                return RefuseRead ? IntegrationValue<CustomizeState>.Refused(GlamourerAccess.ForeignHeld)
                    : IntegrationValue<CustomizeState>.Ok(new(new Dictionary<CustomizeKey, int> { [CustomizeKey.SkinColor] = 7 }, 0));
            if (name is nameof(IIntegrationRuntimeFake.SetCustomize) or nameof(IIntegrationRuntimeFake.SetItem))
                return IntegrationResult.Refused(GlamourerAccess.ForeignHeld);
            if (name == nameof(IIntegrationRuntimeFake.CaptureGlamourerState))
                return IntegrationValue<string>.Ok("baseline");
            if (name == nameof(IIntegrationRuntimeFake.GetActorName))
                return IntegrationValue<string>.Ok(ActorName);
            if (name == nameof(IIntegrationRuntimeFake.GetGlamourerStateJson))
                return StateResult;
            if (name == nameof(IIntegrationRuntimeFake.GetCollectionAssignment))
                return IntegrationValue<CollectionAssignment>.Ok(new(Guid.Empty, "Empty", true));
            if (name == nameof(IIntegrationRuntimeFake.ApplyGlamourerStateJson))
            {
                AppliedActor = (ActorId)args![0]!;
                AppliedState = (string)args[1]!;
            }
            if (name == nameof(IIntegrationRuntimeFake.AddDesign))
            {
                SavedDesign = ((string)args![0]!, (string)args[1]!);
                return IntegrationValue<Guid>.Ok(Guid.NewGuid());
            }
            if (method.ReturnType == typeof(IntegrationResult))
                return IntegrationResult.Ok();
            throw new NotSupportedException(name);
        }
    }
}
