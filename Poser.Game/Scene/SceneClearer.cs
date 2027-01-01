using Poser.Application.World;
using Poser.Application.Posing;
using Poser.Application.Transforms;
using Poser.Application.Scene;
using System;
using Poser.Domain.Identity;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using Poser.Application.Animation;
using Poser.Application.Lifecycle;
using Poser.Domain.Operations;
using Poser.Domain.Animation;
using Poser.Domain.Companions;
using Poser.Game.Bindings;
using Poser.Game.Posing;
using Poser.Domain.Scene;
using Poser.Domain.Actors;
using Poser.Game.Services;
using Poser.Game.Entities;

namespace Poser.Game.Scene;

/// <summary>
/// Empties the scene before a load with Clear the session first, before the
/// load adds anything. The Main Camera stays, and so does your own character
/// when the scene reuses it.
/// </summary>
internal sealed class SceneClearer(
    IActorManager actors,
    StableBindingRegistry bindings,
    GazeService gaze,
    Poser.Application.Integration.IntegrationSelectors integration,
    IActorSpawnService spawns,
    PropSpawnService props,
    Poser.Game.Overlays.OverlayNodeService overlays,
    ILightingService lighting,
    IVirtualCameraService cameras,
    WorldObjects.WorldObjectService worldObjects,
    Poser.Application.Selection.CurrentSelection selection)
{
    // Rollback may only destroy actors the load spawned. A full clear can
    // also return a borrowed actor or remove another GPose actor.
    internal bool RemoveActor(IActor actor, bool spawnedOnly, Action<string> note)
    {
        var lineage = bindings.GetActorId(actor)?.LogicalId;
        ActorRemovalCleanup.Prepare(actor, gaze, integration, bindings, note);
        bool removed = spawnedOnly
            ? spawns.DestroyActor(actor) || !actors.Actors.Contains(actor)
            : spawns.RemoveActorFromScene(actor);
        if (removed && lineage is { } gone) selection.RemoveActorLineage(gone);
        return removed;
    }

    /// <summary>
    /// Removes session entities and reports refused actor removals or cleanup.
    /// Companions leave with their owners. Borrowed map objects are released,
    /// and the default camera remains. Selection is cleared even after a partial clear.
    /// With keepLocalPlayer, the user's own character stays, for a load that puts
    /// it back where the scene had it.
    /// </summary>
    public SceneClearOutcome ClearScene(bool keepLocalPlayer = false, IReadOnlySet<object?>? keepActors = null)
    {
        int actorCount = 0;
        var refused = new List<string>();
        var refusedCleanup = new List<string>();
        foreach (var actor in actors.Actors.ToList())
        {
            // A companion body goes with its owner, and removing an owner
            // earlier in this sweep can retire later wrappers in the
            // snapshot: neither is a refusal worth naming.
            if (actor.ActorKind is ActorKind.Companion or ActorKind.Mount or ActorKind.Ornament
                || actor.Address == nint.Zero || !actors.Actors.Contains(actor))
                continue;
            if ((keepLocalPlayer && actors.IsLocalPlayer(actor)) || keepActors?.Contains(actor) == true)
                continue;
            if (RemoveActor(actor, spawnedOnly: false, refusedCleanup.Add))
                actorCount++;
            else
            {
                // The row gives the reason the actor can't be removed, not just
                // its name.
                refused.Add(spawns.RemovalRefusal(actor) is { } why
                    ? $"{actor.Name}: {why}"
                    : actor.Name);
            }
        }

        int propCount = props.Props.Count;
        props.DestroyAll();

        int overlayCount = overlays.Nodes.Count;
        overlays.DestroyAll();

        int lightCount = lighting.Lights.Count(lighting.IsSpawnedLight);
        lighting.DestroyAllLights();

        int cameraCount = cameras.Cameras.Count(camera => !camera.IsDefault);
        cameras.DestroyAllCameras();

        // Borrowed world objects are not destroyed but given back: each gets
        // the placement and settings it had before it was borrowed. Clearing
        // the scene is one of the four ways a borrowed object is given back.
        int worldObjectCount = worldObjects.Count;
        worldObjects.ReleaseAll();

        // Clear selection for all entity kinds, including actors whose removal
        // was refused. Per-actor deselection above takes effect during removal.
        selection.Clear();

        foreach (var note in refusedCleanup)
            refused.Add(note);

        return new SceneClearOutcome(
            actorCount, propCount, overlayCount, lightCount, cameraCount, worldObjectCount, refused);
    }
}
