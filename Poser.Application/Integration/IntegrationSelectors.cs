using Poser.Domain.Operations;
using Poser.Domain.Identity;
using Poser.Domain.Integration;

namespace Poser.Application.Integration;

/// <summary>
/// Applies Penumbra collections, Glamourer appearance, and Customize+ profiles.
/// Saves the previous appearance for Reset and undo.
/// </summary>
public sealed class IntegrationSelectors
{
    private readonly IIntegrationResolutionPort _actors;
    private readonly IPenumbraPort _penumbra;
    private readonly IGlamourerPort _glamourer;
    private readonly ICustomizePlusPort _customizePlus;
    private readonly IntegrationOwnership _ownership;
    private readonly McdfTransaction _mcdf;
    private readonly IntegrationReset _reset;

    public IntegrationSelectors(
        IIntegrationResolutionPort actors,
        IPenumbraPort penumbra,
        IGlamourerPort glamourer,
        ICustomizePlusPort customizePlus,
        IntegrationOwnership ownership,
        McdfTransaction mcdf,
        IntegrationReset reset)
    {
        _actors = actors;
        _penumbra = penumbra;
        _glamourer = glamourer;
        _customizePlus = customizePlus;
        _ownership = ownership;
        _mcdf = mcdf;
        _reset = reset;
    }

    public IntegrationAvailability Penumbra => _penumbra.Penumbra;
    public IntegrationAvailability Glamourer => _glamourer.Glamourer;
    public IntegrationAvailability CustomizePlus => _customizePlus.CustomizePlus;

    public GlamourerAccess AppearanceAccess(ActorId actor) => _glamourer.ProbeGlamourerAccess(actor);

    private IntegrationResult EditLook(ActorId actor, Func<IntegrationResult> edit)
    {
        if (McdfGate(actor) is { } gate)
            return gate;
        var access = AppearanceAccess(actor);
        return access.CanEdit ? edit() : IntegrationResult.Refused(access);
    }

    public IntegrationOverrides OverridesFor(ActorId actor) => _ownership.OverridesFor(actor);

    /// <summary>Reads the actor's Customize+ profile, to export it or to restore it on undo.</summary>
    public IntegrationValue<string?> CaptureBodyProfile(ActorId actor) => _ownership.CaptureBodyProfile(actor);

    public IntegrationValue<IReadOnlyList<ExternalItem>> ListCollections() => _penumbra.GetCollections();
    public IntegrationValue<IReadOnlyList<ExternalItem>> ListDesigns() => _glamourer.GetDesigns();
    public IntegrationValue<IReadOnlyList<ExternalItem>> ListBodyProfiles() => _customizePlus.GetBodyProfiles();

    /// <summary>Returns the collection currently applied to the actor.</summary>
    public IntegrationValue<CollectionAssignment> ReadCollection(ActorId actor) =>
        _penumbra.GetCollectionAssignment(actor);

    public IntegrationValue<Guid> ReadPlayerCollection() => _penumbra.GetPlayerCollection();

