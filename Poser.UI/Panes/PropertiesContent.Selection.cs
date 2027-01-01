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
using Poser.UI.Widgets;
using static Poser.UI.Widgets.PageForm;
using static Poser.UI.Widgets.TextWidgets;
using static Poser.UI.Widgets.Themes;

namespace Poser.UI;

public sealed partial class PropertiesContent
{
    private int _multiTitleCount;

    private string _multiTitle = string.Empty;

    private string TitleEntity(SelectionId? primary)
    {
        int entities = global::Poser.Application.Selection.EntitySelection
            .CountEntities(_selection.Selected);
        if (entities >= 2)
        {
            // A named group selection uses the group name.
            if (_groups.MatchingSelection(_selection.Selected) is { } group)
                return group.Name;
            if (_multiTitleCount != entities)
            {
                _multiTitleCount = entities;
                _multiTitle = $"{entities} selected";
            }
            return _multiTitle;
        }
        return primary switch
        {
            { Kind: SceneEntityKind.Actor or SceneEntityKind.GazeTarget,
                Actor: { } actorId } =>
                _scene.Snapshot.FindActor(actorId.LogicalId) is { } actor
                    ? ActorNames.Display(_configuration, actor)
                    : "Poser",
            { Kind: SceneEntityKind.Bone, Bone: { } boneId } =>
                _scene.Snapshot.FindActor(boneId.Skeleton.Actor.LogicalId) is { } owner
                    ? ActorNames.Display(_configuration, owner)
                    : "Poser",
            { Kind: SceneEntityKind.Environment } => "Environment",
            { Kind: SceneEntityKind.Light } => LightTitle(primary.Value),
            // Use the entity name rather than its kind label.
            { Kind: SceneEntityKind.Camera } =>
                EntityTitle(primary.Value, "Camera"),
            { Kind: SceneEntityKind.Prop } =>
                EntityTitle(primary.Value, "Object"),
            { Kind: SceneEntityKind.WorldObject } =>
                EntityTitle(primary.Value, "Object"),
            { Kind: SceneEntityKind.Overlay } =>
                EntityTitle(primary.Value, "Overlay"),
            // The empty state SAYS so, in the titlebar too.
            null => "Nothing selected",
            _ => "Poser",
        };
    }

    /// <summary>The selected entity's own name from the snapshot, by kind;
    /// the kind label only when the snapshot no longer holds it.</summary>
    private string EntityTitle(SelectionId id, string fallback)
    {
        switch (id)
        {
            case { Kind: SceneEntityKind.Camera, Camera: { } cameraId }:
                foreach (var camera in _scene.Snapshot.Cameras)
                    if (camera.Id.Equals(cameraId))
                        return camera.Name;
                break;
            case { Kind: SceneEntityKind.Prop, Prop: { } propId }:
                foreach (var prop in _scene.Snapshot.Props)
                    if (prop.Id.Equals(propId))
                        return prop.Name;
                break;
            case { Kind: SceneEntityKind.WorldObject,
                WorldObject: { } worldId }:
                foreach (var worldObject in _scene.Snapshot.WorldObjects)
                    if (worldObject.Id.Equals(worldId))
                        return worldObject.Name;
                break;
            case { Kind: SceneEntityKind.Overlay, Overlay: { } overlayId }:
                foreach (var overlay in _scene.Snapshot.Overlays)
                    if (overlay.Id.Equals(overlayId))
                        return overlay.Name;
                break;
        }
        return fallback;
    }

    private string LightTitle(SelectionId id)
    {
        foreach (var light in _scene.Snapshot.Lights)
            if (id.Light is { } lightId && light.Id.Equals(lightId))
                return light.Name;
        return "Light";
    }

    private void DrawMultiselectPage(Vector2 origin, Vector2 size)
    {
        Span<int> counts = stackalloc int[5];
        foreach (var id in _selection.Selected)
        {
            int slot = id.Kind switch
            {
                SceneEntityKind.Actor => 0,
                SceneEntityKind.Prop or SceneEntityKind.WorldObject => 1,
                SceneEntityKind.Light => 2,
                SceneEntityKind.Camera => 3,
                SceneEntityKind.Overlay => 4,
                _ => -1,
            };
            if (slot >= 0)
                counts[slot]++;
        }
        for (int i = 0; i < 5; i++)
        {
            if (_multiCounts[i] == counts[i] && _multiCountText[i] != null)
                continue;
            _multiCounts[i] = counts[i];
            _multiCountText[i] = counts[i].ToString(
                System.Globalization.CultureInfo.InvariantCulture);
        }

        var groupTargets = _selection.Selected.ToArray();
        var matched = _groups.MatchingSelection(groupTargets);
        Page("multiselect-page", origin, size, page =>
        {
            // The title is STABLE: the group's name lives in the field
            // below, never in the section header — a header that renamed
            // with each keystroke changed the field's identity and threw
            // the keyboard back to the game after one character.
            page.Section(matched != null ? "Group" : "Selection", form =>
            {
                if (matched is { } named)
                    form.TextInput("Name", named.Name,
                        value => _groupSteps.Rename(named.Id, value));
                for (int i = 0; i < 5; i++)
                    if (_multiCounts[i] > 0)
                        form.ReadOnly(MultiKindLabels[i], _multiCountText[i]);
                form.Actions(string.Empty, actions =>
                {
                    if (matched is { } group)
                    {
                        actions.Button("Save to library",
                            () => _scenePane.AskSaveGroup(_groups.Descendants(group).ToArray(), group.Name));
                        actions.Button("Ungroup",
                            () => _groupSteps.Dissolve(group.Id));
                    }
                    else
                    {
                        actions.Button("Group…",
                            () => OpenEntityRename(
                                "Name the group",
                                global::Poser.Domain.Scene.EntityNames.Next("Group", _groups.All.Select(x => x.Name)),
                                name => _groupSteps.Create(
                                    name, groupTargets)));
                    }
                    actions.Button("Move to camera", MoveSelectionToCamera);
                    if (Context.CanDeselectGroup)
                        actions.Button("Deselect", Context.DeselectGroup);
                });
            }, divider: false);
        });
    }

    private void MoveSelectionToCamera() =>
        _notices.Report(_placement.MoveToCamera(_selection.Selected).Outcome, "Move to camera");

    private void DrawSelectionPage(Vector2 origin, Vector2 size)
    {
        if (_poseInspector.IsMultiEntitySelection)
        {
            DrawMultiselectPage(origin, size);
            return;
        }

        switch (_selection.Primary?.Kind)
        {
            case SceneEntityKind.Overlay:
                _overlayPane.Draw(origin, size);
                break;
            case SceneEntityKind.WorldObject:
                _worldObjectsPane.Draw(origin, size);
                break;
            case SceneEntityKind.Prop:
                _propsPane.Draw(origin, size);
                break;
            case SceneEntityKind.Light:
                _lightPane.DrawLight(origin, size);
                break;
            case SceneEntityKind.Camera:
                _cameraPane.DrawCamera(origin, size);
                break;
        }
    }
}
