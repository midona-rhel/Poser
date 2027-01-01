using Poser.Application.Selection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Poser.Application.Scene;
using Poser.Application.Presentation;
using Poser.Application.Transforms;
using Poser.Domain;
using Poser.Domain.Identity;
using Poser.Domain.Scene;

using Poser.Domain.Cameras;
using Poser.UI.Widgets;
using static Poser.UI.Widgets.ButtonWidgets;
using static Poser.UI.Widgets.DropdownWidgets;
using static Poser.UI.Widgets.PageForm;
using static Poser.UI.Widgets.Themes;
using static Poser.UI.Widgets.TransformGridWidgets;

namespace Poser.UI;

/// <summary>Camera angles appear in degrees. The game stores them in radians.</summary>
public sealed class CameraPane
{
    public Action? RequestDestroyAll { get; set; }
    private const float MinFoVDegrees = DollyDrag.MinDegrees;
    private const float MaxFoVDegrees = DollyDrag.MaxDegrees;
    private const float Rad2Deg = 180f / MathF.PI;
    private const float Deg2Rad = MathF.PI / 180f;

    private readonly SceneSession _scene;
    private readonly CurrentSelection _selection;
    private readonly ICameraTargetControl _targets;

    private readonly EntityActions _entityActions;

    private readonly UserNotices _notices;

    private bool _openGeneral = true;
    private bool _openCamera = true;
    private bool _openMovement = true;
    private bool _openTarget = true;
    private bool _openActions = true;

    public Action<FormScope, CameraId, bool>? DrawTrackingActors;

