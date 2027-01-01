using Poser.Application.Scene;
using Poser.Domain;
using Poser.Domain.Scene;
using Poser.Domain.Library;
using Poser.Documents.Files;

namespace Poser.Application.Library;

/// <summary>
/// Loads scenes and saved entries for the Library, file dialogs and spawn browser.
/// Placement uses the current camera or actor when the load starts.
/// </summary>
public sealed class LibrarySceneActions(
    ISceneWorkflow scenes, SceneLoadPreferences preferences, IPlacementAnchorSource anchors,
    ISceneCreation creation, IPendingSceneCreation pending,
    Poser.Application.World.IPlaceService? place = null,
    Poser.Application.AutoSave.SceneAutoSaveService? autoSaves = null)
{
    private static readonly SceneLoadOptions Snapshot = new() { ClearExistingScene = true };

    /// <summary>A snapshot restores every category. Ordinary files use the choices in the dialog.</summary>
    public SceneLoadOptions? ForcedOptions(string? path) =>
        !string.IsNullOrEmpty(path) && autoSaves != null && CharacterFileLibrary.IsInside(autoSaves.RootDirectory, path)
            ? Snapshot : null;

    public Outcome LoadScene(string path, ObjectPlacementMode placement)
    {
        var options = preferences.ForLoad(path, place?.Current.TerritoryId ?? 0, placement, ForcedOptions(path));
        return LoadAtAnchor(path, options.Placement, options);
    }

    // A camera can replace the current view and a map object can refer to an existing object.
    public Outcome AddScene(string path, ObjectPlacementMode placement) =>
        LoadAtAnchor(path, placement, SceneLoadOptions.Only(SceneCategories.Actors | SceneCategories.Props |
            SceneCategories.Lights | SceneCategories.Overlays) with { ReuseExistingActors = false });

    public Outcome SpawnEntry(string path, PoseLibraryEntryKind kind, ObjectPlacementMode placement)
    {
        // Entry loads add to the scene. The full-scene clear option stays separate.
        var options = new SceneLoadOptions { ReuseExistingActors = false, IncludeEnvironment = false, SpawnWorldObjectCopies = true };
        if (kind == PoseLibraryEntryKind.Overlay)
            options = SceneLoadOptions.Only(SceneCategories.Overlays);
        else if (kind == PoseLibraryEntryKind.Environment)
            return scenes.BeginLoad(path, SceneLoadOptions.Only(SceneCategories.Environment));
        return LoadAtAnchor(path, placement, options);
    }

    private Outcome LoadAtAnchor(string path, ObjectPlacementMode placement, SceneLoadOptions options)
    {
        if (placement == ObjectPlacementMode.AsSaved)
            return scenes.BeginLoad(path, options);
        if (anchors.TryCurrentFor(placement, out var position, out var yaw, out var refusal))
            options = options with { Placement = placement, PlacementPosition = position, PlacementYaw = yaw };
        else if (options.DefaultPlacementTerritory != null)
            options = options with { Placement = ObjectPlacementMode.AsSaved };
        else
            return Outcome.Fail(refusal ?? "The placement anchor is unavailable.");
        return scenes.BeginLoad(path, options);
    }

    /// <summary>Spawns a new actor and imports the pose onto it once the
    /// actor is ready.</summary>
    public Outcome SpawnPose(PoseFile pose, PoseImportOptions options, string description)
    {
        var result = creation.CreateActor(new());
        if (result.Handle is not { } actor)
            return Outcome.Fail(result.Detail ?? "The actor could not be spawned.");
        pending.ApplyPoseWhenReady(actor, pose, options, description);
        return Outcome.Ok();
    }
}

