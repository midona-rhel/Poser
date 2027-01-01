using Poser.Application.Integration;
using Poser.Application.Presentation;
using Dalamud.Plugin.Services;
using Poser.Application.Scene;
using Poser.Application.World;

namespace Poser.Game.Scene;

/// <summary>Finish pending spawns, imports and world acquisitions even with every window closed.</summary>
public sealed class SceneCreationTick : IDisposable
{
    private readonly IFramework _framework;
    private readonly PendingSceneCreation _pending;
    private readonly WorldAcquisitionControl _acquisition;

    private readonly CharacterFileSession _files;
    private readonly IUserNotices _notices;

    public SceneCreationTick(IFramework framework, PendingSceneCreation pending,
        WorldAcquisitionControl acquisition, CharacterFileSession files, IUserNotices notices)
    {
        _framework = framework;
        _pending = pending;
        _acquisition = acquisition;
        _files = files;
        _notices = notices;
        _framework.Update += Tick;
    }

    private void Tick(IFramework _)
    {
        _pending.Tick();
        _acquisition.Tick();
        if (_files.Advance() is { Success: false } result)
            _notices.Failed("Import: " + (result.Detail ?? "The character file could not be applied."));
    }

    public void Dispose()
    {
        _framework.Update -= Tick;
        _files.CancelPendingSpawn();
    }
}
