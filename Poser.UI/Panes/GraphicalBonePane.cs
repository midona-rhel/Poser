using Poser.Application.Posing;
using Poser.Domain.Scene;
using System;
using System.Linq;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Dalamud.Plugin.Services;
using Poser.Application.Presentation;
using Poser.Application.Scene;
using Poser.Application.Selection;
using Poser.Domain.Identity;
using Poser.UI.Controls;
using Poser.UI.Widgets;
using Poser.Domain.Preferences;
using Poser.Documents.Data;
using Poser.Documents.Data.Config;
using Poser.Application.Settings;
using static Poser.UI.Widgets.DropdownWidgets;
using static Poser.UI.Widgets.FilterPillWidgets;
using static Poser.UI.Widgets.ScrollRegionWidgets;
using static Poser.UI.Widgets.TextWidgets;
using static Poser.UI.Widgets.Themes;

namespace Poser.UI;

public sealed partial class GraphicalBonePane : IDisposable
{
    private const float HitRadius = 18f;

    private readonly CurrentSelection _selection;
    private readonly CurrentSelection _targets;
    private readonly SceneSession _scene;

    private readonly List<(SelectionId Id, Vector2 Pos, string Name, bool Matches)>
        _dotCandidates = new();
    private Vector2? _marqueeStart;
    private object? _marqueeOwner;
    private readonly object _inspectorHoverOwner = new();
    private readonly ITextureProvider _textureProvider;
    private readonly ICustomizeReadRuntimePort _customizeRead;
    private readonly IReferenceSkeletonReadPort _referenceSkeleton;

    private readonly GraphicalBoneConfig _config;
    private readonly Dictionary<string, IDalamudTextureWrap?> _textures = new();

    private readonly Dictionary<string, System.Threading.Tasks.Task<IDalamudTextureWrap>>
        _pendingTextures = new();

    // Read the PNG dimensions before decoding so the dots stay still when the image appears.
    private readonly Dictionary<string, Vector2> _imageSizes = new();

    private static Vector2? PngSize(byte[] bytes)
    {
        if (bytes.Length < 24 || bytes[0] != 0x89 || bytes[1] != 0x50
            || bytes[2] != 0x4E || bytes[3] != 0x47)
            return null;
        int width = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
        int height = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
        return width > 0 && height > 0 ? new Vector2(width, height) : null;
    }

    /// <summary>Mirror swaps the selection targets while keeping the saved dot positions.</summary>
    public bool SidesSwapped { get; set; }

    private string _filter = "";

    private float _closestHoverDistance;
    private SelectionId? _hoveredBone;
    private int _hoveredDotIndex = -1;
    private int _firstDetailDot;
    private readonly Dictionary<BoneId, SelectionId> _dotIds = new();

    private readonly Application.Posing.IIkConfigurationPort _ikPort;
    private readonly EditorState _editorState;
    private readonly IPoseInteraction _bonePosing;

    private readonly global::Poser.Application.Settings.ConfigurationService _configuration;
    private readonly SkeletonOverlayPresentation _presentation;
    private readonly BoneMapEditorRegistry _editors;
    private readonly Controls.ManipulationState _manipulation;

    public GraphicalBonePane(
        global::Poser.Application.Settings.ConfigurationService configuration,
        SceneSession scene,
        PropertiesContext properties,
        ITextureProvider textureProvider,
        ICustomizeReadRuntimePort customizeRead,
        IReferenceSkeletonReadPort referenceSkeleton,
        SkeletonOverlayPresentation presentation,
        BoneMapEditorRegistry editors,
        Application.Posing.IIkConfigurationPort ikPort,
        EditorState editorState,
        IPoseInteraction bonePosing,
        Controls.ManipulationState manipulation)
    {
        _manipulation = manipulation;
        _configuration = configuration;
        _presentation = presentation;
        _editors = editors;
        _ikPort = ikPort;
        _editorState = editorState;
        _bonePosing = bonePosing;
        _scene = scene;
        _selection = properties.WorkspaceSelection;
        _targets = properties.Selection;
        _textureProvider = textureProvider;
        _customizeRead = customizeRead;
        _referenceSkeleton = referenceSkeleton;

        _config = GraphicalBoneReader.ReadEmbeddedResource();

        foreach (var section in _config.PoseImages.Values)
            if (!string.IsNullOrEmpty(section.Image))
                GetTexture(section.Image);
    }

    private static readonly string[] InspectorPages = ["Body", "Face", "Gear"];
    private enum PoseView { Body, Face, Gear }
    private PoseView _inspectorPage;
    internal Action<bool> SetMirror { get; set; } = null!;

