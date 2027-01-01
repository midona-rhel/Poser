using Poser.Domain.Operations;

namespace Poser.Application.Lifecycle;

public interface ISessionGenerationSource
{
    /// <summary>Current accepted GPose session identity, or null when inactive.</summary>
    SessionGeneration? ActiveSessionGeneration { get; }
}

/// <summary>Give each GPose session a distinct identity. Retire it before
/// cleaning up autosaves so work from that session cannot resume.</summary>
public sealed class SessionLifecycleCoordinator(Action finishAutoSave) : ISessionGenerationSource
{
    private readonly object _gate = new();
    private SessionGeneration? _active;
    private bool _closing;

    public SessionGeneration? ActiveSessionGeneration
    {
        get { lock (_gate) return _active; }
    }

    public SessionGeneration? OnGposeEntered()
    {
        lock (_gate)
        {
            if (_closing)
                return null;
            return _active ??= SessionGeneration.New();
        }
    }

    public void OnGposeExit()
    {
        lock (_gate)
        {
            if (_active == null)
                return;
            _active = null;
        }
        finishAutoSave();
    }

    /// <summary>Stop admission even if the host cannot dispatch the exit to the framework thread.</summary>
    public void InvalidateForUnload()
    {
        lock (_gate)
        {
            _active = null;
            _closing = true;
        }
    }
}
