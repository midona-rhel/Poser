using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dalamud.Plugin;
using Poser.Application.Diagnostics;
using Poser.Application.Gaze;
using Poser.Application.World;
using Poser.Application.Scene;
using Poser.Application.Settings;
using Poser.Application.Transforms;
using Poser.Domain;

namespace Poser.Diagnostics;

/// <summary>Builds a local report from selected fields. No raw scene, log or settings file is copied.</summary>
public sealed class IssueReportService : IIssueReports, IDisposable
{
    private static readonly JsonSerializerOptions Json = new()
    {
        IncludeFields = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly ActionRecorder _recorder;
    private readonly UI.UserNotices _notices;
    private readonly IDalamudPluginInterface _plugin;
    private readonly ConfigurationService _config;
    private readonly SceneSession _scene;
    private readonly IGazeControl _gaze;
    private readonly IEnvironmentControl _environment;

    public IssueReportService(EditHistory history, IDalamudPluginInterface plugin,
        ConfigurationService config, SceneSession scene, UI.UserNotices notices,
        IGazeControl gaze, IEnvironmentControl environment)
    {
        _plugin = plugin;
        _config = config;
        _scene = scene;
        _gaze = gaze;
        _environment = environment;
        _notices = notices;
        _recorder = new ActionRecorder(history);
        notices.Posted += _recorder.Notice;
    }

    public void Dispose()
    {
        _notices.Posted -= _recorder.Notice;
        _recorder.Dispose();
    }

    public void RecordException(Exception exception) => _recorder.Exception(exception);

    public Outcome Save(bool includeScene, out string path)
    {
        path = string.Empty;
        bool created = false;
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(_plugin.GetPluginConfigDirectory(), "issues"));
            path = Path.Combine(folder.FullName, $"poser-issue-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.zip");
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            created = true;
            using var archive = new ZipArchive(file, ZipArchiveMode.Create);
            var snapshot = _scene.Snapshot;
            var config = _config.Config;
            Write(archive, "report.json", new
            {
                Poser = typeof(IssueReportService).Assembly.GetName().Version,
                Dalamud = typeof(IDalamudPluginInterface).Assembly.GetName().Version,
                Os = Environment.OSVersion.Version,
                WrittenAt = DateTime.UtcNow,
                Actors = snapshot.Actors.Count,
                Actions = _recorder.Snapshot(),
                Gaze = from actor in snapshot.Actors
                       let gaze = _gaze.Read(actor.Id)
                       where gaze != null
                       select new
                       {
                           Actor = _recorder.ActorToken(actor.Id.LogicalId),
                           gaze.Active, gaze.TargetStale, gaze.Settings.Mode, gaze.Settings.TargetType,
                           gaze.Settings.EyesLocked, gaze.Settings.HeadLocked, gaze.Settings.BodyLocked,
                           FollowsActor = gaze.Target is { } target ? _recorder.ActorToken(target.LogicalId) : null,
                       },
                Settings = new
                {
                    config.Version, config.OpenOnGPoseEnter, config.CloseWithGPose,
                    config.Display.AnonymousMode, config.Gizmo.GizmoScale,
                    AutoSave = config.AutoSave.Enabled,
                },
            });
            if (includeScene)
            {
                var environment = _environment.Read();
                Write(archive, "scene.json", new
                {
                    Actors = snapshot.Actors.Select(a => new
                    {
                        Actor = _recorder.ActorToken(a.Id.LogicalId),
                        a.IsPlayer, a.IsCompanion, a.IsAdopted, a.IsHidden,
                        Skeletons = a.Skeletons.Count,
                    }),
                    Lights = snapshot.Lights.Select(l => new { l.Kind, l.Ownership, l.IsOn, Attached = l.AttachedBone != null }),
                    Cameras = snapshot.Cameras.Select(c => new { c.Kind, c.IsLive, c.IsDefault, c.IsLocked }),
                    Props = snapshot.Props.Count,
                    WorldObjects = snapshot.WorldObjects.Count,
                    Overlays = snapshot.Overlays.Select(o => new { o.Kind, o.Visible }),
                    Environment = new
                    {
                        environment.CurrentWeatherId, environment.IsWeatherOverrideEnabled,
                        environment.MinuteOfDay, environment.IsTimeFrozen, environment.IsWaterFrozen,
                    },
                });
            }
            return Outcome.Ok();
        }
        catch (Exception ex)
        {
            if (created)
            {
                try { File.Delete(path); }
                catch (Exception cleanup)
                {
                    return Outcome.Fail($"The report failed and its incomplete file could not be removed. {cleanup.Message}");
                }
            }
            return Outcome.Fail(ex.Message);
        }
    }

    private static void Write(ZipArchive zip, string name, object data)
    {
        using var entry = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        JsonSerializer.Serialize(entry, data, Json);
    }
}
