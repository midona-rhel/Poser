using Poser.Domain.Integration;

namespace Poser.Application.Integration;

/// <summary>Appearance saved for undo and redo. LookOmitted records that the look
/// could not be read; restoring keeps the actor's current appearance. A null
/// Collection with Penumbra up means the same for the collection.</summary>
public sealed record ActorAppearanceSnapshot(
    string? StateJson, CollectionAssignment? Collection,
    string? BodyProfileJson, string? BodyProfileName, string? McdfPath, Guid? McdfResources = null,
    SpawnCollectionSnapshot? InheritedCollection = null, bool LookOmitted = false);