    private readonly FileDialog _saveBrowser =
        new("Save Camera", new[] { ".xivc" }, isSaveMode: true);
    private readonly FileDialog _loadBrowser =
        new("Load Camera", new[] { ".xivc" });
    private readonly global::Poser.UI.Controls.RememberedFolder _folder =
        new(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));

    // Wait for the scene list to include the new camera before selecting it.
    private readonly IPendingSceneCreation _pendingCreation;


    private readonly ScenePane _scenePane;
    private readonly ICameraControl _values;

    private readonly global::Poser.Application.Settings.ConfigurationService _configuration;

    public CameraPane(
        global::Poser.Application.Settings.ConfigurationService configuration,
        SceneSession scene,
        PropertiesContext properties,
        ICameraTargetControl targets,
        EntityActions entityActions,
        UserNotices notices,
        ScenePane scenePane,
        ICameraControl values,
        IPendingSceneCreation pendingCreation)
    {
        _configuration = configuration;
        _values = values;
        _pendingCreation = pendingCreation;
        _scene = scene;
        _selection = properties.Selection;
        _scenePane = scenePane;
        _targets = targets;
        _entityActions = entityActions;
        _notices = notices;
    }

    /// <summary>
    /// Draws file dialogs every frame so they survive switching away from
    /// the camera tab or clearing the camera selection.
    /// </summary>
    public void DrawBrowsers()
    {
        _saveBrowser.Draw();
        _loadBrowser.Draw();
    }

    public void OpenLoad(string control)
    {
        _folder.Open(_loadBrowser, path => _scenePane.LoadEntry(
            path, _configuration.Config.DefaultSpawnPlacement, control));
    }

    public void CenterOnActor(ActorId actorId) => _notices.Report(_targets.CenterOnActor(actorId), "Center camera", refusal: true);

    public void ResetSelectedCameraTransform()
    {
        if (_selection.Primary is not
            { Kind: SceneEntityKind.Camera, Camera: { } cameraId })
            return;
        ResetCameraTransform(cameraId);
    }

    public void ResetCameraTransform(CameraId cameraId)
    {
        _notices.Report(_values.ResetPosition(cameraId), "Reset position", refusal: true);
    }

    public void DrawCamera(Vector2 origin, Vector2 size) =>
        DrawTab("camera", origin, size, (page, _, camera) =>
        {
            page.Section("General", _openGeneral, next => _openGeneral = next,
                form => GeneralRows(form, camera),
                divider: false);
            if (camera.Kind == CameraKind.Free)
            {
                page.Section("Movement", _openMovement,
                    next => _openMovement = next,
                    form => MovementRows(form, camera));
                page.Section("Camera", _openCamera, next => _openCamera = next,
                    form => { FreeCameraRows(form, camera); ProjectionRow(form, camera); });
            }
            else
            {
                page.Section("Camera", _openCamera, next => _openCamera = next,
                    form => { OrbitRows(form, camera); ProjectionRow(form, camera); });
            }

            if (InInspector || camera.Kind != CameraKind.Free)
                page.Section("Tracking", _openTarget, next => _openTarget = next, form =>
                {
                    if (camera.Kind != CameraKind.Free) TargetRows(form, camera);
                    if (InInspector) DrawTrackingActors?.Invoke(form, camera.Id, camera.Kind == CameraKind.Free);
                });
            page.Section("Actions", _openActions, next => _openActions = next, form =>
            {
                FileRows(form, camera);
                ActionRows(form, camera);
            });
        });

    internal float TranslationHeight => TargetCamera().Camera?.Kind == CameraKind.Free
        ? TransformGridHeightFor(1)
        : TransformGridHeightFor(2) + ActiveTheme.Controls.FormRowHeight;

    public void DrawRailTranslation(FormScope form)
    {
        var (_, camera) = TargetCamera();
        if (camera == null)
            return;
        bool locked = camera.IsLocked;
        float perPixel = _configuration.Config
            .Transform.For(isBone: false);
        static float Axis(Vector3 v, int axis) =>
            axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;
        static Vector3 WithAxis(Vector3 v, int axis, float next) => axis switch
        {
            0 => v with { X = next },
            1 => v with { Y = next },
            _ => v with { Z = next },
        };

        if (camera.Kind == CameraKind.Free)
        {
            form.Custom(
                string.Empty,
                TransformGridHeightFor(1),
                row => TransformGrid(
                    "rail-camera-transform",
                    row.Origin,
                    row.Width,
                    [(TablerIcon.ArrowsMove, "Position")],
                    (_, a) => Axis(camera.Position, a),
                    (_, a, next) => _notices.Report(_values.Set(camera.Id, CameraProperties.Position,
                        WithAxis(camera.Position, a, next)), "Position", refusal: true),
                    _ => _values.Seal(),
                    _ => perPixel,
                    _ => "0.00",
                    _ => locked));
            return;
        }

        bool pinned = camera.FixedPosition is not null;
        form.Custom(
            string.Empty,
            TransformGridHeightFor(2),
            row => TransformGrid(
                "rail-camera-transform",
                row.Origin,
                row.Width,
                [
                    (TablerIcon.ArrowsDiagonal, "Offset"),
                    (TablerIcon.Crosshair, "World position"),
                ],
                (r, a) => r == 0
                    ? Axis(camera.PositionOffset, a)
                    : Axis(camera.FixedPosition ?? camera.WorldPosition, a),
                (r, a, next) =>
                {
                    if (r == 0)
                        _values.Set(camera.Id, CameraProperties.PositionOffset, WithAxis(camera.PositionOffset, a, next));
                    else if (camera.FixedPosition is { } point)
                        _values.Set(camera.Id, CameraProperties.FixedPosition, WithAxis(point, a, next));
                },
                _ => _values.Seal(),
                _ => perPixel,
                _ => "0.00",
                r => locked ||
                    (r == 1 && !pinned),
                r => r == 1 && !pinned
                    ? "Pin the position to edit it"
                    : locked ? "The camera is locked" : null,
                altReset: r => r == 0 ? 0f : null));

        form.Switch(
            "Pin position", camera.FixedPosition is not null,
            value => _values.Set(camera.Id, CameraProperties.FixedPosition, value ? camera.WorldPosition : null),
            disabled: locked,
            help: "Hold this world position");
    }

    private void DrawTab(
        string id,
        Vector2 origin,
        Vector2 size,
        Action<PageScope, CameraId, CameraReading> sections)
    {
        Page(id, origin, size, page =>
        {
            var (cameraId, camera) = TargetCamera();
            if (camera == null)
            {
                page.EmptyState("Select a camera in the sidebar.");
                return;
            }

            sections(page, cameraId, camera);
        });
    }

    private void GeneralRows(FormScope form, CameraReading camera)
    {
        bool locked = camera.IsLocked;
        form.TextInput("Name", camera.Name, value => _values.Set(camera.Id, CameraProperties.Name, value),
            help: "Name it in the sidebar");
        form.ReadOnly("Type", camera.IsDefault ? "Main camera (default)" :
            camera.Kind == CameraKind.Free ? "Free camera" : "Game camera", help: "Set at creation");
        form.Cells(cells =>
        {
            cells.Cell(
                "Live",
                cell => cell.Switch("##camera-live", camera.IsLive,
                    value => SetLive(camera, value)),
                help: "Look through this camera");
            cells.Cell(
                "Portrait",
                cell => cell.Switch("##camera-portrait", camera.IsPortraitMode,
                    value => _notices.Report(_values.SetPortrait(camera.Id, value), "Portrait", refusal: true), disabled: locked),
                help: "Quarter-turn for portrait framing");
        }, fixedColumns: 2);
    }

    private void OrbitRows(FormScope form, CameraReading camera)
    {
        bool locked = camera.IsLocked;
        form.Cells(cells =>
        {
            cells.Cell(
                "Collision",
                cell => cell.Switch("##camera-collision",
                    !camera.DisableCollision,
                    value => _values.Set(camera.Id, CameraProperties.DisableCollision, !value)),
                help: "Let walls push the camera");
            cells.Cell(
                "Delimit",
                cell => cell.Switch("##camera-delimit",
                    camera.DelimitCamera,
                    value => _values.Set(camera.Id, CameraProperties.DelimitCamera, value)),
                help: "Lift zoom and pitch limits");
        }, fixedColumns: 2);
        var limits = camera.ZoomLimits;
        form.Pair("Zoom", cell => cell.Slider("##camera-zoom", camera.Zoom, limits.X, limits.Y,
                value => _values.Set(camera.Id, CameraProperties.Zoom, value),
                disabled: locked, scale: SliderScale.Log, help: "Distance from the pivot", onBegin: _values.Seal),
            "Dolly", cell => DollyZoom(cell, camera));
        FovRollRow(form, camera);
        var angle = camera.Angle;
        form.Cells(cells =>
        {
            cells.Cell(
                "Angle X",
                cell => cell.Number("##camera-angle-x", angle.X * Rad2Deg,
                    value => _notices.Report(_values.Set(camera.Id, CameraProperties.Angle,
                        camera.Angle with { X = value * Deg2Rad }), "Angle X", refusal: true),
                    perPixel: 0.25f, format: "0.0", disabled: locked),
                help: "Orbit around the pivot, in degrees");
            cells.Cell(
                "Angle Y",
                cell => cell.Number("##camera-angle-y", angle.Y * Rad2Deg,
                    value => _notices.Report(_values.Set(camera.Id, CameraProperties.Angle,
                        camera.Angle with { Y = value * Deg2Rad }), "Angle Y", refusal: true),
                    perPixel: 0.25f, format: "0.0", disabled: locked),
                help: "Orbit above or below, degrees");
        }, fixedColumns: 2);
        var pan = camera.Pan;
        form.Cells(cells =>
        {
            cells.Cell(
                "Pan",
                cell => cell.Number("##camera-pan-x", pan.X * Rad2Deg,
                    value => _notices.Report(_values.Set(camera.Id, CameraProperties.Pan,
                        camera.Pan with { X = value * Deg2Rad }), "Pan", refusal: true),
                    perPixel: 0.25f, format: "0.0", disabled: locked),
                help: "Swing the view, degrees");
            cells.Cell(
                "Tilt",
                cell => cell.Number("##camera-pan-y", pan.Y * Rad2Deg,
                    value => _notices.Report(_values.Set(camera.Id, CameraProperties.Pan,
                        camera.Pan with { Y = value * Deg2Rad }), "Tilt", refusal: true),
                    perPixel: 0.25f, format: "0.0", disabled: locked),
                help: "Tip the view, degrees");
        }, fixedColumns: 2);
    }

    private void TargetRows(FormScope form, CameraReading camera)
    {
        var cameraId = camera.Id;
        if (_targets.Read(cameraId) is not { } target) return;
        bool locked = camera.IsLocked;
        var choices = new List<(ActorId Id, string Name)>();
        var labels = new List<string>();
        int selected = -1;
        var followedId = target.FollowedActor;
        var nativeTargetId = target.GameTarget;
        var displayedId = followedId ?? nativeTargetId;
        foreach (var actor in _scene.Snapshot.Actors)
        {
            string name = ActorNames.Display(_configuration, actor);
            choices.Add((actor.Id, name));
            labels.Add(name);
            if (displayedId is { } exact && actor.Id == exact)
                selected = labels.Count - 1;
        }
        if (selected < 0 && displayedId is { } missingId &&
            target.GameTargetName is { } nativeName && nativeTargetId == missingId)
        {
            // The game target can change before the actor list refreshes.
            choices.Add((missingId, nativeName));
            labels.Add(nativeName);
            selected = labels.Count - 1;
        }
        form.Custom(
            "Follow actor",
            ActiveTheme.Controls.FormRowHeight,
            row =>
            {
                float gap = ActiveTheme.Page.ActionGap * row.Scale;
                var buttonStyle = ControlStyle.Workspace with
                    { Width = UiWidth.Content };
                float buttonWidth = MeasureButton(
                    "Recenter", buttonStyle).X;
                float dropdownWidth = MathF.Max(1f, row.ControlWidth - buttonWidth - gap);
                float controlHeight = ActiveTheme.Controls
                    .WorkspaceHeight;
                ImGui.SetCursorScreenPos(row.CenterControl(controlHeight));
                if (labels.Count > 0)
                {
                    Dropdown(
                        "##camera-follow",
                        labels.ToArray(),
                        selected,
                        index =>
                        {
                            if ((uint)index < (uint)choices.Count)
                                FollowActor(
                                    choices[index].Id,
                                    choices[index].Name,
                                    cameraId);
                        },
                        ControlStyle.Workspace with
                        {
                            Width = UiWidth.Fixed(dropdownWidth / row.Scale),
                        },
                        disabled: locked || target.IsTracking ||
                            target.IsTargetLocked,
                        help: "Seat the pivot on an actor");
                }
                else
                {
                    Button(
                        "No actors available",
                        style: ControlStyle.Workspace with
                        {
                            Width = UiWidth.Fixed(dropdownWidth / row.Scale),
                        },
                        disabled: true,
                        id: "##camera-follow-empty");
                }

                ImGui.SetCursorScreenPos(new Vector2(
                    row.ControlOrigin.X + dropdownWidth + gap,
                    row.CenterControl(controlHeight).Y));
                Button(
                    "Recenter",
                    () => _notices.Report(_targets.Recenter(cameraId, _selection.Primary), "Recenter", refusal: true),
                    style: buttonStyle,
                    disabled: locked || !camera.IsLive,
                    help: camera.IsLive ? "Center the followed actor" : "Look through this camera first",
                    id: "##camera-recenter");

            });
        void SetLock(bool enabled) =>
            _notices.Report(_targets.SetTargetLocked(cameraId, enabled), "Lock on actor", refusal: true);
        const string lockHelp = "Lock onto the followed actor. Right-click when unlocked to toggle the game target.";
        Action? toggleTarget = target.IsTracking || target.IsTargetLocked ? null :
            () => _notices.Report(_targets.ToggleGameTarget(cameraId), "Game target", refusal: true);
        if (InInspector)
            form.Pair("Lock on actor", cell => cell.Switch("##camera-actor-lock", target.IsTargetLocked,
                    SetLock, locked, lockHelp, toggleTarget),
                "Tracking", cell => cell.Switch("##camera-track", target.IsTracking,
                    value => _targets.SetTracking(cameraId, value), locked, "Keep the tracked bones in view every frame"));
        else
            form.Switch("Lock on actor", target.IsTargetLocked, SetLock, disabled: locked,
                help: lockHelp, onRightClick: toggleTarget);
    }

    private void MovementRows(FormScope form, CameraReading camera)
    {
        form.Cells(cells =>
        {
            cells.Cell(
                "Movement",
                cell => cell.Switch("##camera-move", camera.MovementEnabled,
                    value => _values.Set(camera.Id, CameraProperties.MovementEnabled, value)),
                help: "Fly with WASD while live");
            cells.Cell(
                "Horizontal only",
                cell => cell.Switch("##camera-move2d", camera.Move2D,
                    value => _values.Set(camera.Id, CameraProperties.Move2D, value)),
                help: "Stay in the horizontal plane");
        }, fixedColumns: 2);
        form.Pair(
            "Speed",
            cell => cell.Slider("##camera-speed", camera.MovementSpeed,
                FreeCameraSpeed.Minimum, FreeCameraSpeed.Maximum,
                value => _values.Set(camera.Id, CameraProperties.MovementSpeed, value),
                format: "0.000",
                help: "Flight speed. The wheel adjusts it", onBegin: _values.Seal),
            "Sensitivity",
            cell => cell.Slider("##camera-sensitivity",
                camera.MouseSensitivity, FreeCameraSensitivity.Minimum, FreeCameraSensitivity.Maximum,
                value => _values.Set(camera.Id, CameraProperties.MouseSensitivity, value),
                format: "0.000",
                help: "How far a right-drag turns the view", onBegin: _values.Seal));
    }

    private void FovRollRow(FormScope form, CameraReading camera)
    {
        form.Pair("FoV", cell => cell.Slider("##camera-fov", camera.FoV * Rad2Deg, MinFoVDegrees, MaxFoVDegrees,
                value => _values.Set(camera.Id, CameraProperties.FoV, value * Deg2Rad),
                format: "0.0", altReset: camera.DefaultFoV * Rad2Deg, onBegin: _values.Seal,
                help: "Lens offset, degrees"),
            "Roll", cell => cell.Slider("##camera-roll", camera.Roll * Rad2Deg, -180f, 180f,
                value => _values.Set(camera.Id, CameraProperties.Roll, value * Deg2Rad),
                format: "0.0", disabled: camera.IsLocked, altReset: camera.DefaultRoll * Rad2Deg, onBegin: _values.Seal,
                help: "Tilt around the view axis, in degrees"));
    }

    private CameraId? _dollyCamera;
    private DollyFrame? _dollyStart;

    private void DollyZoom(FormPairCell cell, CameraReading camera)
    {
        // The slider and its numeric field share one sample per edit.
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) _dollyCamera = null;
        void Change(float degrees)
        {
            if (_dollyCamera != camera.Id)
            {
                _values.Seal();
                _dollyCamera = camera.Id;
                _dollyStart = _values.CaptureDolly(camera.Id, new Vector2(0.5f));
                if (_dollyStart == null)
                    _notices.Report(Outcome.Fail("Center the view on a visible surface."), "Dolly", refusal: true);
            }
            if (_dollyStart is { } start)
                _notices.Report(_values.DollyZoom(camera.Id, degrees * Deg2Rad, start), "Dolly", refusal: true);
        }
        cell.Slider("##camera-dolly", camera.FoV * Rad2Deg, DollyDrag.Minimum(camera),
            MaxFoVDegrees, Change, format: "0.0", disabled: !camera.CanDollyZoom,
            onBegin: () => _dollyCamera = null, onCommit: () => _dollyCamera = null,
            help: "Keep the surface at the center of the view framed as the field of view changes.");
    }

    private void FreeCameraRows(
        FormScope form, CameraReading camera)
    {
        bool locked = camera.IsLocked;
        FovRollRow(form, camera);
        form.Pair("Dolly", cell => DollyZoom(cell, camera),
            "Delimit angle", cell => cell.Switch("##camera-angle-limit", camera.DelimitAngle,
                value => _values.Set(camera.Id, CameraProperties.DelimitAngle, value),
                help: "Let pitch wrap past vertical"));
        var rotation = camera.Rotation;
        form.Cells(cells =>
        {
            cells.Cell(
                "Yaw",
                cell => cell.Number("##camera-yaw", rotation.X * Rad2Deg,
                    value => _notices.Report(_values.Set(camera.Id, CameraProperties.Rotation,
                        camera.Rotation with { X = value * Deg2Rad }), "Yaw", refusal: true),
                    perPixel: 0.25f, format: "0.0", disabled: locked,
                    altReset: camera.DefaultRotation.X * Rad2Deg),
                help: "Which way the camera faces, in degrees");
            cells.Cell(
                "Pitch",
                cell => cell.Number("##camera-pitch", rotation.Y * Rad2Deg,
                    value => _notices.Report(_values.Set(camera.Id, CameraProperties.Rotation,
                        camera.Rotation with { Y = value * Deg2Rad }), "Pitch", refusal: true),
                    perPixel: 0.25f, format: "0.0", disabled: locked,
                    altReset: camera.DefaultRotation.Y * Rad2Deg),
                help: "Look up or down, degrees");
        }, fixedColumns: 2);
    }

    private void ProjectionRow(FormScope form, CameraReading camera)
    {
        form.Pair("Orthographic", cell => cell.Switch("##camera-orthographic", camera.Orthographic,
                value => _values.Set(camera.Id, CameraProperties.Orthographic, value)),
            "Zoom", cell => cell.Slider("##camera-ortho-zoom", camera.OrthographicZoom, 0.1f, 10f,
                value => _values.Set(camera.Id, CameraProperties.OrthographicZoom, value),
                disabled: !camera.Orthographic, onBegin: _values.Seal),
            help: "Flatten perspective and set the width of the view.");
    }

    private void FileRows(FormScope form, CameraReading camera)
    {
        form.Actions("Camera file", actions =>
        {
            actions.Button("Load", () => OpenLoad("Camera ▸ Load"),
                help: "Add a camera from a file to the scene");
            actions.Button("Save to file…", () => OpenSave(camera.Id));
            actions.Button("Save to library",
                () => _scenePane.AskSaveEntry(SelectionId.ForCamera(camera.Id), "camera", camera.Name));
        });
    }

    private void ActionRows(FormScope form, CameraReading camera)
    {
        form.Actions("Camera", actions =>
        {
            actions.Button("Clone",
                () => _pendingCreation.DuplicateAndSelect(SelectionId.ForCamera(camera.Id)),
                help: "Duplicate this camera");
            if (!camera.IsDefault)
                actions.Button("Destroy",
                    () =>
                    {
                        _ = _entityActions.Remove(SelectionId.ForCamera(camera.Id));
                    },
                    help: "Remove this camera from the scene",
                    variant: ButtonVariant.Danger);
        });
        if (_scene.Snapshot.Cameras.Any(candidate => !candidate.IsDefault))
            form.Actions("All cameras", actions => actions.Button("Destroy all cameras…",
                () => RequestDestroyAll?.Invoke(), variant: ButtonVariant.Danger), alignRight: true);
    }

    public void FollowActor(ActorId actorId, string displayName, CameraId cameraId) =>
        _notices.Report(_targets.Follow(cameraId, actorId, displayName), "Follow", refusal: true);

    public void ToggleTrackedBone(CameraId cameraId, BoneId boneId) =>
        _notices.Report(_targets.ToggleTrackedBone(cameraId, boneId), "Track bone", refusal: true);

    private void SetLive(CameraReading camera, bool live) =>
        _notices.Report(_values.SetLive(camera.Id, live), "Live", refusal: true);

    public void OpenSave(CameraId id)
    {
        _folder.Open(_saveBrowser,
            path => _scenePane.SaveEntryTo(SelectionId.ForCamera(id), path, _saveBrowser.CreateOnly));
    }

    public CameraReading? BallCamera() => TargetCamera().Camera;

    private (CameraId Id, CameraReading? Camera) TargetCamera()
    {
        if (_selection.Primary is not
            { Kind: SceneEntityKind.Camera, Camera: { } cameraId })
            return (default, null);
        return (cameraId, _values.Read(cameraId));
    }
}
