using Poser.Application.Integration;
using Poser.Application.Posing;
using Poser.Application.Transforms;
using Poser.Domain;
using Poser.Domain.Identity;
using Poser.Domain.Integration;

namespace Poser.Application.Appearance;

/// <summary>
/// Applies equipment changes through Glamourer and records successful changes
/// for undo. Each undo step restores the values read before the write.
/// If an outfit stops partway through, its successful changes are still recorded.
/// Undo also reaches the actor after it was removed and brought back by undo.
/// </summary>
public sealed class WardrobeSession : IWardrobeControl
{
    private readonly ValueJournal _journal;
    private readonly IntegrationSelectors _integration;
    private readonly DisruptiveSteps _disruptive;
    private readonly IActorReplacements _replacements;

    public WardrobeSession(
        ValueJournal journal,
        IntegrationSelectors integration,
        DisruptiveSteps disruptive,
        IActorReplacements replacements)
    {
        _journal = journal;
        _integration = integration;
        _disruptive = disruptive;
        _replacements = replacements;
    }

    public IntegrationValue<WardrobeState> Read(ActorId actor) => _integration.ReadWardrobe(actor);

    public IntegrationResult SetItem(
        ActorId actor, EquipSlot slot, ulong itemId, byte dye1, byte dye2, string description) =>
        ChangeSlot(actor, slot, description, _ => new(itemId, dye1, dye2));

    public IntegrationResult SetDye(ActorId actor, EquipSlot slot, int which, byte dye, string description) =>
        ChangeSlot(actor, slot, description, worn => new(worn.ItemId,
            which == 0 ? dye : worn.Dye1, which == 1 ? dye : worn.Dye2));

    private IntegrationResult ChangeSlot(ActorId actor, EquipSlot slot, string description, Func<WardrobeSlot, WardrobeSlot> change) =>
        Change(actor, description, state => state.Slot(slot), change,
            (id, worn) => _integration.SetItem(id, slot, worn.ItemId, worn.Dye1, worn.Dye2));

    public IntegrationResult SetFacewear(ActorId actor, ulong bonusItemId, string description) =>
        Change(actor, description, state => state.Facewear, _ => bonusItemId, _integration.SetFacewear);

    public IntegrationResult SetSwitch(ActorId actor, MetaSwitch which, bool on) =>
        Change(actor, which switch
        {
            MetaSwitch.HatVisible => on ? "Show hat" : "Hide hat",
            MetaSwitch.VisorToggled => on ? "Toggle visor" : "Untoggle visor",
            MetaSwitch.WeaponVisible => on ? "Show weapon" : "Hide weapon",
            _ => "Set switch",
        }, state => which switch
        {
            MetaSwitch.HatVisible => state.HatVisible,
            MetaSwitch.VisorToggled => state.VisorToggled,
            MetaSwitch.WeaponVisible => state.WeaponVisible,
            _ => false,
        }, _ => on, (id, value) => _integration.SetMetaSwitch(id, which, value));

    private IntegrationResult Change<T>(ActorId actor, string description, Func<WardrobeState, T> read,
        Func<T, T> change, Func<ActorId, T, IntegrationResult> write)
    {
        var state = Read(actor);
        if (!state.Success || state.Value is null)
            return new(false, state.Detail ?? "The wardrobe could not be read.", state.AppearanceRefusal);
        var before = read(state.Value);
        var after = change(before);
        if (EqualityComparer<T>.Default.Equals(before, after)) return IntegrationResult.Ok();
        var result = write(actor, after);
        if (!result.Success) return result;
        var now = _replacements.Track(actor);
        _journal.Record(SelectionId.ForActor(actor), description, before, after,
            value => now() is { } id ? write(id, value).Outcome : Gone(), () => now() is not null);
        return result;
    }

    /// <summary>Applies all specified outfit slots as one undo step. Unspecified
    /// slots are unchanged. Processing stops at the first failed write, and
    /// earlier successful changes remain undoable together.</summary>
    public IntegrationResult SetOutfit(
        ActorId actor, string description, Func<EquipSlot, WardrobeSlot?> outfit)
    {
        var state = Read(actor);
        if (!state.Success || state.Value is null)
            return new(false, state.Detail ?? "The wardrobe could not be read.", state.AppearanceRefusal);
        var before = new Dictionary<EquipSlot, WardrobeSlot>();
        var after = new Dictionary<EquipSlot, WardrobeSlot>();
        IntegrationResult outcome = IntegrationResult.Ok();
        foreach (var (slot, worn) in state.Value.Slots)
        {
            if (outfit(slot) is not { } wanted || wanted == worn)
                continue;
            var result = _integration.SetItem(actor, slot, wanted.ItemId, wanted.Dye1, wanted.Dye2);
            if (!result.Success)
            {
                outcome = result;
                break;
            }
            before[slot] = worn;
            after[slot] = wanted;
        }
        if (before.Count == 0)
            return outcome;
        var now = _replacements.Track(actor);
        _journal.Record<IReadOnlyDictionary<EquipSlot, WardrobeSlot>>(SelectionId.ForActor(actor), description, before, after,
            Dress, () => now() is not null);
        return outcome;

        Outcome Dress(IReadOnlyDictionary<EquipSlot, WardrobeSlot> slots)
        {
            if (now() is not { } id)
                return Gone();
            foreach (var (slot, worn) in slots)
            {
                var result = _integration.SetItem(id, slot, worn.ItemId, worn.Dye1, worn.Dye2);
                if (!result.Success)
                    return result.Outcome;
            }
            return Outcome.Ok();
        }
    }

    public IntegrationResult Revert(ActorId actor) =>
        _disruptive.Run(actor, "Revert look", () => _integration.RevertState(actor));

    private static Outcome Gone() => Outcome.Fail("The actor is no longer available.");
}
