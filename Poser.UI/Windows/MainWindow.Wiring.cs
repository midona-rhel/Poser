using Poser.Application.Animation;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Poser.Application.Scene;
using Poser.Application.Selection;
using Poser.Domain.Identity;
using Poser.Domain.Presentation;
using Poser.Domain.Scene;
using Poser.Domain.Transforms;
using Poser.Domain.Companions;
using Poser.UI.Controls;
using Poser.UI.Views;
using Poser.Domain.Preferences;

namespace Poser.UI;

/// <summary>The shell wiring: every delegate the view model and the panes
/// call back into the window through, set once at construction.</summary>
public partial class MainWindow
{
    private void WireShell()
    {
        _selection.CompanionResolver = ResolveSiblingBone;
        _vm.OnRowDrop = OnRowDropped;
        // A click on the tree's open space drops the whole selection.
        _vm.OnEmptyClick = () => _selection.Clear();
        _vm.DragGhostText = DragGhostFor;
        // Recenter by following the selected actor with this row's camera.
        _vm.OnCameraRecenter = row =>
        {
            if (row.Tag is not SelectionId
                { Kind: SceneEntityKind.Camera, Camera: { } recenterId })
                return;
            if (SelectedActorRef() is not { Actor: { } trackActorId })
                return;
            string trackLabel = _scene.Snapshot.FindActor(trackActorId.LogicalId) is { } tracked
                ? ActorNames.Display(_configuration, tracked)
                : "Actor";
            _cameraPane.FollowActor(trackActorId, trackLabel, recenterId);
        };
        _vm.OnGroupLock = row =>
        {
            if (row.Tag is GroupRowTag lockTag)
                _entityActions.ToggleGroupLock(lockTag.Id);
        };
        _vm.OnGroupVisibility = row =>
        {
            if (row.Tag is GroupRowTag tag && _groups.Find(tag.Id) is { } group)
                _groupSteps.SetHidden(group, !group.Hidden);
        };
        _vm.OnGroupPause = row =>
        {
            if (row.Tag is GroupRowTag tag && _groups.Find(tag.Id) is { } group)
                _groupSteps.SetPaused(group, !group.Paused);
        };
        _vm.OnGizmoOperation = i => _editorState.TransformTool = (TransformTool)i;
        _vm.OnGizmoSpace = i => _editorState.TransformOrientation = (TransformOrientation)i;
        _vm.OnRotationPivot = i => _editorState.RotationPivot = (Domain.Preferences.RotationPivot)i;
        _vm.OnSymmetry = i => _editorState.SetSymmetry(_scene.Selection, (SymmetryMode)i);
        // The menu reads the current marker state from these entries.
        foreach (var (_, entry) in _worldClasses)
            _vm.WorldClasses.Add(entry);
        _vm.OnWorldClassToggle = ToggleWorldClass;
        _vm.OnUndo = () => _transformEditing.Undo();
        _vm.OnRedo = () => _transformEditing.Redo();
        _vm.OnSettings = () => OnSettingsRequested?.Invoke();
        _vm.OnBurger = anchor =>
        {
            _shellMenuAnchor = anchor;
            _shellMenuOpenRequested = true;
        };
        _vm.OnSpawn = anchor =>
            OnSpawnBrowserRequested?.Invoke(anchor, SpawnBrowserTab.All);
        _vm.OnRowClicked = OnRowClicked;
        _vm.OnRowExpandToggled = row =>
        {
            if (row.ExpandKey is not { } expandKey)
                return;
            _sidebar.ToggleDisclosure(expandKey);
        };
        _vm.OnRowContextMenu = _contextMenus.OpenFor;
        _vm.OnActorTarget = row =>
        {
            if (ResolveActorRow(row) is { } actor)
                _actorControl.SetGameTarget(actor.Id);
        };
        _vm.OnActorVisibility = row =>
        {
            if (row.Tag is SelectionId { Kind: SceneEntityKind.Actor } id)
                _entityActions.ToggleVisibility(id);
        };
        _vm.OnActorPause = row =>
        {
            if (row.Tag is not SelectionId
                { Kind: SceneEntityKind.Actor, Actor: { } actor })
                return;
            if (!_animation.IsSupported(actor))
                return;
            _notices.Report(_animation.TogglePlayback(actor), "Animation playback");
        };
        // Handle toggles change only the overlay's presentation state.
        _vm.IsHandleShown = row => row.Tag switch
        {
            SelectionId handleId => _overlayPresentation.IsHandleShown(handleId),
            GroupRowTag group => _overlayPresentation.IsHandleShown(group.Id),
            _ => true,
        };
        _vm.OnHandleToggle = row =>
        {
            if (row.Tag is SelectionId handleId)
                _overlayPresentation.ToggleHandle(handleId);
            else if (row.Tag is GroupRowTag group)
                _overlayPresentation.ToggleHandle(group.Id);
        };
        // Pause effects directly from their row without selecting them first.
        _vm.OnRowPause = row =>
        {
            if (row.Tag is not SelectionId
                { Kind: SceneEntityKind.WorldObject, WorldObject: { } pausedId })
                return;
            if (_objectControl.Read(pausedId) is not { } handle)
                return;
            if (!handle.IsVfx)
                return;
            _objectControl.Set(pausedId, Application.Presentation.WorldObjectProperties.VfxPaused, !handle.VfxPaused);
            row.Paused = _objectControl.Read(pausedId)?.VfxPaused ?? row.Paused;
        };
        // Toggle the same night state shown in the properties page.
        _vm.OnRowNight = row =>
        {
            if (row.Tag is not SelectionId
                { Kind: SceneEntityKind.WorldObject, WorldObject: { } nightId })
                return;
            if (_objectControl.Read(nightId) is not { IsVfx: false } handle)
                return;
            _objectControl.Set(nightId, Application.Presentation.WorldObjectProperties.NightState, !handle.NightState);
            row.Night = _objectControl.Read(nightId)?.NightState ?? row.Night;
        };
        _vm.OnColliderCollision = row =>
        {
            if (row.Tag is SelectionId { Overlay: { } id }
                && _overlayControl.Read(id) is { State.Collider: { } collider })
            {
                _overlayControl.EditCollider(id, c => c with { Enabled = !collider.Enabled });
                row.CollisionEnabled = !collider.Enabled;
            }
        };
        _vm.OnColliderLock = row =>
        {
            if (row.Tag is SelectionId { Overlay: { } id }
                && _overlayControl.Read(id) is { State.Collider: { } collider })
            {
                _entityActions.ToggleLock(SelectionId.ForOverlay(id));
                row.ColliderLocked = _overlayControl.Read(id)?.State.Collider?.Locked ?? collider.Locked;
            }
        };
        _vm.OnLightVisibility = row =>
        {
            // A reference picture wears the same eye seat: its toggle is
            // whether the window stands. Hidden is not closed — the entry, its
            // placement and its opacity all survive, which is what makes this
            // a toggle rather than a delete.
            if (row.Tag is ReferenceImageInstance eyeImage)
            {
                bool nextShown = ReferenceImageSession.IsHidden(eyeImage);
                _referenceImages.SetHidden(eyeImage, !nextShown);
                row.LightOn = nextShown;
                return;
            }
            if (row.Tag is SelectionId id && _entityActions.ToggleVisibility(id) is { } visible)
                row.LightOn = visible;
        };
        // The camera's inline verb, reachable without selecting it first:
        // make this the live camera, or step the live one back to the main
        // camera. Liveness participates in the scene signature, so the toggle
        // republishes on the next refresh; the warm-frame flag restate lands
        // the glyph's new state immediately.
        _vm.OnCameraLive = row =>
        {
            if (row.Tag is not SelectionId
                { Kind: SceneEntityKind.Camera, Camera: { } rowCameraId })
                return;
            if (_cameraControl.Read(rowCameraId) is not { } camera)
                return;
            _cameraControl.SetLive(rowCameraId, !camera.IsLive);
            row.CameraLive = _cameraControl.Read(rowCameraId)?.IsLive ?? row.CameraLive;
        };
        _vm.OnCameraLock = row =>
        {
            if (row.Tag is not SelectionId { Camera: { } rowCameraId }
                || _cameraControl.Read(rowCameraId) is not { } camera)
                return;
            _entityActions.ToggleLock(SelectionId.ForCamera(rowCameraId));
            row.CameraLocked = _cameraControl.Read(rowCameraId)?.IsLocked ?? row.CameraLocked;
        };
        _vm.OnOverlayVisibility = row =>
        {
            if (row.OverlayBones is not { } bones)
                return;
            if (row.OverlayMemoryKey is { } key)
                _overlayPresentation.ToggleVisibleWithMemory(key, bones);
            else
                _overlayPresentation.SetVisible(
                    bones, !_overlayPresentation.AreVisible(bones));
        };
        _vm.OverlayVisibilityOf =
            bones => (int)_overlayPresentation.Resolve(bones);
        _vm.CanApplyDefaultBonePresets = _overlayPresentation.CanApplyDefaults;
        _vm.OnDefaultBonePresets = row =>
        {
            if (row.DefaultBonePresetAction && row.OverlayBones is { } bones)
                _overlayPresentation.ApplyPresets(bones);
        };
    }
}
