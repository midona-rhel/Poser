using Poser.Domain.Scene;
using Poser.Application.Scene;
using Poser.Application.Selection;
using System.Linq;
#if DEBUG
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using Poser.Application.Animation;
using Poser.Domain.Animation;
using Poser.Domain.Identity;
using Poser.Game.Bindings;
using Poser.Application.Transforms;
using Poser.Application.Input;
using Poser.Application.Lifecycle;
using Poser.Game.Entities;
using Poser.Game.Services;
using Poser.UI;
using static Poser.UI.Widgets.Themes;
using Poser.Documents.Files;

namespace Poser.Bridge;

/// <summary>
/// A small local web server, in Debug builds only, that test scripts use to drive
/// Poser. Requests that touch the game run on the game's main thread, and every
/// answer is JSON.
/// </summary>
public sealed partial class DebugBridge : IDisposable
{
    public const int Port = 47999;

    private readonly IFramework _framework;
    private readonly Game.Environment.EnvironmentService _environment;
    private readonly Game.Environment.EnvironmentControl _environmentControl;
    private readonly global::Poser.UI.PoseFileInspectorSection _poseFiles;
    private readonly global::Poser.UI.PoseLibraryPane _poseLibrary;
    private readonly IPluginLog _log;
    private readonly Game.Animation.AnimationSession _animation;
    private readonly Game.Animation.AnimationNativeState _port;
    private readonly IActorManager _actors;
    private readonly StableBindingRegistry _bindings;
    private readonly Game.Scene.SceneLifecycleHistory _lifecycle;
    private readonly ISceneCreation _creation;
    private readonly IPendingSceneCreation _pendingCreation;
    private readonly global::Poser.Game.Integration.PenumbraIpc _penumbra;
    private readonly global::Poser.Application.Integration.IGlamourerPort _glamourer;
    private readonly global::Poser.Application.Integration.ICustomizePlusPort _customizePlus;
    private readonly global::Poser.Application.Integration.IntegrationSelectors _session;
    private readonly global::Poser.Application.Appearance.IActorAppearanceControl _appearance;
    private readonly global::Poser.Application.Settings.ReleaseNotesState _releaseNotes;
    private readonly global::Poser.Game.Services.ISkeletonService _skeletons;
    private readonly global::Poser.Application.Gaze.IGazeControl _gaze;
    private readonly global::Poser.Game.WorldObjects.WorldObjectService _worldObjects;
    private readonly global::Poser.Application.Library.IPoseLibraryService _library;
    private readonly global::Poser.Application.Companions.CompanionCatalog _companions;
    private readonly global::Poser.Game.Posing.IkBakeCapture _ikBake;
    private readonly global::Poser.Game.Services.IBonePosingService _bonePosing;
    private readonly Application.Posing.IIkConfigurationPort _ikConfiguration;
    private readonly ITransformEditing _transforms;
    private readonly global::Poser.UI.SkeletonOverlayWindow _overlay;
    private readonly global::Poser.UI.SkeletonOverlayPresentation _overlayPresentation;
    private readonly global::Poser.Application.Viewport.IViewportReads _viewport;
    private readonly TcpListener _listener;
    private readonly ITextureProvider _textures;
    private readonly ITextureReadbackProvider _readback;
    private readonly ISceneWorkflow _scenes;
    private readonly global::Poser.Application.Lifecycle.ActionGate _gate;

    // Routes that only read, cancel the running action, or press keys and move the mouse
    // the way a person would. Every other route starts something.
    private static readonly HashSet<string> RoutesAllowedWhileBusy = new(StringComparer.Ordinal)
    {
        "/actors", "/history", "/bone", "/bones", "/bonediff", "/state", "/resources", "/log",
        "/screenshot", "/cameras", "/groups", "/layers", "/glamstate", "/wardrobe", "/customize",
        "/uidrag", "/uiinput", "/uiwindows", "/uiscale", "/uiprobestate", "/shortcut", "/gamekeys",
        "/bakestate", "/importstate", "/profile", "/natives", "/appearanceevidence", "/penumbraidentity",
        "/catalogmodels", "/fonts", "/meta", "/cancel", "/dump", "/watch", "/busy",
    };

    /// <summary>A person cannot start an action while another one runs, and neither can a
    /// script here. Null when the route may run.</summary>
    private string? HeldByRunningAction(string path, Dictionary<string, string> query)
    {
        if (_gate.Running is not { } running || RoutesAllowedWhileBusy.Contains(path))
            return null;
        // These routes read when they are given nothing to change.
        bool reads = path switch
        {
            "/sceneautosaveconfig" => !query.ContainsKey("mode"),
            "/scene" => !query.ContainsKey("path"),
            "/rig" => !query.ContainsKey("allEars"),
            "/selectionremove" => !query.ContainsKey("start"),
            "/ik" => query.GetValueOrDefault("action", "read") == "read",
            "/posefile" => query.GetValueOrDefault("action", "read") == "read",
            "/loop" or "/physicsfreeze" or "/scrubfallback" or "/positionlock" => !query.ContainsKey("on"),
            "/expressionbake" => !query.ContainsKey("timeline"),
            "/environment" => !query.Keys.Any(key => key is "weather" or "hold" or "minute" or "frozen"),
            "/actorspeed" => !query.ContainsKey("value") && !query.ContainsKey("clear"),
            "/face" => !query.ContainsKey("unit") && !query.ContainsKey("reset"),
            "/presentation" => !query.Keys.Any(key => key is "visible" or "opacity" or "tint" or "wet" or "wetness" or "reset"),
            "/light" => !query.ContainsKey("property"),
            "/emote" => query.GetValueOrDefault("list") == "1",
            "/mcdf" => !query.Keys.Any(key => key is "import" or "spawn" or "reset" or "export"),
            "/selection" or "/parenting" => query.Count == 0,
            "/grouptransform" => !query.Keys.Any(key => key is "dx" or "dy" or "dz" or "yaw" or "scale"),
            _ => false,
        };
        return reads ? null : Json(new { ok = false, Detail = $"Wait for {running.Name} to finish." });
    }
    private readonly IdleModExport _idleExport;
    private readonly IDataManager _idleData;
    private readonly ISigScanner _idleScanner;
    private readonly Application.Scene.SceneLoadPreferences _scenePreferences;
    private readonly IPlacementAnchorSource _anchors;
    private readonly IGPoseService _gpose;
    private readonly IPosingService _posing;
    private readonly Application.Posing.IPoseCommands _poseCommands;
    private readonly Application.Integration.ICharacterFiles _characterFiles;
    private readonly IObjectTable _objects;
    private readonly IVirtualCameraService _cameras;
    private readonly Application.Presentation.ICameraControl _cameraControl;
    private readonly Application.Viewport.ICameraProjection _cameraProjection;
    private readonly CancellationTokenSource _stop = new();

    private readonly global::Poser.Application.Settings.ConfigurationService _configuration;
    private readonly IServiceProvider _services;
    private Task<SelectionRemovalResult>? _selectionRemovalProbe;

    public DebugBridge(
        IServiceProvider services,
        global::Poser.Application.Settings.ConfigurationService configuration,
        Game.Environment.EnvironmentService environment,
        Game.Environment.EnvironmentControl environmentControl,
        global::Poser.UI.PropertiesContent properties,
        global::Poser.UI.PoseLibraryPane poseLibrary,
        IFramework framework,
        IPluginLog log,
        Game.Animation.AnimationSession animation,
        Game.Animation.AnimationNativeState port,
        IActorManager actors,
        StableBindingRegistry bindings,
        Game.Scene.SceneLifecycleHistory lifecycle,
        ISceneCreation creation, IPendingSceneCreation pendingCreation,
        global::Poser.Game.Integration.PenumbraIpc penumbra,
        global::Poser.Application.Integration.IGlamourerPort glamourer,
        global::Poser.Application.Integration.ICustomizePlusPort customizePlus,
        global::Poser.Application.Integration.IntegrationSelectors session,
        global::Poser.Application.Appearance.IActorAppearanceControl appearance,
        global::Poser.Application.Settings.ReleaseNotesState releaseNotes,
        global::Poser.Game.Services.ISkeletonService skeletons,
        global::Poser.Application.Gaze.IGazeControl gaze,
        global::Poser.Game.Services.IBonePosingService bonePosing,
        Application.Posing.IIkConfigurationPort ikConfiguration,
        global::Poser.Application.Lifecycle.ActionGate gate,
        global::Poser.Game.WorldObjects.WorldObjectService worldObjects,
        global::Poser.Application.Companions.CompanionCatalog companions,
        global::Poser.Game.Posing.IkBakeCapture ikBake,
        global::Poser.Application.Library.IPoseLibraryService library,
        ITransformEditing transforms,
        global::Poser.Application.Viewport.IViewportReads viewport,
        global::Poser.UI.SkeletonOverlayWindow overlay,
        global::Poser.UI.SkeletonOverlayPresentation overlayPresentation,
        ITextureProvider textures,
        ITextureReadbackProvider readback,
        ISceneWorkflow scenes,
        Application.Scene.SceneLoadPreferences scenePreferences,
        IPlacementAnchorSource anchors,
        IGPoseService gpose,
        IPosingService posing,
        Application.Posing.IPoseCommands poseCommands,
        Application.Integration.ICharacterFiles characterFiles, IObjectTable objects,
        IVirtualCameraService cameras, Application.Presentation.ICameraControl cameraControl,
        Application.Viewport.ICameraProjection cameraProjection,
        Game.Transforms.TransformParenting parenting,
        SceneSession sceneSession, Application.Posing.IActorColliderCapture bodyColliders,
        IdleModExport idleExport, IDataManager idleData, ISigScanner idleScanner)
    {
        _services = services;
        _configuration = configuration;
        _environmentControl = environmentControl;
        _poseFiles = properties.PoseFiles;
        _poseLibrary = poseLibrary;
        _idleExport = idleExport;
        _idleData = idleData; _idleScanner = idleScanner;
        _parenting = parenting;
        _sceneSession = sceneSession; _bodyColliders = bodyColliders;
        _textures = textures;
        _readback = readback;
        _scenes = scenes;
        _scenePreferences = scenePreferences;
        _anchors = anchors;
        _gpose = gpose;
        _posing = posing;
        _poseCommands = poseCommands;
        _characterFiles = characterFiles;
        _objects = objects;
        _cameras = cameras;
        _cameraControl = cameraControl;
        _cameraProjection = cameraProjection;
        _environment = environment;
        _overlayPresentation = overlayPresentation;
        _transforms = transforms;
        _viewport = viewport;
        _overlay = overlay;
        _ikBake = ikBake;
        _companions = companions;
        _worldObjects = worldObjects;
        _library = library;
        _bonePosing = bonePosing;
        _ikConfiguration = ikConfiguration;
        _gate = gate;
        _penumbra = penumbra;
        _glamourer = glamourer;
        _customizePlus = customizePlus;
        _session = session;
        _appearance = appearance;
        _releaseNotes = releaseNotes;
        _skeletons = skeletons;
        _gaze = gaze;
        _framework = framework;
        _log = log;
        _animation = animation;
        _port = port;
        _actors = actors;
        _bindings = bindings;
        _lifecycle = lifecycle;
        _creation = creation;
        _pendingCreation = pendingCreation;
        _listener = new TcpListener(IPAddress.Loopback, Port);
        try
        {
            _listener.Start();
            _framework.Update += AdvanceUiDrag;
            _ = Task.Run(AcceptLoop);
            _log.Information($"[Bridge] listening on http://127.0.0.1:{Port}/");
        }
        catch (Exception ex)
        {
            _log.Error($"[Bridge] could not listen on {Port}: {ex.Message}");
        }
    }

    private int _disposed;