    /// <summary>
    /// Saves the actor's appearance for undo. If the look or collection cannot be read,
    /// this fails, unless <paramref name="omitUnreadable"/> is set. Removing an actor, a
    /// scene load reusing one, and handing a world actor back set it. The look is
    /// unreadable when Glamourer is down or another plugin, such as a sync plugin, holds
    /// it; the collection when another plugin assigned it or Penumbra cannot list its
    /// collections. Poser could not put either back anyway. The saved copy then
    /// leaves them out, and restoring keeps the actor's current ones.
    /// </summary>
    public IntegrationValue<ActorAppearanceSnapshot> TryCaptureHistory(ActorId actor, bool captureCollection = true,
        bool omitUnreadable = false)
    {
        if (_mcdf.Busy) return IntegrationValue<ActorAppearanceSnapshot>.Fail("Wait for the current character-file operation to finish.");
        var owned = OverridesFor(actor);
        Guid? resources = null;
        if (owned.Mcdf is { } mcdf)
        {
            if (mcdf.OperationDirectory is not { } directory || mcdf.SourcePath == null)
                return IntegrationValue<ActorAppearanceSnapshot>.Fail("The imported appearance resources are unavailable.");
            var retained = _mcdf.RetainHistory(directory);
            if (!retained.Success) return IntegrationValue<ActorAppearanceSnapshot>.Fail(retained.Detail!);
            resources = retained.Value;
            if (mcdf.RedrawPending)
                return IntegrationValue<ActorAppearanceSnapshot>.Fail("The actor's previous redraw has not completed.");
        }
        string? state = null;
        bool lookOmitted = false;
        CollectionAssignment? collection = null;
        SpawnCollectionSnapshot? inherited = null;
        if (owned.Mcdf == null)
        {
            if (Glamourer.Available || owned.DesignOwned)
            {
                var look = GetStateJson(actor);
                if (omitUnreadable
                    && look.AppearanceRefusal is GlamourerAccessKind.Unavailable or GlamourerAccessKind.ForeignHeld)
                    lookOmitted = true;
                else if (!look.Success || look.Value == null)
                    return IntegrationValue<ActorAppearanceSnapshot>.Fail(look.Detail ?? "The actor's appearance could not be captured.");
                else
                    state = look.Value;
            }
            if (captureCollection && (Penumbra.Available || owned.CollectionOwned))
            {
                var read = ReadCollection(actor);
                if (!read.Success || read.Value == null)
                    return IntegrationValue<ActorAppearanceSnapshot>.Fail(read.Detail ?? "The actor's collection could not be captured.");
                if (_ownership.ForeignTemporaryCollection(actor, owned, read.Value) is not { } foreign)
                    collection = read.Value;
                else
                {
                    var captured = _penumbra.CaptureInheritedCollection(actor);
                    if (captured.Success && captured.Value != null)
                    {
                        inherited = captured.Value;
                        collection = read.Value;
                    }
                    else if (!omitUnreadable)
                        return IntegrationValue<ActorAppearanceSnapshot>.Fail(captured.Detail ?? foreign);
                }
            }
        }
        var body = _ownership.CaptureBodyProfile(actor);
        return body.Success
            ? IntegrationValue<ActorAppearanceSnapshot>.Ok(new(state, collection, body.Value,
                owned.BodyProfileName, owned.Mcdf?.SourcePath, resources, inherited, lookOmitted))
            : IntegrationValue<ActorAppearanceSnapshot>.Fail(body.Detail ?? "The Customize+ profile could not be captured.");
    }

    public async Task<IntegrationResult> RestoreHistoryAndWait(ActorId actor, ActorAppearanceSnapshot snapshot,
        Func<bool> stillCurrent, CancellationToken cancellation)
    {
        await _mcdf.CurrentCompletion.WaitAsync(cancellation);
        // The saved appearance has no MCDF, so take off any MCDF the actor has now.
        if (snapshot.McdfPath == null)
        {
            var reset = await _actors.OnFrameworkThread(() =>
                cancellation.IsCancellationRequested || !stillCurrent()
                    ? IntegrationResult.Fail("The actor restoration is no longer current.")
                    : _mcdf.Reset(actor));
            if (!reset.Success) return reset;
            await _mcdf.CurrentCompletion.WaitAsync(cancellation);
        }
        Task pending = Task.CompletedTask;
        Guid? operation = null;
        var started = await _actors.OnFrameworkThread(() =>
        {
            if (cancellation.IsCancellationRequested || !stillCurrent())
                return IntegrationResult.Fail("The actor restoration is no longer current.");
            IntegrationResult result;
            if (snapshot.McdfPath is { } path)
            {
                result = snapshot.McdfResources is { } resources
                    ? _mcdf.RestoreHistory(actor, resources, path) : _mcdf.BeginImport(actor, path);
                operation = _mcdf.Receipt?.OperationId;
            }
            else
                result = RestoreCapturedAppearance(actor, snapshot);
            pending = _mcdf.CurrentCompletion;
            return result;
        });
        if (!started.Success) return started;
        try { await pending.WaitAsync(cancellation); }
        catch (OperationCanceledException)
        {
            if (operation is { } admitted)
                await _actors.OnFrameworkThread(() => _mcdf.CancelIfCurrent(admitted));
            throw;
        }
        return await _actors.OnFrameworkThread(() =>
        {
            if (cancellation.IsCancellationRequested || !stillCurrent())
                return IntegrationResult.Fail("The actor restoration is no longer current.");
            return operation == null || _mcdf.Receipt is { State: OperationReceiptState.Applied } receipt
                && receipt.OperationId == operation
                ? IntegrationResult.Ok()
                : IntegrationResult.Fail(_mcdf.Receipt?.Detail ?? "The character-file restoration failed.");
        });
    }

