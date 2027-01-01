using Poser.Domain.Transforms;
using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;
using Poser.Application.Transforms;
using Poser.Game.Entities;
using Poser.Game.Services;

namespace Poser.Game.Posing;

/// <summary>
/// Requests a transitive-action pass to refresh raw transform caches before an
/// export writes them. Every requested slot must refresh before a capture can
/// succeed; an interrupted or timed-out pass refuses the write. File and
/// clipboard exports, scene capture and posed duplication use the same
/// lifecycle; independent captures may be armed at once.
/// </summary>
public sealed class PoseExportCapture : IDisposable
{
    /// <summary>Maximum ticks to wait for refreshed caches.</summary>
    private const int CompletionTimeoutTicks = 60;

    private readonly IFramework _framework;
    private readonly IBonePosingService _posing;
    private readonly IPluginLog _log;

    private sealed class Export(IReadOnlyList<ISkeleton> slots, Func<IReadOnlyList<ISkeleton>, bool> write,
        Action<bool>? finished)
    {
        private readonly SkeletonBuild[] _builds = slots.Select(skeleton => new SkeletonBuild(skeleton)).ToArray();
        public int Remaining = slots.Count;
        public bool Failed;
        public bool Ready => Remaining == 0 && !Failed && _builds.All(build => build.Current);
        public bool Write() => write(slots);
        public void Finish(bool ok) => finished?.Invoke(ok);
    }

    private readonly Dictionary<long, Export> _pending = [];
    private long _generation;

    public PoseExportCapture(IFramework framework, IBonePosingService posing, IPluginLog log)
    {
        _framework = framework;
        _posing = posing;
        _log = log;
    }

    /// <summary>Whether an export is waiting to complete.</summary>
    public bool IsPending => _pending.Count > 0;

    /// <summary>Arms an export using the supplied write callback.</summary>
    public GestureResult Begin(
        IReadOnlyList<ISkeleton> slots,
        Func<IReadOnlyList<ISkeleton>, bool> write,
        Action<bool>? onFinished = null)
    {
        if (!_framework.IsInFrameworkUpdateThread)
            return GestureResult.Fail("Pose export must run on the framework thread.");
        if (slots.Count == 0)
            return GestureResult.Fail("The actor has no skeleton to export.");

        var id = ++_generation;
        _pending.Add(id, new Export(slots.ToArray(), write, onFinished));
        foreach (var slot in slots)
            _posing.RegisterTransitiveAction(slot, null, ran => EndSlot(id, ran));
        _framework.RunOnTick(() => Complete(id), delayTicks: CompletionTimeoutTicks);
        return GestureResult.Ok();
    }

    private void EndSlot(long id, bool ran)
    {
        if (!_pending.TryGetValue(id, out var export))
            return;
        export.Failed |= !ran;
        if (--export.Remaining == 0)
            _framework.RunOnTick(() => Complete(id));
    }

    private void Complete(long id)
    {
        if (!_pending.Remove(id, out var export))
            return;
        bool ok;
        try
        {
            var ready = export.Ready;
            if (!ready)
                _log.Warning("Pose export needs a completed refresh on each original skeleton.");
            ok = ready && export.Write();
        }
        catch (Exception ex)
        {
            _log.Warning($"Pose export write threw: {ex.Message}");
            ok = false;
        }
        try
        {
            export.Finish(ok);
        }
        catch (Exception ex)
        {
            _log.Warning($"Pose export completion callback threw: {ex.Message}");
        }
    }

    public void Dispose() => _pending.Clear();
}
