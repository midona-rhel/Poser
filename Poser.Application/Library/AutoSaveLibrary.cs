using Poser.Documents.Library;

namespace Poser.Application.Library;

/// <summary>
/// Scans autosave folders in the background. Concurrent requests schedule at most
/// one additional pass, and TakeLatest transfers the latest result to the caller.
/// </summary>
public sealed class AutoSaveLibrary(string rootDirectory, string sceneRoot)
{
    public string RootDirectory { get; } = rootDirectory;
    private readonly object _sync = new();
    private bool _scanning, _queued;
    private List<AutoSaveFolder>? _latest;

    internal bool Contains(string path) => CharacterFileLibrary.IsInside(RootDirectory, path)
        || CharacterFileLibrary.IsInside(sceneRoot, path);

    public void RequestScan()
    {
        var root = RootDirectory;
        lock (_sync)
        {
            _latest = null;
            if (_scanning) { _queued = true; return; }
            _scanning = true;
        }
        _ = Task.Run(() =>
        {
            while (true)
            {
                List<AutoSaveFolder> result;
                try { result = AutoSaveLibraryReader.Read(root, sceneRoot); }
                catch { result = []; }
                lock (_sync)
                {
                    if (_queued)
                    {
                        _queued = false;
                        continue;
                    }
                    _scanning = false;
                    Volatile.Write(ref _latest, result);
                    return;
                }
            }
        });
    }

    public List<AutoSaveFolder>? TakeLatest() => Interlocked.Exchange(ref _latest, null);
}