    private IntegrationResult RestoreCapturedAppearance(ActorId actor, ActorAppearanceSnapshot snapshot)
    {
        var failures = new List<string>();
        void Check(IntegrationResult result)
        {
            if (!result.Success) failures.Add(result.Detail ?? "Appearance restore failed.");
        }
        if (snapshot.InheritedCollection is { } inherited)
        {
            var restored = _penumbra.RestoreInheritedCollection(actor, inherited);
            if (!restored.Success) return restored;
        }
        else if (snapshot.Collection is { } collection)
        {
            if (collection.HasIndividualAssignment)
                Check(SetCollection(actor, collection.EffectiveId, collection.EffectiveName, redraw: false));
            else
            {
                var restored = _penumbra.RestoreCollection(actor, new(false, null));
                Check(restored);
                if (restored.Success)
                {
                    var current = OverridesFor(actor);
                    _ownership.Mutate(actor, current with
                    {
                        Baseline = current.Baseline with { Collection = null },
                        CollectionOwned = false,
                        CollectionName = null,
                    });
                }
            }
        }
        if (snapshot.BodyProfileJson is { } profile)
            Check(ApplyBodyProfileJson(actor, profile, snapshot.BodyProfileName ?? "Restored profile"));
        else
            Check(ResetBodyProfile(actor));
        if (snapshot.StateJson is { } json)
        {
            var ownership = OwnLook(actor);
            Check(ownership);
            if (ownership.Success) Check(ApplyStateJson(actor, json));
        }
        return failures.Count == 0 ? IntegrationResult.Ok() : IntegrationResult.Fail(string.Join("; ", failures));
    }

    public IntegrationResult OpenGlamourer(ActorId actor) => _glamourer.OpenGlamourer(actor);

    // ── the wardrobe ─────────────────────────────

    public IntegrationResult SetItem(ActorId actor, EquipSlot slot, ulong itemId, byte dye1, byte dye2) =>
        EditLook(actor, () => _glamourer.SetItem(actor, slot, itemId, dye1, dye2));

    public IntegrationResult SetFacewear(ActorId actor, ulong bonusItemId) => EditLook(actor, () => _glamourer.SetFacewear(actor, bonusItemId));

    public IntegrationResult SetMetaSwitch(ActorId actor, MetaSwitch which, bool on) => EditLook(actor, () => _glamourer.SetMetaSwitch(actor, which, on));

    private IntegrationValue<T> ReadLook<T>(ActorId actor, Func<IntegrationValue<T>> read)
    {
        var access = AppearanceAccess(actor);
        return access.CanEdit ? read() : IntegrationValue<T>.Refused(access);
    }

    public IntegrationValue<string> GetStateJson(ActorId actor) => ReadLook(actor, () => _glamourer.GetGlamourerStateJson(actor));

    public IntegrationValue<WardrobeState> ReadWardrobe(ActorId actor) => ReadLook(actor, () => _glamourer.GetWardrobeState(actor));

    public IntegrationValue<CustomizeState> ReadCustomize(ActorId actor) => ReadLook(actor, () => _glamourer.GetCustomizeState(actor));

    public IntegrationResult SetCustomize(ActorId actor, IReadOnlyDictionary<CustomizeKey, int> values) =>
        EditLook(actor, () => _glamourer.SetCustomize(actor, values));

    public IntegrationResult ApplyStateJson(ActorId actor, string stateJson) => EditLook(actor, () => _glamourer.ApplyGlamourerStateJson(actor, stateJson));

    public IntegrationResult RevertState(ActorId actor) => EditLook(actor, () => _glamourer.RevertGlamourerState(actor));

    public IntegrationValue<Guid> SaveActorDesign(ActorId actor, string name)
    {
        var state = GetStateJson(actor);
        if (!state.Success || state.Value is null)
            return new(false, default, state.Detail, state.AppearanceRefusal);
        // Save the captured appearance; this does not change the actor.
        return _glamourer.AddDesign(state.Value, name);
    }

    // ── Collection, design and Customize+ profile ────────────────────────

