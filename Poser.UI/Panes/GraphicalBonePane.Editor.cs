using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Poser.Application.Presentation;
using Poser.Domain.Identity;
using Poser.Domain.Posing;
using Poser.Domain.Scene;
using Poser.UI.Widgets;
using Poser.Documents.Config;
using static Poser.UI.Widgets.ButtonWidgets;
using static Poser.UI.Widgets.CheckboxWidgets;
using static Poser.UI.Widgets.DropdownWidgets;
using static Poser.UI.Widgets.FilterPillWidgets;
using static Poser.UI.Widgets.ScrollRegionWidgets;
using static Poser.UI.Widgets.TextInputWidgets;
using static Poser.UI.Widgets.TextWidgets;
using static Poser.UI.Widgets.Themes;
using static Poser.UI.Widgets.WindowFrameWidgets;

namespace Poser.UI;

public sealed partial class GraphicalBonePane
{
    private readonly Guid[] _selectedPresets = new Guid[2];
    private readonly List<(PortableBoneId Bone, string Section)> _drawnPoints = new();
    private IReadOnlyList<BoneMapPoint>? _layout;
    private Vector2 _mapOrigin, _mapSize;
    private string _pointSection = "body";
    private bool _drawingEditor, _addingCustomPoint;
    private BoneMapPresetDraft? _draft;
    private bool _editDefault;
    private string? _mapBackground;
    private string? _mapTemplate;
    private List<BoneMapPoint> _editorDefaults = new();
    private ActorId? _editActor;
    private string _editFilter = string.Empty;
    private string? _editError;
    private readonly string _editorId = "bone-map-editor-" + Guid.NewGuid().ToString("N");
    private (PortableBoneId Bone, string Section)? _dragPoint, _contextPoint;
    private Vector2 _dragOffset;
    private readonly object _editorHoverOwner = new();

    internal bool EditingMap(ActorId actor, BoneMapKind kind, Guid? preset) =>
        _editActor == actor && _draft?.Kind == kind && (preset == null || _draft.SourceId == preset);

    private static float PresetActionsWidth() =>
        136f + InspectorStyle.ActionGap + InspectorStyle.EditWidth;

    private void DrawPresetActions(int page, ActorDescriptor actor, Guid? presetId, Vector2 origin, float width, bool inspector)
    {
        float scale = ImGuiHelpers.GlobalScale;
        var style = ControlStyle.Workspace;
        if (inspector) style = style with { Height = UiHeight.Fixed(InspectorStyle.FieldHeight) };
        var presets = presetId.HasValue ? EditorPresets(actor, (BoneMapKind)page) : [];
        string[] names = presetId.HasValue ? presets.Select(item => item.Name).ToArray() : ["Gear"];
        int selected = presetId.HasValue ? Array.FindIndex(presets, item => item.Id == presetId) : 0;
        string? hint = presetId.HasValue ? null : "Choose Body or Face to edit a map.";
        float presetWidth = inspector ? width / scale - InspectorStyle.ActionGap - InspectorStyle.EditWidth : 136f;
        ImGui.SetCursorScreenPos(inspector ? origin : origin + new Vector2(width - PresetActionsWidth() * scale, 0));
        Dropdown("##map-preset", names, selected,
            index => _selectedPresets[page] = presets[index].Id,
            style with { Width = UiWidth.Fixed(presetWidth) },
            disabled: !presetId.HasValue, help: hint);
        ImGui.SetCursorScreenPos(origin + new Vector2(width - InspectorStyle.EditWidth * scale, 0));
        if (Button("Edit", disabled: !presetId.HasValue || _draft != null,
            help: hint ?? (_draft != null ? "Finish the open map editor first" : null),
            style: style with { Width = UiWidth.Fixed(InspectorStyle.EditWidth) }))
        {
            _openEditorPage = page;
            _editActor = actor.Id;
        }
    }

    private int? _openEditorPage;

