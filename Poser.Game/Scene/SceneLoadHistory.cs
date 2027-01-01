using Poser.Application.Transforms;
using Poser.Domain.Transforms;
using Poser.Application.Scene;

namespace Poser.Game.Scene;

/// <summary>The most recent operation represented by a scene-load history
/// step. Redo creates new entities, so undo must use the new operation.</summary>
internal sealed class SceneLoadReplay(SceneOperation current)
{
    public SceneOperation Current = current;
    public IReadOnlyDictionary<(string Kind, Guid Key), SceneEntityHandle> Entities = current.HistoryEntities;
    public IReadOnlyDictionary<Guid, Guid> Groups = current.HistoryGroups;
}

/// <summary>
/// A committed load is one history step even when individual entities report
/// failures. Undo removes entities and relationships created by that load and
/// restores baselines it replaced. Redo loads the file additively and never
/// clears the session again. A clear performed before the original load is not
/// recorded and cannot be undone by this step.
/// </summary>
internal sealed class SceneLoadHistory(
    EditHistory history, GPoseSceneState sceneState, SceneHistoryBinder historyBinder,
    SceneLoadRollback rollback,
    SceneWorkflow workflow)
{
    public void Append(SceneOperation operation, string path, SceneLoadOptions options)
    {
        if (operation.Replay is not null)
            return;
        // Redo creates new native entities. Keep the inverse attached to that
        // new operation rather than the first load's emptied rollback lists.
        var load = new SceneLoadReplay(operation);
        var replay = options with { ClearExistingScene = false };
        history.Append(new JournalStep(
            $"Load {operation.FileName}",
            () => !workflow.Disposed && !workflow.Busy,
            () => workflow.BeginReplay(path, replay, load).Success)
        {
            RequiredAsset = path,
            // Busy is a scene operation still running, not a dead step:
            // pressing undo twice during a save must not discard the load.
            OnRefusal = () => workflow.Busy ? RefusalAction.Keep : RefusalAction.DropOnRepeat,
            CompleteReplay = (undo, _, _, completed) =>
                _ = Complete(load, undo, completed),
        });
    }

    private async Task Complete(SceneLoadReplay load, bool undo, Action<GestureResult> completed)
    {
        string? failure;
        try
        {
            if (undo)
            {
                RetainBindings(load);
                failure = await rollback.Run(load.Current);
            }
            else
            {
                var operation = load.Current;
                await workflow.Drain;
                failure = operation.Committed ? null
                    : operation.TerminalDetail ?? $"Loading {operation.FileName} again did not complete.";
            }
        }
        catch (Exception ex) { failure = ex.Message; }

        if (workflow.Disposed) return;
        await sceneState.OnFramework(() =>
        {
            completed(failure is null ? GestureResult.Ok() : GestureResult.Fail(failure));
            return true;
        });
    }

    private void RetainBindings(SceneLoadReplay load)
    {
        // Register before removal publishes missing bindings. Both transform
        // patches and group snapshots follow the same replacement on redo.
        foreach (var (key, token) in load.Entities)
            if (historyBinder.ResolveHistoryEntity(token) is { } entity)
                history.RetainLifecycleEntity(entity, () =>
                    load.Entities.TryGetValue(key, out var current) ? historyBinder.ResolveHistoryEntity(current) : null);
    }
}
