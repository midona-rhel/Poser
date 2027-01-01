using Poser.Game.Transforms;
using Poser.Application.Scene;

namespace Poser.Game.Scene;

/// <summary>
/// Removes a load's groups and parent links, restores environment and camera
/// baselines, releases created entities, and restores actors reused by the load.
/// Used both when a load aborts and when the user undoes a committed load.
/// </summary>
internal sealed class SceneLoadRollback(
    GPoseSceneState sceneState, SceneEntityLoader sceneEntities, ISceneStructure structure,
    TransformParenting parenting)
{
    /// <summary>
    /// Takes the load back. Main thread only. Each entity and saved state is
    /// taken off the operation's lists once it is undone, so running it again
    /// only retries what failed. Returns what could not be undone, or null.
    /// </summary>
    public async Task<string?> Run(SceneOperation operation)
    {
        // A queued rollback can arrive after GPose has closed or a new session has begun.
        if (sceneState.ActiveSession != operation.Session)
            return null;

        var failures = new List<string>();

        void Attempt(string name, Action apply)
        {
            try { apply(); }
            catch (Exception ex) { failures.Add($"{name}: {ex.Message}"); }
        }

        void Reverse<T>(List<T> items, Action<T> undo, string name)
        {
            for (int i = items.Count - 1; i >= 0; i--)
            {
                try
                {
                    undo(items[i]);
                    items.RemoveAt(i);
                }
                catch (Exception ex) { failures.Add($"{name}: {ex.Message}"); }
            }
        }

        if (operation.ImportedGroups.Count > 0)
            Attempt("group removal", () =>
            {
                structure.Remove(operation.ImportedGroups);
                operation.ImportedGroups.Clear();
            });
        Reverse(operation.ImportedLinks, link => parenting.Restore(link.Child, link.Previous), "parent restore");

        if (operation.EnvironmentBaseline is { } environment)
            Attempt("environment restore", () =>
            {
                sceneState.ApplyEnvironment(environment);
                operation.EnvironmentBaseline = null;
            });
        if (operation.WorldBaseline is { } world)
            Attempt("world toggle restore", () =>
            {
                if (sceneState.ApplyWorld(world) is { } error) failures.Add(error);
                else operation.WorldBaseline = null;
            });
        if (operation.DefaultCameraBaseline is { } camera)
            Attempt("default camera restore", () =>
            {
                sceneEntities.RestoreDefaultCamera(camera);
                operation.DefaultCameraBaseline = null;
            });

        Reverse(operation.BorrowedWorldObjects, sceneEntities.ReleaseWorldObject, "world object release");
        Reverse(operation.CreatedCameras, sceneEntities.DestroyCamera, "camera removal");
        Reverse(operation.SpawnedLights, sceneEntities.DestroyLight, "light removal");
        Reverse(operation.StagedOverlays, sceneEntities.DestroyOverlay, "overlay removal");
        Reverse(operation.SpawnedProps, sceneEntities.DestroyProp, "object removal");
        Reverse(operation.SpawnedActors, sceneEntities.DestroyActor, "actor removal");
        await RestoreActors(operation.ActorRestores, failures);
        return failures.Count == 0 ? null : string.Join("; ", failures);
    }

    // Start each restore on the game thread. Keep only the actors that need a retry.
    internal static async Task RestoreActors(List<Func<Task<string?>>> restores, List<string> failures)
    {
        if (restores.Count == 0) return;
        var results = await Task.WhenAll(restores.Select(Restore));
        for (int i = results.Length - 1; i >= 0; i--)
            if (results[i] is { } failure)
                failures.Add($"actor restore: {failure}");
            else
                restores.RemoveAt(i);

        static async Task<string?> Restore(Func<Task<string?>> restore)
        {
            try { return await restore(); }
            catch (Exception ex) { return ex.Message; }
        }
    }
}