    public void DrawEditor()
    {
        if (_openEditorPage is { } opening)
        {
            _openEditorPage = null;
            if (_editActor is not { } editingId || _scene.Snapshot.FindActor(editingId) is not { } editingActor) return;
            var preset = SelectedPreset(opening, editingActor);
            _editorDefaults = BuildDefaults(editingActor, (BoneMapKind)opening, preset?.Template);
            _editDefault = preset == null || BoneMapTemplates.IsBuiltIn(preset.Id);
            _draft = new((BoneMapKind)opening, _editorDefaults, preset);
            _editors.Register(this);
            _editFilter = string.Empty;
            _editError = null;
        }
        if (_draft == null) return;
        using var manipulationFade = _manipulation.FadeScope();
        if (_manipulation.HideActive)
        {
            _presentation.PublishMapHover(_editorHoverOwner, null);
            FloatingMenu.Dismiss(_editorId + "-point");
            _contextPoint = null;
        }
        var actor = _editActor is { } id ? _scene.Snapshot.FindActor(id) : null;
        if (actor != null && !IsHumanoid(actor.Id)) actor = null;
        bool open = true;
        float scale = ImGuiHelpers.GlobalScale;
        FloatingSurface.Window(_editorId, ref open,
            MathF.Min(1040f, ImGui.GetIO().DisplaySize.X / scale - 24f),
            MathF.Min(670f, ImGui.GetIO().DisplaySize.Y / scale - 24f), frame =>
            {
                if (_draft == null) return;
                var rects = WindowFrame(_editorId, frame.Min, frame.Size, new WindowFrameProps
                {
                    Title = $"Edit {_draft.Kind} map",
                    OnClose = CloseEditor,
                    BandHeight = 44f,
                    RailWidth = 284f,
                    FooterLeft = left => left.Label(_editError ?? (_editDefault
                        ? "Built-in template is locked. Choose New or Copy to edit."
                        : "Drag points to arrange them. Right-click for actions.")),
                    FooterRight = right =>
                    {
                        right.Button("Cancel", CloseEditor, style: ControlStyle.Comfortable);
                        right.Button("Confirm", () => { if (_editDefault || SaveEditor()) CloseEditor(); },
                            style: ControlStyle.Comfortable, variant: ButtonVariant.Primary);
                    },
                });
                if (_draft == null) return;
                DrawEditorPresetToolbar(rects.Band);
                DrawEditorBody(actor, rects.Rail, rects.Body);
            }, exclusive: false, hidden: _manipulation.Hidden);
        if (!open) CloseEditor();
    }

    private bool SaveEditor()
    {
        if (_editDefault || _draft is not { } draft) return false;
        _editError = draft.Save(_configuration, out var saved);
        if (saved == null) return false;
        LoadEditorPreset(saved);
        return true;
    }

    private void CreateEditorPreset(bool copy)
    {
        if (_draft is not { } current) return;
        var store = _configuration.Config.Skeleton.BoneMapPresets;
        var created = copy
            ? BoneMapPresetDraft.CopyOf(current.Kind, _editorDefaults, store,
                current.Name, current.Points, current.Background, current.Template)
            : BoneMapPresetDraft.New(current.Kind, _editorDefaults, store, current.Template);
        _editError = created.Save(_configuration, out var saved);
        if (saved != null) LoadEditorPreset(saved);
    }

    private void CloseEditor()
    {
        _editors.Remove(this);
        _draft = null;
        _editActor = null;
        _dragPoint = null;
        _contextPoint = null;
        _presentation.PublishMapHover(_editorHoverOwner, null);
        FloatingMenu.Dismiss(_editorId + "-point");
    }