    /// <summary>
    /// Requests a Penumbra redraw using the actor's current collection.
    /// </summary>
    public IntegrationResult Redraw(ActorId actor)
    {
        var redraw = _penumbra.RequestRedraw(actor);
        return redraw.Success
            ? IntegrationResult.Ok()
            : IntegrationResult.Fail($"The redraw failed: {redraw.Detail}");
    }

    public IntegrationResult SetCollection(ActorId actor, Guid collection, string name)
        => SetCollection(actor, collection, name, redraw: true);

    public async Task<IntegrationResult> SetCollectionAndWait(ActorId actor, Guid collection,
        string name, TimeSpan timeout, CancellationToken cancellation)
    {
        var applied = await _actors.OnFrameworkThread(() => SetCollection(actor, collection, name, redraw: false));
        if (!applied.Success) return applied;
        return await _penumbra.RedrawAndWait(actor, timeout, cancellation);
    }

    private IntegrationResult SetCollection(ActorId actor, Guid collection, string name, bool redraw)
    {
        if (McdfGate(actor) is { } gate)
            return gate;
        var current = OverridesFor(actor);

        var incoming = _penumbra.GetCollectionAssignment(actor);
        if (!incoming.Success || incoming.Value is not { } assignment)
            return IntegrationResult.Fail(incoming.Detail ?? "The incoming collection could not be captured.");
        SpawnCollectionSnapshot? inherited = null;
        if (_ownership.ForeignTemporaryCollection(actor, current, assignment) is { } foreign)
        {
            // This is a temporary collection Poser gave the actor when spawning it.
            // Save what it holds before replacing it, so Reset can put it back.
            var captured = _penumbra.CaptureInheritedCollection(actor);
            if (!captured.Success || captured.Value == null)
                return IntegrationResult.Fail(captured.Detail ?? foreign);
            inherited = captured.Value;
        }
        var baseline = current.Baseline.Collection ?? new CollectionBaseline(
            assignment.HasIndividualAssignment,
            assignment.HasIndividualAssignment ? assignment.EffectiveId : null)
        { InheritedCollection = inherited };

        var applied = _penumbra.SetIndividualCollection(actor, collection);
        if (!applied.Success)
            return applied;

        _ownership.Mutate(actor, current with
        {
            Baseline = current.Baseline with { Collection = baseline },
            CollectionOwned = true,
            CollectionName = name,
        });
        // Keep the original collection for Reset even if the redraw fails.
        if (!redraw) return IntegrationResult.Ok();
        var request = _penumbra.RequestRedraw(actor);
        return request.Success
            ? IntegrationResult.Ok()
            : IntegrationResult.Fail(
                $"The collection was assigned, but the redraw failed: {request.Detail}");
    }

    public IntegrationResult ResetCollection(ActorId actor)
    {
        var current = OverridesFor(actor);
        if (!current.CollectionOwned)
            return IntegrationResult.Ok();

        var restored = _reset.RestoreCollection(actor, ref current, resolvable: true, out _);
        if (!restored.Success)
            return restored;

        _ownership.Mutate(actor, current);
        var redraw = _penumbra.RequestRedraw(actor);
        return redraw.Success
            ? IntegrationResult.Ok()
            : IntegrationResult.Fail(
                $"The assignment was restored, but the redraw failed: {redraw.Detail}");
    }

    public IntegrationResult ApplyDesign(ActorId actor, Guid design, string name)
    {
        if (McdfGate(actor) is { } gate)
            return gate;
        var access = AppearanceAccess(actor);
        if (!access.CanEdit)
            return IntegrationResult.Refused(access);
        var current = OverridesFor(actor);

        var state = current.Baseline.GlamourerState;
        if (state == null)
        {
            // Save the current look first, so Reset can bring it back.
            var incoming = _glamourer.CaptureGlamourerState(actor);
            if (!incoming.Success || incoming.Value is not { } captured)
                return new(false, incoming.Detail ?? "The incoming Glamourer state could not be captured.", incoming.AppearanceRefusal);
            state = captured;
        }

        var applied = _glamourer.ApplyDesign(actor, design);
        if (!applied.Success)
            return applied;

        _ownership.Mutate(actor, current with
        {
            Baseline = current.Baseline with { GlamourerState = state },
            DesignOwned = true,
            DesignName = name,
            DesignActorName = current.DesignActorName ?? NameOf(actor),
        });
        return IntegrationResult.Ok();
    }

