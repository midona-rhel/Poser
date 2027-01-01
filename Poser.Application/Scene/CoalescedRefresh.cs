namespace Poser.Application.Scene;

/// <summary>
/// Collects requests for a refresh and runs at most one per frame. A request
/// only marks that a refresh is wanted; the owner runs it in its frame update.
/// However many requests come in one frame (a load that clears first sends one
/// for each actor it adds and removes), there is one refresh. It never runs
/// inside the code that asked for it, which may be a game hook.
/// </summary>
public sealed class CoalescedRefresh
{
    private int _pending;
    private volatile bool _stopped;

    public void Request() => Interlocked.Exchange(ref _pending, 1);

    /// <summary>Take the request before reading bindings so changes discovered during
    /// that read will trigger another pass on the next frame.</summary>
    public bool TryTake() => !_stopped && Volatile.Read(ref _pending) != 0
        && Interlocked.Exchange(ref _pending, 0) != 0;

    public void Cancel() => Interlocked.Exchange(ref _pending, 0);
    public void Stop() => _stopped = true;
}
