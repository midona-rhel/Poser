using Poser.Documents.Library;
using Poser.Application.AutoSave;

namespace Poser.Application.Library;

/// <summary>
/// Scans autosave folders in the background. Concurrent requests schedule at most
/// one additional pass, and TakeLatest transfers the latest result to the caller.
/// </summary>
public sealed class AutoSaveLibrary(string rootDirectory, string defaultRootDirectory,
    SceneAutoSaveService scenes, Action<string> error)
{
    public string RootDirectory { get; } = rootDirectory;
    /// <summary>Old pose backups are removed once, before the first scan lists them:
    /// in the backup folder, and in the default one older versions wrote to before
    /// the folder moved.</summary>
    private bool _oldRemoved;
    private readonly object _sync = new();
    private bool _scanning, _queued;
    private List<AutoSaveFolder>? _latest;

    public void RequestScan()
    {
        var root = RootDirectory;
        lock (_sync)
        {
            if (_scanning) { _queued = true; return; }
            _scanning = true;
        }
        _ = Task.Run(() =>
        {
            if (!_oldRemoved)
            {
                _oldRemoved = true;
                Poser.Documents.AutoSave.OldAutoSaves.RemovePoseBackups(root, error);
                if (!string.Equals(Path.GetFullPath(defaultRootDirectory), Path.GetFullPath(root),
                        StringComparison.OrdinalIgnoreCase))
                    Poser.Documents.AutoSave.OldAutoSaves.RemovePoseBackups(defaultRootDirectory, error);
            }
            while (true)
            {
                List<AutoSaveFolder> result;
                try { result = AutoSaveLibraryReader.Read(root, scenes.RootDirectory); }
                catch { result = []; }
                Volatile.Write(ref _latest, result);
                lock (_sync)
                {
                    if (!_queued) { _scanning = false; return; }
                    _queued = false;
                }
            }
        });
    }

    public List<AutoSaveFolder>? TakeLatest() => Interlocked.Exchange(ref _latest, null);
}

