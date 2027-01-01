using Dalamud.Plugin.Services;
using Poser.Domain.Posing;
using Poser.Game.Entities;

namespace Poser.Game;

/// <summary>Bone indices and cached transforms belong to one build of one slot.</summary>
internal readonly record struct SkeletonBuild(ISkeleton Skeleton, long Revision)
{
    public SkeletonBuild(ISkeleton skeleton) : this(skeleton, skeleton.BuildRevision) { }

    public bool Current => Skeleton.IsValid && Skeleton.BuildRevision == Revision;
}

/// <summary>One pass per slot. Imports look up bones by partial and name on the
/// live skeleton. Captures that use cached transforms or indices require the
/// same build from registration through completion.</summary>
internal sealed class TransitiveActionScheduler(IPluginLog log)
{
    internal sealed class Batch
    {
        internal readonly List<(SkeletonBuild? Required, Action<IBone, BonePoseInfo>? Apply, Action<bool>? Done)> Work = [];
        internal SkeletonBuild? Started;
        internal Action<IBone, BonePoseInfo>? Apply;
        internal bool Executed;
        internal bool Waited;
    }

    private readonly Dictionary<SkeletonKey, Batch> _batches = [];

    public bool Contains(SkeletonKey key) => _batches.ContainsKey(key);

    public void Register(ISkeleton skeleton, Action<IBone, BonePoseInfo>? action,
        Action<bool>? completed, bool byName)
    {
        var key = SkeletonKey.Of(skeleton);
        if (!_batches.TryGetValue(key, out var batch))
            _batches.Add(key, batch = new Batch());
        if (batch.Started != null)
        {
            // A request made after the apply pass cannot claim its result.
            completed?.Invoke(false);
            return;
        }
        batch.Work.Add((byName ? null : new SkeletonBuild(skeleton), action, completed));
    }

    public Batch? Begin(SkeletonKey key, ISkeleton live)
    {
        if (!_batches.TryGetValue(key, out var batch) || batch.Started != null)
            return null;
        batch.Started = new SkeletonBuild(live);
        foreach (var work in batch.Work)
            if (work.Required == null || work.Required == batch.Started)
                batch.Apply += work.Apply;
        return batch;
    }

    // A registration made after rendering waits through the next framework
    // update. If rendering never returns, retire it before a later pose can run it.
    public void Advance()
    {
        List<Batch>? expired = null;
        foreach (var (key, batch) in _batches)
        {
            if (batch.Waited)
            {
                _batches.Remove(key);
                (expired ??= []).Add(batch);
            }
            else
                batch.Waited = true;
        }
        if (expired != null)
            foreach (var batch in expired)
                Finish(batch, false);
    }

    public void EndTransitiveActions(bool success = false)
    {
        if (_batches.Count == 0)
            return;
        var ended = _batches.Values.ToArray();
        _batches.Clear();
        foreach (var batch in ended)
            Finish(batch, success && batch.Executed && batch.Started is { Current: true });
    }

    public void Orphan(SkeletonKey key)
    {
        if (_batches.Remove(key, out var batch))
            Finish(batch, false);
    }

    private void Finish(Batch batch, bool success)
    {
        foreach (var work in batch.Work)
        {
            try { work.Done?.Invoke(success && (work.Required == null || work.Required == batch.Started)); }
            catch (Exception ex) { log.Warning($"Bone action completion failed: {ex.Message}"); }
        }
    }
}
