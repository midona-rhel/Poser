using Poser.Domain.Integration;

namespace Poser.Application.Integration;

/// <summary>Appearance saved for undo and redo. LookOmitted records that Glamourer
/// could not read the look; restoring keeps the actor's current appearance.</summary>
public sealed record ActorAppearanceSnapshot(
    string? StateJson, CollectionAssignment? Collection,
    string? BodyProfileJson, string? BodyProfileName, string? McdfPath, Guid? McdfResources = null,
    SpawnCollectionSnapshot? InheritedCollection = null, bool LookOmitted = false);