    private void DrawEditorBody(ActorDescriptor? actor, WindowFrameRect rail, WindowFrameRect body)
    {
        if (_draft is not { } draft) return;
        float s = ImGuiHelpers.GlobalScale;
        var origin = rail.Min + new Vector2(12f * s);
        ImGui.SetCursorScreenPos(origin);
        if (actor == null)
        {
            Text("The original actor is no longer available. Close and reopen the editor.");
            return;
        }
        float left = rail.Size.X - 24f * s;
        float height = MathF.Max(100f * s, rail.Size.Y - 24f * s);
        FilterPill("##available-bones", _editFilter, value => _editFilter = value, "Search",
            ControlStyle.Workspace with { Width = UiWidth.Region(left / s) });
        ImGui.SetCursorScreenPos(origin + new Vector2(0f, 36f * s));
        var availableBones = AvailableBones(actor);
        var selectableBones = availableBones.Values.Where(bone => !bone.IsHidden).ToArray();
        var duplicates = selectableBones.GroupBy(bone => bone.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        ScrollRegion("##map-bones", left / s, height / s - 36f, scroll =>
        {
            foreach (var bone in selectableBones
                .Where(bone => _configuration.Config.Display.ShowNsfwBones || !Domain.Posing.BoneInfo.BoneInfoService.IsNsfw(bone.Id.CanonicalName))
                .Where(bone => bone.DisplayName.Contains(_editFilter, StringComparison.OrdinalIgnoreCase)
                    || bone.Id.CanonicalName.Contains(_editFilter, StringComparison.OrdinalIgnoreCase))
                .OrderBy(bone => bone.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(bone => bone.Id.Slot).ThenBy(bone => bone.Id.PartialId))
            {
                var key = PortableBoneId.From(bone.Id);
                var row = ImGui.GetCursorScreenPos();
                float inset = ActiveTheme.Controls.InputPaddingX * s;
                float rowHeight = 28f * s;
                var checkbox = MeasureCheckbox();
                ImGui.SetCursorScreenPos(row + new Vector2(scroll.ContentWidth * s - checkbox.X - inset,
                    (rowHeight - checkbox.Y) * 0.5f));
                ImGui.PushID(bone.Id.ToString());
                Checkbox("include", draft.Contains(key), on =>
                { if (on) draft.Add(key); else draft.Remove(key); }, disabled: _editDefault);
                var nameOrigin = row + new Vector2(inset, 0f);
                float nameWidth = scroll.ContentWidth * s - 2f * inset - checkbox.X - 8f * s;
                string label = $"{bone.DisplayName} — {bone.Id.CanonicalName}";
                if (duplicates.Contains(bone.DisplayName)) label += $" · {bone.Id.Slot}/{bone.Id.PartialId}";
                TextInBand(nameOrigin, new Vector2(nameWidth, rowHeight), label,
                    default, TextConstraint.Truncate(nameWidth));
                if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(nameOrigin, nameOrigin + new Vector2(nameWidth, 26f * s)))
                {
                    HoverHelp.Preview("bone-name", nameOrigin, nameOrigin + new Vector2(nameWidth, 26f * s),
                        $"{bone.DisplayName} · {bone.Id.CanonicalName} · {bone.Id.Slot}/{bone.Id.PartialId}");
                    if (!_editDefault && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
                    {
                        string section = draft.Points.FirstOrDefault(point => point.Bone == key)?.Section
                            ?? _editorDefaults.FirstOrDefault(point => point.Bone == key)?.Section
                            ?? (draft.Kind == BoneMapKind.Body ? "body" : "face");
                        _contextPoint = (key, section);
                        FloatingMenu.Dismiss(_editorId + "-point");
                        FloatingMenu.Open(_editorId + "-point", ImGui.GetMousePos(), PointMenu(draft, _contextPoint.Value));
                    }
                }
                ImGui.PopID();
                ImGui.SetCursorScreenPos(row + new Vector2(0f, rowHeight));
            }
        });
        ImGui.SetCursorScreenPos(body.Min + new Vector2(12f * s));
        // Auto keeps the map's own art (the body page's five pictures, the face
        // page's head for the actor's race); any one picture can back either map.
        string[] backgrounds = [draft.Kind == BoneMapKind.Face ? "Auto" : "Illustrations",
            "Body", "Armor", "Hands", "Tail", "Toes", "Human head", "Miqo’te head", "Viera head", "Hrothgar head", "None"];
        string?[] values = [null, "PoseBody", "PoseArmor", "PoseHand", "PoseTail", "PoseToes",
            "PoseHeadWithEars", "PoseHeadMiqote", "PoseHeadVieraFloppy", "PoseHeadHroth", "none"];
        Dropdown("Background", backgrounds, Math.Max(0, Array.IndexOf(values, draft.Background)),
            index => draft.Background = values[index],
            ControlStyle.Workspace with { Width = UiWidth.Fixed(180f) }, disabled: _editDefault);
        ImGui.SetCursorScreenPos(body.Min + new Vector2(12f * s, 48f * s));
        var canvas = Vector2.Max(Vector2.One, body.Size - new Vector2(24f * s, 60f * s));
        ImGui.BeginChild("##map-preview", canvas, false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        try { DrawMap((int)draft.Kind, canvas, actor); }
        finally { ImGui.EndChild(); }
    }

    private void DrawEditorPresetToolbar(WindowFrameRect band)
    {
        if (_draft is not { } draft) return;
        var actor = _editActor is { } actorId ? _scene.Snapshot.FindActor(actorId) : null;
        if (actor == null) return;
        var presets = EditorPresets(actor, draft.Kind);
        string[] names = presets.Select(item => item.Name).ToArray();
        int selected = Math.Max(0, Array.FindIndex(presets, item => item.Id == draft.SourceId));
        bool dirty = !_editDefault && draft.HasChanges;
        float s = ImGuiHelpers.GlobalScale;
        float height = ActiveTheme.Controls.WorkspaceHeight;
        var row = band.Min + new Vector2(12f * s, (band.Size.Y - height * s) * 0.5f);
        float width = band.Size.X / s - 24f;
        float selectorWidth = MathF.Min(220f, (width - 376f) * 0.42f);
        float nameWidth = MathF.Min(280f, width - selectorWidth - 376f);
        var style = ControlStyle.Workspace;
        ImGui.SetCursorScreenPos(row);
        string preview = draft.Name;
        ActionDropdown("##edit-map-preset", names, selected, preview,
            index => LoadEditorPreset(presets[index]),
            style with { Width = UiWidth.Fixed(selectorWidth) }, disabled: dirty,
            help: dirty ? "Save or discard these edits before switching presets" : null);
        // The selector may have replaced the draft on this frame.
        draft = _draft!;
        ImGui.SetCursorScreenPos(row + new Vector2((selectorWidth + 8f) * s, 0));
        TextInput("##map-preset-name", draft.Name, value => draft.Name = value,
            style with { Width = UiWidth.Fixed(nameWidth) }, placeholder: "Preset name", disabled: _editDefault);
        float next = selectorWidth + nameWidth + 16f;
        ImGui.SetCursorScreenPos(row + new Vector2(next * s, 0));
        if (Button("New", style: style with { Width = UiWidth.Fixed(56f) }, disabled: dirty, id: "new-map-preset"))
        {
            CreateEditorPreset(copy: false);
            return;
        }
        ImGui.SetCursorScreenPos(row + new Vector2((next + 64f) * s, 0));
        if (Button("Copy", style: style with { Width = UiWidth.Fixed(56f) }, id: "copy-map-preset"))
        {
            CreateEditorPreset(copy: true);
            return;
        }
        ImGui.SetCursorScreenPos(row + new Vector2((next + 128f) * s, 0));
        if (Button("Save", style: style with { Width = UiWidth.Fixed(56f) }, disabled: _editDefault, id: "save-map-edits"))
        {
            SaveEditor();
            return;
        }
        ImGui.SetCursorScreenPos(row + new Vector2((next + 192f) * s, 0));
        if (Button("Discard", style: style with { Width = UiWidth.Fixed(72f) }, disabled: _editDefault, id: "discard-map-edits"))
        {
            LoadEditorPreset(presets.FirstOrDefault(item => item.Id == draft.SourceId));
            return;
        }
        ImGui.SetCursorScreenPos(row + new Vector2((width - 64f) * s, 0));
        if (Button("Delete", style: style with { Width = UiWidth.Fixed(64f) }, disabled: _editDefault,
            id: "delete-map-preset", help: "Delete this custom map preset"))
        {
            _editError = draft.Delete(_configuration);
            if (_editError == null)
                LoadEditorPreset(null);
        }
    }

    private void LoadEditorPreset(BoneMapPreset? preset)
    {
        if (_draft is not { } draft) return;
        if (_editActor is { } id && _scene.Snapshot.FindActor(id) is { } actor)
        {
            if (preset == null)
            {
                _selectedPresets[(int)draft.Kind] = Guid.Empty;
                preset = SelectedPreset((int)draft.Kind, actor);
            }
            _editorDefaults = BuildDefaults(actor, draft.Kind, preset?.Template);
        }
        _editDefault = preset == null || BoneMapTemplates.IsBuiltIn(preset.Id);
        _draft = new(draft.Kind, _editorDefaults, preset);
        _editors.Register(this);
        _selectedPresets[(int)draft.Kind] = preset?.Id ?? Guid.Empty;
        _dragPoint = null;
        _contextPoint = null;
        _editError = null;
        FloatingMenu.Dismiss(_editorId + "-point");
    }

    private void DrawAdditionalPoints(ActorDescriptor actor)
    {
        if (_layout == null) return;
        var available = AvailableBones(actor);
        _addingCustomPoint = true;
        try
        {
            foreach (var point in _layout)
            {
                if (_drawnPoints.Contains((point.Bone, point.Section)) || !available.TryGetValue(point.Bone, out var bone)) continue;
                _pointSection = point.Section;
                DrawBoneAt(bone, _mapOrigin + new Vector2(point.X, point.Y) * _mapSize);
            }
        }
        finally { _addingCustomPoint = false; }
    }

    private void HandleEditorCanvas(bool hovered)
    {
        if (_editDefault || _draft is not { } draft) return;
        if (hovered && _hoveredDotIndex >= 0 && _hoveredDotIndex < _drawnPoints.Count)
        {
            var point = _drawnPoints[_hoveredDotIndex];
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                _dragPoint = point;
                _dragOffset = ImGui.GetMousePos() - _dotCandidates[_hoveredDotIndex].Pos;
            }
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            {
                _contextPoint = point;
                FloatingMenu.Dismiss(_editorId + "-point");
                FloatingMenu.Open(_editorId + "-point", ImGui.GetMousePos(), PointMenu(draft, point));
            }
        }
        if (_dragPoint is { } drag)
        {
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) _dragPoint = null;
            else if (ImGui.IsMousePosValid() && ImGui.IsMouseHoveringRect(_mapOrigin, _mapOrigin + _mapSize, false))
            {
                var position = (ImGui.GetMousePos() - _dragOffset - _mapOrigin) / _mapSize;
                draft.Move(drag.Bone, drag.Section, position.X, position.Y);
            }
        }
        if (_contextPoint is { } context)
        {
            FloatingMenu.Refresh(_editorId + "-point", PointMenu(draft, context));
            int action = FloatingMenu.Draw(_editorId + "-point");
            if (action == 0) draft.Reset(context.Bone, context.Section, toDefault: false);
            if (action == 1) draft.Reset(context.Bone, context.Section, toDefault: true);
            if (action == 2) draft.Remove(context.Bone);
            if (action == 3 && _editActor is { } actorId && _scene.Snapshot.FindActor(actorId) is { } actor)
                draft.PlaceMirror(context.Bone, context.Section, AvailableBones(actor), SectionCenter(context.Section));
            if (action == 4 && _editActor is { } owner && _scene.Snapshot.FindActor(owner) is { } target)
                draft.RemoveWithChildren(context.Bone, AvailableBones(target));
            if (action == 5) draft.Add(context.Bone);
        }
    }

    private ContextMenuItem[] PointMenu(BoneMapPresetDraft draft, (PortableBoneId Bone, string Section) point)
    {
        var actor = _editActor is { } id ? _scene.Snapshot.FindActor(id) : null;
        var mirror = actor == null ? null : draft.PreviewMirror(point.Bone, point.Section,
            AvailableBones(actor), SectionCenter(point.Section));
        return
        [
            new("Reset position", TablerIcon.ArrowBackUp, disabled: !draft.CanReset(point.Bone, point.Section, false)),
            new("Move to default location", TablerIcon.ArrowBackUp, disabled: !draft.CanReset(point.Bone, point.Section, true)),
            new("Remove", TablerIcon.Trash, disabled: !draft.Contains(point.Bone)),
            new(mirror != null && draft.Points.Any(item => item.Bone == mirror.Bone && item.Section == mirror.Section)
                ? "Place mirror opposite" : "Add mirror opposite", TablerIcon.SelectMirror, disabled: mirror == null,
                help: "Reflect across the mapped parent axis, or the panel center when no parent is mapped. Requires an available mirror and space inside the map."),
            new("Remove with children", TablerIcon.Trash, help: "Remove this bone and all descendants from the map, not the actor."),
            new("Add to map", TablerIcon.Plus, disabled: draft.Contains(point.Bone)),
        ];
    }

    private static float SectionCenter(string section) => section switch
    {
        "body" => 337f / 2054f,
        "armor" => 1064f / 2054f,
        "hands" or "tail" or "ivcs_toes" => 1754f / 2054f,
        _ => 0.5f,
    };
}
