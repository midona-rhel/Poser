using System.Numerics;
using Poser.Application.Transforms;
using Poser.Domain.Identity;
using Poser.Domain.Transforms;

namespace Poser.Application.Diagnostics;

/// <summary>Issue reports describe the action without retaining its label, file name or error message.</summary>
public sealed record ActionRecord(
    DateTime At,
    string Kind,
    IReadOnlyList<ActionTarget>? Targets = null,
    object? Before = null,
    object? After = null);

public sealed record ActionTarget(
    TransformTargetKind Kind,
    string? Actor,
    PoseSlot? Slot,
    int? Partial,
    PoseTransform Before,
    PoseTransform? After);

/// <summary>Records committed changes only. Only the explicitly listed value types are retained.</summary>
public sealed class ActionRecorder : IDisposable
{
    private const int Capacity = 500;
    private readonly EditHistory _history;
    private readonly Queue<ActionRecord> _recent = new(Capacity);
    private readonly Dictionary<Guid, string> _tokens = new();

    public ActionRecorder(EditHistory history)
    {
        _history = history;
        _history.Appended += OnAppended;
    }

    public void Dispose() => _history.Appended -= OnAppended;

    public string ActorToken(Guid lineage)
    {
        lock (_recent)
        {
            if (!_tokens.TryGetValue(lineage, out var token))
                _tokens[lineage] = token = $"Actor {_tokens.Count + 1}";
            return token;
        }
    }

    public void Notice(string kind, string _) => Add(new(DateTime.UtcNow, kind));
    public void Exception(Exception exception) => Add(new(DateTime.UtcNow, exception.GetType().Name));

    public IReadOnlyList<ActionRecord> Snapshot()
    {
        lock (_recent) return _recent.ToArray();
    }

    private static object? Scalar(object? value) => value switch
    {
        bool or byte or sbyte or short or ushort or int or uint or long or ulong
            or float or double or decimal or Vector2 or Vector3 or Vector4 or Quaternion => value,
        Enum option => option.ToString(),
        _ => null,
    };

    private void OnAppended(HistoryEntry entry)
    {
        var now = DateTime.UtcNow;
        Add(entry switch
        {
            TransformPatch patch => new(now, "Transform", Describe(patch)),
            JournalStep step => new(now,
                step.RequiredAsset != null ? "File" : step.CompleteReplay != null ? "Disruptive" : "Value",
                Before: Scalar(step.BeforeValue), After: Scalar(step.AfterValue)),
            SceneLifecyclePatch => new(now, "Lifecycle"),
            _ => new(now, "Step"),
        });
    }

    private void Add(ActionRecord record)
    {
        lock (_recent)
        {
            if (_recent.Count == Capacity) _recent.Dequeue();
            _recent.Enqueue(record);
        }
    }

    private List<ActionTarget> Describe(TransformPatch patch)
    {
        var targets = new List<ActionTarget>(patch.Before.Count);
        for (int i = 0; i < patch.Before.Count; i++)
        {
            var before = patch.Before[i];
            var id = before.Target;
            var actor = id.Kind is TransformTargetKind.Actor or TransformTargetKind.Bone
                ? ActorToken(id.ActorLineage) : null;
            targets.Add(new(id.Kind, actor, id.Bone?.Skeleton.Slot, id.Bone?.PartialId, before.Transform,
                i < patch.After.Count ? patch.After[i].Transform : null));
        }
        return targets;
    }
}
