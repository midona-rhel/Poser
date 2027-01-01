using System.Collections.Generic;
using Poser.Documents.Files;

namespace Poser.Application.Scene;

/// <summary>
/// Removes excluded categories from a captured document before writing it.
/// Modded appearance is removed unless requested and packaged as embedded data;
/// an unpackaged file reference is removed and reported in the save notes.
/// </summary>
public static class SceneSavePolicy
{
    internal static void CopyMapObjects(SceneFile scene)
    {
        if (scene.WorldObjects == null) return;
        foreach (var item in scene.WorldObjects)
            item.Spawned = true;
    }

    /// <summary>Applies category and appearance options. Returns the number of
    /// requested appearance packages removed because they were not portable,
    /// so the caller can report a partial save.</summary>
    public static int Apply(
        SceneFile scene,
        SceneSaveOptions options,
        List<string> notes)
    {
        if (!options.IncludeActors)
            scene.Actors.Clear();
        if (!options.IncludeProps)
            scene.Props.Clear();
        if (!options.IncludeLights)
            scene.Lights.Clear();
        if (!options.IncludeCameras)
            scene.Cameras.Clear();
        if (!options.IncludeEnvironment)
        {
            scene.Environment = null;
            scene.World = null;
        }
        if (!options.IncludeOverlays)
            scene.Overlays = null;
        if (!options.IncludeWorldObjects)
            scene.WorldObjects = null;
        else if (options.OnlyEntityKeys != null)
            CopyMapObjects(scene);

        int excluded = 0;
        int unsealed = 0;
        foreach (var actor in scene.Actors)
        {
            if (options.IncludeModdedAppearance && actor.Mcdf is { IsPortable: true })
            {
                actor.AppearanceNotSaved = false;
                continue;
            }

            // Sealing tries every included actor. A failed fresh export leaves no reference.
            if (options.IncludeModdedAppearance)
                unsealed++;
            else if (actor.Mcdf != null)
                excluded++;
            actor.Mcdf = null;
            if (actor.AppearanceNotSaved)
                notes.Add(AppearanceNotSavedNote(actor.Name));
        }

        if (excluded == 1)
            notes.Add("Modded appearance was not saved.");
        else if (excluded > 1)
            notes.Add($"Modded appearance was not saved for {excluded} actors.");

        return unsealed;
    }

    /// <summary>Explains the appearance fallback when saving and loading an actor.</summary>
    public static string AppearanceNotSavedNote(string actor) =>
        $"Actor '{actor}''s appearance was not saved, so it loads wearing your character's appearance.";
}