    /// <summary>
    /// Puts a saved look on the actor without locking it, as a design: the actor stays
    /// editable, and Reset gives back the look it had before. Used for a scene appearance.
    /// </summary>
    public IntegrationResult ApplySavedLook(ActorId actor, string state, string name)
    {
        var owned = OwnLook(actor);
        if (!owned.Success)
            return owned;
        var applied = _glamourer.RestoreGlamourerState(actor, state);
        if (!applied.Success)
            return applied;
        _ownership.Mutate(actor, OverridesFor(actor) with { DesignName = name });
        return IntegrationResult.Ok();
    }

    /// <summary>
    /// Saves the current Glamourer state once, before wardrobe or character edits.
    /// Reset can restore that state instead of reverting to the game's appearance.
    /// </summary>
    public IntegrationResult OwnLook(ActorId actor)
    {
        if (McdfGate(actor) is { } gate)
            return gate;
        var access = AppearanceAccess(actor);
        if (!access.CanEdit)
            return IntegrationResult.Refused(access);
        var current = OverridesFor(actor);
        if (current.DesignOwned)
            return IntegrationResult.Ok();
        var state = current.Baseline.GlamourerState;
        if (state == null)
        {
            var incoming = _glamourer.CaptureGlamourerState(actor);
            if (!incoming.Success || incoming.Value is not { } captured)
                return new(false, incoming.Detail ?? "The Glamourer state could not be captured.", incoming.AppearanceRefusal);
            state = captured;
        }
        _ownership.Mutate(actor, current with
        {
            Baseline = current.Baseline with { GlamourerState = state },
            DesignOwned = true,
            DesignName = current.DesignName ?? "Edited look",
            DesignActorName = current.DesignActorName ?? NameOf(actor),
        });
        return IntegrationResult.Ok();
    }

    private string? NameOf(ActorId actor)
    {
        var named = _actors.GetActorName(actor);
        return named.Success && !string.IsNullOrWhiteSpace(named.Value) ? named.Value : null;
    }

    public IntegrationResult ResetDesign(ActorId actor)
    {
        if (McdfGate(actor) is { } gate)
            return gate;
        var access = AppearanceAccess(actor);
        if (!access.CanEdit)
            return IntegrationResult.Refused(access);
        var current = OverridesFor(actor);
        if (!current.DesignOwned)
            return IntegrationResult.Ok();

        var restored = _reset.RestoreDesign(actor, ref current, resolvable: true);
        if (!restored.Success)
            return restored;

        _ownership.Mutate(actor, current);
        return IntegrationResult.Ok();
    }

    public IntegrationResult SetBodyProfile(ActorId actor, Guid profile, string name)
    {
        if (McdfGate(actor) is { } gate) return gate;
        var json = _customizePlus.GetBodyProfileJson(profile);
        return json.Success && json.Value is { } value
            ? ApplyBodyProfileJson(actor, value, name)
            : IntegrationResult.Fail(json.Detail ?? "The profile could not be read.");
    }

    /// <summary>Applies the saved profile contents so undo does not depend on later edits to the original profile.</summary>
    public IntegrationResult ApplyBodyProfileJson(ActorId actor, string profileJson, string name)
    {
        if (McdfGate(actor) is { } gate)
            return gate;
        var current = OverridesFor(actor);

        var applied = _customizePlus.ApplyTemporaryBodyProfile(actor, profileJson);
        if (!applied.Success)
            return IntegrationResult.Fail(applied.Detail ?? "The temporary profile could not be applied.");

        _ownership.Mutate(actor, current with
        {
            TemporaryBodyProfile = applied.Value,
            BodyProfileName = name,
            BodyProfileJson = profileJson,
        });
        return IntegrationResult.Ok();
    }

    public IntegrationResult ResetBodyProfile(ActorId actor)
    {
        var current = OverridesFor(actor);
        var restored = _reset.RestoreBodyProfile(ref current);
        if (!restored.Success)
            return restored;

        _ownership.Mutate(actor, current);
        return IntegrationResult.Ok();
    }

    private IntegrationResult? McdfGate(ActorId actor)
    {
        if (_mcdf.Busy)
            return IntegrationResult.Fail("An MCDF operation is running; wait for it to finish.");
        return OverridesFor(actor).Mcdf != null
            ? IntegrationResult.Fail(
                "An imported character file owns this actor's external appearance. Reset MCDF first.")
            : null;
    }
}