    private static float MapHeader(bool humanoid)
    {
        float row = InspectorStyle.FieldHeight + ActiveTheme.Page.ActionGap;
        return ActiveTheme.Spacing.Six + row + (humanoid ? InspectorStyle.TabHeight + row : 0f);
    }

    internal float MinimumHeight(ActorId actor) => MapHeader(IsHumanoid(actor)) + InspectorStyle.CompactMapHeight;

    internal float DrawInspectorMap(ActorId actor, float width, float availableHeight)
    {
        bool humanoid = IsHumanoid(actor);
        var page = humanoid ? _inspectorPage : PoseView.Body;
        float header = MapHeader(humanoid);
        float drawing = Math.Clamp(availableHeight - header, InspectorStyle.CompactMapHeight, InspectorStyle.MapHeight);
        float height = header + drawing;
        var size = new Vector2(width, height * ImGuiHelpers.GlobalScale);
        return DrawMap(page == PoseView.Face ? 1 : 0, size, null, page == PoseView.Gear,
            inspector: true) ? size.Y : 0f;
    }

    private bool DrawMap(int page, Vector2 contentArea, ActorDescriptor? editActor,
        bool gear = false, bool inspector = false)
    {
        bool editing = editActor != null;
        _drawingEditor = editing;
        object hoverOwner = editing ? _editorHoverOwner : inspector ? _inspectorHoverOwner : this;
        _presentation.PublishMapHover(hoverOwner, null);
        _drawnPoints.Clear();
        _closestHoverDistance = float.MaxValue;
        _hoveredBone = null;
        _hoveredDotIndex = -1;
        _firstDetailDot = int.MaxValue;
        _dotCandidates.Clear();
        _dotKeys.Clear();
        _dotParents.Clear();
        _dotIds.Clear();

        var actor = editActor ?? GetSelectedActor();
        if (actor?.CharacterSkeleton is not { } skeleton)
            return false;
        PopulateBoneIds(actor);
        bool humanoid = _customizeRead.IsStandardHumanoid(actor.Id);
        var preset = humanoid && !editing && !gear ? SelectedPreset(page, actor) : null;
        var liveDraft = editing ? _draft : preset == null ? null : MatchingEditor(actor.Id, preset);
        // Saved maps and open drafts use coordinates relative to the entire drawing.
        bool showRegions = page == 0 && liveDraft == null && preset != null && BoneMapTemplates.IsBuiltIn(preset.Id);
        _layout = showRegions ? null : liveDraft?.Points ?? preset?.Points;
        _mapBackground = !humanoid ? null : liveDraft != null ? liveDraft.Background : preset?.Background;
        _mapTemplate = !humanoid ? null : liveDraft != null ? liveDraft.Template : preset?.Template;

        bool hasTail = false;
        bool hasFeet = false;
        if (humanoid && page == 0 && !gear)
        {
            hasTail = FindBone(skeleton, "n_sippo_a") is { } tail && _dotIds.ContainsKey(tail.Id);
            hasFeet = _configuration.Config.Display.ShowNsfwBones
                && FindBone(skeleton, "iv_asi_oya_a_l") is { } toe && _dotIds.ContainsKey(toe.Id);
        }

        var theme = ActiveTheme;
        float scale = ImGuiHelpers.GlobalScale;
        float bandPad = theme.Page.ActionGap * scale;
        var origin = ImGui.GetCursorScreenPos();
        float top = inspector ? theme.Spacing.Six * scale : bandPad;
        var bandOrigin = origin + new Vector2(0f, top);
        float field = inspector ? InspectorStyle.FieldHeight : theme.Controls.WorkspaceHeight;
        float bandHeight = top + field * scale + bandPad;
        float trailing = !humanoid ? 164f : inspector ? 0f : PresetActionsWidth() + InspectorStyle.ActionGap;
        ImGui.SetCursorScreenPos(bandOrigin);
        if (!editing) FilterPill(
            "##graphical-bone-filter",
            _filter,
            next => _filter = next,
            "Find a bone",
            ControlStyle.Workspace with
            {
                Height = UiHeight.Fixed(field),
                Width = UiWidth.Region(contentArea.X / scale - trailing),
            });
        if (humanoid && !editing)
        {
            float width = contentArea.X;
            if (inspector)
            {
                bandOrigin.Y += field * scale + bandPad;
                bandHeight += field * scale + bandPad;
                width -= ActionBarWidgets.SwitchWidth("Mirror", scale) + bandPad;
                ActionBarWidgets.ActionBar("inspector-map-mirror", bandOrigin, new Vector2(contentArea.X, field * scale),
                    static _ => { }, right => right.Switch("Mirror", SidesSwapped, SetMirror,
                        "Swap left and right on the Body, Face and Gear maps."), ActionBarSeparator.None);
            }
            DrawPresetActions(page, actor, preset?.Id, bandOrigin, width, inspector);
        }
        if (!humanoid)
        {
            ImGui.SetCursorScreenPos(bandOrigin + new Vector2(contentArea.X - 158f * scale, 0));
            Dropdown("##rig-map-view", ["Best view", "Front", "Side", "Top", "Branches"], _generatedView,
                value => { _generatedView = value; _generatedLayoutSize = Vector2.Zero; },
                ControlStyle.Workspace with { Width = UiWidth.Fixed(158f) });
        }

        float header = editing ? 0f : bandHeight;
        if (inspector && humanoid)
        {
            float tabs = InspectorStyle.TabHeight;
            var at = origin + new Vector2(0f, header - bandPad);
            ImGui.SetCursorScreenPos(at);
            SegmentedControlWidgets.InspectorTabs("##inspector-map", InspectorPages, (int)_inspectorPage,
                index => _inspectorPage = (PoseView)index, new Vector2(contentArea.X, tabs * scale));
            header += tabs * scale;
        }
        else if (humanoid && !editing)
        {
            ImGui.SetCursorScreenPos(origin + new Vector2(0f, header - bandPad));
            DrawRegionTabs(hasTail, hasFeet, contentArea.X / scale, showRegions);
            header += theme.Controls.NavigationHeight * scale;
        }
        origin.Y += header;
        var mapArea = new Vector2(contentArea.X, MathF.Max(1f, contentArea.Y - header));
        if (!humanoid)
        {
            ImGui.SetCursorScreenPos(origin);
            ScrollRegion("##generated-bones", mapArea.X / scale, mapArea.Y / scale,
                scope =>
                {
                    EnsureGeneratedBones(actor, new(scope.ContentWidth, mapArea.Y / scale));
                    DrawCanvas(ImGui.GetCursorScreenPos(), new(scope.ContentWidth * scale,
                        MathF.Max(mapArea.Y, _generatedHeight * scale)));
                });
            return true;
        }
        return DrawCanvas(origin, mapArea);

        bool DrawCanvas(Vector2 origin, Vector2 mapArea)
        {
            _mapOrigin = origin;
            _mapSize = mapArea;
            ImGui.SetCursorScreenPos(origin);
            ImGui.InvisibleButton("##bone-map-canvas", mapArea);
            ImGui.SetItemAllowOverlap();
            ImGui.SetCursorScreenPos(origin);
            var drawList = ImGui.GetWindowDrawList();
            drawList.PushClipRect(origin, origin + mapArea, true);
            if (!humanoid)
                DrawGeneratedBones(actor, origin, mapArea);
            else if (page == 0)
            {
                var region = inspector ? Region.Overview : _region;
                DrawBodyPage(skeleton, mapArea, gear ? Region.Gear : showRegions ? region : Region.CompleteMap, hasTail, hasFeet);
            }
            else
                DrawFacePage(skeleton, actor.Id, mapArea);
            DrawAdditionalPoints(actor);
            ResolveAndDrawDots(inspector && humanoid);
            drawList.PopClipRect();

            bool hovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows)
                && ImGui.IsMouseHoveringRect(origin, origin + mapArea);
            if (hovered) _presentation.PublishMapHover(hoverOwner, _hoveredBone?.Bone);

            if (editing)
            {
                HandleEditorCanvas(hovered);
                return true;
            }

            if (_hoveredBone is { } hoveredId && ImGui.IsMouseClicked(ImGuiMouseButton.Left) && hovered)
            {
                var io = ImGui.GetIO();
                if (io.KeyCtrl || io.KeyShift)
                    _selection.Toggle(hoveredId);
                else
                    _selection.Select(hoveredId);
            }
            BoxSelect(origin, mapArea, hovered, hoverOwner);

            return true;
        }
    }

    private void BoxSelect(Vector2 origin, Vector2 mapArea, bool hovered, object owner)
    {
        if (_hoveredBone == null && hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            _marqueeOwner = owner;
            _marqueeStart = ImGui.GetMousePos();
        }
        if (_marqueeOwner != owner || _marqueeStart is not { } start)
            return;
        var mouse = Vector2.Clamp(ImGui.GetMousePos(), origin, origin + mapArea);
        var min = Vector2.Min(start, mouse);
        var max = Vector2.Max(start, mouse);
        bool dragged = (max - min).LengthSquared() > 16f;
        if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            if (!dragged)
                return;
            var drawList = ImGui.GetWindowDrawList();
            drawList.PushClipRect(origin, origin + mapArea, true);
            drawList.AddRectFilled(min, max, ImGui.ColorConvertFloat4ToU32(ActiveTheme.Chrome.AccentFill));
            drawList.AddRect(min, max, ImGui.ColorConvertFloat4ToU32(ActiveTheme.AccentHover));
            drawList.PopClipRect();
            return;
        }
        _marqueeStart = null;
        if (!dragged)
            return;
        var caught = new List<SelectionId>();
        foreach (var (id, pos, _, matches) in _dotCandidates)
            if (matches && pos.X >= min.X && pos.X <= max.X && pos.Y >= min.Y && pos.Y <= max.Y)
                caught.Add(id);
        if (caught.Count == 0)
            return;
        var io = ImGui.GetIO();
        if (!io.KeyCtrl && !io.KeyShift)
            _selection.Clear();
        foreach (var id in caught)
            _selection.Add(id);
    }

    private enum Region { Overview, Hands, Feet, Tail, Gear, CompleteMap }
    private static readonly string[] RegionNames = ["Overview", "Hands", "Feet", "Tail"];
    private Region _region;

    private void DrawRegionTabs(bool tail, bool feet, float width, bool enabled)
    {
        bool Disabled(int index) => !enabled || (Region)index switch
        {
            Region.Tail => !tail,
            Region.Feet => !feet,
            _ => false,
        };
        if (enabled && Disabled((int)_region)) _region = Region.Overview;
        SegmentedControlWidgets.SegmentedControl("##body-region", RegionNames, enabled ? (int)_region : 0,
            index => _region = (Region)index,
            new ControlStyle { Width = UiWidth.Region(width) },
            itemDisabled: Disabled, underline: true);
    }

    private void DrawBodyPage(SkeletonDescriptor skeleton, Vector2 contentArea, Region region, bool tail, bool feet)
    {
        float margin = ActiveTheme.Spacing.Six * ImGuiHelpers.GlobalScale;
        var available = Vector2.Max(Vector2.One, contentArea - new Vector2(margin * 2f));
        var origin = ImGui.GetCursorScreenPos();

        static Vector4 Fit(Vector2 size, Vector2 center, Vector2 bounds)
        {
            float scale = MathF.Min(bounds.X / size.X, bounds.Y / size.Y);
            return new Vector4(center - size * scale * 0.5f, size.X * scale, size.Y * scale);
        }

        void Body(Vector4 rect)
        {
            DrawBoneSectionAt("body", rect, true, skeleton);
            if (FindBone(skeleton, "n_root") is { } root)
            {
                _pointSection = "body";
                DrawBoneAt(root, new Vector2(rect.X + rect.Z * 0.5f, rect.Y + rect.W * (1105f / 1147f)));
            }
        }

        var center = origin + contentArea * 0.5f;
        if (region == Region.CompleteMap)
        {
            // Presets store every dot as a fraction of this 2054 by 1147 drawing.
            var canvas = Fit(new(2054, 1147), center, available);
            _mapOrigin = new(canvas.X, canvas.Y);
            _mapSize = new(canvas.Z, canvas.W);
            DrawPictureBackground(_mapOrigin, _mapSize);
            float scale = canvas.Z / 2054f;
            Vector4 Slot(float x, float y, float w, float h) =>
                new(canvas.X + x * scale, canvas.Y + y * scale, w * scale, h * scale);
            Body(Slot(0, 0, 674, 1147));
            DrawBoneSectionAt("armor", Slot(714, 0, 700, 1147), true, skeleton);
            DrawBoneSectionAt("hands", Slot(1454, 0, 600, 427), true, skeleton);
            if (tail) DrawBoneSectionAt("tail", Slot(1529, 447, 450, 464), false, skeleton);
            if (feet) DrawBoneSectionAt("ivcs_toes", Slot(1454, 931, 600, 216), true, skeleton);
            return;
        }

        if (region != Region.Overview)
        {
            var (name, size) = region switch
            {
                Region.Hands => ("hands", new Vector2(600, 427)),
                Region.Feet => ("ivcs_toes", new Vector2(600, 216)),
                Region.Gear => ("armor", new Vector2(700, 1147)),
                Region.Tail => ("tail", new Vector2(450, 464)),
                _ => throw new ArgumentOutOfRangeException(nameof(region)),
            };
            DrawBoneSectionAt(name, Fit(size, center, available), region != Region.Tail, skeleton);
            return;
        }

        // The Inspector keeps the detail drawings centred at a fixed scale. The
        // workspace divides its whole right column among the available drawings.
        bool inspector = InInspector;
        var area = inspector ? contentArea : available;
        var start = origin + (contentArea - area) * 0.5f;
        float column = area.X * 0.46f;
        float scaleY = area.Y / InspectorStyle.MapHeight;
        float gap = inspector ? InspectorStyle.MapGap * scaleY : 0f;
        var bodyCenter = start + new Vector2(column, area.Y) * 0.5f;
        Body(Fit(new(674, 1147), bodyCenter, new(column, area.Y - 2f * gap)));
        if (inspector) _firstDetailDot = _dotCandidates.Count;

        float hands = inspector ? InspectorStyle.HandHeight : 427f;
        float tailHeight = inspector ? InspectorStyle.TailHeight : 300f;
        float toes = inspector ? InspectorStyle.FeetHeight : 216f;
        float units = hands + (tail ? tailHeight : 0f) + (feet ? toes : 0f);
        float factor = inspector ? scaleY : area.Y / units;
        float total = units * factor + (tail ? gap : 0f) + (feet ? gap : 0f);
        float y = start.Y + (area.Y - total) * 0.5f;
        void Side(string name, Vector2 size, float height)
        {
            var slot = new Vector2(area.X - column, height * factor);
            var mid = new Vector2(start.X + column, y) + slot * 0.5f;
            var bounds = inspector ? slot : Vector2.Max(Vector2.One, slot - new Vector2(margin));
            DrawBoneSectionAt(name, Fit(size, mid, bounds), name != "tail", skeleton);
            y += slot.Y + gap;
        }
        Side("hands", new(600, 427), hands);
        if (tail) Side("tail", new(450, 464), tailHeight);
        if (feet) Side("ivcs_toes", new(600, 216), toes);
    }

    private Vector2 _faceSourceSize = Vector2.One;

    private void DrawFacePage(SkeletonDescriptor skeleton, ActorId actorId, Vector2 contentArea)
    {
        string headSection = _mapTemplate ?? _customizeRead.HeadSectionFor(actorId);
        if (!_config.PoseImages.TryGetValue(headSection, out var section) ||
            string.IsNullOrEmpty(section.Image))
        {
            DrawFaceEmptyState(
                contentArea,
                "This model has no face map. Select a bone in the bone list or Matrix.");
            return;
        }
        var texture = GetTexture(section.Image);
        if (texture == null && !_pendingTextures.ContainsKey(section.Image))
        {
            DrawFaceEmptyState(
                contentArea,
                "The face map for this model could not be loaded.");
            return;
        }

        float s = ImGuiHelpers.GlobalScale;
        float margin = ActiveTheme.Spacing.Six * s;
        var viewportOrigin = ImGui.GetCursorScreenPos();
        var available = Vector2.Max(
            Vector2.One,
            contentArea - new Vector2(margin * 2f));
        var sourceSize = texture != null
            ? new Vector2(texture.Width, texture.Height)
            : _imageSizes.TryGetValue(section.Image, out var declared)
                ? declared
                : _faceSourceSize;
        float fit = MathF.Min(
            available.X / sourceSize.X,
            available.Y / sourceSize.Y);
        var imageSize = sourceSize * fit;
        var imageOrigin =
            viewportOrigin + (contentArea - imageSize) * 0.5f;
        _mapOrigin = imageOrigin;
        _mapSize = Vector2.Max(Vector2.One, imageSize);
        _faceSourceSize = sourceSize;
        DrawPictureBackground(imageOrigin, imageSize);
        DrawBoneSectionAt(
            headSection,
            new Vector4(
                imageOrigin.X,
                imageOrigin.Y,
                imageSize.X,
                imageSize.Y),
            drawMirrors: true,
            skeleton);
    }

    private static void DrawFaceEmptyState(Vector2 contentArea, string text)
    {
        float s = ImGuiHelpers.GlobalScale;
        var style = new TextStyle
        {
            Size = ActiveTheme.Typography.LabelSize,
            Color = ActiveTheme.FormHint,
        };
        float wrap = MathF.Max(1f, contentArea.X - 2f * ActiveTheme.Spacing.Eight * s);
        var origin = ImGui.GetCursorScreenPos();
        TextAt(
            origin + new Vector2(
                (contentArea.X - wrap) * 0.5f,
                contentArea.Y * 0.35f),
            text,
            style,
            TextConstraint.Wrap(wrap / s, alignment: TextAlign.Center));
    }

    private void DrawBoneSectionAt(
        string sectionName,
        Vector4 rect,
        bool drawMirrors,
        SkeletonDescriptor skeleton)
    {
        if (!_config.PoseImages.TryGetValue(sectionName, out var section) ||
            string.IsNullOrEmpty(section.Image))
            return;
        var texture = GetTexture(section.Image);
        var min = new Vector2(rect.X, rect.Y);
        var size = new Vector2(rect.Z, rect.W);
        Vector2 sourceSize;
        if (texture != null)
        {
            if (_mapBackground == null)
            {
                // PoseHand includes a thin frame. Trim only the image so the bone coordinates stay aligned.
                var trim = section.Image == "PoseHand" ? new Vector2(0.015f, 0.017f) : Vector2.Zero;
                var bottom = new Vector2(1f - trim.X, 1f);
                ImGui.GetWindowDrawList().AddImage(texture.Handle, min + size * trim, min + size * bottom,
                    trim, bottom, ColorEx.ApplyAlpha(0xFFFFFFFFu));
            }
            sourceSize = new Vector2(texture.Width, texture.Height);
        }
        else if (_pendingTextures.ContainsKey(section.Image)
            && _imageSizes.TryGetValue(section.Image, out var declared))
        {
            DrawPendingFill(min, size);
            sourceSize = declared;
        }
        else
        {
            if (_pendingTextures.ContainsKey(section.Image))
                DrawPendingFill(min, size);
            return;
        }
        var scalingFactors = size / sourceSize;

        _pointSection = sectionName.EndsWith("head", StringComparison.Ordinal)
            || sectionName.StartsWith("viera_head", StringComparison.Ordinal) ? "face" : sectionName;
        foreach (var graphicBone in section.Bones)
        {
            var bone = FindBone(skeleton, graphicBone.Name);
            var mirrorBoneName = drawMirrors ? GetMirrorBoneName(graphicBone.Name) : null;
            var mirrorBone = mirrorBoneName != null ? FindBone(skeleton, mirrorBoneName) : null;

            var primaryPosition = min + new Vector2(
                graphicBone.PositionVector.X * scalingFactors.X,
                graphicBone.PositionVector.Y * scalingFactors.Y);
            if (bone != null)
                DrawBoneAt(bone, primaryPosition);

            if (mirrorBone != null)
            {
                float mirrorX = sourceSize.X - graphicBone.PositionVector.X;
                var mirrorPosition = min + new Vector2(
                    mirrorX * scalingFactors.X,
                    graphicBone.PositionVector.Y * scalingFactors.Y);
                DrawBoneAt(mirrorBone, mirrorPosition);
            }
        }
    }

    private void DrawPictureBackground(Vector2 origin, Vector2 size)
    {
        if (_mapBackground is null or "none" || GetTexture(_mapBackground) is not { } picture)
            return;
        var source = new Vector2(picture.Width, picture.Height);
        float fit = MathF.Min(size.X / source.X, size.Y / source.Y);
        var drawn = source * fit;
        var min = origin + (size - drawn) * 0.5f;
        ImGui.GetWindowDrawList().AddImage(picture.Handle, min, min + drawn,
            Vector2.Zero, Vector2.One, ColorEx.ApplyAlpha(0xFFFFFFFFu));
    }

    private void DrawBoneAt(BoneDescriptor bone, Vector2 screenPos)
    {
        if (!_dotIds.ContainsKey(bone.Id)) return;
        var portable = Poser.Domain.Posing.PortableBoneId.From(bone.Id);
        string section = _pointSection;
        if (_layout != null && !_addingCustomPoint)
        {
            var saved = _layout.FirstOrDefault(item => item.Bone == portable && item.Section == section);
            if (saved == null) return;
            screenPos = _mapOrigin + new Vector2(saved.X, saved.Y) * _mapSize;
        }
        _drawnPoints.Add((portable, section));
        if (!_drawingEditor && SidesSwapped && GetMirrorBoneName(bone.Id.CanonicalName) is { } mirrorName)
        {
            if (_scene.Snapshot.FindActor(bone.Id.Skeleton.Actor) is { } actor
                && AvailableBones(actor).TryGetValue(portable with { CanonicalName = mirrorName }, out var mirrored)
                && _dotIds.ContainsKey(mirrored.Id))
                bone = mirrored;
        }
        var selectionId = _dotIds[bone.Id];
        bool matches = _drawingEditor || MatchesFilter(bone.DisplayName, bone.Id.CanonicalName);
        (string, PoseSlot, string, int)? parentKey = bone.Parent is { } parent
            ? (_pointSection, parent.Slot, parent.CanonicalName, parent.PartialId)
            : null;
        _dotKeys[(_pointSection, bone.Id.Slot, bone.Id.CanonicalName, bone.Id.PartialId)] =
            screenPos;
        _dotParents.Add(parentKey);
        _dotCandidates.Add((selectionId, screenPos, bone.DisplayName, matches));
    }

    private bool MatchesFilter(string displayName, string canonicalName) =>
        _filter.Length == 0
        || displayName.Contains(_filter, StringComparison.OrdinalIgnoreCase)
        || canonicalName.Contains(_filter, StringComparison.OrdinalIgnoreCase);

    private const float FilteredDotOpacity = 0.25f;

    private static uint FadeU32(uint color, float factor)
    {
        uint alpha = (uint)Math.Clamp(
            ((color >> 24) & 0xFF) * factor, 0f, 255f);
        return (color & 0x00FFFFFF) | (alpha << 24);
    }

    private readonly Dictionary<(string, PoseSlot, string, int), Vector2> _dotKeys =
        new();
    private readonly List<(string, PoseSlot, string, int)?> _dotParents = new();

    private readonly HashSet<(SkeletonId Skeleton, int Partial, string Name)> _armedIk = new();
    private readonly HashSet<SkeletonId> _checkedSkeletons = new();
    private readonly HashSet<(SkeletonId Skeleton, int Partial, string Name)> _mirrorPartners = new();

    private void ResolveAndDrawDots(bool inspectorMap)
    {
        float s = ImGuiHelpers.GlobalScale;
        var mouse = ImGui.GetMousePos();
        bool hovering = ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows);
        for (int i = 0; hovering && i < _dotCandidates.Count; i++)
        {
            var candidate = _dotCandidates[i];
            if (!candidate.Matches
                || !ImGui.IsMouseHoveringRect(candidate.Pos - new Vector2(HitRadius * s), candidate.Pos + new Vector2(HitRadius * s)))
                continue;
            float distance = Vector2.Distance(mouse, candidate.Pos);
            if (distance < HitRadius * s && distance < _closestHoverDistance)
            {
                _closestHoverDistance = distance;
                _hoveredBone = candidate.Id;
                _hoveredDotIndex = i;
            }
        }

        var drawList = ImGui.GetWindowDrawList();
        string? hoveredName = null;
        var skeletonColors =
            _configuration.Visual.Skeleton;
        _armedIk.Clear();
        _checkedSkeletons.Clear();
        _mirrorPartners.Clear();
        foreach (var (id, _, _, _) in _dotCandidates)
        {
            if (id.Bone is not { } fact)
                continue;
            if (_checkedSkeletons.Add(fact.Skeleton))
            {
                foreach (var chain in _ikPort.Chains(fact.Skeleton))
                {
                    if (!chain.Config.Enabled)
                        continue;
                    foreach (var chainBone in chain.Bones)
                        _armedIk.Add((fact.Skeleton, chain.Endpoint.PartialId, chainBone));
                }
            }
            if (!_selection.IsSelected(id))
                continue;
            var appConfig =
                _configuration.Config;
            if (Domain.Posing.BoneSymmetry.EffectiveMode(
                    appConfig.PerBoneSymmetry,
                    appConfig.BoneSymmetryOverrides,
                    appConfig.AutoLinkPairedBones,
                    _editorState.SymmetryMode,
                    fact.CanonicalName) != SymmetryMode.Off
                && Domain.Posing.PoseMath.GetMirrorBoneName(fact.CanonicalName)
                    is { } mirror)
                _mirrorPartners.Add((fact.Skeleton, fact.PartialId, mirror));
            if (_bonePosing.LinkedBonesEnabled)
                foreach (var linked in global::Poser.Domain.Posing
                    .BoneLinkCatalog.GetLinked(fact.CanonicalName))
                    _mirrorPartners.Add((fact.Skeleton, fact.PartialId, linked));
        }
        float circleRadius = skeletonColors.MapDotRadius;
        Span<uint> colors = _dotCandidates.Count <= 512
            ? stackalloc uint[_dotCandidates.Count]
            : new uint[_dotCandidates.Count];
        for (int i = 0; i < _dotCandidates.Count; i++)
        {
            var candidate = _dotCandidates[i];
            bool isSelected = _selection.IsSelected(candidate.Id);
            bool isHovered = i == _hoveredDotIndex;
            var fact = candidate.Id.Bone;
            uint circleColor = isSelected
                ? skeletonColors.ResolveSelectedBoneColor()
                : isHovered
                    ? skeletonColors.ResolveHoveredBoneColor()
                    : fact is { } ikBone && _armedIk.Contains((ikBone.Skeleton, ikBone.PartialId, ikBone.CanonicalName))
                        ? skeletonColors.IkChainColor
                        : fact is { } paired && _mirrorPartners.Contains((paired.Skeleton, paired.PartialId, paired.CanonicalName))
                            ? skeletonColors.MirroredBoneColor
                            : skeletonColors.BoneColor;
            if (!candidate.Matches)
                circleColor = FadeU32(circleColor, FilteredDotOpacity);
            colors[i] = ColorEx.ApplyAlpha(circleColor);
        }
        for (int i = 0; !inspectorMap && i < _dotParents.Count; i++)
        {
            if (_dotParents[i] is not { } parentKey
                || !_dotKeys.TryGetValue(parentKey, out var parentPos))
                continue;
            drawList.AddLine(
                _dotCandidates[i].Pos, parentPos,
                FadeU32(colors[i], 0.55f), 1f * s);
        }
        // A selected or hovered dot must remain visible when two fingers overlap.
        for (int pass = 0; pass < (inspectorMap ? 2 : 1); pass++)
        {
            for (int i = 0; i < _dotCandidates.Count; i++)
            {
                var candidate = _dotCandidates[i];
                bool selected = _selection.IsSelected(candidate.Id);
                bool hovered = i == _hoveredDotIndex;
                if (inspectorMap && (hovered || selected) != (pass == 1)) continue;
                float radius = i >= _firstDetailDot ? circleRadius * (5f / 6f) : circleRadius;
                BoneMapWidgets.Dot(drawList, candidate.Pos, radius * s, colors[i], selected, hovered, inspectorMap);
                if (hovered) hoveredName = candidate.Name;
            }
        }

        if (hoveredName != null)
        {
            HoverHelp.Preview("gbp-dot",
                mouse - new Vector2(4f, 4f),
                mouse + new Vector2(4f, 4f),
                hoveredName);
        }
    }

    private static void DrawPendingFill(Vector2 min, Vector2 size)
    {
        ImGui.GetWindowDrawList().AddRectFilled(
            min,
            min + size,
            ImGui.ColorConvertFloat4ToU32(ColorEx.ApplyAlpha(
                ActiveTheme.SurfaceRaised)),
            ActiveTheme.Radii.Surface * ImGuiHelpers.GlobalScale);
    }

    private IDalamudTextureWrap? GetTexture(string imageName)
    {
        if (_textures.TryGetValue(imageName, out var cached))
            return cached;

        if (_pendingTextures.TryGetValue(imageName, out var pending))
        {
            if (!pending.IsCompleted)
                return null;
            _pendingTextures.Remove(imageName);
            try
            {
                _textures[imageName] = pending.Result;
            }
            catch
            {
                _textures[imageName] = null;
            }
            return _textures[imageName];
        }

        var bytes = GraphicalBoneReader.GetImageBytes(imageName);
        if (bytes == null)
        {
            _textures[imageName] = null;
            return null;
        }

        if (PngSize(bytes) is { } declared)
            _imageSizes[imageName] = declared;
        _pendingTextures[imageName] = _textureProvider.CreateFromImageAsync(bytes);
        return null;
    }

    private static BoneDescriptor? FindBone(SkeletonDescriptor skeleton, string name) =>
        skeleton.Bones.FirstOrDefault(bone => bone.Id.CanonicalName == name);

    private ActorDescriptor? GetSelectedActor()
    {
        if (_targets.PrimaryActor is not { } id)
            return _scene.Snapshot.Actors.FirstOrDefault();
        return _scene.Snapshot.FindActor(id);
    }

    private void PopulateBoneIds(ActorDescriptor actor)
    {
        foreach (var bone in AvailableBones(actor).Values)
        {
            if (bone.IsHidden) continue;
            bool showNsfw = _configuration.Config.Display.ShowNsfwBones;
            if (!showNsfw && Domain.Posing.BoneInfo.BoneInfoService.IsNsfw(bone.Id.CanonicalName))
                continue;
            _dotIds[bone.Id] = SelectionId.ForBone(bone.Id);
        }
    }

    private static string? GetMirrorBoneName(string boneName) =>
        Domain.Posing.PoseMath.GetMirrorBoneName(boneName);

    public void Dispose()
    {
        CloseEditor();
        _presentation.PublishMapHover(this, null);
        _presentation.PublishMapHover(_inspectorHoverOwner, null);
        _presentation.PublishMapHover(_editorHoverOwner, null);
        foreach (var texture in _textures.Values)
        {
            texture?.Dispose();
        }
        _textures.Clear();
        foreach (var pending in _pendingTextures.Values)
            pending.ContinueWith(
                static task =>
                {
                    if (task.IsCompletedSuccessfully)
                        task.Result.Dispose();
                },
                System.Threading.Tasks.TaskScheduler.Default);
        _pendingTextures.Clear();
    }
}