    /// <summary>Safe to call twice. The listener stops before the token is
    /// cancelled, because cancelling a token while a connection wait is pending
    /// on it throws during unload. The unload would then fail and leave the port
    /// held by the old copy of the plugin.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        // ImGui cleanup must run on the game's main thread, also during unload.
        // Do not wait for it here: unload may itself be running on that thread.
        _ = _framework.RunOnFrameworkThread(() =>
        {
            FinishUiDrag();
            StopLifetimeTrace();
            _framework.Update -= AdvanceUiDrag;
            StopKeyMessages();
        });
        try { _listener.Stop(); } catch { }
        try { _stop.Cancel(); } catch (ObjectDisposedException) { } catch (AggregateException) { }
        try { _stop.Dispose(); } catch { }
    }

    private async Task AcceptLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
            catch { break; }
            _ = Task.Run(() => Serve(client));
        }
    }

    private async Task Serve(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                var buffer = new byte[16384];
                int read = await stream.ReadAsync(buffer, 0, buffer.Length, _stop.Token);
                if (read <= 0)
                    return;
                var request = Encoding.UTF8.GetString(buffer, 0, read);
                var firstLine = request.Split("\r\n", 2)[0];
                var parts = firstLine.Split(' ');
                if (parts.Length < 2)
                    return;
                var url = parts[1];
                int q = url.IndexOf('?');
                string path = q < 0 ? url : url[..q];
                var query = ParseQuery(q < 0 ? string.Empty : url[(q + 1)..]);
                string body;
                int status = 200;
                try
                {
                    body = await Route(path, query);
                }
                catch (Exception ex)
                {
                    status = 500;
                    body = Json(new { error = ex.GetType().Name, message = ex.Message });
                }
                var payload = Encoding.UTF8.GetBytes(body);
                var header = Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 {status} OK\r\nContent-Type: application/json\r\n"
                    + $"Content-Length: {payload.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(header, 0, header.Length);
                await stream.WriteAsync(payload, 0, payload.Length);
                await stream.FlushAsync();
            }
            catch (Exception ex)
            {
                _log.Warning($"[Bridge] request failed: {ex.Message}");
            }
        }
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            string key = eq < 0 ? pair : pair[..eq];
            string value = eq < 0 ? "1" : pair[(eq + 1)..];
            result[WebUtility.UrlDecode(key)] = WebUtility.UrlDecode(value);
        }
        return result;
    }

    private static bool TryBoolean(string value, out bool result)
    {
        if (value == "1") { result = true; return true; }
        if (value == "0") { result = false; return true; }
        return bool.TryParse(value, out result);
    }

    /// <summary>A refusal when the request has a parameter the route does not know, so a
    /// misspelled or made-up parameter cannot quietly change something.</summary>
    private static string? UnknownParameter(Dictionary<string, string> query, params string[] known)
    {
        var unknown = query.Keys.Where(key => !known.Contains(key, StringComparer.OrdinalIgnoreCase)).ToArray();
        return unknown.Length == 0 ? null
            : Json(new { error = $"Unknown parameter: {string.Join(", ", unknown)}. Nothing was changed." });
    }

    /// <summary>Bridge output that includes fields, with Poser's own type resolver.</summary>
    private static readonly JsonSerializerOptions BridgeJsonFields = new()
    {
        IncludeFields = true,
        TypeInfoResolver = PoserJsonContracts.TypeInfo,
    };

    private static string Json(object value) =>
        JsonSerializer.Serialize(value, PoserJsonContracts.Default);

    // ── Routing ─────────────────────────────────────────────────────────

    private Task<string> SaveReport(Dictionary<string, string> query) =>
        _framework.RunOnFrameworkThread(() =>
        {
            if (HeldByRunningAction("/issuereport", query) is { } refusal)
                return refusal;
            var reports = (Application.Diagnostics.IIssueReports)_services.GetService(typeof(Application.Diagnostics.IIssueReports))!;
            var result = reports.Save(query.GetValueOrDefault("scene") == "1", out var saved);
            return result.Success
                ? Json(new { ok = true, saved, timedOut = false })
                : Json(new { ok = false, failure = result.Detail, timedOut = false });
        });

    private Task<string> Route(string path, Dictionary<string, string> query)
    {
        // Fixture requests must always pass the session check before dispatch.
        if (query.ContainsKey("fixtureActor") || query.ContainsKey("fixtureSession"))
            return _framework.RunOnFrameworkThread(() => RouteOnFramework(path, query));
        switch (path)
        {
            case "/issuereport":
                return SaveReport(query);
            case "/":
            case "/help":
                return Task.FromResult(Json(new
                {
                    bridgeVersion = 2,
                    capabilities = new[]
                    {
                        "scene.load.additive",
                        "scene.load.clear-first",
                        "scene.load.placement",
                        "groups.read", "groups.create", "groups.add", "groups.nest", "groups.remove",
                        "actor.model.read", "actor.model.set", "actor.model.reset", "actor.model.spawn",
                        "prop.model.read", "prop.model.set",
                        "world-object.model.read", "world-object.model.respawn",
                        "world-source.read", "world-source.acquire",
                        "overlay-node.create", "overlay-node.read", "overlay-node.move", "overlay-node.scale",
                        "library.entry.save", "library.entry.spawn", "library.entry.placement", "library.entry.camera-save",
                        "scene-autosave.isolated-root", "scene-autosave.result.read",
                        "actor.weapon-state.read", "actor.weapon-state.set", "actor.weapon-visibility.set",
                        "bone.authored-modification.read",
                        "ui.sidebar.materialized-bone-labels.read",
                        "actor.appearance-evidence.read", "actor.integration-identity.read",
                        "actor.penumbra-identity.read", "actor.mcdf.cancel", "actor.mcdf.presentation-trace",
                        "integration.cleanup-owned-ids.capture", "integration.cleanup-owned-ids.verify",
                        "integration.cleanup-owned-ids.fixture",
                        "ui.scale.read", "camera.lock.set",
                        "ui.reference-images.read", "ui.reference-images.add", "ui.reference-images.remove",
                        "gaze.target.set", "camera.target.follow",
                        "autosave.status.read", "autosave.library.refresh", "autosave.library.read",
                        "selection.entities",
                    },
                    endpoints = new[]
                    {
                        "/actors",
                        "/busy (the action that is running, such as Import pose, or null; other actions wait for it)",
                        "/selection?actors=INDEX,INDEX or entity=EXACT_ID or entities=EXACT_ID,EXACT_ID (omit to read; empty actors/entities to clear)",
                        "/selectionremove?start=1&expected=id,id (normal selected-entity removal; omit start to read completion)",
                        "/shortcut?chord=Ctrl%2BI&kind=Down|Held|Released (probes configured bindings; no binding edits)",
                        "/gpose?action=leave|enter (leaves or enters GPose like the game's /gpose)",
                        "/cpose (runs the game's /cpose on your character; use it outside GPose)",
                        "/issuereport?scene=1|0 (saves an issue report the way the report dialog does; answers with the saved path or the failure)",
                        "/loads[?collect=0] (how many loads of Poser are in memory, after three full collections unless collect=0; growing by one per reload is a leak)",
                        "/gamekeys?keys=SHIFT,A&frames=60&mode=messages (holds game keys for that many frames, then records as many without; mode=messages sends real key messages; omit keys to read the recorded camera values)",
                        "/parenting (read), ?create=collider|light, ?child=ID&parent=ID|none, ?child=ID&dx=NUMBER&dy=NUMBER&dz=NUMBER&yaw=DEGREES&scale=NUMBER, ?child=ID&remove=1",
                        "/bodycolliders?actor=NAME|INDEX (generate through the normal command)",
                        "/cameras (read-only camera values; no scene file written)",
                        "/camera?create=Free|Game or ?camera=NAME&action=live|angle|pan|roll|fov|dolly|zoom&x=NUMBER&y=NUMBER (application commands)",
                        "/camera?camera=NAME&action=probe-native-pan&x=NUMBER&y=NUMBER (Debug: native pan for camera-rest recording tests)",
                        "/sceneadd?path=ABSOLUTE_PATH&placement=AsSaved (new actors, props, lights and overlays only)",
                        "/scene", "/scene?path=ABSOLUTE_PATH&placement=AsSaved|InFrontOfCamera&clear=true|false&relativeToOrigin=true|false",
                        "/groups", "/group?action=create&name=NAME&members=SELECTION_ID,SELECTION_ID|add&group=ID&member=SELECTION_ID|nest&parent=ID&child=ID|remove&group=ID",
                        "/catalogmodels?actor=NAME|INDEX&limit=20", "/actormodel?actor=NAME|INDEX&model=ID|reset=true or ?spawn=MODEL_ID",
                        "/propmodel?prop=SELECTION_ID&model=ID&submodel=ID&variant=ID",
                        "/objectdye?object=SELECTION_ID&stain=N&stain2=N or &tint=R,G,B (0 to 1); &tocamera=1 moves it to the camera; ?createprop=1 spawns a prop; nothing else reads",
                        "/worldobjectmodel?object=SELECTION_ID&path=ABSOLUTE_RESOURCE_PATH",
                        "/overlaynode?action=create&kind=Talk|Balloon|Status or ?overlay=SELECTION_ID&x=NUMBER&y=NUMBER|scale=NUMBER|dragX=NUMBER&dragY=NUMBER",
                        "/libraryentry?action=save&entity=SELECTION_ID&path=NEW_ABSOLUTE_PATH or action=spawn&kind=Overlay&path=ABSOLUTE_PATH&placement=AsSaved|InFrontOfCamera|RelativeToCamera|RelativeToSelectedActor",
                        "/worldsources?kinds=Object,Effect,Light&force=true or ?acquire=CANDIDATE_GUID",
                        "/sceneautosaveconfig (read) or ?mode=isolate&root=ABSOLUTE_DISPOSABLE_PATH or ?mode=restore&root=PRIOR_OVERRIDE",
                        "/screenshot", "/rig?actor=NAME|INDEX", "/resources?actor&full=1",
                        "/bone?actor=NAME|INDEX&name=BONE&partial=0 (evaluated/raw plus full authored modification)",
                        "/bonepresetaction?actor&name=BONE&slot=Character&partial=0&map=Body|Face&operation=Add|Remove (omit operation to inspect)",
                        "/uiinput?x=SCREEN_X&y=SCREEN_Y&button=0&down=1|0&key=Enter&text=TEXT&wheel=AMOUNT",
                        "/uidrag?x=START_X&y=START_Y&toX=END_X&toY=END_Y&frames=12&ctrl=0 (ctrl=1 holds Ctrl, read status without coordinates; cancel=1 releases)",
                        "/uiwindows (read); ?name=EXACT_POSER_WINDOW_NAME&open=true|false&x=SCREEN_X&y=SCREEN_Y&width=PIXELS&height=PIXELS controls a registered Poser window",
                        "/uiscale (read-only Dalamud scale, viewport pixels and frame telemetry)",
                        "/referenceimages (read) or ?add=ABSOLUTE_IMAGE_PATH or ?remove=RETURNED_ID",
                        "/uiprobestate?case=bone-labels&actor=NAME|INDEX (materialized Sidebar labels plus effective/preview friendly-name state)",
                        "/history", "/undo?selected=1", "/redo?selected=1 (any other parameter is refused)", "/overlay?all=1&visible=1&show=1&mode=Default|Octahedra|Joints", "/profile",
                        "/glamstate?actor", "/wardrobe?actor", "/setitem?actor&slot=3&item=ID&dye1=0&dye2=0",
                        "/customize?actor", "/setcustomize?actor&key=Hairstyle&value=5",
                        "/setbone?actor&name=j_ude_a_l&partial=0&deg=30&axis=x|y|z&dx=0&dy=0&dz=0  (journaled)",
                        "/ik?actor&name=BONE&action=read|set|defaults|bone|entity&solver=TwoJoint|Ccd|Fabrik|Rope&parentDepth=3&childDepth=0&targetMode=Actor|World&enabled=1|0&collisions=1|0 (journaled)",
                        "/state?actor=NAME|INDEX",
                        "/weaponstate?actor=NAME|INDEX&drawn=true|false&visible=true|false (production draw/sheath and appearance visibility controls)",
                        "/appearanceevidence?actor=NAME|INDEX (identity plus production Penumbra/Glamourer reads)",
                        "/penumbraidentity?actor=NAME|INDEX (stable actor, native GPose slot, exact production integration name and Penumbra assignment)",
                        "/mcdf?actor=NAME|INDEX&import=PATH|cancel=true (production character-file command plus retained presentation trace)",
                        "/integrationcleanupids (pending read), ?prepareCustomizeActor=NAME|INDEX, ?captureActor=NAME|INDEX, ?verifyPenumbra=CAPTURED_GUID, or ?verifyCustomize=CAPTURED_GUID (one-shot exact owned IDs)",
                        "/gazetarget?actor=NAME|INDEX|SELECTION_ID&target=NAME|INDEX|SELECTION_ID",
                        "/cameratarget?camera=CAMERA_SELECTION_ID (read) or &actor=NAME|INDEX|SELECTION_ID (follow)",
                        "/autosavestatus (the folder older Poser versions kept pose backups in)",
                        "/autosavelibrary?action=refresh|read",
                        "/gaze?actor", "/gazemode?actor&mode=None|Forward|Camera|Position|Entity",
                        "/gazepoint?actor&x=0&y=0&z=0&part=None|Eyes|Head|Body  (one committed edit)",
                        "/apply?actor&slot=1&timeline=8136",
                        "/play?actor&slot=1", "/pause?actor&slot=1",
                        "/pauseall?actor", "/resumeall?actor",
                        "/scrub?actor&slot=1&time=SECONDS",
                        "/loop?actor&slot=1&on=1|0 (read without on)",
                        "/speed?actor&slot=1&value=0.5", "/clearspeed?actor&slot=1",
                        "/reset?actor&slot=1",
                        "/layers?actor (every layer: live timeline, clock reading, speed, weight, loop, ended, selection; held expression; paused)",
                        "/weight?actor&slot=1&value=0.5 (1 releases)",
                        "/expression?actor&hold=TIMELINE | &release=1",
                        "/expressionbake?actor&timeline=TIMELINE (read whether a bake runs without timeline)",
                        "/resetall?actor (Reset > All in the inspector's Pose section)",
                        "/actorspeed?actor&value=SPEED | &clear=1 (the whole actor's speed; read without either)",
                        "/positionlock?actor&on=1|0 (read without on)",
                        "/face?actor&unit=ID&weight=W | &reset=1 (the face sliders; read without either)",
                        "/presentation?actor&visible=1|0&opacity=0..1&tint=R,G,B,A&model=Character&wet=1|0&wetness=W,S,D&reset=1 (read without any)",
                        "/light?light=INDEX|SELECTION_ID&property=NAME&value=VALUE (a LightProperties value; read without property)",
                        "/environment?weather=ID&hold=1|0&minute=0..1439&frozen=1|0 (read without any)",
                        "/physicsfreeze?on=1|0", "/scrubfallback?on=1|0 (both read without on)",
                        "/posefile?actor&action=read|import|export&path=ABSOLUTE_PATH&full=1",
                        "/lips?actor&timeline=TIMELINE (0 restores)",
                        "/emote?actor&name=EMOTE_NAME&pick=N&start=1 (the General section's Apply; pick chooses between emotes with the same name; a name that is not exact, or list=1, only lists the matches; with list=1, kind=Expression searches expressions)",
                        "/stance?actor&stance=Idle|SitGround|SitChair|Sleeping&pose=0",
                        "/seeklayer?actor&slot=1&time=SECONDS (by the layer's own clock; an ended layer is played again held first)",
                        "/wear?actor&slot=3&item=ITEM_ID&dye1=0&dye2=0 (the wardrobe's journaled item change; without item: read the slot)",
                        "/poseedit?actor&action=reset|mirror|stash|applystash&region=All|Body|Face|Hair",
                        "/watch?actor", "/dump?actor", "/findclocks?actor",
                        "/clone?actor", "/dupepose?actor",
                        "/log?lines=200&filter=REGEX",
                        "/actorname", "/bake", "/bakestate", "/bonediff", "/bones",
                        "/cancel", "/clips", "/clothingonly", "/collections", "/destroy",
                        "/dupe", "/envhold", "/equip", "/fonts", "/gameui",
                        "/gazelock", "/gazeparts", "/gazeprobe", "/grouptransform", "/idlecheck",
                        "/idleexport", "/importstate", "/interior", "/library", "/lifetimetrace",
                        "/meta", "/movediag", "/natives", "/peek", "/placement",
                        "/poke", "/redraw", "/releasenotes", "/rotatebone", "/scalebone",
                        "/setcollection", "/sigscan", "/spawncatalog", "/spawnobject", "/testlight",
                        "/worldobjects", "/writelog",
                    },
                }));
            case "/log":
                return Task.FromResult(TailLog(query));
            case "/screenshot":
                return Screenshot();
            case "/bodycolliders":
                return CreateBodyColliders(query);
            case "/clothingonly":
                return ClothingOnly(query);
            case "/worldobjectmodel":
                return WorldObjectModel(query);
            case "/worldsources":
                return WorldSources(query);
            case "/autosavestatus":
                return _framework.RunOnFrameworkThread(() => Json(AutoSaveStatus()));
            case "/autosavelibrary":
                return _framework.RunOnFrameworkThread(() => Json(AutoSaveLibraryCommand(query)));
            case "/sceneautosaveconfig":
                return _framework.RunOnFrameworkThread(() => HeldByRunningAction(path, query) ?? Json(SceneAutoSaveConfigCommand(query)));
            case "/idleexport":
                return ExportIdle(query);
            case "/idlecheck":
                if (query.TryGetValue("repackage", out var destination))
                    return _framework.RunOnFrameworkThread(() => HeldByRunningAction(path, query) ?? Json(Game.Animation.IdleModDiagnostics.Repackage(
                        query["path"], destination, query["race"], query["face"], _idleData, _idleScanner)));
                return _framework.RunOnFrameworkThread(() => Json(Game.Animation.IdleModDiagnostics.Inspect(
                    query["path"], query["race"], query["face"], _idleData, _idleScanner)));
            case "/peek":
                return Task.FromResult(Peek(query));
            case "/poke":
                return _framework.RunOnFrameworkThread(() => HeldByRunningAction(path, query) ?? Poke(query));
            default:
                return _framework.RunOnFrameworkThread(() => RouteOnFramework(path, query));
        }
    }

    private async Task<string> ExportIdle(Dictionary<string, string> query)
    {
        string? waitMessage = null;
        var actor = await _framework.RunOnFrameworkThread(() =>
        {
            waitMessage = HeldByRunningAction("/idleexport", query);
            var live = FindActor(query.GetValueOrDefault("actor", "0"));
            return live == null ? (ActorId?)null : _bindings.GetActorId(live);
        });
        if (waitMessage != null) return waitMessage;
        if (actor == null) return Json(new { error = "No such actor." });
        await _idleExport.ExportAsync(actor.Value, query["path"]);
        return Json(new { ok = true, path = query["path"] });
    }

    private object History() => new
    {
        canUndo = _transforms.CanUndo,
        canRedo = _transforms.CanRedo,
        undo = _transforms.UndoDescription,
        redo = _transforms.RedoDescription,
    };

    private async Task<string> Screenshot()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var viewport = await _framework.RunOnFrameworkThread(
            () => Dalamud.Bindings.ImGui.ImGui.GetMainViewport().ID);
        using var texture = await _textures.CreateFromImGuiViewportAsync(
            new Dalamud.Interface.Textures.ImGuiViewportTextureArgs
            {
                ViewportId = viewport,
                AutoUpdate = false,
                TakeBeforeImGuiRender = false,
            }, "Poser debug screenshot", timeout.Token);
        using var stream = new MemoryStream();
        var png = _readback.GetSupportedImageEncoderInfos()
            .First(codec => codec.MimeTypes.Contains("image/png"));
        await _readback.SaveToStreamAsync(texture, png.ContainerGuid, stream,
            leaveWrapOpen: true, leaveStreamOpen: true, cancellationToken: timeout.Token);
        return Json(new { mimeType = "image/png", width = texture.Width,
            height = texture.Height, data = Convert.ToBase64String(stream.ToArray()) });
    }

    private string? FixtureSession =>
        ((Application.Lifecycle.ISessionGenerationSource)_services.GetService(
            typeof(Application.Lifecycle.ISessionGenerationSource))!).ActiveSessionGeneration?.Value.ToString("N");

    private string RouteOnFramework(string path, Dictionary<string, string> query)
    {
        if ((query.ContainsKey("fixtureActor") || query.ContainsKey("fixtureSession"))
            && (!query.Remove("fixtureSession", out var session) || session != FixtureSession
                || !query.Remove("fixtureActor", out var expectedActor)
                || !_gpose.IsGPosing || _actors.Actors.Count == 0
                || _bindings.GetActorId(_actors.Actors[0])?.LogicalId.ToString("N") != expectedActor))
            return Json(new { fixtureChanged = true, error = "GPose or Actor 1 changed. The check stopped." });
        if (HeldByRunningAction(path, query) is { } waitMessage) return waitMessage;
        if (path == "/parenting") return ParentingProbe(query);
        switch (path)
        {
            case "/groups": return Json(ReadGroups());
            case "/group": return Json(GroupCommand(query));
            case "/grouptransform": return Json(GroupTransformCommand(query));
            case "/catalogmodels": return Json(CatalogModels(query));
            case "/actormodel": return Json(ActorModel(query));
            case "/propmodel": return Json(PropModelCommand(query));
            case "/objectdye": return Json(ObjectDyeCommand(query));
            case "/overlaynode": return Json(OverlayNodeCommand(query));
            case "/libraryentry": return Json(LibraryEntryCommand(query));
            case "/gazetarget": return Json(GazeTargetCommand(query));
            case "/cameratarget": return Json(CameraTargetCommand(query));
            case "/importstate":
                return Json(new { import = _poseFiles.DebugImportState, library = _poseLibrary.DebugTargetState });
            case "/interior":
            {
                if (query.TryGetValue("value", out var brightness))
                {
                    _environmentControl.SetInteriorBrightness(float.Parse(brightness, CultureInfo.InvariantCulture));
                    _environmentControl.Seal();
                }
                if (query.GetValueOrDefault("release") == "1")
                    _environmentControl.ReleaseInteriorBrightness();
                if (query.GetValueOrDefault("reset") == "1")
                    _environmentControl.ResetInteriorBrightness();
                var reading = _environmentControl.Read();
                return Json(new { reading.IsHousingInterior, reading.InteriorBrightness,
                    reading.IsInteriorBrightnessOverridden, binding = _environment.HousingInteriorBinding, history = History() });
            }
            case "/gpose":
            {
                // Leaves or enters GPose the way the game's own /gpose does, to try
                // what Poser does when GPose ends.
                string action = query.GetValueOrDefault("action", "");
                if (action is not ("leave" or "enter"))
                    return Json(new { error = "action must be leave or enter" });
                unsafe
                {
                    var ui = FFXIVClientStructs.FFXIV.Client.UI.UIModule.Instance();
                    if (action == "leave") ui->ExitGPose();
                    else ui->EnterGPose();
                }
                return Json(new { ok = true, action });
            }
            case "/cpose":
            {
                // Runs the game's own /cpose on your character, outside GPose, so the
                // GPose copy starts in a standing pose Poser did not set. It sends
                // only this one command and never other chat text.
                unsafe
                {
                    var command = FFXIVClientStructs.FFXIV.Client.System.String.Utf8String.FromString("/cpose");
                    FFXIVClientStructs.FFXIV.Client.UI.UIModule.Instance()->ProcessChatBoxEntry(command);
                    command->Dtor(true);
                }
                return Json(new { ok = true });
            }
            case "/loads":
            {
                // How many loads of Poser are still in memory. Each Debug deploy loads a
                // new one; after a reload the old one should be freed, so the count stays
                // the same. A count that grows by one per reload is a leaked reload.
                // collect=0 reads without forcing collections first.
                if (query.GetValueOrDefault("collect") != "0")
                    for (int i = 0; i < 3; i++)
                    {
                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                    }
                int assemblies = AppDomain.CurrentDomain.GetAssemblies().Count(a => a.GetName().Name == "Poser");
                return Json(new { assemblies, heapMb = GC.GetTotalMemory(false) / 1048576 });
            }
            case "/gamekeys":
            {
                // Holds real game keys, which /shortcut and /uiinput cannot do, and
                // records the game camera each frame so a jitter can be measured.
                var service = (global::Poser.Game.Cameras.VirtualCameraService)_cameras;
                // record=1 keeps the last minute of frames; record=read returns them;
                // record=0 stops. For a problem someone makes happen by hand.
                if (query.TryGetValue("record", out var record))
                {
                    var rolling = service.DebugRolling(record == "read" ? null : record == "1");
                    return Json(new { columns = rolling.Columns, samples = record == "read" ? rolling.Samples : [],
                        frames = rolling.Samples.Length });
                }
                if (query.TryGetValue("keys", out var names))
                {
                    var keys = names.Split(',', StringSplitOptions.RemoveEmptyEntries)
                        .Select(name => Enum.Parse<Dalamud.Game.ClientState.Keys.VirtualKey>(name, true)).ToArray();
                    int frames = int.Parse(query.GetValueOrDefault("frames", "60"), CultureInfo.InvariantCulture);
                    if (frames <= 0 || keys.Length == 0)
                        return Json(new { error = "Choose keys and a positive frame count." });
                    // mode=messages sends real key messages, which Dalamud and other
                    // plugins also see; the default writes the game's input frame only.
                    if (query.GetValueOrDefault("mode") == "messages")
                    {
                        StartKeyMessages(keys, frames);
                        service.DebugHoldKeys([], frames);
                    }
                    else
                        service.DebugHoldKeys(keys, frames);
                }
                var keyHold = service.DebugKeyHold();
                return Json(new { framesLeft = keyHold.FramesLeft, columns = keyHold.Columns, samples = keyHold.Samples });
            }
            case "/shortcut":
            {
                // Settings are also saved after other edits and on shutdown, so a
                // change made here for testing would stay. This route only reads them.
                if (query.ContainsKey("action") || query.ContainsKey("primary") ||
                    query.ContainsKey("secondary") || query.ContainsKey("reset") || query.ContainsKey("clear"))
                    return Json(new { error = "Change bindings in Settings. This endpoint only probes configured shortcuts." });
                if (query.TryGetValue("chord", out var chord))
                {
                    var ui = (global::Poser.UI.UIManager)_services.GetService(typeof(IUIManager))!;
                    return Json(ui.DebugShortcut(chord,
                        Enum.Parse<KeyEventKind>(query.GetValueOrDefault("kind", "Down"), true)));
                }
                return Json(global::Poser.Documents.Config.KeybindRegistry.Resolve(_configuration.Config.UI.Bindings));
            }
            case "/placement": return JsonSerializer.Serialize(PlacementCommand(query), BridgeJsonFields);
            case "/selection":
            {
                if (query.TryGetValue("entities", out var entityKeys))
                {
                    var available = SelectionProbeEntities().ToArray();
                    var ids = new List<SelectionId>();
                    foreach (var key in entityKeys.Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var match = available.Where(entry => entry.Id.ToString() == key).ToArray();
                        if (match.Length != 1 || _sceneSession.Resolve(match[0].Id) != match[0].Id)
                            return Json(new { error = $"No such current entity: {key}" });
                        ids.Add(match[0].Id);
                    }
                    _sceneSession.Selection.Clear();
                    foreach (var selectedId in ids) _sceneSession.Selection.Add(selectedId);
                }
                else if (query.TryGetValue("entity", out var entityKey))
                {
                    var match = SelectionProbeEntities().Where(entry => entry.Id.ToString() == entityKey).ToArray();
                    if (match.Length != 1 || _sceneSession.Resolve(match[0].Id) != match[0].Id)
                        return Json(new { error = "No such current entity." });
                    _sceneSession.Selection.Select(match[0].Id);
                }
                else if (query.TryGetValue("actors", out var actorKeys) || query.GetValueOrDefault("clear") == "1")
                {
                    var ids = new List<SelectionId>();
                    foreach (var selectionKey in (actorKeys ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var target = FindActor(selectionKey);
                        if (target == null || _bindings.GetActorId(target) is not { } targetId)
                            return Json(new { error = "No such actor." });
                        ids.Add(SelectionId.ForActor(targetId));
                    }
                    _sceneSession.Selection.Clear();
                    foreach (var selectedId in ids) _sceneSession.Selection.Add(selectedId);
                }
                return Json(_sceneSession.Selection.Selected.Select(id => id.ToString()).ToArray());
            }
            case "/selectionremove":
            {
                if (query.GetValueOrDefault("start") == "1")
                {
                    if (_selectionRemovalProbe is { IsCompleted: false })
                        return Json(new { error = "A removal is already running." });
                    var selected = _sceneSession.Selection.Selected.ToArray();
                    if (selected.Length == 0 || !query.TryGetValue("expected", out var expected)
                        || !selected.Select(id => id.ToString()).Order(StringComparer.Ordinal)
                            .SequenceEqual(expected.Split(',').Order(StringComparer.Ordinal)))
                        return Json(new { error = "The selection changed. Nothing was removed." });
                    var actions = (ISelectedEntityActions)_services.GetService(typeof(ISelectedEntityActions))!;
                    _selectionRemovalProbe = actions.Remove(selected);
                }
                if (_selectionRemovalProbe is null) return Json(new { started = false });
                if (!_selectionRemovalProbe.IsCompleted) return Json(new { running = true });
                if (!_selectionRemovalProbe.IsCompletedSuccessfully)
                    return Json(new { error = _selectionRemovalProbe.Exception?.GetBaseException().Message ?? "Removal cancelled." });
                var result = _selectionRemovalProbe.Result;
                var removed = result.Items.Where(item => item.Status == SelectionRemovalStatus.Removed)
                    .Select(item => item.Id.ToString()).ToArray();
                return Json(new { running = false, result, removed, complete = removed.Length == result.Items.Count });
            }
            case "/uidrag":
                return UiDrag(query);
            case "/uiscale":
            {
                var viewport = Dalamud.Bindings.ImGui.ImGui.GetMainViewport();
                return Json(new
                {
                    globalScale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale,
                    viewportPositionPixels = new { x = viewport.Pos.X, y = viewport.Pos.Y },
                    viewportSizePixels = new { x = viewport.Size.X, y = viewport.Size.Y },
                    frame = Dalamud.Bindings.ImGui.ImGui.GetFrameCount(),
                    framerate = Dalamud.Bindings.ImGui.ImGui.GetIO().Framerate,
                });
            }
            case "/referenceimages":
                return ReferenceImages(query);
            case "/integrationcleanupids":
                return Json(IntegrationCleanupIds(query));
            case "/uiwindows":
            {
                var windows = (global::Poser.UI.Composition.UiWindowSet)_services.GetService(typeof(global::Poser.UI.Composition.UiWindowSet))!;
                if (query.TryGetValue("name", out var requestedName))
                {
                    var requested = windows.System.Windows.SingleOrDefault(window => window.WindowName == requestedName);
                    if (requested is null)
                        return Json(new { error = "No registered Poser window has that exact name." });

                    bool? requestedOpen = null;
                    if (query.TryGetValue("open", out var openText))
                    {
                        if (!bool.TryParse(openText, out var parsedOpen))
                            return Json(new { error = "open must be true or false." });
                        requestedOpen = parsedOpen;
                    }

                    static bool TryWindowNumber(string? text, out float value)
                    {
                        value = default;
                        return text is not null
                            && float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                            && float.IsFinite(value);
                    }

                    var native = Dalamud.Bindings.ImGui.ImGuiP.FindWindowByName(requested.WindowName);
                    var hasX = query.TryGetValue("x", out var xText);
                    var hasY = query.TryGetValue("y", out var yText);
                    var x = default(float);
                    var y = default(float);
                    if (hasX != hasY || hasX && (!TryWindowNumber(xText, out x) || !TryWindowNumber(yText, out y)))
                        return Json(new { error = "x and y must be supplied together as finite numbers." });

                    var hasWidth = query.TryGetValue("width", out var widthText);
                    var hasHeight = query.TryGetValue("height", out var heightText);
                    var width = default(float);
                    var height = default(float);
                    if (hasWidth != hasHeight
                        || hasWidth && (!TryWindowNumber(widthText, out width) || !TryWindowNumber(heightText, out height)
                            || width < 64f || width > 8192f || height < 64f || height > 8192f))
                        return Json(new { error = "width and height must be supplied together as finite values from 64 through 8192 pixels." });

                    if (requestedOpen is { } requestedOpenValue) requested.IsOpen = requestedOpenValue;
                    if (hasX)
                    {
                        var position = new System.Numerics.Vector2(x, y);
                        if (native.IsNull)
                        {
                            requested.Position = position;
                            requested.PositionCondition = Dalamud.Bindings.ImGui.ImGuiCond.Once;
                        }
                        else Dalamud.Bindings.ImGui.ImGui.SetWindowPos(requested.WindowName, position);
                    }
                    if (hasWidth)
                    {
                        var size = new System.Numerics.Vector2(width, height);
                        if (native.IsNull)
                        {
                            requested.Size = size;
                            requested.SizeCondition = Dalamud.Bindings.ImGui.ImGuiCond.Once;
                        }
                        else Dalamud.Bindings.ImGui.ImGui.SetWindowSize(requested.WindowName, size);
                    }
                }

                var result = new List<object>();
                foreach (var window in windows.System.Windows)
                {
                    var native = Dalamud.Bindings.ImGui.ImGuiP.FindWindowByName(window.WindowName);
                    result.Add(new
                    {
                        name = window.WindowName,
                        registered = true,
                        published = !native.IsNull,
                        x = native.IsNull ? (float?)null : native.Pos.X,
                        y = native.IsNull ? (float?)null : native.Pos.Y,
                        width = native.IsNull ? (float?)null : native.Size.X,
                        height = native.IsNull ? (float?)null : native.Size.Y,
                        open = window.IsOpen,
                    });
                }
                return Json(result);
            }
            case "/uiinput":
            {
                // Input goes only into ImGui's input queue, never to the desktop
                // or the game's targeting. Each request is one event; after a drag
                // or key press, release the held button or key with down=0.
                var io = Dalamud.Bindings.ImGui.ImGui.GetIO();
                var down = query.TryGetValue("down", out var pressed) && pressed == "1";
                if (query.TryGetValue("x", out var x) && query.TryGetValue("y", out var y))
                    io.AddMousePosEvent(float.Parse(x, CultureInfo.InvariantCulture), float.Parse(y, CultureInfo.InvariantCulture));
                if (query.TryGetValue("button", out var button))
                {
                    int number = int.Parse(button);
                    if (number < 0 || number > 4)
                        return Json(new { error = "Mouse button must be 0 through 4." });
                    io.AddMouseButtonEvent(number, down);
                }
                if (query.TryGetValue("key", out var key))
                    io.AddKeyEvent(Enum.Parse<Dalamud.Bindings.ImGui.ImGuiKey>(key, true), down);
                if (query.TryGetValue("text", out var text))
                    io.AddInputCharacters(text);
                if (query.TryGetValue("wheel", out var wheel))
                    io.AddMouseWheelEvent(0, float.Parse(wheel, CultureInfo.InvariantCulture));
                return Json(new { ok = true, viewport = new
                {
                    x = Dalamud.Bindings.ImGui.ImGui.GetMainViewport().Pos.X,
                    y = Dalamud.Bindings.ImGui.ImGui.GetMainViewport().Pos.Y,
                } });
            }
            case "/sceneadd":
            case "/scene":
            {
                if (path == "/sceneadd" && UnknownParameter(query, "path", "placement") is { } unknown)
                    return unknown;
                if (query.GetValueOrDefault("cancel") == "1") _scenes.Cancel();
                if (!query.TryGetValue("path", out var scenePath))
                    return Json(new { gpose = _gpose.IsGPosing, busy = _scenes.Busy,
                        progress = _scenes.Progress });
                if (!Path.IsPathFullyQualified(scenePath))
                    return Json(new { error = "An absolute scene path is required." });
                if (query.TryGetValue("save", out var save) && save == "1")
                {
                    // A test save never overwrites an existing scene file.
                    if (File.Exists(scenePath))
                        return Json(new { error = "Choose a new file for the diagnostic save." });
                    var saveOptions = SceneSaveOptions.Default;
                    if (query.TryGetValue("onlyActor", out var onlyActor))
                    {
                        var target = FindActor(onlyActor);
                        if (target == null || _bindings.GetActorId(target) is not { } targetId)
                            return Json(new { error = "No such actor." });
                        saveOptions = SceneSaveOptions.Only(
                            SceneCategories.Actors, new[] { targetId.LogicalId });
                    }
                    if (query.GetValueOrDefault("animation") == "1")
                        saveOptions = saveOptions with { IncludeAnimation = true };
                    if (query.GetValueOrDefault("appearance") == "1")
                        saveOptions = saveOptions with { IncludeModdedAppearance = true };
                    var saved = _scenes.BeginSave(scenePath, options: saveOptions with { CreateOnly = true });
                    return Json(new { ok = saved.Success, saved.Detail, progress = _scenes.Progress });
                }
                var placement = path == "/sceneadd"
                    ? global::Poser.Domain.Scene.ObjectPlacementMode.AsSaved : _scenePreferences.Options.Placement;
                if (query.TryGetValue("placement", out var requestedPlacement)
                    && (!Enum.TryParse<global::Poser.Domain.Scene.ObjectPlacementMode>(
                            requestedPlacement, true, out placement)
                        || !Enum.IsDefined(placement)))
                    return Json(new { error = "Unknown scene placement mode." });
                if (path == "/sceneadd")
                {
                    var added = BridgeLibraryActions.AddScene(scenePath, placement);
                    return Json(new { ok = added.Success, added.Detail, progress = _scenes.Progress });
                }
                bool clear = false;
                if (query.TryGetValue("clear", out var requestedClear)
                    && !TryBoolean(requestedClear, out clear))
                    return Json(new { error = "clear must be true, false, 1 or 0." });
                bool relativeToOrigin = _scenePreferences.Options.PlaceRelativeToCurrentOrigin;
                if (query.TryGetValue("relativeToOrigin", out var requestedRelative)
                    && !TryBoolean(requestedRelative, out relativeToOrigin))
                    return Json(new { error = "relativeToOrigin must be true, false, 1 or 0." });
                var options = _scenePreferences.Options with
                {
                    ClearExistingScene = clear,
                    PlaceRelativeToCurrentOrigin = relativeToOrigin,
                };
                if (!_anchors.TryCurrentFor(placement, out var position, out var yaw, out var refusal))
                    return Json(new { error = refusal });
                var result = _scenes.BeginLoad(scenePath, options with
                {
                    Placement = placement, PlacementPosition = position, PlacementYaw = yaw,
                });
                return Json(new { ok = result.Success, result.Detail,
                    clearExistingScene = clear, placeRelativeToCurrentOrigin = relativeToOrigin,
                    placement = placement.ToString(), progress = _scenes.Progress });
            }
            case "/lifetimetrace":
                return Json(ConfigureLifetimeTrace(query));
            case "/environment":
                // The Environment tab's commands, each its own undo step.
                if (query.TryGetValue("weather", out var weatherText)
                    && byte.TryParse(weatherText, out var weather))
                    _environmentControl.SetWeather(weather, _environment.TransitionTime);
                if (query.TryGetValue("hold", out var hold))
                    _environmentControl.SetWeatherOverrideEnabled(hold == "1");
                if (query.TryGetValue("minute", out var minuteText))
                    _environmentControl.SetMinuteOfDay(int.Parse(minuteText, CultureInfo.InvariantCulture));
                if (query.TryGetValue("frozen", out var frozenText))
                    _environmentControl.SetTimeFrozen(frozenText == "1");
                if (query.Keys.Any(key => key is "weather" or "hold" or "minute" or "frozen"))
                    _environmentControl.Seal();
                return Json(new
                {
                    current = _environment.CurrentWeatherId,
                    held = _environment.IsWeatherOverrideEnabled,
                    available = _environment.IsWeatherOverrideAvailable,
                    minuteOfDay = _environment.MinuteOfDay,
                    dayOfMonth = _environment.DayOfMonth,
                    timeFrozen = _environment.IsTimeFrozen,
                    _environment.WeatherRequested,
                    _environment.WeatherBeforeUpdate,
                    _environment.WeatherAfterUpdate,
                    _environment.WeatherUpdateCount,
                    territory = _environment.TerritoryWeathers,
                    all = _environment.AllWeathers,
                });
            case "/actors":
                return Json(ListActors());
            case "/busy":
                return Json(new { running = _gate.Running?.Name });
            case "/cameras":
                return JsonSerializer.Serialize(new
                {
                    view = _cameraProjection.GetViewMatrix(),
                    projection = _cameraProjection.GetProjectionMatrix(),
                    cameras = _cameras.Cameras.Select(camera => new
                    {
                        id = _bindings.GetCameraId(camera)?.ToString(),
                        camera.Name, camera.Kind, camera.IsDefault, camera.IsLive,
                        camera.IsLocked, camera.MovementEnabled,
                        camera.MovementSpeed, camera.MouseSensitivity,
                        camera.Angle, camera.Pan, camera.Roll, camera.Zoom, camera.FoV, camera.BaseFoV, camera.DelimitCamera,
                        camera.PositionOffset, camera.TargetOffset, camera.WorldPosition,
                        camera.FixedPosition, camera.Position, camera.Rotation,
                        camera.TargetActorName, camera.IsTargetLocked,
                    }).ToArray(),
                }, BridgeJsonFields);
            case "/camera":
            {
                if (query.TryGetValue("create", out var kind))
                    return Json(_creation.CreateCamera(Enum.Parse<Domain.Scene.CameraKind>(kind, true)));
                var selected = _cameras.Cameras.FirstOrDefault(c =>
                    _bindings.GetCameraId(c)?.ToString() == query.GetValueOrDefault("camera"))
                    ?? _cameras.Cameras.FirstOrDefault(c => c.Name == query.GetValueOrDefault("camera"));
                if (selected == null || _bindings.GetCameraId(selected) is not { } cameraId)
                    return Json(new { error = "No such camera." });
                float Number(string key) => float.Parse(query.GetValueOrDefault(key, "0"), CultureInfo.InvariantCulture);
                if (query.GetValueOrDefault("action") == "probe-native-pan")
                {
                    // Changes the pan directly, the way the game's own pan controls do,
                    // to test CameraRestRecorder.
                    selected.Pan = new(Number("x"), Number("y"));
                    return Json(Domain.Outcome.Ok());
                }
                var result = query.GetValueOrDefault("action") switch
                {
                    "live" => _cameraControl.SetLive(cameraId, true),
                    "lock" when query.TryGetValue("value", out var value)
                        && TryBoolean(value, out var locked) =>
                        _cameraControl.Set(cameraId, Application.Presentation.CameraProperties.IsLocked, locked),
                    "angle" => _cameraControl.Set(cameraId, Application.Presentation.CameraProperties.Angle, new(Number("x"), Number("y"))),
                    "pan" => _cameraControl.Set(cameraId, Application.Presentation.CameraProperties.Pan, new(Number("x"), Number("y"))),
                    "roll" => _cameraControl.Set(cameraId, Application.Presentation.CameraProperties.Roll, Number("x")),
                    "dolly" => _cameraControl.DollyZoom(cameraId, Number("x")),
                    "fov" => _cameraControl.Set(cameraId, Application.Presentation.CameraProperties.FoV, Number("x")),
                    "zoom" => _cameraControl.Set(cameraId, Application.Presentation.CameraProperties.Zoom, Number("x")),
                    _ => new Domain.Outcome(false, "Unknown camera command."),
                };
                _cameraControl.Seal();
                return Json(result);
            }
            case "/profile":
            {
                // Include GC counters because collection pauses are not
                // attributed to individual profiler scopes.
                var profiler = (global::Poser.UI.FrameProfiler)_services.GetService(typeof(global::Poser.UI.FrameProfiler))!;
                profiler.SetEnabled(true);
                var samples = new global::Poser.UI.FrameProfiler.Sample[64];
                int n = profiler.Snapshot(samples);
                var units = new List<object>();
                for (int i = 0; i < n; i++)
                    units.Add(new { samples[i].Label, self = Math.Round(samples[i].AverageSelfMs, 3), peak = Math.Round(samples[i].PeakSelfMs, 1), incl = Math.Round(samples[i].AverageInclusiveMs, 3), samples[i].Hits });
                return Json(new
                {
                    frame = Dalamud.Bindings.ImGui.ImGui.GetFrameCount(),
                    avgMs = Math.Round(profiler.AverageFrameMs, 3),
                    peakMs = Math.Round(profiler.PeakFrameMs, 1),
                    gc0 = GC.CollectionCount(0), gc1 = GC.CollectionCount(1), gc2 = GC.CollectionCount(2),
                    allocated = GC.GetTotalAllocatedBytes(false),
                    resolveUs = global::Poser.Game.Entities.Skeleton.ResolveCalls == 0 ? 0.0
                        : Math.Round(global::Poser.Game.Entities.Skeleton.ResolveTicks * 1_000_000.0
                            / System.Diagnostics.Stopwatch.Frequency / global::Poser.Game.Entities.Skeleton.ResolveCalls, 2),
                    resolveCalls = global::Poser.Game.Entities.Skeleton.ResolveCalls,
                    units,
                });
            }
            case "/overlay":
            {
                // The overlay's scope and visibility, for perf captures:
                // all=1 shows every actor's bones, visible=1 shows them.
                var skeleton = _configuration.Config.Skeleton;
                if (query.TryGetValue("all", out var all))
                    skeleton.OnlyActiveActorBones = all != "1";
                if (query.TryGetValue("visible", out var visible))
                    _overlay.UserVisible = visible == "1";
                // show=1 marks every bone of every actor shown, as the
                // sidebar's toggles would; show=0 hides them all again.
                if (query.TryGetValue("show", out var show))
                {
                    var everyBone = new List<global::Poser.Domain.Identity.BoneId>();
                    foreach (var each in _actors.Actors)
                        foreach (var each_skeleton in _skeletons.GetSkeletons(each))
                            foreach (var bone in each_skeleton.Bones)
                                if (_bindings.GetBoneId(bone) is { } boneId)
                                    everyBone.Add(boneId);
                    _overlayPresentation.SetVisible(everyBone, show == "1");
                }
                if (query.TryGetValue("mode", out var mode))
                    skeleton.SkeletonViewMode = Enum.Parse<global::Poser.Domain.Preferences.SkeletonViewMode>(mode, true);
                return Json(new { onlyActiveActor = skeleton.OnlyActiveActorBones, visible = _overlay.UserVisible, open = _overlay.IsOpen, bones = _overlay.LastBoneCount, mode = skeleton.SkeletonViewMode.ToString() });
            }
            case "/history":
                return Json(History());
            case "/light":
                return LightCommand(query);
            case "/envhold":
            {
                // Debug: ?section=Fog&on=1|0 holds a section; ?tail=VALUE writes the float at
                // EnvState Fog +0x60 (beyond the first 0x28 bytes Poser maps); returns that float.
                if (query.TryGetValue("section", out var sectionText)
                    && Enum.TryParse<global::Poser.Domain.Scene.EnvSection>(sectionText, true, out var section)
                    && query.TryGetValue("on", out var onText))
                    _environment.SetSectionHeld(section, onText == "1");
                float tail;
                unsafe
                {
                    var manager = FFXIVClientStructs.FFXIV.Client.Graphics.Environment.EnvManager.Instance();
                    float* at = (float*)((byte*)manager + 0x58 + 0xC0 + 0x60);
                    if (query.TryGetValue("tail", out var tailText) && float.TryParse(tailText,
                            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value))
                        *at = value;
                    tail = *at;
                }
                return Json(new { fogHeld = _environment.IsSectionHeld(global::Poser.Domain.Scene.EnvSection.Fog), tail, weather = _environment.CurrentWeatherId });
            }
            case "/sigscan":
            {
                // Debug: every match of ?sig= in .text, module-relative (up to 8).
                var scanner = (Dalamud.Plugin.Services.ISigScanner)_services.GetService(typeof(Dalamud.Plugin.Services.ISigScanner))!;
                var sig = query.GetValueOrDefault("sig", "");
                var hits = new List<string>();
                try
                {
                    foreach (var hit in scanner.ScanAllText(sig).Take(8))
                        hits.Add($"ffxiv+0x{hit - scanner.Module.BaseAddress:X}");
                }
                catch (Exception ex) { hits.Add(ex.Message); }
                string? first = null;
                try { first = $"ffxiv+0x{scanner.ScanText(sig) - scanner.Module.BaseAddress:X}"; } catch (Exception ex) { first = ex.Message; }
                return Json(new { first, hits });
            }
            case "/movediag":
            {
                var target = FindActor(query.GetValueOrDefault("actor", "0"));
                if (target == null || _bindings.GetActorId(target) is not { } targetId)
                    return Json(new { error = "actor is unavailable" });
                var before = _posing.GetEffectiveTransform(target);
                global::Poser.Domain.Transforms.GestureResult? result = null;
                if (query.ContainsKey("dx") || query.ContainsKey("sx") || query.ContainsKey("sy") || query.ContainsKey("sz") || query.ContainsKey("yaw"))
                {
                    float Value(string name, float fallback) => query.TryGetValue(name, out var value)
                        ? float.Parse(value, CultureInfo.InvariantCulture) : fallback;
                    var desired = new global::Poser.Domain.Transforms.PoseTransform(
                        before.Position + new System.Numerics.Vector3(Value("dx", 0), 0, 0),
                        System.Numerics.Quaternion.Normalize(before.Rotation * System.Numerics.Quaternion.CreateFromAxisAngle(
                            System.Numerics.Vector3.UnitY, Value("yaw", 0) * MathF.PI / 180)),
                        new(Value("sx", before.Scale.X), Value("sy", before.Scale.Y), Value("sz", before.Scale.Z)));
                    result = _transforms.SetAbsolute(TransformTargetId.ForActor(targetId), desired, "Bridge actor transform");
                }
                var after = _posing.GetEffectiveTransform(target);
                float[]? nativeScale;
                unsafe
                {
                    var native = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)target.Address;
                    nativeScale = native->DrawObject == null ? null : new[]
                    {
                        native->DrawObject->Object.Scale.X,
                        native->DrawObject->Object.Scale.Y,
                        native->DrawObject->Object.Scale.Z,
                    };
                }
                var rendered = (_skeletons.GetSkeletons(target).FirstOrDefault(s => s.Slot == PoseSlot.Character)
                    as global::Poser.Game.Entities.Skeleton)?.GetModelTransform();
                return Json(new
                {
                    target.Name, ok = result?.Success, detail = result?.Detail,
                    position = new[] { after.Position.X, after.Position.Y, after.Position.Z },
                    scale = new[] { after.Scale.X, after.Scale.Y, after.Scale.Z },
                    nativeScale,
                    renderedRotation = rendered is { } r ? new[] { r.Rotation.X, r.Rotation.Y, r.Rotation.Z, r.Rotation.W } : null,
                    history = History(),
                });
            }
            case "/gameui":
            {
                // Debug: the game's own UI hide (RaptureAtkModule.SetUiVisibility), ?visible=0|1.
                unsafe
                {
                    var atk = FFXIVClientStructs.FFXIV.Client.UI.RaptureAtkModule.Instance();
                    if (atk == null) return Json(new { error = "no RaptureAtkModule" });
                    if (query.TryGetValue("visible", out var v))
                        atk->SetUiVisibility(v == "1");
                }
                var gameGui = (Dalamud.Plugin.Services.IGameGui)_services.GetService(typeof(Dalamud.Plugin.Services.IGameGui))!;
                return Json(new { hidden = gameGui.GameUiHidden });
            }
            case "/scrubfallback":
                // Scrubs write the clock directly (on=1) or seek the way the game does (on=0).
                // Without on, this only reads which one is used.
                if (query.TryGetValue("on", out var fallbackOn))
                    global::Poser.Game.Animation.TimelineSeekService.ForceFallback = fallbackOn == "1";
                return Json(new { fallback = global::Poser.Game.Animation.TimelineSeekService.ForceFallback });
            case "/physicsfreeze":
            {
                // The scene's physics freeze (the patch at PartialSkeleton.SetBoneModelSpace+0x346/+0x34F).
                // Without on, this only reads whether physics is frozen.
                if (!query.TryGetValue("on", out var freezeOn))
                    return Json(new { frozen = _animation.IsPhysicsFrozen });
                var result = _animation.SetScenePhysicsFrozen(freezeOn == "1");
                return Json(new { result.Success, result.Detail, frozen = _animation.IsPhysicsFrozen });
            }
            case "/natives":
            {
                // The native check: ?recheck=1 runs it again; ?all=1 lists every row,
                // otherwise only the ones that aren't ok (plus the counts).
                var health = (global::Poser.Application.Diagnostics.INativeHealth?)_services.GetService(
                    typeof(global::Poser.Application.Diagnostics.INativeHealth));
                if (health == null)
                    return Json(new { error = "no native check" });
                if (query.GetValueOrDefault("recheck") == "1")
                    health.Recheck();
                var report = health.Report;
                bool all = query.GetValueOrDefault("all") == "1";
                return Json(new
                {
                    checkedAt = report.CheckedAt.ToString("HH:mm:ss"),
                    report.Complete,
                    counts = report.Rows.GroupBy(r => r.State.ToString()).ToDictionary(g => g.Key, g => g.Count()),
                    groups = report.Rows.GroupBy(r => r.Group).ToDictionary(g => g.Key,
                        g => g.GroupBy(r => r.State.ToString()).ToDictionary(x => x.Key, x => x.Count())),
                    rows = report.Rows.Where(r => all || r.State is not (global::Poser.Application.Diagnostics.NativeHealthState.Ok
                        or global::Poser.Application.Diagnostics.NativeHealthState.Unchecked)),
                });
            }
            case "/testlight":
            {
                if (query.GetValueOrDefault("spawn") == "1")
                {
                    var light = _lifecycle.SpawnLight(LightKind.Spot);
                    return Json(new { ok = light != null, name = light?.Name });
                }
                return Json(_sceneSession.Snapshot.Lights.Select(light => new { id = light.Id.ToString(), light.Name }));
            }
            case "/releasenotes":
                _releaseNotes.Open();
                return Json(new { ok = true });
            case "/undo":
            {
                if (UnknownParameter(query, "selected") is { } undoRefusal) return undoRefusal;
                var result = query.GetValueOrDefault("selected") == "1"
                    ? _transforms.UndoSelected() : _transforms.Undo();
                return Json(new { ok = result.Success, result.Detail, history = History() });
            }
            case "/redo":
            {
                if (UnknownParameter(query, "selected") is { } redoRefusal) return redoRefusal;
                var result = query.GetValueOrDefault("selected") == "1"
                    ? _transforms.RedoSelected() : _transforms.Redo();
                return Json(new { ok = result.Success, result.Detail, history = History() });
            }
        }

        if (!query.TryGetValue("actor", out var actorKey))
            return Json(new { error = "actor is required" });
        var actor = FindActor(actorKey);
        if (actor == null)
            return Json(new { error = $"no actor matches '{actorKey}'" });
        if (_bindings.GetActorId(actor) is not { } id)
            return Json(new { error = "actor has no stable id" });

        AnimationSlot Slot() => query.TryGetValue("slot", out var s)
            && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)
            ? (AnimationSlot)v : AnimationSlot.UpperBody;

        switch (path)
        {
            case "/rig":
                if (query.TryGetValue("allEars", out var allEars))
                    _configuration.Config.Skeleton.ShowAllVieraEars = allEars == "1";
                return Json(Rig(actor));
            case "/state":
                return Json(State(id, actor));
            case "/resetall":
                return ResetAll(id);
            case "/actorspeed":
                return ActorSpeed(query, id);
            case "/positionlock":
                return PositionLock(query, id);
            case "/face":
                return FaceSliders(query, id);
            case "/presentation":
                return Presentation(query, id);
            case "/appearanceevidence":
            {
                var descriptor = _sceneSession.Snapshot.FindActor(id);
                var collection = _penumbra.GetCollectionAssignment(id);
                var access = _session.AppearanceAccess(id);
                var wardrobe = _session.ReadWardrobe(id);
                var customize = _session.ReadCustomize(id);
                return Json(new
                {
                    actor = id.ToString(),
                    nativeName = actor.Name,
                    displayName = _configuration.GetDisplayName(id.LogicalId, actor.Name),
                    objectIndex = _objects.CreateObjectReference(actor.Address)?.ObjectIndex,
                    actorKind = actor.ActorKind.ToString(),
                    isOwned = descriptor?.IsOwned,
                    isAdopted = descriptor?.IsAdopted,
                    penumbra = new
                    {
                        success = collection.Success,
                        collection.Detail,
                        value = collection.Value,
                    },
                    glamourer = new
                    {
                        accessKind = access.Kind.ToString(),
                        access.Detail,
                        wardrobeSuccess = wardrobe.Success,
                        wardrobeDetail = wardrobe.Detail,
                        wardrobe = wardrobe.Value,
                        customizeSuccess = customize.Success,
                        customizeDetail = customize.Detail,
                        customize = customize.Value,
                    },
                });
            }
            case "/penumbraidentity":
                return PenumbraIdentity(id, actor);
            case "/uiprobestate":
            {
                if (!string.Equals(query.GetValueOrDefault("case"), "bone-labels", StringComparison.Ordinal))
                    return Json(new { error = "case must be bone-labels." });
                var main = (global::Poser.UI.MainWindow)_services.GetService(
                    typeof(global::Poser.UI.MainWindow))!;
                var settings = (global::Poser.UI.SettingsWindow)_services.GetService(
                    typeof(global::Poser.UI.SettingsWindow))!;
                var friendly = settings.DebugFriendlyBoneNames();
                var rows = main.DebugMaterializedBoneRows(id)
                    .Select(row => new
                    {
                        boneIdentity = ((SelectionId)row.Tag!).Bone!.Value.ToString(),
                        row.Label,
                    })
                    .ToArray();
                return Json(new
                {
                    actor = id.ToString(),
                    materialized = rows.Length > 0,
                    sidebarFilter = main.DebugSidebarFilter,
                    effectiveFriendlyBoneNames = friendly.Effective,
                    previewFriendlyBoneNames = friendly.Preview,
                    settingsOpen = settings.IsOpen,
                    rows,
                });
            }
            case "/weaponstate":
            {
                global::Poser.Domain.Outcome? result = null;
                global::Poser.Domain.Integration.IntegrationResult? visibilityResult = null;
                var wardrobe = (global::Poser.Application.Appearance.IWardrobeControl)_services.GetService(
                    typeof(global::Poser.Application.Appearance.IWardrobeControl))!;
                var beforeWardrobe = wardrobe.Read(id);
                if (query.TryGetValue("drawn", out var requested))
                {
                    if (!TryBoolean(requested, out var drawn))
                        return Json(new { accepted = false, applied = false,
                            reason = "drawn must be true, false, 1 or 0." });
                    result = _animation.SetWeaponDrawn(id, drawn);
                }
                if (query.TryGetValue("visible", out var requestedVisibility))
                {
                    if (!TryBoolean(requestedVisibility, out var visible))
                        return Json(new { accepted = false, applied = false,
                            reason = "visible must be true, false, 1 or 0." });
                    visibilityResult = wardrobe.SetSwitch(
                        id, global::Poser.Domain.Integration.MetaSwitch.WeaponVisible, visible);
                }
                var afterWardrobe = wardrobe.Read(id);
                var snapshot = _port.ProbeSnapshot(id);
                bool accepted = (result?.Success ?? true) && (visibilityResult?.Success ?? true);
                return Json(new
                {
                    accepted,
                    applied = result is not null || visibilityResult is not null ? accepted : (bool?)null,
                    reason = result?.Success == false ? result?.Detail : visibilityResult?.Detail,
                    actor = id.ToString(),
                    weaponDrawn = snapshot?.WeaponDrawn,
                    weaponHidden = snapshot?.WeaponHidden,
                    weaponVisibleBefore = beforeWardrobe.Success ? beforeWardrobe.Value?.WeaponVisible : null,
                    weaponVisible = afterWardrobe.Success ? afterWardrobe.Value?.WeaponVisible : null,
                    wardrobeDetail = afterWardrobe.Detail,
                    hasDrawObject = snapshot?.HasDrawObject,
                    rig = Rig(actor),
                });
            }
            case "/apply":
            {
                if (!query.TryGetValue("timeline", out var tl)
                    || !ushort.TryParse(tl, NumberStyles.Integer, CultureInfo.InvariantCulture, out var timeline))
                    return Json(new { error = "timeline is required" });
                var chosen = _animation.ChooseSlot(id, Slot(), timeline);
                if (!chosen.Success)
                    return Json(new { ok = false, step = "choose", chosen.Detail });
                var staged = _animation.PlaySelectedSlot(id, Slot(), null, false, resume: false);
                return Json(new { ok = staged.Success, step = "stage", staged.Detail, state = State(id, actor) });
            }
            case "/play":
            {
                var r = _animation.PlaySelectedSlot(id, Slot(), null, false, resume: true);
                return Json(new { ok = r.Success, r.Detail, state = State(id, actor) });
            }
            case "/pause":
            {
                var r = _animation.PauseSlot(id, Slot());
                return Json(new { ok = r.Success, r.Detail, state = State(id, actor) });
            }
            case "/pauseall":
            {
                var r = _animation.Pause(id);
                return Json(new { ok = r.Success, r.Detail, state = State(id, actor) });
            }
            case "/resumeall":
            {
                var r = _animation.Resume(id);
                return Json(new { ok = r.Success, r.Detail, state = State(id, actor) });
            }
            case "/seeklayer":
            case "/scrub":
            {
                if (!query.TryGetValue("time", out var t)
                    || !float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var time))
                    return Json(new { error = "time (seconds) is required" });
                var slot = Slot();
                bool ended = _animation.EndedLength(id, slot) != null;
                if (!ended && path == "/seeklayer")
                {
                    var seek = _animation.SeekLayer(id, slot, time);
                    return Json(new { ok = seek.Success, seek.Detail, replayed = false });
                }
                var owner = Guid.NewGuid();
                var moved = _animation.ScrubTo(id, slot, owner, time);
                _animation.EndScrub(owner);
                return Json(new { ok = moved.Success, moved.Detail, replayed = ended && moved.Success, state = State(id, actor) });
            }
            case "/wear":
            {
                var wardrobe = (global::Poser.Application.Appearance.IWardrobeControl)_services.GetService(
                    typeof(global::Poser.Application.Appearance.IWardrobeControl))!;
                var slot = (global::Poser.Domain.Integration.EquipSlot)byte.Parse(query.GetValueOrDefault("slot", "3"));
                if (!query.TryGetValue("item", out var it))
                {
                    var worn = wardrobe.Read(id);
                    var piece = worn.Value?.Slot(slot);
                    return Json(new { ok = worn.Success, worn.Detail, slot = slot.ToString(), item = piece?.ItemId, dye1 = piece?.Dye1, dye2 = piece?.Dye2 });
                }
                byte d1 = byte.Parse(query.GetValueOrDefault("dye1", "0")), d2 = byte.Parse(query.GetValueOrDefault("dye2", "0"));
                var set = wardrobe.SetItem(id, slot, ulong.Parse(it), d1, d2, $"Wear {slot}");
                return Json(new { ok = set.Success, set.Detail });
            }
            case "/layers":
            {
                var reading = _animation.Read(id);
                var owned = _animation.OverridesFor(id);
                var layers = new List<object>();
                foreach (var slot in new[] { AnimationSlot.Base, AnimationSlot.UpperBody, AnimationSlot.Facial, AnimationSlot.Additive, AnimationSlot.Lips })
                {
                    var control = _animation.FindSlotControl(id, slot);
                    layers.Add(new
                    {
                        slot = slot.ToString(),
                        live = reading?.TimelineFor(slot),
                        selected = _animation.SelectedFor(id, slot),
                        time = control?.Time,
                        duration = control?.Duration,
                        nativeSpeed = reading?.SpeedFor(slot),
                        speed = owned.SpeedFor(slot),
                        weight = owned.WeightFor(slot),
                        loopWanted = owned.LoopWantedSlots.Contains(slot),
                        ended = _animation.EndedLength(id, slot),
                    });
                }
                return Json(new
                {
                    paused = _animation.IsPaused(id),
                    anyPlaying = _animation.AnyPlaying(id),
                    overallSpeed = owned.OverallSpeed,
                    heldExpression = _animation.HeldExpressionFor(id),
                    advanced = _animation.IsAdvanced(id),
                    layers,
                });
            }
            case "/weight":
            {
                if (!query.TryGetValue("value", out var wv)
                    || !float.TryParse(wv, NumberStyles.Float, CultureInfo.InvariantCulture, out var weight))
                    return Json(new { error = "value is required" });
                var r = _animation.SetSlotWeight(id, Slot(), weight);
                return Json(new { ok = r.Success, r.Detail });
            }
            case "/expression":
            {
                if (query.GetValueOrDefault("release") == "1")
                {
                    var released = _animation.ReleaseExpression(id);
                    return Json(new { ok = released.Success, released.Detail });
                }
                if (!query.TryGetValue("hold", out var ht)
                    || !ushort.TryParse(ht, NumberStyles.Integer, CultureInfo.InvariantCulture, out var held))
                    return Json(new { error = "hold=TIMELINE or release=1" });
                var r = _animation.HoldExpression(id, held);
                return Json(new { ok = r.Success, r.Detail });
            }
            case "/lips":
            {
                if (!query.TryGetValue("timeline", out var lt)
                    || !ushort.TryParse(lt, NumberStyles.Integer, CultureInfo.InvariantCulture, out var lips))
                    return Json(new { error = "timeline is required" });
                var r = _animation.SetLips(id, lips);
                return Json(new { ok = r.Success, r.Detail });
            }
            case "/emote":
            {
                // The General section's Apply, with the emote its list offers under that name.
                if (!query.TryGetValue("name", out var wanted))
                    return Json(new { error = "name is required" });
                var animationLoader = (IAnimationCatalogLoader)_services.GetService(typeof(IAnimationCatalogLoader))!;
                animationLoader.EnsureLoaded();
                animationLoader.Retry();
                var catalog = (AnimationCatalog)_services.GetService(typeof(AnimationCatalog))!;
                if (!catalog.IsLoaded)
                    return Json(new { error = animationLoader.LastError ?? "The animation list is still loading. Ask again." });
                // list=1 only lists what the Animation tab's search shows for that text, among
                // emotes or, with kind=Expression, among expressions.
                if (query.GetValueOrDefault("list") == "1")
                    return Json(new { matches = catalog.Search(wanted,
                            Enum.Parse<AnimationKind>(query.GetValueOrDefault("kind", "Emote"), true))
                        .Take(50).Select(entry => new
                        {
                            entry.Name, entry.EmoteId, entry.TimelineId, slot = entry.Slot.ToString(),
                        }) });
                var found = catalog.Search(wanted, AnimationKind.Emote);
                var named = found.Where(entry => string.Equals(entry.Name, wanted, StringComparison.OrdinalIgnoreCase)).ToArray();
                // Several emotes can share a name; ?pick=N chooses one of them, counting from 0.
                int pick = int.Parse(query.GetValueOrDefault("pick", "0"));
                if (named.Length == 0 || (named.Length > 1 && !query.ContainsKey("pick")) || pick < 0 || pick >= named.Length)
                    return Json(new
                    {
                        error = named.Length == 0 ? "No emote has that name." : "Several emotes have that name; add pick=N.",
                        matches = found.Take(20).Select(entry => new
                        {
                            entry.Name, entry.EmoteId, entry.TimelineId, slot = entry.Slot.ToString(),
                        }),
                    });
                var r = _animation.ApplyGeneral(id, named[pick], query.GetValueOrDefault("start", "1") != "0");
                var played = _animation.GeneralFor(id)?.Played;
                return Json(new { ok = r.Success, r.Detail, played = played?.TimelineId, slot = played?.Slot.ToString() });
            }
            case "/expressionbake":
            {
                // The Animation tab's Bake expression for the expression with that timeline.
                // Without timeline, this only reads whether a bake is running.
                var preview = (global::Poser.Application.Animation.IExpressionPreview)_services.GetService(
                    typeof(global::Poser.Application.Animation.IExpressionPreview))!;
                if (!query.TryGetValue("timeline", out var bakeTimeline))
                    return Json(new { baking = preview.IsBaking });
                ushort row = ushort.Parse(bakeTimeline, CultureInfo.InvariantCulture);
                var chose = _animation.ChooseSlot(id, AnimationSlot.Facial, row);
                var baked = preview.Bake(id, row);
                return Json(new { chose = chose.Success, ok = baked.Success, baked.Detail, baking = preview.IsBaking });
            }
            case "/stance":
            {
                if (!Enum.TryParse<global::Poser.Domain.Animation.AnimationStance>(query.GetValueOrDefault("stance", "Idle"), true, out var stance))
                    return Json(new { error = "stance must be Idle, SitGround, SitChair or Sleeping" });
                int pose = int.TryParse(query.GetValueOrDefault("pose", "0"), out var pv) ? pv : 0;
                var r = _animation.SetStance(id, stance, pose);
                return Json(new { ok = r.Success, r.Detail });
            }
            case "/loop":
            {
                // Without on, this only reads whether the layer's loop is on.
                if (!query.TryGetValue("on", out var o))
                    return Json(new { loop = _animation.OverridesFor(id).LoopWantedSlots.Contains(Slot()) });
                bool on = o != "0";
                ushort timeline = _animation.SelectedFor(id, Slot())
                    ?? _animation.Read(id)?.TimelineFor(Slot()) ?? 0;
                var r = _animation.SetSlotLoop(id, Slot(), timeline, on);
                return Json(new { ok = r.Success, r.Detail, timeline, state = State(id, actor) });
            }
            case "/speed":
            {
                if (!query.TryGetValue("value", out var sv)
                    || !float.TryParse(sv, NumberStyles.Float, CultureInfo.InvariantCulture, out var speed))
                    return Json(new { error = "value is required" });
                var r = _animation.SetSlotSpeed(id, Slot(), speed);
                return Json(new { ok = r.Success, r.Detail, state = State(id, actor) });
            }
            case "/clearspeed":
            {
                var r = _animation.ClearSlotSpeed(id, Slot());
                return Json(new { ok = r.Success, r.Detail, state = State(id, actor) });
            }
            case "/cancel":
            {
                // Probe which cancellation arguments stop one layer.
                nint a2 = query.TryGetValue("a2", out var x2) ? (nint)long.Parse(x2, CultureInfo.InvariantCulture) : 0;
                nint a3 = query.TryGetValue("a3", out var x3) ? (nint)long.Parse(x3, CultureInfo.InvariantCulture) : 0;
                var r = _port.ProbeCancel(id, a2, a3);
                return Json(new { ok = r.Success, r.Detail, state = State(id, actor) });
            }
            case "/poseedit":
            {
                var action = query.GetValueOrDefault("action", "read").ToLowerInvariant();
                var result = action switch
                {
                    "read" => Domain.Posing.PoseEditResult.Ok(0),
                    "reset" => _poseCommands.Reset(id,
                        Enum.Parse<Domain.Posing.PoseRegion>(query.GetValueOrDefault("region", "All"), true)),
                    "mirror" => _poseCommands.Mirror(id),
                    "stash" => _poseCommands.Stash(id),
                    "applystash" => _poseCommands.ApplyStash(id),
                    _ => Domain.Posing.PoseEditResult.Fail("Unknown pose edit."),
                };
                return Json(new { ok = result.Success, result.Affected, result.Detail,
                    authored = _poseCommands.HasAuthoredEdits(id), stash = _poseCommands.HasStash });
            }
            case "/reset":
            {
                var r = _animation.ResetSlot(id, Slot());
                return Json(new { ok = r.Success, r.Detail, state = State(id, actor) });
            }
            case "/writelog":
                _port.ProbeSetTimelineLogging(!query.ContainsKey("off"));
                return Json(new { ok = true, logging = _port.ProbeLogging });
            case "/watch":
                _port.ProbeWatchReset(id);
                return Json(new { ok = true });
            case "/dump":
                _port.ProbeDump(id);
                return Json(new { ok = true });
            case "/findclocks":
                _port.ProbeFindClocks(id);
                return Json(new { ok = true });
            case "/setcollection":
            {
                var read = _penumbra.GetCollectionAssignment(id);
                if (!read.Success || read.Value is not { } cur)
                    return Json(new { error = read.Detail });
                var guid = query.TryGetValue("id", out var g) ? Guid.Parse(g) : cur.EffectiveId;
                var name = _session.ListCollections().Value?.FirstOrDefault(c => c.Id == guid)?.Name ?? guid.ToString();
                var r = query.ContainsKey("reset") ? _appearance.ResetCollection(id)
                    : _appearance.SetCollection(id, guid, name);
                return Json(new { ok = r.Success, r.Detail, tried = guid.ToString(), was = $"{cur.EffectiveName} {cur.EffectiveId} individual={cur.HasIndividualAssignment}" });
            }
            case "/resources":
            {
                var paths = _penumbra.GetActorResourcePaths(id);
                if (!paths.Success || paths.Value is not { } tree)
                    return Json(new { error = paths.Detail });
                var modded = tree.Where(p => !p.Value.Contains(p.Key)).Select(p => p.Key).ToArray();
                if (query.ContainsKey("full"))
                    return Json(new { total = tree.Count, entries = tree.Select(p => new { resolved = p.Key, game = p.Value }).ToArray() });
                return Json(new { total = tree.Count, modded = modded.Length, sample = modded.Take(4).Select(m => m.Length > 90 ? m[^90..] : m).ToArray() });
            }
            case "/bone":
            {
                string name = query.TryGetValue("name", out var bn) ? bn : "j_kosi";
                int wantPartial = query.TryGetValue("partial", out var wp) ? int.Parse(wp) : -1;
                foreach (var skeleton in _skeletons.GetSkeletons(actor))
                    foreach (var bone in skeleton.Bones)
                        if (bone.BoneName == name && (wantPartial < 0 || bone.PartialId == wantPartial))
                        {
                            // The interface keeps bones up to date only for selected or
                            // edited skeletons. Read the model matrix the way it does, so
                            // this skeleton's bones are fresh before they are reported.
                            if (_bindings.GetBoneId(bone) is { } liveBone)
                                _viewport.GetSkeletonModelMatrix(liveBone);
                            var t = bone.LastTransform; var rw = bone.LastRawTransform;
                            var modification = _bonePosing.GetModification(bone);
                            return Json(new { name, partial = bone.PartialId, bone.BoneIndex,
                                bone.IsPartialRoot, bone.IsSkeletonRoot,
                                parent = bone.ParentBone is { } parent ? new { parent.BoneName, parent.PartialId } : null,
                                children = bone.ChildBones.Select(child => new { child.BoneName, child.PartialId }).ToArray(),
                                scale = new { t.Scale.X, t.Scale.Y, t.Scale.Z }, position = new { t.Position.X, t.Position.Y, t.Position.Z }, rotation = new { t.Rotation.X, t.Rotation.Y, t.Rotation.Z, t.Rotation.W },
                                raw = new { scale = rw.Scale.X, pos = new { rw.Position.X, rw.Position.Y, rw.Position.Z }, rot = new { rw.Rotation.X, rw.Rotation.Y, rw.Rotation.Z, rw.Rotation.W } },
                                modification = modification is { } m ? new { scale = m.Scale.X, rotW = m.Rotation.W, pos = m.Position.Y } : null,
                                authoredModification = modification is { } authored ? new
                                {
                                    slot = skeleton.Slot.ToString(),
                                    partial = bone.PartialId,
                                    name = bone.BoneName,
                                    position = new { authored.Position.X, authored.Position.Y, authored.Position.Z },
                                    rotation = new { authored.Rotation.X, authored.Rotation.Y, authored.Rotation.Z, authored.Rotation.W },
                                    scale = new { authored.Scale.X, authored.Scale.Y, authored.Scale.Z },
                                } : null });
                        }
                return Json(new { error = "no such bone" });
            }
            case "/bones":
            {
                var rows = new List<object>();
                foreach (var skeleton in _skeletons.GetSkeletons(actor))
                {
                    foreach (var bone in skeleton.Bones) _ = bone.LastTransform;
                    if (skeleton is Skeleton live) live.UpdateBoneTransforms(BoneCacheTypes.LastTransform);
                    foreach (var bone in skeleton.Bones)
                    {
                        var t = bone.LastTransform;
                        rows.Add(new { slot = skeleton.Slot.ToString(), name = bone.BoneName, partial = bone.PartialId,
                            position = new { t.Position.X, t.Position.Y, t.Position.Z },
                            rotation = new { t.Rotation.X, t.Rotation.Y, t.Rotation.Z, t.Rotation.W },
                            scale = new { t.Scale.X, t.Scale.Y, t.Scale.Z } });
                    }
                }
                return Json(new { bones = rows });
            }
            case "/mcdf":
                return Mcdf(query, id);
            case "/bonediff":
            {
                var other = _actors.Actors[int.Parse(query["other"])];
                var mine = new Dictionary<string, (int Partial, global::Poser.Domain.Transforms.Transform T)>();
                foreach (var sk in _skeletons.GetSkeletons(actor))
                    foreach (var b in sk.Bones)
                        mine[$"{b.PartialId}:{b.BoneName}"] = (b.PartialId, b.LastTransform);
                var missing = new List<string>(); var differ = new List<string>(); int same = 0;
                var perPartial = new Dictionary<int, (int Same, int Diff)>();
                foreach (var sk in _skeletons.GetSkeletons(other))
                    foreach (var b in sk.Bones)
                    {
                        string key = $"{b.PartialId}:{b.BoneName}";
                        if (!mine.TryGetValue(key, out var m)) { missing.Add(key); continue; }
                        var t = b.LastTransform;
                        bool eq = (t.Position - m.T.Position).Length() < 0.002f
                            && (t.Scale - m.T.Scale).Length() < 0.002f
                            && MathF.Abs(System.Numerics.Quaternion.Dot(t.Rotation, m.T.Rotation)) > 0.9999f;
                        var pp = perPartial.GetValueOrDefault(b.PartialId);
                        perPartial[b.PartialId] = eq ? (pp.Same + 1, pp.Diff) : (pp.Same, pp.Diff + 1);
                        if (eq) same++; else differ.Add($"{key} dp={(t.Position - m.T.Position).Length():0.000} ds={(t.Scale - m.T.Scale).Length():0.000} dq={1 - MathF.Abs(System.Numerics.Quaternion.Dot(t.Rotation, m.T.Rotation)):0.0000}");
                    }
                var byPartial = differ.GroupBy(x => x.Split(':')[0]).ToDictionary(g => g.Key, g => g.Take(6).ToArray());
                return Json(new { same, differ = differ.Count, missing = missing.Count, perPartial = perPartial.ToDictionary(k => k.Key.ToString(), v => $"{v.Value.Same} same / {v.Value.Diff} diff"), examples = byPartial, missingExamples = missing.Take(6).ToArray() });
            }
            case "/bake":
            {
                string name = query["name"]; int part = query.TryGetValue("partial", out var bp) ? int.Parse(bp) : 0;
                foreach (var skeleton in _skeletons.GetSkeletons(actor))
                    foreach (var bone in skeleton.Bones)
                        if (bone.BoneName == name && bone.PartialId == part)
                        {
                            if (_bindings.GetBoneId(bone) is not { } boneId)
                                return Json(new { error = "bone has no binding" });
                            var target = global::Poser.Domain.Identity.TransformTargetId.ForBone(boneId);
                            var begun = _ikBake.Begin(target);
                            return Json(new { ok = begun.Success, begun.Detail, pending = _ikBake.IsPending });
                        }
                return Json(new { error = "no such bone" });
            }
            case "/posefile":
            {
                var imports = (Application.Posing.IPoseImportCommands)_services.GetService(typeof(Application.Posing.IPoseImportCommands))!;
                var poseAction = query.GetValueOrDefault("action", "read");
                if (poseAction is not ("read" or "import" or "export"))
                    return Json(new { error = "action must be read, import or export." });
                if (poseAction == "read")
                    return Json(new { busy = imports.IsImportBusy, bakePending = _ikBake.IsPending, bakeNote = _ikBake.Note?.Text });
                var posePath = query.GetValueOrDefault("path", "");
                if (!Path.IsPathFullyQualified(posePath))
                    return Json(new { error = "An absolute pose path is required." });
                if (poseAction == "export")
                {
                    if (File.Exists(posePath)) return Json(new { error = "Choose a new diagnostic export file." });
                    var capture = (Application.Posing.IPoseFileCapture)_services.GetService(typeof(Application.Posing.IPoseFileCapture))!;
                    var exported = capture.ExportPose(id, posePath);
                    return Json(new { ok = exported.Success, exported.Detail });
                }
                var options = Documents.Files.PoseImportOptions.Default;
                if (query.GetValueOrDefault("full") == "1")
                {
                    options.ApplyPosition = true;
                    options.ApplyScale = true;
                    options.ResetBeforeImport = true;
                    options.FreezeOnImport = true;
                }
                var read = Documents.Files.PoseFile.Read(posePath);
                if (read.Pose is not { } pose)
                    return Json(new { ok = false, Detail = read.Failure!.Detail });
                var imported = imports.ImportPose(id, pose, options, $"Import {Path.GetFileName(posePath)}");
                return Json(new { ok = imported.Success, imported.Detail });
            }
            case "/library":
            {
                // A full rescan, timed: how long the listing takes for
                // every source, and what it found.
                var before = _library.Snapshot.Revision;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                _library.RequestScan();
                while (clock.ElapsedMilliseconds < 20000
                    && (_library.IsScanning || _library.Snapshot.Revision == before))
                    System.Threading.Thread.Sleep(5);
                clock.Stop();
                var snapshot = _library.Snapshot;
                return Json(new
                {
                    milliseconds = clock.ElapsedMilliseconds,
                    scanning = _library.IsScanning,
                    entries = snapshot.Entries.Count,
                    folders = snapshot.Folders.Count,
                    revision = snapshot.Revision,
                });
            }
            case "/fonts":
            {
                var typography = ActiveTheme.Typography;
                object Probe(float size)
                {
                    var handle = global::Poser.UI.FontRegistry.Resolve(
                        global::Poser.UI.FontFamily.Mono, global::Poser.UI.FontWeight.Regular, size);
                    return new { size, resolved = handle != null, available = handle?.Available };
                }
                var registry = typeof(global::Poser.UI.FontRegistry);
                const System.Reflection.BindingFlags Hidden = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
                var directory = registry.GetField("_fontDirectory", Hidden)?.GetValue(null) as string;
                var files = registry.GetField("_files", Hidden)?.GetValue(null) as System.Collections.IDictionary;
                var known = new List<string>();
                if (files != null)
                    foreach (System.Collections.DictionaryEntry entry in files)
                        known.Add($"{entry.Key} => {entry.Value ?? "(default)"}");
                return Json(new { directory, files = known, lastError = global::Poser.UI.FontRegistry.LastError, body = Probe(typography.BodySize), label = Probe(typography.LabelSize), caption = Probe(typography.CaptionSize) });
            }
            case "/bakestate":
                return Json(new { pending = _ikBake.IsPending, note = _ikBake.Note?.Text });
            case "/destroy":
            {
                bool gone = _lifecycle.DespawnActor(actor);
                return Json(new { ok = gone });
            }
            case "/ik":
            {
                string name = query["name"]; int part = query.TryGetValue("partial", out var ip) ? int.Parse(ip) : 0;
                foreach (var skeleton in _skeletons.GetSkeletons(actor))
                    foreach (var bone in skeleton.Bones)
                        if (bone.BoneName == name && bone.PartialId == part)
                        {
                            if (_bindings.GetBoneId(bone) is not { } boneId)
                                return Json(new { error = "bone has no stable id" });
                            var target = TransformTargetId.ForBone(boneId);
                            var current = _ikConfiguration.Get(target);
                            if (current == null)
                                return Json(new { error = "bone cannot use IK" });
                            var ikAction = query.GetValueOrDefault("action", "read");
                            if (ikAction is not ("read" or "set" or "defaults" or "bone" or "entity"))
                                return Json(new { error = "action must be read, set, defaults, bone or entity." });
                            if (ikAction == "read")
                                return JsonSerializer.Serialize(new { actorId = id.ToString(), config = current },
                                    BridgeJsonFields);
                            if (ikAction == "defaults")
                            {
                                var reset = _ikConfiguration.ResetDefaults(target);
                                return Json(new { ok = reset.Success, reset.Detail });
                            }
                            if (ikAction is "bone" or "entity" &&
                                FindActor(query.GetValueOrDefault("targetActor", "0")) is { } followed)
                            {
                                if (ikAction == "entity")
                                {
                                    var followedLight = _sceneSession.Snapshot.Lights.FirstOrDefault();
                                    if (followedLight == null) return Json(new { error = "Spawn a test light first." });
                                    var picked = _ikConfiguration.SetEntityTarget(target, SelectionId.ForLight(followedLight.Id));
                                    return Json(new { ok = picked.Success, picked.Detail });
                                }
                                var targetBone = _skeletons.GetSkeletons(followed).SelectMany(s => s.Bones)
                                    .FirstOrDefault(b => b.BoneName == query.GetValueOrDefault("targetName") && b.PartialId == 0);
                                if (targetBone == null || _bindings.GetBoneId(targetBone) is not { } followedBone)
                                    return Json(new { error = "Target bone not found." });
                                var bonePicked = _ikConfiguration.SetBoneTarget(target, followedBone);
                                return Json(new { ok = bonePicked.Success, bonePicked.Detail });
                            }
                            var next = current with
                            {
                                Enabled = !query.TryGetValue("enabled", out var en) || en != "0",
                                Solver = query.TryGetValue("solver", out var sv) ? Enum.Parse<global::Poser.Domain.Posing.IkSolver>(sv, true) : current.Solver,
                                CcdDepth = query.TryGetValue("depth", out var dp) ? int.Parse(dp) : current.CcdDepth,
                                ParentDepth = query.TryGetValue("parentDepth", out var pd) ? int.Parse(pd) : current.ParentDepth,
                                ChildDepth = query.TryGetValue("childDepth", out var cd) ? int.Parse(cd) : current.ChildDepth,
                                TargetMode = query.TryGetValue("targetMode", out var tm) ? Enum.Parse<Domain.Posing.IkTargetMode>(tm, true) : current.TargetMode,
                                Collisions = query.TryGetValue("collisions", out var collisions) ? collisions != "0" : current.Collisions,
                                EnforceEndRotation = query.TryGetValue("endRotation", out var endRotation) ? endRotation != "0" : current.EnforceEndRotation,
                                HoldRotation = query.TryGetValue("keepRotation", out var keepRotation) ? keepRotation != "0" : current.HoldRotation,
                                CcdIterations = query.TryGetValue("iterations", out var it) ? int.Parse(it) : current.CcdIterations,
                                SwivelDegrees = query.TryGetValue("swivel", out var sw) ? float.Parse(sw, CultureInfo.InvariantCulture) : current.SwivelDegrees,
                            };
                            // This goes through the same IK settings code as the Inspector,
                            // with its undo steps, so depth and mode changes behave the same.
                            var result = _ikConfiguration.Set(target, next);
                            return JsonSerializer.Serialize(new { ok = result.Success, result.Detail,
                                actorId = id.ToString(), config = _ikConfiguration.Get(target), history = History() },
                                BridgeJsonFields);
                        }
                return Json(new { error = "no such bone" });
            }
            case "/wardrobe":
            {
                var wardrobe = _session.ReadWardrobe(id);
                return wardrobe.Success ? Json(wardrobe.Value!) : Json(new { error = wardrobe.Detail });
            }
            case "/customize":
            {
                var look = _session.ReadCustomize(id);
                return look.Success ? Json(look.Value!) : Json(new { error = look.Detail });
            }
            case "/setcustomize":
            {
                var key = Enum.Parse<global::Poser.Domain.Integration.CustomizeKey>(query["key"], true);
                int value = int.Parse(query["value"], CultureInfo.InvariantCulture);
                var values = new Dictionary<global::Poser.Domain.Integration.CustomizeKey, int> { [key] = value };
                if (query.TryGetValue("race", out var race))
                    values[global::Poser.Domain.Integration.CustomizeKey.Race] = int.Parse(race, CultureInfo.InvariantCulture);
                var customize = (Application.Appearance.ICustomizeControl)_services.GetService(typeof(Application.Appearance.ICustomizeControl))!;
                var set = key is global::Poser.Domain.Integration.CustomizeKey.Clan
                    or global::Poser.Domain.Integration.CustomizeKey.Race
                    or global::Poser.Domain.Integration.CustomizeKey.Gender
                    ? customize.SetBody(id, values, "Bridge body customization")
                    : customize.SetMany(id, values, "Bridge customization");
                customize.Seal();
                return Json(new { ok = set.Success, set.Detail });
            }
            case "/glamstate":
            {
                var state = _session.GetStateJson(id);
                return state.Success ? state.Value! : Json(new { error = state.Detail });
            }
            case "/actorname":
            {
                if (query.TryGetValue("name", out var name))
                    _configuration.SetNickname(id.LogicalId, name);
                return Json(new { nativeName = actor.Name,
                    nickname = _configuration.GetNickname(id.LogicalId),
                    displayName = _configuration.GetDisplayName(id.LogicalId, actor.Name) });
            }
            case "/setitem":
            {
                var slot = (global::Poser.Domain.Integration.EquipSlot)byte.Parse(query["slot"]);
                ulong item = ulong.Parse(query["item"]);
                byte d1 = query.TryGetValue("dye1", out var s1) ? byte.Parse(s1) : (byte)0;
                byte d2 = query.TryGetValue("dye2", out var s2) ? byte.Parse(s2) : (byte)0;
                var set = _session.SetItem(id, slot, item, d1, d2);
                return Json(new { ok = set.Success, set.Detail });
            }
            case "/bonepresetaction":
            {
                string name = query.GetValueOrDefault("name", "");
                string slot = query.GetValueOrDefault("slot", "Character");
                int partial = int.Parse(query.GetValueOrDefault("partial", "0"), CultureInfo.InvariantCulture);
                var matches = _skeletons.GetSkeletons(actor).Where(s => s.Slot.ToString() == slot)
                    .SelectMany(s => s.Bones).Where(b => b.BoneName == name && b.PartialId == partial).ToArray();
                if (matches.Length != 1 || _bindings.GetBoneId(matches[0]) is not { } boneId)
                    return Json(new { error = "Expected one exact bound bone." });
                var pane = ((global::Poser.UI.PropertiesContent)_services.GetService(typeof(global::Poser.UI.PropertiesContent))!).BoneMap;
                var map = query.GetValueOrDefault("map", "Body");
                var notices = (UserNotices)_services.GetService(typeof(UserNotices))!;
                var actions = pane.AddToPresetActions(boneId, notices)
                    .FirstOrDefault(item => item.Label == map).SubmenuItems;
                if (actions == null) return Json(new { error = "No preset actions for this actor/map." });
                if (query.TryGetValue("operation", out var operation))
                {
                    var action = actions.FirstOrDefault(item => item.Label == operation);
                    if (action.Disabled || action.OnInvoke == null)
                        return Json(new { error = "The requested action is unavailable." });
                    action.OnInvoke();
                }
                return Json(new { ok = true, actions = actions.Select(item => new { item.Label, item.Disabled }) });
            }
            case "/setbone":
            {
                // This sets the bone the normal way, with an undo step. /rotatebone
                // below writes straight to the game side, for comparison.
                string name = query["name"]; int part = query.TryGetValue("partial", out var sp) ? int.Parse(sp) : 0;
                float deg = float.Parse(query.GetValueOrDefault("deg", "0"), CultureInfo.InvariantCulture);
                var axis = query.TryGetValue("axis", out var ax) && ax == "x" ? System.Numerics.Vector3.UnitX : ax == "z" ? System.Numerics.Vector3.UnitZ : System.Numerics.Vector3.UnitY;
                foreach (var skeleton in _skeletons.GetSkeletons(actor))
                    foreach (var bone in skeleton.Bones)
                        if (bone.BoneName == name && bone.PartialId == part)
                        {
                            if (_bindings.GetBoneId(bone) is not { } boneId)
                                return Json(new { error = "bone has no stable id" });
                            if (_viewport.GetBoneModelTransform(boneId) is not { } current)
                                return Json(new { error = "bone has no model transform this frame" });
                            var turned = System.Numerics.Quaternion.Normalize(
                                current.Rotation * System.Numerics.Quaternion.CreateFromAxisAngle(axis, deg * MathF.PI / 180f));
                            float Move(string component) => float.Parse(query.GetValueOrDefault(component, "0"), CultureInfo.InvariantCulture);
                            var desired = new global::Poser.Domain.Transforms.PoseTransform(
                                current.Position + new System.Numerics.Vector3(Move("dx"), Move("dy"), Move("dz")), turned, current.Scale);
                            var written = _transforms.SetAbsolute(
                                global::Poser.Domain.Identity.TransformTargetId.ForBone(boneId), desired, $"Bridge {name}");
                            return Json(new { ok = written.Success, written.Detail, modified = _bonePosing.HasModifications(bone), history = History() });
                        }
                return Json(new { error = "no such bone" });
            }
            case "/rotatebone":
            {
                string name = query["name"]; int part = query.TryGetValue("partial", out var rp) ? int.Parse(rp) : 0;
                float deg = float.Parse(query["deg"], CultureInfo.InvariantCulture);
                var axis = query.TryGetValue("axis", out var ax) && ax == "x" ? System.Numerics.Vector3.UnitX : ax == "z" ? System.Numerics.Vector3.UnitZ : System.Numerics.Vector3.UnitY;
                var turn = System.Numerics.Quaternion.CreateFromAxisAngle(axis, deg * MathF.PI / 180f);
                foreach (var skeleton in _skeletons.GetSkeletons(actor))
                    foreach (var bone in skeleton.Bones)
                        if (bone.BoneName == name && bone.PartialId == part)
                        {
                            var raw = bone.LastRawTransform;
                            float dx = query.TryGetValue("dx", out var dxs) ? float.Parse(dxs, CultureInfo.InvariantCulture) : 0f;
                            float dy = query.TryGetValue("dy", out var dys) ? float.Parse(dys, CultureInfo.InvariantCulture) : 0f;
                            float dz = query.TryGetValue("dz", out var dzs) ? float.Parse(dzs, CultureInfo.InvariantCulture) : 0f;
                            float scale = query.TryGetValue("scale", out var factor) ? float.Parse(factor, CultureInfo.InvariantCulture) : 1f;
                            var wanted = new global::Poser.Domain.Transforms.Transform(raw.Position + new System.Numerics.Vector3(dx, dy, dz), System.Numerics.Quaternion.Normalize(raw.Rotation * turn), raw.Scale * scale);
                            var pose = _bonePosing.GetPoseInfo(skeleton).GetPoseInfo(bone.BoneName, bone.PartialId);
                            var propagation = pose.DefaultPropagation;
                            try
                            {
                                if (query.TryGetValue("propagation", out var propagate))
                                    pose.DefaultPropagation = Enum.Parse<global::Poser.Domain.Posing.TransformComponents>(propagate, true);
                                _bonePosing.ApplyTransform(bone, wanted, raw);
                            }
                            finally { pose.DefaultPropagation = propagation; }
                            var m = _bonePosing.GetModification(bone);
                            return Json(new { ok = true, modification = m is { } mod ? new { mod.Rotation.X, mod.Rotation.Y, mod.Rotation.Z, mod.Rotation.W } : null });
                        }
                return Json(new { error = "no such bone" });
            }
            case "/scalebone":
            {
                string name = query["name"]; int part = int.Parse(query["partial"]); float sc = float.Parse(query["s"], CultureInfo.InvariantCulture);
                foreach (var skeleton in _skeletons.GetSkeletons(actor))
                    foreach (var bone in skeleton.Bones)
                        if (bone.BoneName == name && bone.PartialId == part)
                        {
                            var raw = bone.LastRawTransform;
                            var wanted = new global::Poser.Domain.Transforms.Transform(raw.Position, raw.Rotation, new System.Numerics.Vector3(sc, sc, sc));
                            _bonePosing.ApplyTransform(bone, wanted, raw);
                            return Json(new { ok = true, raw = new { raw.Scale.X, raw.Rotation.W }, modification = _bonePosing.GetModification(bone)?.Scale.X });
                        }
                return Json(new { error = "no such bone" });
            }
            case "/gazeprobe":
            {
                if (query.GetValueOrDefault("start") == "1"
                    && _skeletons.GetSkeleton(actor) is Skeleton liveSkeleton)
                    Game.Diagnostics.GazeEvaluationProbe.Start(liveSkeleton);
                return JsonSerializer.Serialize(Game.Diagnostics.GazeEvaluationProbe.Read(),
                    BridgeJsonFields);
            }
            case "/gazeparts":
            {
                var result = _gaze.SetParts(id, Enum.Parse<GazeTargetType>(query["parts"], true));
                return Json(new { ok = result.Success, result.Detail });
            }
            case "/gazelock":
            {
                var result = _gaze.SetPartLock(id, Enum.Parse<GazeTargetType>(query["part"], true),
                    query.GetValueOrDefault("locked") == "1");
                return Json(new { ok = result.Success, result.Detail });
            }
            case "/gazemode":
            {
                var mode = Enum.Parse<GazeTargetMode>(query["mode"], true);
                var r = _gaze.SetMode(id, mode);
                return Json(new { ok = r.Success, r.Detail, mode = _gaze.Read(id)?.Settings.Mode.ToString() });
            }
            case "/gazepoint":
            {
                var point = new System.Numerics.Vector3(
                    float.Parse(query["x"], CultureInfo.InvariantCulture),
                    float.Parse(query["y"], CultureInfo.InvariantCulture),
                    float.Parse(query["z"], CultureInfo.InvariantCulture));
                var part = query.TryGetValue("part", out var partName)
                    ? Enum.Parse<GazeTargetType>(partName, true) : GazeTargetType.None;
                var r = part == GazeTargetType.None
                    ? _gaze.SetGazePosition(id, point)
                    : _gaze.SetPartPosition(id, part, point);
                // Each request is one finished change, not a held drag, so its
                // undo step is closed at once.
                _gaze.Seal();
                return Json(new { ok = r.Success, r.Detail });
            }
            case "/gaze":
            {
                var g = _gaze.Read(id);
                if (g is null) return Json(new { error = "actor is no longer bound" });
                static object Point(System.Numerics.Vector3 p) => new { x = p.X, y = p.Y, z = p.Z };
                return Json(new
                {
                    mode = g.Settings.Mode.ToString(), parts = g.Settings.TargetType.ToString(),
                    target = g.Target?.ToString(), active = g.Active, stale = g.TargetStale,
                    anchor = Point(g.Settings.Position), eyes = Point(g.Settings.EyesPosition),
                    head = Point(g.Settings.HeadPosition), body = Point(g.Settings.BodyPosition),
                    locks = new { eyes = g.Settings.EyesLocked, head = g.Settings.HeadLocked, body = g.Settings.BodyLocked },
                });
            }
            case "/equip":
            {
                unsafe
                {
                    var character = (FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)actor.Address;
                    if (character == null)
                        return Json(new { error = "no character" });
                    var equips = new List<string>();
                    var ids = character->DrawData.EquipmentModelIds;
                    for (int i = 0; i < ids.Length; i++)
                        equips.Add($"{ids[i].Id}.{ids[i].Variant}.{ids[i].Stain0}");
                    var main = character->DrawData.Weapon(FFXIVClientStructs.FFXIV.Client.Game.Character.DrawDataContainer.WeaponSlot.MainHand).ModelId;
                    var cust = new System.ReadOnlySpan<byte>((byte*)&character->DrawData.CustomizeData, 26);
                    string? humanEquip = null, humanCust = null, raceSex = null;
                    var draw = (byte*)character->GameObject.DrawObject;
                    if (draw != null)
                    {
                        var he = new List<string>();
                        for (int i = 0; i < 10; i++)
                        {
                            byte* e = draw + 0xA40 + i * 4;
                            he.Add($"{*(ushort*)e}.{e[2]}.{e[3]}");
                        }
                        humanEquip = string.Join(" ", he);
                        humanCust = Convert.ToHexString(new System.ReadOnlySpan<byte>(draw + 0xA20, 26));
                        raceSex = $"{*(ushort*)(draw + 0xAA0):X4}";
                    }
                    var glassesIds = character->DrawData.GlassesIds;
                    string flags = $"{*((byte*)&character->DrawData + 0x23E):X2}{*((byte*)&character->DrawData + 0x23F):X2}";
                    return Json(new
                    {
                        equipment = string.Join(" ", equips),
                        main = $"{main.Id}.{main.Type}.{main.Variant}",
                        customize = Convert.ToHexString(cust),
                        humanEquip, humanCust, raceSex,
                        glasses = $"{glassesIds[0]} {glassesIds[1]}",
                        flags,
                        modelCharaId = character->ModelContainer.ModelCharaId,
                        skeletonId = character->ModelContainer.ModelSkeletonId,
                        drawObject = $"0x{(nint)draw:X}",
                    });
                }
            }
            case "/meta":
            {
                var meta = _penumbra.GetActorMetaManipulations(id);
                if (!meta.Success || meta.Value is not { } m)
                    return Json(new { error = meta.Detail });
                return Json(new { length = m.Length, hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(m)))[..12] });
            }
            case "/spawncatalog":
            {
                string want = query.TryGetValue("name", out var cn) ? cn.ToLowerInvariant() : "wind-up titan";
                ((global::Poser.Application.Catalog.ICompanionCatalogLoader)_services.GetService(
                    typeof(global::Poser.Application.Catalog.ICompanionCatalogLoader))!).EnsureLoaded();
                if (!_companions.IsLoaded)
                    return Json(new { ok = false, detail = "The minion and mount list is still loading. Ask again." });
                global::Poser.Domain.Companions.SpawnCatalogEntry? entry = null;
                foreach (var companion in _companions.Entries)
                {
                    var e = global::Poser.Domain.Companions.SpawnCatalogEntry.From(companion);
                    if (e.NameLower == want || (entry == null && e.NameLower.Contains(want)))
                        entry = e;
                }
                if (entry is not { } found)
                    return Json(new { ok = false, detail = "no catalog entry matches" });
                var spawned = _creation.CreateActor(new(Catalog: found));
                return Json(new { ok = spawned.Handle is not null, detail = spawned.Detail, entry = found.Name, kind = found.Kind.ToString() });
            }
            case "/spawnobject":
            {
                string modelPath = query.TryGetValue("path", out var sp) ? sp : "bgcommon/hou/outdoor/general/0022/bgparts/gar_b0_m0022a.mdl";
                var seat = _worldObjects.Adopted.Count > 0 ? _worldObjects.Adopted[0].Transform : global::Poser.Domain.Transforms.Transform.Identity;
                var placement = new global::Poser.Domain.Transforms.Transform(seat.Position + new System.Numerics.Vector3(0f, 0.5f, 0f), seat.Rotation, System.Numerics.Vector3.One);
                var made = _worldObjects.Spawn(modelPath, placement, true, out var detail);
                return Json(new { ok = made != null, detail, address = made == null ? null : $"0x{made.Address:X}", name = made?.Name });
            }
            case "/worldobjects":
            {
                var rows = new List<object>();
                unsafe
                {
                    foreach (var handle in _worldObjects.Adopted)
                    {
                        var node = (byte*)handle.Address;
                        string tail = node == null || handle.IsFurniture || handle.IsVfx ? "" : Convert.ToHexString(new System.ReadOnlySpan<byte>(node + 0xC0, 0x20));
                        rows.Add(new { handle.Name, handle.Path, handle.Spawned, handle.IsVfx, handle.IsFurniture, handle.Stain, handle.Tint, handle.Opacity, handle.Visible, address = $"0x{handle.Address:X}", paused = handle.AnimationPaused, ready = _worldObjects.IsReadyProbe(handle), tail });
                    }
                }
                return Json(new { rows });
            }
            case "/redraw":
            {
                var r = _penumbra.RequestRedraw(id);
                return Json(new { ok = r.Success, r.Detail });
            }
            case "/collections":
            {
                var list = _session.ListCollections();
                return Json(new { ok = list.Success, list.Detail, items = list.Value?.Select(i => $"{i.Name} {i.Id}").ToArray() });
            }
            case "/clips":
                _port.ProbeClips(id);
                return Json(new { ok = true });
            case "/clone":
            case "/dupepose":
            case "/dupe":
            {
                var copy = _creation.Duplicate(SelectionId.ForActor(id), withPose: path == "/dupepose");
                var copyId = copy.Handle is { } receipt ? _creation.Resolve(receipt)?.Actor : null;
                return Json(new { ok = copy.Handle is not null, detail = copy.Detail, id = copyId?.ToString() });
            }
        }
        return Json(new { error = $"unknown endpoint {path}" });
    }

    // ── Helpers (framework thread) ──────────────────────────────────────

    private unsafe object Rig(IActor actor)
    {
        var slots = new List<object>();
        foreach (var cached in _skeletons.GetSkeletons(actor))
        {
            var body = Game.SlotCharacterBases.Resolve(actor.Address, cached.Slot);
            var native = body == null ? null : body->Skeleton;
            var partials = new List<object>();
            if (native != null)
                for (int p = 0; p < native->PartialSkeletonCount; p++)
                    for (int poseIndex = 0; poseIndex < 4; poseIndex++)
                    {
                        var pose = native->PartialSkeletons[p].GetHavokPose(poseIndex);
                        if (pose == null || pose->Skeleton == null)
                            continue;
                        partials.Add(new { partial = p, pose = poseIndex,
                            bones = pose->Skeleton->Bones.Length });
                    }
            var published = _sceneSession.Snapshot.Actors.FirstOrDefault(a => a.Id == _bindings.GetActorId(actor))?
                .Skeletons.FirstOrDefault(s => s.Id.Slot == cached.Slot);
            var visible = cached.Bones.Where(b => !b.IsHiddenBone).Select(b => b.BoneName).ToArray();
            var publishedVisible = published?.Bones.Where(b => !b.IsHidden).Select(b => b.Id.CanonicalName).ToArray();
            slots.Add(new { slot = cached.Slot.ToString(), cachedBones = cached.Bones.Count,
                cached.BuildRevision, skeletonId = published?.Id.ToString(),
                visibleBoneNames = visible, publishedVisibleBoneNames = publishedVisible,
                visible, published = publishedVisible, nativePartials = partials,
                boneNames = cached.Bones.Select(b => b.BoneName).ToArray(), partials,
                chains = _bonePosing.GetIkChains(cached).Select(c => new
                {
                    endpoint = c.Endpoint.BoneName, c.Endpoint.PartialId, config = c.Config,
                }).ToArray() });
        }
        var transform = _posing.GetEffectiveTransform(actor);
        return new { actor.Name, slots, transform = new
        {
            position = new { transform.Position.X, transform.Position.Y, transform.Position.Z },
            rotation = new { transform.Rotation.X, transform.Rotation.Y, transform.Rotation.Z, transform.Rotation.W },
            scale = new { transform.Scale.X, transform.Scale.Y, transform.Scale.Z },
        } };
    }

    private object ListActors()
    {
        var list = new List<object>();
        int index = 0;
        foreach (var actor in _actors.Actors)
        {
            var id = _bindings.GetActorId(actor);
            list.Add(new { index, actor.Name, id = id?.ToString(), paused = id is { } aid && _animation.IsPaused(aid) });
            index++;
        }
        return new { actors = list, gpose = _gpose.IsGPosing, fixtureSession = FixtureSession };
    }

    private IActor? FindActor(string key)
    {
        var actors = _actors.Actors;
        if (int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index)
            && index >= 0 && index < actors.Count)
            return actors[index];
        IActor? partial = null;
        foreach (var actor in actors)
        {
            if (string.Equals(actor.Name, key, StringComparison.OrdinalIgnoreCase))
                return actor;
            if (partial == null && actor.Name.Contains(key, StringComparison.OrdinalIgnoreCase))
                partial = actor;
        }
        return partial;
    }

    private static unsafe string? TargetIdOf(IActor actor) =>
        actor.Address == nint.Zero ? null
            : $"0x{((FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)actor.Address)->TargetId.Id:X}";

    private object State(ActorId id, IActor actor)
    {
        var reading = _animation.Read(id);
        var owned = _animation.OverridesFor(id);
        var snapshot = _port.ProbeSnapshot(id);
        var slots = new List<object>();
        if (reading != null)
        {
            foreach (var slot in reading.Slots)
            {
                if (slot.TimelineId == 0 && Math.Abs(slot.Speed - 1f) < 0.001f)
                    continue;
                slots.Add(new { slot = (int)slot.Slot, name = slot.Slot.ToString(), timeline = slot.TimelineId, speed = slot.Speed });
            }
        }
        var controls = new List<object>();
        if (reading != null)
        {
            foreach (var control in _port.ProbeControls(id))
                controls.Add(new { partial = control.Id.Partial, control = control.Id.Control, time = control.Time, duration = control.Duration, speed = control.PlaybackSpeed });
        }
        return new
        {
            actor = actor.Name,
            id = id.ToString(),
            localPlayer = _actors.IsLocalPlayer(actor),
            identity = new {
                local = _objects.LocalPlayer == null ? null : new { name = _objects.LocalPlayer.Name.TextValue, world = _objects.LocalPlayer.HomeWorld.RowId, id = _objects.LocalPlayer.GameObjectId },
                actor = _objects.CreateObjectReference(actor.Address) is { } reference
                    ? new { name = reference.Name.TextValue, type = reference.GetType().Name, id = reference.GameObjectId,
                        world = (reference as Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter)?.HomeWorld.RowId } : null,
            },
            penumbra = _penumbra.Penumbra,
            glamourer = _glamourer.Glamourer,
            paused = _animation.IsPaused(id),
            anyPlaying = _animation.AnyPlaying(id),
            overallSpeed = reading?.OverallSpeed,
            baseOverride = reading?.BaseTimeline,
            emoteId = snapshot?.EmoteId,
            mode = snapshot?.Mode,
            stance = reading?.Stance.ToString(),
            pose = reading?.Pose,
            renderFlags = snapshot?.RenderFlags,
            // The character's game target. The game turns the head toward it.
            gameTarget = TargetIdOf(actor),
            hasDrawObject = snapshot?.HasDrawObject,
            physicsFrozen = _animation.IsPhysicsFrozen,
            drawObject = DrawObjectAddress(actor),
            drawObjectVisible = snapshot?.DrawObjectVisible,
            weaponDrawn = snapshot?.WeaponDrawn,
            weaponHidden = snapshot?.WeaponHidden,
            hatHidden = snapshot?.HatHidden,
            visorToggled = snapshot?.VisorToggled,
            bodyProfile = BodyProfile(id),
            integration = Owned(id),
            collection = _session.ReadCollection(id) is { Success: true, Value: { } c } ? $"{c.EffectiveName} {c.EffectiveId} individual={c.HasIndividualAssignment}" : null,
            schedulerFrames = snapshot?.SchedulerFrames,
            childFrames = snapshot?.ChildFrames,
            slots,
            controls,
            owned = new
            {
                baseTimeline = owned.BaseTimeline,
                selected = owned.SelectedSlots,
                looped = owned.LoopedSlots,
                slotSpeeds = owned.SlotSpeeds.ToDictionary(pair => pair.Key, pair => pair.Value.Current),
                overallSpeed = owned.OverallSpeed,
            },
        };
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = false)]
    private static extern unsafe bool ReadProcessMemory(
        nint process, nint address, void* buffer, nint size, out nint read);

    /// <summary>Writes one float (f=) or int (i=) at addr — a probe tool.</summary>
    private static unsafe string Poke(Dictionary<string, string> query)
    {
        if (!query.TryGetValue("addr", out var a))
            return Json(new { error = "addr (hex) is required" });
        nint address = (nint)Convert.ToInt64(a.Replace("0x", string.Empty), 16);
        var probe = new byte[4];
        fixed (byte* dst = probe)
        {
            if (!ReadProcessMemory((nint)(-1), address, dst, 4, out var read) || read != 4)
                return Json(new { error = "unreadable", address = $"0x{address:X}" });
        }
        if (query.TryGetValue("f", out var f))
            *(float*)address = float.Parse(f, CultureInfo.InvariantCulture);
        else if (query.TryGetValue("i", out var i))
            *(int*)address = int.Parse(i, CultureInfo.InvariantCulture);
        else
            return Json(new { error = "f= or i= is required" });
        return Json(new { ok = true, address = $"0x{address:X}" });
    }

    /// <summary>Reads any address safely, showing each 4 bytes as a float and an int.</summary>
    private static unsafe string Peek(Dictionary<string, string> query)
    {
        if (!query.TryGetValue("addr", out var a))
            return Json(new { error = "addr (hex) is required" });
        nint address = (nint)Convert.ToInt64(a.Replace("0x", string.Empty), 16);
        int size = query.TryGetValue("n", out var n)
            && int.TryParse(n, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? Math.Min(v, 0x800) : 0x40;
        var buffer = new byte[size];
        bool ok;
        nint read;
        fixed (byte* dst = buffer)
            ok = ReadProcessMemory((nint)(-1), address, dst, size, out read) && read == size;
        if (!ok)
            return Json(new { error = "unreadable", address = $"0x{address:X}" });
        var words = new List<object>();
        for (int off = 0; off + 4 <= size; off += 4)
        {
            float f = BitConverter.ToSingle(buffer, off);
            words.Add(new { off = $"{off:x3}", f = float.IsFinite(f) ? f : (float?)null, i = BitConverter.ToInt32(buffer, off) });
        }
        return Json(new { address = $"0x{address:X}", words });
    }

    private object Owned(ActorId id)
    {
        var o = _session.OverridesFor(id);
        return new { o.CollectionOwned, o.CollectionName, o.DesignOwned, tempBody = o.TemporaryBodyProfile?.ToString(), bodyJson = o.BodyProfileJson?.Length, mcdf = o.Mcdf?.FileName, mcdfBody = o.Mcdf?.AppliedProfileJson?.Length, mcdfCollection = o.Mcdf?.TemporaryCollection?.ToString() };
    }

    private static unsafe string DrawObjectAddress(IActor actor)
    {
        var character = (FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)actor.Address;
        return character == null ? "0" : $"0x{(nint)character->GameObject.DrawObject:X}";
    }

    private object BodyProfile(ActorId id)
    {
        var probe = _customizePlus.GetActiveSavedBodyProfile(id);
        return new
        {
            ok = probe.Success,
            detail = probe.Detail,
            active = probe.Value?.ToString(),
            saved = probe.Success ? probe.Value.HasValue : (bool?)null,
        };
    }

    private static string TailLog(Dictionary<string, string> query)
    {
        int lines = query.TryGetValue("lines", out var l)
            && int.TryParse(l, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 200;
        string? filter = query.TryGetValue("filter", out var f) && f.Length > 0 ? f : null;
        var path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "XIVLauncher", "dalamud.log");
        var all = new List<string>();
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var reader = new StreamReader(stream))
        {
            string? line;
            while ((line = reader.ReadLine()) != null)
                all.Add(line);
        }
        var selected = new List<string>();
        var regex = filter != null ? new System.Text.RegularExpressions.Regex(filter) : null;
        for (int i = all.Count - 1; i >= 0 && selected.Count < lines; i--)
        {
            if (regex == null || regex.IsMatch(all[i]))
                selected.Add(all[i]);
        }
        selected.Reverse();
        return Json(new { lines = selected });
    }
}
#endif

