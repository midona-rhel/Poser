using System;
using Poser.Application.Viewport;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Poser.Application.Scene;
using Poser.Application.Selection;
using Poser.Domain.Identity;
using Poser.Domain.Scene;
using Poser.Domain.Transforms;
using Poser.Application.Posing;
using Poser.UI.Widgets;
using Poser.Domain.Preferences;
using Poser.Documents.Config;
using Poser.Application.Settings;
using static Poser.UI.Widgets.Themes;

namespace Poser.UI;

/// <summary>
/// Overlay window that draws skeleton bones on screen for bone selection.
/// Visual style based on Ktisis - simple dots with lines, hover popup for overlapping bones.
/// </summary>
public partial class SkeletonOverlayWindow : Window, IDisposable
{
    private readonly ICameraProjection _cameraService;
    private readonly CurrentSelection _selection;
    private readonly SceneSession _scene;
    private readonly IViewportReads _viewport;
    private readonly EditorState _editorState;
    private readonly SkeletonOverlayPresentation _presentation;
    private readonly GizmoOverlayWindow _gizmo;
    private readonly Application.Transforms.ValueJournal _values;
    private readonly UserNotices _notices;
    private BendGuide? _bend;
    private sealed record BendDrag(BendGuide Start, Controls.WorldGizmoProjection Projection,
        Vector3 Grab, Matrix4x4 Inverse);
    private BendDrag? _bendDrag;
    private bool _sampling;
    private readonly Controls.ManipulationState _manipulation;
    private readonly Controls.BonePick _bonePick;
    private readonly FrameProfiler _profiler;
    private readonly Application.Posing.IIkConfigurationPort _ikPort;
    private readonly IkCommands _ikCommands;
    private readonly IPoseInteraction _poseInteraction;
    private readonly WorldAdoptionSource _adoption;
    private readonly Application.Scene.SceneGroups _groups;

    // Configuration from settings
    private SkeletonConfiguration Config => _configuration.Visual.Skeleton;

    private float DotRadius => Config.BoneDotRadius;
    private float LineThickness => Config.BoneLineThickness;
    private float LineOpacity => Config.BoneLineOpacity;
    private float LineOpacityWhileUsing => Config.BoneLineOpacityWhileUsing;
    private float OctahedraWidth => Config.OctahedraWidth;

    private uint BoneColor => Config.BoneColor;
    private uint OutlineColor => Config.BoneOutlineColor;

    // While the stored color still equals its fresh-install default, the
    // selected/hovered family follows the live accent (theme + AccentIndex);
    // an explicit ColorWell override pins the stored value instead.
    private uint SelectedBoneColor => Config.ResolveSelectedBoneColor();
    private uint ModifiedBoneColor => Config.ModifiedBoneColor;
    private uint HoveredBoneColor => Config.ResolveHoveredBoneColor();
    private uint IkChainColor => Config.IkChainColor;
    private uint MirroredBoneColor => Config.MirroredBoneColor;

    private bool ShowSkeletonLines => Config.ShowSkeletonLines;
    private bool LineToCircle => Config.SkeletonLineToCircle;
    private bool HideSkeletonWhileDragging =>
        Config.HideSkeletonWhileDragging;
    private bool ShowNsfwBones =>
        _configuration.Config.Display.ShowNsfwBones;

    // Reuse value-type buffers for each frame's projected handles. Mutating
    // passes use spans because foreach over List<T> would change copies.
    private struct BoneDisplayData
    {
        public string Name;
        public SelectionId Id;
        public Vector2 ScreenPos;
        public Vector2? ParentScreenPos;
        public float CameraDistance;
        public bool IsHovered;
        public bool IsSelected;
        public bool IsIkChain;
        public bool IsMirrorPartner;
        /// <summary>The owning actor's dimming multiplier — 1 unless the
        /// inactive-actor fade is on and this actor is not the active one.
        /// Held per handle because the draw passes iterate handles, not
        /// actors.</summary>
        public float Opacity;
    }

    private struct ActorDisplayData
    {
        public string Name;
        public SelectionId Id;
        public Vector2 ScreenPos;
        public float CameraDistance;
        public bool IsHovered;
        public float Opacity;
        /// <summary>The grouped-child rule's middle state: the child's
        /// GROUP is selected as a whole, so the handle draws as only the
        /// inner ring — smaller, present, less important. A child-level
        /// selection puts every sibling back at full size.</summary>
        public bool Reduced;
    }

    /// <summary>One light's handle in the world. Lights carry no skeleton and
    /// no hierarchy, so a light is exactly one dot plus a small mark saying
    /// which way it faces.</summary>
    private struct LightDisplayData
    {
        public string Name;
        public SelectionId Id;
        public PoseTransform Transform;
        public Vector2 ScreenPos;
        public float CameraDistance;
        public bool IsSelected;
        public LightViewportState? Live;
        public bool IsHovered;
        /// <summary>The grouped-child middle state — see
        /// <see cref="ActorDisplayData.Reduced"/>.</summary>
        public bool Reduced;
    }

    /// <summary>One thing the world holds that the scene does not. It carries
    /// no SelectionId because it is not in the scene yet: its click adds it,
    /// and the ordinary handle it then gets is what selects it.</summary>
    private struct AdoptDisplayData
    {
        public string Name;
        public WorldAdoptionKind Kind;
        public int Candidate;
        public Vector2 ScreenPos;
        public float CameraDistance;
        public float Radius;
        public bool IsHovered;
    }

    /// <summary>One group's handle: a single dot at the membership's
    /// centroid, the whole-group grab. Engaged = its head is the active
    /// group, or a member (or a member's bone) is selected; MEMBER handles
    /// hide while their group is not engaged, so a grouped set reads as
    /// one thing until the user steps inside.</summary>
    private struct GroupDisplayData
    {
        public string Name;
        public Guid Id;
        public Vector2 ScreenPos;
        public float CameraDistance;
        public bool IsHovered;
        public bool IsEngaged;
        /// <summary>A child group of the whole-group selection: only its
        /// inner ring, like every other member of that group.</summary>
        public bool Reduced;
    }

    private readonly HashSet<SelectionId> _selectedIds = new();
    private readonly List<BoneDisplayData> _bones = new();
    private readonly List<ActorDisplayData> _actors = new();
    private readonly List<LightDisplayData> _lights = new();
    private readonly List<AdoptDisplayData> _adopts = new();
    private readonly List<GroupDisplayData> _groupDots = new();
    private readonly HashSet<Guid> _engagedGroups = new();
    /// <summary>Per-frame scratch indexed like a skeleton's descriptors,
    /// grown to the largest skeleton seen; and the descriptor index of
    /// every bone id per skeleton, rebuilt only when the snapshot hands
    /// out a new descriptor list.</summary>
    private Vector2[] _screenScratch = Array.Empty<Vector2>();
    private Vector3[] _worldScratch = Array.Empty<Vector3>();
    private bool[] _placedScratch = Array.Empty<bool>();
    /// <summary>Which descriptor indices are selected, built once per
    /// skeleton per frame from the few selected ids — a selection id is a
    /// wide record struct, and building and hashing one per bone per frame
    /// was the overlay's second cost (traced 2026-09-02).</summary>
    private bool[] _selectedScratch = Array.Empty<bool>();
    private sealed class BoneCache(IReadOnlyList<BoneDescriptor> source)
    {
        public readonly IReadOnlyList<BoneDescriptor> Source = source;
        public readonly Dictionary<BoneId, int> Index = new(source.Count);
        public readonly int[] Parents = new int[source.Count];
        public readonly bool[] Visible = new bool[source.Count];
        public Limb[]? LimbMarkers;
        public int? Version;
    }

    private readonly Dictionary<SkeletonId, BoneCache> _boneCaches = [];

    private BoneCache CacheFor(SkeletonDescriptor skeleton)
    {
        var bones = skeleton.Bones;
        if (!_boneCaches.TryGetValue(skeleton.Id, out var cache) || !ReferenceEquals(cache.Source, bones))
        {
            cache = new BoneCache(bones);
            for (int i = 0; i < bones.Count; i++)
                cache.Index[bones[i].Id] = i;
            for (int i = 0; i < bones.Count; i++)
                cache.Parents[i] = bones[i].Parent is { } parent && cache.Index.TryGetValue(parent, out var at) ? at : -1;
            _boneCaches[skeleton.Id] = cache;
        }
        if (cache.Version != _presentation.Version)
        {
            for (int i = 0; i < bones.Count; i++)
                cache.Visible[i] = _presentation.IsVisible(bones[i].Id);
            cache.Version = _presentation.Version;
        }
        return cache;
    }

    private void OnSceneChanged(SceneSnapshot scene)
    {
        foreach (var (id, cache) in _boneCaches)
        {
            var current = scene.FindActor(id.Actor)?.GetSkeleton(id.Slot);
            if (current == null || current.Id != id || !ReferenceEquals(cache.Source, current.Bones))
                _boneCaches.Remove(id);
        }
        _clusterLocked = false;
        _popupOpen = false;
        if (_bonePick.OnlyActor is { } actor && scene.FindActor(actor) == null)
            _bonePick.Cancel();
    }

    private readonly Dalamud.Plugin.Services.ITextureProvider _textures;

    // The dots are CIRCLES baked once — a white disc under a black ring,
    // anti-aliased at 64 px — and drawn as one tinted quad each: the tint
    // colours the disc and leaves the ring black. Two tessellated circles
    // per bone were the overlay's largest cost (0.95 ms a frame on a
    // thousand bones, traced 2026-09-03); a quad is four vertices.
    private const int DotSpriteSize = 64;
    private const float DotSpriteRadius = 26f;
    private Dalamud.Interface.Textures.TextureWraps.IDalamudTextureWrap? _dotPlain;
    private Dalamud.Interface.Textures.TextureWraps.IDalamudTextureWrap? _dotSelected;
    private bool _dotSpritesFailed;

    // A connector is the same idea: a strip baked once, white with a soft
    // band along each edge, drawn as one tinted quad turned along the
    // bone. A path-stroked line call per bone cost 0.25 ms a frame.
    private const int LineSpriteLength = 64;
    private const int LineSpriteHeight = 8;
    private Dalamud.Interface.Textures.TextureWraps.IDalamudTextureWrap? _lineSprite;

    public void Dispose()
    {
        _scene.SceneChanged -= OnSceneChanged;
        EndSession();
        _primitiveOverlays.Clear();
        _drawnColliders.Clear();
        _expiredColliderOverlays.Clear();
        _dotPlain?.Dispose();
        _dotSelected?.Dispose();
        _lineSprite?.Dispose();
        _dotPlain = null;
        _dotSelected = null;
        _lineSprite = null;
    }

    private bool EnsureLineSprite()
    {
        if (_lineSprite != null)
            return true;
        if (_dotSpritesFailed)
            return false;
        try
        {
            int w = LineSpriteLength, h = LineSpriteHeight;
            var pixels = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
            {
                // Full inside, fading over two rows at each edge.
                float edge = MathF.Min(y + 0.5f, h - 0.5f - y);
                byte alpha = (byte)MathF.Round(255f * Math.Clamp(edge / 2f, 0f, 1f));
                for (int x = 0; x < w; x++)
                {
                    int at = (y * w + x) * 4;
                    pixels[at] = 255;
                    pixels[at + 1] = 255;
                    pixels[at + 2] = 255;
                    pixels[at + 3] = alpha;
                }
            }
            _lineSprite = _textures.CreateFromRaw(
                Dalamud.Interface.Textures.RawImageSpecification.Rgba32(w, h),
                pixels,
                "Poser bone line");
            return true;
        }
        catch (Exception ex)
        {
            _dotSpritesFailed = true;
            _log.Warning($"[Overlay] line sprite could not be baked; drawing lines: {ex.Message}");
            return false;
        }
    }

    private bool EnsureDotSprites()
    {
        if (_dotPlain != null && _dotSelected != null)
            return true;
        if (_dotSpritesFailed)
            return false;
        try
        {
            _dotPlain ??= BakeDot(ringWidth: DotSpriteRadius / 4f);
            _dotSelected ??= BakeDot(ringWidth: DotSpriteRadius * 3f / 8f);
            return true;
        }
        catch (Exception ex)
        {
            _dotSpritesFailed = true;
            _log.Warning($"[Overlay] dot sprites could not be baked; drawing polygons: {ex.Message}");
            return false;
        }
    }

    /// <summary>A disc of the sprite radius under a ring of the given width,
    /// both edges anti-aliased over one pixel; white inside, black ring.</summary>
    private Dalamud.Interface.Textures.TextureWraps.IDalamudTextureWrap BakeDot(float ringWidth)
    {
        int size = DotSpriteSize;
        var pixels = new byte[size * size * 4];
        float centre = size / 2f;
        float inner = DotSpriteRadius - ringWidth;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float dx = x + 0.5f - centre;
            float dy = y + 0.5f - centre;
            float d = MathF.Sqrt(dx * dx + dy * dy);
            float outer = Math.Clamp(DotSpriteRadius - d + 0.5f, 0f, 1f);
            float fill = Math.Clamp(inner - d + 0.5f, 0f, 1f);
            byte grey = (byte)MathF.Round(255f * fill);
            int at = (y * size + x) * 4;
            pixels[at] = grey;
            pixels[at + 1] = grey;
            pixels[at + 2] = grey;
            pixels[at + 3] = (byte)MathF.Round(255f * outer);
        }
        return _textures.CreateFromRaw(
            Dalamud.Interface.Textures.RawImageSpecification.Rgba32(size, size),
            pixels,
            "Poser bone dot");
    }
    /// <summary>Brio's popup: the cluster FROZEN at the press or the
    /// wheel notch that opened it, so its order and its entries never
    /// change while it is open — the reference's stability. Its rect is
    /// what the last paint covered.</summary>
    private readonly List<BoneDisplayData> _popupItems = new();
    private readonly List<string> _popupLabels = new();
    private bool _popupOpen;
    private Vector2 _popupAnchor;
    /// <summary>Ktisis' dot radius: the hit box is at least this dot.</summary>
    private const float ReferenceDotRadius = 7f;

    // Hover list state (Ktisis-style). The frozen candidates outlive the
    // frame that found them, so this list is NOT one of the per-frame
    // buffers: it is rewritten only when the candidate set changes, and an
    // EMPTY list is what 'no cluster' means. Its labels are cached with it,
    // because the popup wants them as a list and rebuilding one per frame
    // would put back the allocation the buffers just removed.
    private readonly List<BoneDisplayData> _hoveredBones = new();
    private readonly List<string> _hoverLabels = new();
    private int _hoverIndex;
    /// <summary>Once the wheel turns, the cluster LOCKS: its members stay
    /// until the pointer leaves every one of them, so dots that breathe
    /// in and out of the hit box cannot shuffle the list under the wheel.
    /// The list's width is measured when it appears and held until it
    /// goes, for the same reason.</summary>
    private bool _clusterLocked;
    private float? _listWidth;
    private float _popupWidth;
    private SelectionId? _pressedWorldTarget;
    private WorldAdoptionCandidate? _pressedAdoptTarget;
    private PendingAdoption? _pendingAdoption;
    private Guid? _pressedGroupTarget;
    private const string HoverListOwnerId = "##skeleton-overlay-bones";

    // Check the candidate again on the next frame before adopting it.
    private readonly record struct PendingAdoption(
        WorldAdoptionCandidate Candidate,
        Vector2 ReleasePoint);

    private readonly global::Poser.Application.Settings.ConfigurationService _configuration;

    public SkeletonOverlayWindow(
        global::Poser.Application.Settings.ConfigurationService configuration,
        IPoseInteraction poseInteraction,
        SceneSession scene,
        IViewportReads viewport,
        ICameraProjection cameraService,
        EditorState editorState,
        SkeletonOverlayPresentation presentation,
        GizmoOverlayWindow gizmo,
        Application.Transforms.ValueJournal values,
        UserNotices notices,
        Application.Posing.IIkConfigurationPort ikPort,
        IkCommands ikCommands,
        WorldAdoptionSource adoption,
        Application.Scene.SceneGroups groups,
        Dalamud.Plugin.Services.IPluginLog log,
        Dalamud.Plugin.Services.ITextureProvider textures,
        Controls.ManipulationState manipulation,
        Controls.BonePick bonePick,
        FrameProfiler profiler)
        : base("##poser_skeleton_overlay",
            ImGuiWindowFlags.NoBackground |
            ImGuiWindowFlags.NoDecoration |
            ImGuiWindowFlags.NoInputs |
            ImGuiWindowFlags.NoMove |
            ImGuiWindowFlags.NoScrollbar |
            ImGuiWindowFlags.NoScrollWithMouse |
            ImGuiWindowFlags.NoCollapse |
            ImGuiWindowFlags.NoSavedSettings |
            ImGuiWindowFlags.NoBringToFrontOnFocus)
    {
        _configuration = configuration;
        _scene = scene;
        scene.SceneChanged += OnSceneChanged;
        _selection = scene.Selection;
        _viewport = viewport;
        _cameraService = cameraService;
        _editorState = editorState;
        _presentation = presentation;
        _gizmo = gizmo;
        _values = values;
        _notices = notices;
        _ikPort = ikPort;
        _ikCommands = ikCommands;
        _poseInteraction = poseInteraction;
        _adoption = adoption;
        _groups = groups;
        _log = log;
        _textures = textures;
        _manipulation = manipulation;
        _bonePick = bonePick;
        _profiler = profiler;

        RespectCloseHotkey = false;
    }

    private readonly Dalamud.Plugin.Services.IPluginLog _log;

    public override void PreDraw()
    {
        base.PreDraw();
        ImGuiHelpers.SetNextWindowPosRelativeMainViewport(Vector2.Zero, ImGuiCond.Always);
        var io = ImGui.GetIO();
        Size = io.DisplaySize;
        SizeCondition = ImGuiCond.Always;
    }

    /// <summary>Shows opted-in bones. Selected bones and their linked, mirrored
    /// or IK partners can remain visible when this is off. Entity handles
    /// have separate visibility settings.</summary>
    public bool UserVisible { get; set; }

    /// <summary>How many bones the last frame collected — the bridge's
    /// check that a perf capture drew what it meant to.</summary>
    public int LastBoneCount { get; private set; }

    private bool AnySelectionAnchor()
    {
        foreach (var id in _selection.Selected)
            if (id.Kind is SceneEntityKind.Bone
                // A gaze point belongs to an actor: keep that actor's skeleton
                // anchored so aiming the gaze never blanks the dots under it.
                or SceneEntityKind.GazeTarget
                // A selected light anchors the overlay for the same reason an
                // actor does: its handle is the edit's on-screen anchor.
                or SceneEntityKind.Light)
                return true;
            else if (id.Kind == SceneEntityKind.Actor
                && !Config.HideSkeletonOnActorSelection)
                return true;
        return false;
    }

    public override void Draw()
    {
        // This surface reads the finalize hook's bone snapshot; asking for
        // it is what keeps the hook walking while the overlay shows.
        _viewport.RequestBoneSnapshot();
        using var profile = _profiler.Scope("Window · Bone overlay");
        try
        {
            DrawCore();
        }
        catch (Exception ex)
        {
            _log.Error($"[Overlay] draw failed: {ex}");
            throw;
        }
    }

    internal void PumpInteraction(bool hidden)
    {
        _bonePick.Pump(IsOpen && !hidden);
        if (_presentation.PlantPreview is { } preview &&
            (hidden || !IsOpen || _bonePick.Active || _selection.Primary?.Bone != preview ||
             _selection.Selected.Count != 1 || ImGui.IsKeyPressed(ImGuiKey.Escape) || ImGui.IsMouseClicked(ImGuiMouseButton.Right)))
            _presentation.PlantPreview = null;
        if (_presentation.PlantPreview == null && (_sampling || _placing != null)) StopPreview();
        else if (_placing is { } plant &&
                 plant.Update(!ImGui.IsMouseDown(ImGuiMouseButton.Left) && !ImGui.IsMouseReleased(ImGuiMouseButton.Left)) is { } result)
        {
            _placing = null;
            _notices.Report(result, "Plant", refusal: true);
            StopPreview();
        }
        if (_bendDrag is { } drag)
        {
            bool cancel = hidden || !IsOpen || !_presentation.ShowLimbHandles
                || _selection.Primary?.Bone != drag.Start.Endpoint || ImGui.IsKeyPressed(ImGuiKey.Escape);
            if (cancel || !ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                if (cancel) SetSwivel(drag.Start.Endpoint, drag.Start.Swivel);
                _values.Seal();
                _bendDrag = null;
            }
            else
            {
                _manipulation.HoldDrag();
                if (drag.Projection.RayPlane(ImGui.GetMousePos(), drag.Projection.Pivot,
                    drag.Projection.ViewDirection) is { } hit)
                {
                    var offset = Vector3.TransformNormal(hit - drag.Grab, drag.Inverse);
                    SetSwivel(drag.Start.Endpoint, drag.Start.Angle(drag.Start.Offset + offset));
                }
            }
        }
        if (!_bonePick.Active)
            _pressedWorldTarget = null;
    }

    internal void EndSession()
    {
        StopPreview();
        _bend = null;
        _bendDrag = null;
        _presentation.ShowLimbHandles = false;
        _boneCaches.Clear();
        _bonePick.Cancel();
        _pressedWorldTarget = null;
        _pressedGroupTarget = null;
        _pressedAdoptTarget = null;
        _pendingAdoption = null;
        _popupOpen = _clusterLocked = false;
    }

    private void DrawCore()
    {
        var drawList = ImGui.GetBackgroundDrawList();
        var viewportPos = ImGui.GetMainViewport().Pos;
        var io = ImGui.GetIO();
        var mousePos = io.MousePos;
        bool picking = _bonePick.Active;
        bool brio = !picking && Config.BonePickBehavior == BonePickBehavior.Brio;
        if (picking)
        {
            _popupOpen = false;
            _pressedAdoptTarget = null;
            _pressedGroupTarget = null;
            _pendingAdoption = null;
        }
        // BOTH halves of "a window swallows the clicks it receives"
        // (#79): the Interactive registry knows Poser's own surfaces, and
        // the ImGui hover test knows every real window — each catches
        // interfaces the other cannot see.
        bool pointerBlocked = Interactive.PointerOccluded(
            InteractionOwner.World,
            mousePos)
            || ImGui.IsWindowHovered(
                ImGuiHoveredFlags.AnyWindow |
                ImGuiHoveredFlags.AllowWhenBlockedByPopup |
                ImGuiHoveredFlags.AllowWhenBlockedByActiveItem)
            || _manipulation.PointerOwned
            || _manipulation.ShellDragHeld;

        // Ahead of the Alt gate: the listing's cadence and the select that
        // finishes an adoption are bookkeeping, and holding Alt is a request
        // to see the world, not to suspend the scene.
        _adoption.Tick();

        // Holding Alt temporarily hides the skeleton dots for an unobstructed
        // view; the window stays open and interaction resumes on release.
        if (io.KeyAlt)
        {
            if (picking)
                UpdateBonePick(null, pointerBlocked: true);
            _pressedAdoptTarget = null;
            _pressedGroupTarget = null;
            return;
        }

        if (_presentation.PlantPreview is { } endpoint)
        {
            if (!pointerBlocked)
            {
                io.WantCaptureMouse = true;
                ImGui.SetNextFrameWantCaptureMouse(true);
                if (_placing is { } plant)
                    SlidePlant(drawList, viewportPos, mousePos - viewportPos, plant);
                else DrawPlantPreview(drawList, viewportPos, mousePos - viewportPos, endpoint);
            }
            return;
        }

        // The master switch controls bones. Entity handles use their own
        // visibility settings; the bone picker also reveals filtered bones.
        bool drawArmature =
            (UserVisible && _presentation.AnyVisible) || AnySelectionAnchor()
            || picking || _presentation.MapHoveredBone != null;
        // Published for the gizmo's armature-visibility gate: the master
        // toggle alone — the per-skeleton half is the presentation's
        // AnyVisibleFor, asked at the gizmo, so a hidden actor beside a
        // visible one still loses its gizmo. The selection-anchor dot
        // never counts as bones being shown.
        _presentation.ArmatureShown = UserVisible;

        var selectedIds = _selectedIds;
        selectedIds.Clear();
        foreach (var id in _selection.Selected)
            selectedIds.Add(id);
        var bones = _bones;
        var actors = _actors;
        var lights = _lights;
        var adopts = _adopts;
        bones.Clear();
        actors.Clear();
        lights.Clear();
        adopts.Clear();
        var cameraPosition = _cameraService.GetCameraPosition();
        DrawColliders(viewportPos, cameraPosition, actors);

        // Which groups are ENGAGED this frame decides which member handles
        // exist at all, so it resolves before any collection loop runs.
        // THE RULE (2026-08-31, depth 2026-09-02): children hidden while
        // their group is unengaged; only the inner ring while the GROUP is
        // the selection; full size while a DIRECT CHILD is the selection.
        // A whole-group selection engages that group and its parent only —
        // never the nested groups whose members ride along in the
        // selection — so grandchildren stay behind their own group's dot.
        var wholeGroup = _groups.ActiveSelection(_selection.Selected)?.Id;
        _engagedGroups.Clear();
        foreach (var group in _groups.All)
        {
            bool engaged;
            if (wholeGroup is { } selectedGroup)
                engaged = group.Id == selectedGroup
                    || group.Children.Contains(selectedGroup);
            else
            {
                engaged = false;
                foreach (var id in _selection.Selected)
                {
                    if (engaged)
                        break;
                    engaged = group.Members.Contains(id)
                        || (id.Bone is { } engagedBone && group.Members.Contains(
                            SelectionId.ForActor(engagedBone.Skeleton.Actor)));
                }
            }
            if (engaged)
                _engagedGroups.Add(group.Id);
        }
        var groupDots = _groupDots;
        groupDots.Clear();
        foreach (var group in _groups.All)
        {
            // Filter before drawing and picking, just like individual entity handles.
            if (!_presentation.IsHandleShown(group.Id))
                continue;
            // A nested group's dot hides behind its parent like any
            // member does, unless it is engaged itself.
            if (group.ParentId is { } parentId
                && !_engagedGroups.Contains(parentId)
                && !_engagedGroups.Contains(group.Id))
                continue;
            var memberSum = Vector3.Zero;
            int placed = 0;
            foreach (var member in group.Members)
                if (MemberWorldPosition(member) is { } memberAt)
                {
                    memberSum += memberAt;
                    placed++;
                }
            if (placed == 0)
                continue;
            var centroid = memberSum / placed;
            if (!_cameraService.WorldToScreen(centroid, out var groupScreen))
                continue;
            groupDots.Add(new GroupDisplayData
            {
                Name = group.Name,
                Id = group.Id,
                ScreenPos = viewportPos + groupScreen,
                CameraDistance = Vector3.Distance(cameraPosition, centroid),
                IsEngaged = _engagedGroups.Contains(group.Id),
                Reduced = group.ParentId is { } parentGroup
                    && parentGroup == wholeGroup,
            });
        }

        // Adoption handles: everything the world holds that the scene does
        // not. They sit UNDER the scene's own handles, in paint and in
        // pointer priority alike — what the scene already holds is what a
        // click over both is more likely to mean.
        var candidates = _adoption.Candidates;
        for (int i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            if (!_cameraService.WorldToScreen(candidate.Position, out var screen))
                continue;
            adopts.Add(new AdoptDisplayData
            {
                Name = candidate.Name,
                Kind = candidate.Kind,
                Candidate = i,
                ScreenPos = viewportPos + screen,
                CameraDistance = Vector3.Distance(
                    cameraPosition, candidate.Position),
                Radius = AdoptRadius(candidate.DistanceFromCamera),
            });
        }

        // Lights are otherwise invisible in the world: without a handle there
        // is no way to select or even find one from the viewport.
        foreach (var light in _scene.Snapshot.Lights)
        {
            var lightSelectionId = SelectionId.ForLight(light.Id);
            if (!_presentation.IsHandleShown(lightSelectionId)
                || HiddenByGroup(lightSelectionId))
                continue;
            if (_viewport.GetLightTransform(light.Id) is not { } lightTransform ||
                !_cameraService.WorldToScreen(lightTransform.Position, out var lightScreen))
                continue;
            bool lightSelected = selectedIds.Contains(lightSelectionId);
            var display = _viewport.GetLight(light.Id);
            lights.Add(new LightDisplayData
            {
                Name = light.Name,
                Id = lightSelectionId,
                Transform = lightTransform,
                ScreenPos = viewportPos + lightScreen,
                CameraDistance = Vector3.Distance(
                    cameraPosition, lightTransform.Position),
                IsSelected = lightSelected,
                Live = display,
                Reduced = wholeGroup is not null
                    && _groups.GroupOf(lightSelectionId) is { } lightGroup
                    && lightGroup.Id == wholeGroup,
            });
        }

        // A prop's handle is the one viewport route to SELECTING it — the
        // model itself takes no clicks — so props draw whenever the scene
        // holds them, the light rule. The actor-dot pipeline serves the
        // handle unchanged: a named dot that selects its SelectionId.
        foreach (var prop in _scene.Snapshot.Props)
        {
            var propSelectionId = SelectionId.ForProp(prop.Id);
            if (!_presentation.IsHandleShown(propSelectionId)
                || HiddenByGroup(propSelectionId))
                continue;
            if (_viewport.GetPropTransform(prop.Id) is not { } propTransform ||
                !_cameraService.WorldToScreen(
                    propTransform.Position, out var propScreen))
                continue;
            actors.Add(new ActorDisplayData
            {
                Name = prop.Name,
                Id = propSelectionId,
                ScreenPos = viewportPos + propScreen,
                CameraDistance = Vector3.Distance(
                    cameraPosition, propTransform.Position),
                // A prop belongs to no actor, so the actor fade has nothing to
                // say about it.
                Opacity = 1f,
                Reduced = wholeGroup is not null
                    && _groups.GroupOf(propSelectionId) is { } propGroup
                    && propGroup.Id == wholeGroup,
            });
        }

        // A world object's handle is likewise the one viewport route to
        // selecting it — the model takes no clicks — so it rides the same
        // named-dot pipeline as a prop.
        foreach (var worldObject in _scene.Snapshot.WorldObjects)
        {
            var worldSelectionId = SelectionId.ForWorldObject(worldObject.Id);
            if (!_presentation.IsHandleShown(worldSelectionId)
                || HiddenByGroup(worldSelectionId))
                continue;
            if (_viewport.GetWorldObjectTransform(worldObject.Id)
                    is not { } worldTransform ||
                !_cameraService.WorldToScreen(
                    worldTransform.Position, out var worldScreen))
                continue;
            actors.Add(new ActorDisplayData
            {
                Name = worldObject.Name,
                Id = worldSelectionId,
                ScreenPos = viewportPos + worldScreen,
                CameraDistance = Vector3.Distance(
                    cameraPosition, worldTransform.Position),
                Opacity = 1f,
                Reduced = wholeGroup is not null
                    && _groups.GroupOf(worldSelectionId) is { } worldGroup
                    && worldGroup.Id == wholeGroup,
            });
        }

        // The dimming verdict is one question per frame — which lineage is
        // active — and one lookup per actor, so it is resolved before the two
        // actor passes rather than inside either.
        var activeLineage = ResolveActiveLineage();

        // Actor origin handles draw for EVERY actor, armature or not — the
        // sidebar's manip toggle is their one gate (user 2026-08-12): the
        // handle is how an actor is picked from the viewport at all.
        foreach (var actor in _scene.Snapshot.Actors)
        {
            var actorSelectionId = SelectionId.ForActor(actor.Id);
            if (_presentation.IsHandleShown(actorSelectionId) &&
                !HiddenByGroup(actorSelectionId) &&
                _viewport.GetActorTransform(actor.Id) is { } actorTransform &&
                _cameraService.WorldToScreen(actorTransform.Position, out var actorScreen))
            {
                actors.Add(new ActorDisplayData
                {
                    // Nickname / anonymous-mask aware, like every surface. The
                    // raw object-index suffix is stripped first so the mask and
                    // nickname lookups see the same name the shell shows.
                    Name = ActorNames.Display(_configuration, actor),
                    Id = actorSelectionId,
                    ScreenPos = viewportPos + actorScreen,
                    CameraDistance = Vector3.Distance(cameraPosition, actorTransform.Position),
                    Opacity = ActorOpacity(actor.Id, activeLineage),
                    Reduced = wholeGroup is not null
                        && _groups.GroupOf(actorSelectionId) is { } actorGroup
                        && actorGroup.Id == wholeGroup,
                });
            }
        }

        // Collect all bones that project to screen successfully — snapshot
        // descriptors give identity/hierarchy, the viewport projection gives
        // model-space facts, and the camera service projects to screen.
        BoneId? hoveredLimb = null;
        float closestLimb = float.MaxValue;
        bool markLimbs = _presentation.ShowLimbHandles && !picking;
        var onlyActor = Config.OnlyActiveActorBones || markLimbs ? SelectionActorLineage() : null;
        var markerActor = markLimbs ? onlyActor : null;
        Span<bool> markerOnly = stackalloc bool[Domain.Posing.IkChains.SupportedEndpoints.Count];
        bool hasProjection = _cameraService.TryGetProjection(out var projection);
        if (drawArmature || markerActor.HasValue)
        foreach (var actor in _scene.Snapshot.Actors)
        {
            // Bones of the active actor only: the one actor the selection
            // belongs to. Several actors selected is not bone work.
            if (Config.OnlyActiveActorBones && !picking
                && onlyActor != actor.Id.LogicalId
                && _presentation.MapHoveredBone?.Skeleton.Actor != actor.Id)
                continue;
            // A pick limited to one actor shows that actor alone.
            if (picking
                && _bonePick.OnlyActor is { } pickActor
                && pickActor != actor.Id)
                continue;
            var actorSelectionId = SelectionId.ForActor(actor.Id);
            float armatureOpacity = ActorOpacity(actor.Id, activeLineage);

            // The overlay projects every present slot skeleton; each slot has
            // its own model matrix (a weapon's draw object moves with the
            // hand, not the actor origin).
            foreach (var slotSkeleton in actor.Skeletons)
            {
            bool markSlot = markerActor == actor.Id.LogicalId && slotSkeleton.Id.Slot == PoseSlot.Character;
            if (!drawArmature && !markSlot) continue;
            var descriptors = slotSkeleton.Bones;
            if (descriptors.Count == 0)
                continue;

            // The skeleton-matrix query refreshes/registers skeleton caches
            // inside the runtime boundary.
            if (_viewport.GetSkeletonModelMatrix(descriptors[0].Id) is not { } modelMatrix)
                continue;

            var armedIkBones = CollectArmedIkBones(slotSkeleton.Id);
            bool showNsfw = ShowNsfwBones;
            var cache = CacheFor(slotSkeleton);
            var index = cache.Index;
            var parents = cache.Parents;
            var visibleMask = cache.Visible;
            int count = descriptors.Count;
            EnsureScratch(count);
            var selectedMask = _selectedScratch;
            Array.Clear(selectedMask, 0, count);
            foreach (var id in _selection.Selected)
                if (id.Kind == SceneEntityKind.Bone
                    && id.Bone is { } selectedBone
                    && selectedBone.Skeleton.Equals(slotSkeleton.Id)
                    && index.TryGetValue(selectedBone, out int at))
                    selectedMask[at] = true;

            // The anchor rule extends to IMPLICATED bones: partners the
            // selection's symmetry or link will also move, and armed IK
            // chain members, collect even while the armature is hidden
            // or filtered — marking can only tint a collected bone.
            var symmetryConfig = _configuration.Config;
            HashSet<string>? implicated =
                armedIkBones != null ? new(armedIkBones) : null;
            for (int b = 0; b < count; b++)
            {
                if (!selectedMask[b])
                    continue;
                var bone = descriptors[b];
                var canonical = bone.Id.CanonicalName;
                if (Domain.Posing.BoneSymmetry.EffectiveMode(
                        symmetryConfig.PerBoneSymmetry,
                        symmetryConfig.BoneSymmetryOverrides,
                        symmetryConfig.AutoLinkPairedBones,
                        _editorState.SymmetryMode,
                        canonical) != SymmetryMode.Off
                    && Domain.Posing.PoseMath.GetMirrorBoneName(canonical)
                        is { } mirror)
                    (implicated ??= new()).Add(mirror);
                if (_poseInteraction.LinkedBonesEnabled || symmetryConfig.AutoLinkPairedBones)
                    foreach (var linked in global::Poser.Domain.Posing
                        .BoneLinkCatalog.GetLinked(canonical))
                        (implicated ??= new()).Add(linked);
            }

            // One live skeleton per slot, then every bone straight from
            // its cached transform — the references' walk, not a registry
            // resolve per bone. Positions land in scratch arrays indexed
            // like the descriptors; the parent is an index lookup.
            var screen = _screenScratch;
            var world = _worldScratch;
            var placed = _placedScratch;
            Array.Clear(placed, 0, count);
            for (int b = 0; b < count; b++)
            {
                var bone = descriptors[b];
                // Opted-in bones draw while the master switch is on; a
                // SELECTED bone draws regardless — the anchor rule, which is
                // what stops the switch stranding an edit with no on-screen
                // handle.
                bool shown = picking
                    || (UserVisible && visibleMask[b])
                    || _presentation.MapHoveredBone == bone.Id;
                if (bone.IsHidden
                    || (!shown
                        && !selectedMask[b]
                        && implicated?.Contains(bone.Id.CanonicalName)
                            != true))
                    continue;
                if (!showNsfw && Domain.Posing.BoneInfo.BoneInfoService.IsNsfw(bone.Id.CanonicalName))
                    continue;
                placed[b] = true;
            }
            // Include the markers in the normal pose read, then remove any extra bones
            // before building the list used for picking and skeleton lines.
            ReadOnlySpan<Limb> markers = markSlot ? cache.LimbMarkers ??= IkCommands.LimbMarkers(descriptors) : [];
            for (int i = 0; i < markers.Length; i++)
            {
                markerOnly[i] = !placed[markers[i].End];
                placed[markers[i].End] = true;
            }
            _viewport.ReadBonePositions(slotSkeleton.Id, descriptors, placed.AsSpan(0, count), world.AsSpan(0, count));
            for (int b = 0; b < count; b++)
            {
                if (!placed[b]) continue;
                placed[b] = false;
                var worldPos = Vector3.Transform(world[b], modelMatrix);
                // The projection refuses what lies behind the camera.
                if (hasProjection
                    ? !projection.Project(worldPos, out var screenPos)
                    : !_cameraService.WorldToScreen(worldPos, out screenPos))
                    continue;
                screen[b] = viewportPos + screenPos;
                world[b] = worldPos;
                placed[b] = true;
            }
            for (int i = 0; i < markers.Length; i++)
            {
                int b = markers[i].End;
                if (!placed[b]) continue;
                var id = descriptors[b].Id;
                float radius = _gizmo.LimbHandleRadius;
                float distance = Vector2.Distance(screen[b], mousePos);
                bool hovered = !pointerBlocked && !_popupOpen && distance <= radius && distance < closestLimb;
                if (hovered)
                {
                    closestLimb = distance;
                    hoveredLimb = id;
                }
                DrawLimbHandle(drawList, id, screen[b], radius, selectedMask[b], hovered);
                if (selectedMask[b] && _selection.Primary?.Bone == id &&
                    DrawBendGuide(drawList, markers[i], descriptors, modelMatrix, world[b], radius,
                        !pointerBlocked && !_popupOpen))
                {
                    pointerBlocked = true;
                    hoveredLimb = null;
                }
                if (markerOnly[i]) placed[b] = false;
            }
            for (int b = 0; b < count; b++)
            {
                if (!placed[b])
                    continue;
                var bone = descriptors[b];
                Vector2? parentScreenPos = null;
                int parentAt = parents[b];
                if (parentAt >= 0 && placed[parentAt])
                    parentScreenPos = screen[parentAt];
                var selectionId = SelectionId.ForBone(bone.Id);
                bones.Add(new BoneDisplayData
                {
                    Name = bone.DisplayName,
                    Id = selectionId,
                    ScreenPos = screen[b],
                    ParentScreenPos = parentScreenPos,
                    CameraDistance = Vector3.Distance(cameraPosition, world[b]),
                    IsSelected = selectedMask[b],
                    IsIkChain = armedIkBones?.Contains(bone.Id.CanonicalName) == true,
                    Opacity = armatureOpacity,
                });
            }
            }
        }
        if (hoveredLimb is { } limb)
        {
            pointerBlocked = true;
            io.WantCaptureMouse = true;
            ImGui.SetNextFrameWantCaptureMouse(true);
            _manipulation.HoldPointer();
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !Interactive.Blocked)
            {
                bool additive = io.KeyShift || (!brio && io.KeyCtrl);
                SelectNow(SelectionId.ForBone(limb), additive);
                if (!additive && _ikPort.Get(TransformTargetId.ForBone(limb)) is { Enabled: true })
                    _gizmo.GrabLimb();
            }
        }
        LastBoneCount = bones.Count;
        MarkMirrorPartners(bones, _editorState.SymmetryMode);
        // Eyes and ears that move together by default are partners too.
        if (_poseInteraction.LinkedBonesEnabled
            || _configuration.Config.AutoLinkPairedBones)
            MarkLinkPartners(bones);

        // No armature filter here anymore: every entry above was already
        // gated by its sidebar manip toggle at collection, and a masked
        // handle was never collected — so nothing hidden is interactive.

        var actorRadius = 8f * ImGuiHelpers.GlobalScale;
        foreach (ref var actor in CollectionsMarshal.AsSpan(actors))
            actor.IsHovered = !pointerBlocked
                && !picking
                && IsHoveringDot(actor.ScreenPos, actorRadius);
        foreach (ref var light in CollectionsMarshal.AsSpan(lights))
            light.IsHovered = !pointerBlocked
                && !picking
                && IsHoveringDot(light.ScreenPos, actorRadius);
        foreach (ref var adopt in CollectionsMarshal.AsSpan(adopts))
            adopt.IsHovered = !pointerBlocked
                && !picking
                && IsHoveringDot(adopt.ScreenPos, adopt.Radius);
        // Handles are NORMALIZED (2026-08-31): every kind, the group
        // dot included, wears the actor handle's exact size and look.
        float groupRadius = actorRadius;
        foreach (ref var groupDot in CollectionsMarshal.AsSpan(groupDots))
            groupDot.IsHovered = !pointerBlocked
                && !picking
                && IsHoveringDot(groupDot.ScreenPos, groupRadius);

        // The overlap popup suppresses bone hover and world selection until it closes.
        bool dotsSuppressed = _popupOpen;
        if (pointerBlocked || dotsSuppressed)
        {
            foreach (ref var bone in CollectionsMarshal.AsSpan(bones))
                bone.IsHovered = false;
            _pressedWorldTarget = null;
        }
        else
        {
            UpdateHoverState(bones, mousePos);
        }

        CommitPendingAdoption();

        // Only-selected keeps every IMPLICATED bone too: symmetry and
        // link partners and armed IK chains still move with the
        // selection, so they stay visible (ruled 2026-09-01).
        if (Config.ShowSelectedBonesOnly)
            bones.RemoveAll(bone =>
                !bone.IsHovered && !IsPriorityBone(bone) && bone.Id.Bone != _presentation.MapHoveredBone);

        // Draw skeleton
        // A HELD drag, world gizmo or inspector ball: hovering a handle
        // is not a manipulation and hides nothing.
        var isGizmoActive = _manipulation.DragHeld
            || _manipulation.ShellDragHeld;
        var lineOpacity = isGizmoActive ? LineOpacityWhileUsing : LineOpacity;
        // Brio's HideSkeletonWhenGizmoActive: the armature goes away for the
        // length of a drag rather than fading. Hover and press were resolved
        // above and stay resolved — the gizmo owns the pointer while it is
        // engaged anyway, so this is a paint decision only.
        bool paintArmature = !(isGizmoActive && HideSkeletonWhileDragging);

        // Under everything the scene owns; see the collection comment.
        DrawAdoptionHandles(drawList, adopts);

        if (paintArmature)
        switch (Config.SkeletonViewMode)
        {
            case SkeletonViewMode.Default:
                // Octahedra/Joints have no connector lines to suppress: their
                // bodies ARE the bones.
                if (ShowSkeletonLines)
                    DrawLines(drawList, bones, lineOpacity);
                DrawDots(drawList, bones);
                break;
            case SkeletonViewMode.Octahedra:
                DrawOctahedra(drawList, bones, lineOpacity);
                DrawDots(drawList, bones);
                break;
            case SkeletonViewMode.Joints:
                DrawJoints(drawList, bones);
                break;
        }

        // A map hover is an exact cross-surface locator, even on an otherwise hidden bone.
        if (paintArmature && _presentation.MapHoveredBone is { } mapBone)
            foreach (var bone in bones)
                if (bone.Id.Bone == mapBone)
                {
                    drawList.AddCircle(bone.ScreenPos, (DotRadius + 4f) * ImGuiHelpers.GlobalScale,
                        HoveredBoneColor, 24, 2f * ImGuiHelpers.GlobalScale);
                    break;
                }

        // Brio-style model-transform point at each actor origin. This is the
        // world-space route back from bone posing to whole-actor selection.
        foreach (var actor in actors)
        {
            bool selected = _selection.IsSelected(actor.Id);
            uint color = selected ? SelectedBoneColor : BoneColor;
            if (actor.Opacity < 1f)
                color = SetAlpha(color, GetAlpha(color) * actor.Opacity);
            float radius = selected || actor.IsHovered ? actorRadius + 2f : actorRadius;
            if (actor.Reduced)
            {
                // Group-as-whole selected: the child is only its inner
                // ring — smaller, with the highlight centred on it.
                drawList.AddCircleFilled(
                    actor.ScreenPos, radius * 0.45f, color, 16);
                drawList.AddCircle(actor.ScreenPos, radius * 0.45f,
                    OutlineColor, 16, 1f * ImGuiHelpers.GlobalScale);
                continue;
            }
            drawList.AddCircleFilled(actor.ScreenPos, radius, color, 20);
            drawList.AddCircle(actor.ScreenPos, radius, OutlineColor, 20, 2f * ImGuiHelpers.GlobalScale);
            drawList.AddCircle(actor.ScreenPos, radius * 0.45f, OutlineColor, 16, 1f * ImGuiHelpers.GlobalScale);
        }

        // The group's handle at the membership's centroid: one grab for
        // the whole set, drawn as a NORMAL handle — the standard fill,
        // rim ring, inner ring at actor size. Engaged wears the accent.
        foreach (var dot in groupDots)
        {
            uint groupColor = dot.IsEngaged ? SelectedBoneColor : BoneColor;
            float dotRadius = dot.IsEngaged || dot.IsHovered
                ? groupRadius + 2f
                : groupRadius;
            if (dot.Reduced)
            {
                drawList.AddCircleFilled(
                    dot.ScreenPos, dotRadius * 0.45f, groupColor, 16);
                drawList.AddCircle(dot.ScreenPos, dotRadius * 0.45f,
                    OutlineColor, 16, 1f * ImGuiHelpers.GlobalScale);
                continue;
            }
            drawList.AddCircleFilled(dot.ScreenPos, dotRadius, groupColor, 20);
            drawList.AddCircle(dot.ScreenPos, dotRadius, OutlineColor, 20,
                2f * ImGuiHelpers.GlobalScale);
            drawList.AddCircle(dot.ScreenPos, dotRadius * 0.45f, OutlineColor,
                16, 1f * ImGuiHelpers.GlobalScale);
        }

        DrawLights(drawList, viewportPos, lights, actorRadius);

        int hoveredActorIndex = NearestHovered(actors);
        int hoveredLightIndex = NearestHovered(lights);
        int hoveredGroupIndex = NearestHoveredGroup(groupDots);
        bool hasHoveredActor = hoveredActorIndex >= 0;
        bool hasHoveredLight = hoveredLightIndex >= 0;
        bool hasHoveredGroup = hoveredGroupIndex >= 0;
        // An adoption handle answers only where no scene handle does.
        int hoveredAdoptIndex = hasHoveredActor || hasHoveredLight
            || hasHoveredGroup
            ? -1
            : NearestHovered(adopts);
        bool hasHoveredAdopt = hoveredAdoptIndex >= 0;
        // The world entity under the pointer wears the game's own mark, and
        // stops wearing it the moment the pointer leaves. Ktisis' rule, driven
        // from the same place: the hover is resolved once per frame and the
        // NULL case is stated on every frame it does not resolve
        // (SceneDraw.cs:84-87) — that null is what makes leaving clear it.
        var hoveredCandidates = _adoption.Candidates;
        int hoveredCandidateIndex = hasHoveredAdopt && !pointerBlocked
            ? adopts[hoveredAdoptIndex].Candidate
            : -1;
        _adoption.SetHovered(
            hoveredCandidateIndex >= 0 &&
            hoveredCandidateIndex < hoveredCandidates.Count
                ? hoveredCandidates[hoveredCandidateIndex]
                : null);
        if (hasHoveredAdopt && !pointerBlocked)
        {
            var adopt = adopts[hoveredAdoptIndex];
            var overlayMouse = ImGui.GetMousePos();
            // A hovered handle says its NAME and nothing else (user, round 4).
            // What kind of thing it is, the handle's own shape and colour
            // already say; a type suffix is the overlay describing itself
            // where the pointer asked what it was on.
            HoverHelp.Preview("sow-adopt",
                overlayMouse - new Vector2(4f, 4f),
                overlayMouse + new Vector2(4f, 4f),
                adopt.Name,
                animated: false);
        }
        if (hasHoveredLight && !pointerBlocked)
        {
            var overlayMouse = ImGui.GetMousePos();
            HoverHelp.Preview("sow-light",
                overlayMouse - new Vector2(4f, 4f), overlayMouse + new Vector2(4f, 4f),
                lights[hoveredLightIndex].Name, animated: false);
        }
        else if (hasHoveredGroup && !pointerBlocked)
        {
            var overlayMouse = ImGui.GetMousePos();
            HoverHelp.Preview("sow-group",
                overlayMouse - new Vector2(4f, 4f),
                overlayMouse + new Vector2(4f, 4f),
                groupDots[hoveredGroupIndex].Name, animated: false);
        }
        else if (hasHoveredActor && !pointerBlocked)
        {
            var hoveredActor = actors[hoveredActorIndex];
            var overlayMouse = ImGui.GetMousePos();
            HoverHelp.Preview("sow-actor",
                overlayMouse - new Vector2(4f, 4f), overlayMouse + new Vector2(4f, 4f),
                hoveredActor.Name,
                animated: false);
        }

        // The candidates, in skeleton order as both references keep them;
        // the highlight index survives a changing cluster (Ktisis).
        UpdateHoveredBones(bones);
        bool hasWorldBone = AnyHovered(bones);
        // A pick always cycles the highlight without selecting. Outside a pick,
        // Ktisis moves the highlight and nothing
        // else (SelectableGui.DrawSelectList). Brio: over a cluster the
        // notch opens the popup on the frozen cluster and selects its
        // first entry; over one dot it selects that dot
        // (PosingOverlayWindow.HandleInput).
        if (hasWorldBone && !_popupOpen && io.MouseWheel != 0f)
        {
            _clusterLocked = true;
            if (!brio)
                _hoverIndex = CycleHoverIndex(
                    _hoverIndex, _hoveredBones.Count, io.MouseWheel);
            else
            {
                if (_hoveredBones.Count > 1)
                    OpenPopup(mousePos);
                SelectNow(_hoveredBones[0].Id, io.KeyShift);
            }
            io.WantCaptureMouse = true;
            ImGui.SetNextFrameWantCaptureMouse(true);
        }
        // A light handle sits in front of everything else it overlaps: it is
        // the only route to a light from the viewport, and a bone dot behind it
        // is still reachable from the sidebar.
        // The group dot outranks the member dots it may overlap — but
        // lights stay in front of everything, the standing rule.
        var worldTarget = hasHoveredLight
            ? lights[hoveredLightIndex].Id
            : hasHoveredGroup
                ? (SelectionId?)null
                : hasHoveredActor
                    ? actors[hoveredActorIndex].Id
                    : hasWorldBone && _hoveredBones.Count > 0
                        ? _hoveredBones[brio ? 0 : _hoverIndex].Id
                        : (SelectionId?)null;
        // Dalamud routes every click ImGui has not claimed BEFORE the press
        // to the game — an unclaimed pointer means the press never reaches
        // ImGui at all (no IsMouseClicked, ever). Claiming on hover is what
        // makes a world dot clickable in the first place: the gizmo
        // overlay's exact contract, held through the press so the release
        // edge arrives too.
        var adoptTarget = hasHoveredAdopt
            ? candidates[adopts[hoveredAdoptIndex].Candidate]
            : (WorldAdoptionCandidate?)null;
        if ((picking && !pointerBlocked) || worldTarget != null || _pressedWorldTarget != null
            || adoptTarget != null || _pressedAdoptTarget != null
            || hasHoveredGroup || _pressedGroupTarget != null)
        {
            io.WantCaptureMouse = true;
            ImGui.SetNextFrameWantCaptureMouse(true);
        }

        if (picking)
            UpdateBonePick(worldTarget, pointerBlocked);
        else
        {
            bool blocked = pointerBlocked || dotsSuppressed;
            UpdateWorldPress(worldTarget, blocked);
            UpdateGroupPress(hasHoveredGroup && !hasHoveredLight ? groupDots[hoveredGroupIndex].Id : null, blocked);
            UpdateAdoptPress(worldTarget == null ? adoptTarget : null, blocked);
        }
        DrawHoverList(mousePos, brio);
    }

    // ── inactive-actor dimming (Ktisis SceneDraw.GetOpacityMultiplier) ────

    /// <summary>
    /// The lineage the overlay treats as active this frame, or null when the
    /// fade is off or nothing qualifies. Ktisis' <c>ActiveState</c> reads as
    /// written: Target asks the game, Selection asks the app, and Both accepts
    /// either — so Both resolves the target FIRST and falls back to the
    /// selection, which is the only reading under which "both" can name one
    /// actor.
    /// </summary>
    private Guid? ResolveActiveLineage()
    {
        if (!Config.DimInactiveActors)
            return null;
        var source = Config.ActiveActorSource;
        if (source is ActiveActorSource.Target or ActiveActorSource.Both
            && _actors_GPoseTargetLineage() is { } targetLineage)
            return targetLineage;
        if (source is ActiveActorSource.Selection or ActiveActorSource.Both)
            return SelectedActorLineage();
        return null;
    }

    /// <summary>The GAME's target as a stable lineage, or null when there is
    /// none or it has no binding.</summary>
    private Guid? _actors_GPoseTargetLineage() =>
        _viewport.GameTarget?.LogicalId;

    /// <summary>The actor the current selection belongs to — a selected bone
    /// names its actor exactly as a selected actor does, so posing one actor
    /// keeps that actor lit.</summary>
    private Guid? SelectedActorLineage()
    {
        foreach (var id in _selection.Selected)
        {
            if (id.Bone is { } bone)
                return bone.Skeleton.Actor.LogicalId;
            if (id.Actor is { } actor
                && id.Kind is SceneEntityKind.Actor or SceneEntityKind.GazeTarget)
                return actor.LogicalId;
        }
        return null;
    }

    /// <summary>The single actor the selection belongs to — bones, actor,
    /// gaze — or null when it belongs to none or to more than one.</summary>
    private Guid? SelectionActorLineage()
    {
        Guid? found = null;
        foreach (var id in _selection.Selected)
        {
            Guid lineage;
            if (id.Bone is { } bone)
                lineage = bone.Skeleton.Actor.LogicalId;
            else if (id.Actor is { } actor
                     && id.Kind is SceneEntityKind.Actor or SceneEntityKind.GazeTarget)
                lineage = actor.LogicalId;
            else
                continue;
            if (found is { } other && other != lineage)
                return null;
            found = lineage;
        }
        return found;
    }

    private float ActorOpacity(ActorId actor, Guid? activeLineage) =>
        activeLineage is not { } active || actor.LogicalId == active
            ? 1f
            : Config.InactiveActorOpacity;

    private const int HoverPadding = 6;

    /// <summary>Index of the hovered handle NEAREST the camera, or -1.
    /// Ties keep the earlier entry, as the ordered query this replaces
    /// did.</summary>
    private static int NearestHovered(List<ActorDisplayData> actors)
    {
        int best = -1;
        float bestDistance = 0f;
        for (int i = 0; i < actors.Count; i++)
        {
            var actor = actors[i];
            if (!actor.IsHovered)
                continue;
            if (best < 0 || actor.CameraDistance < bestDistance)
            {
                best = i;
                bestDistance = actor.CameraDistance;
            }
        }
        return best;
    }

    private static int NearestHovered(List<LightDisplayData> lights)
    {
        int best = -1;
        float bestDistance = 0f;
        for (int i = 0; i < lights.Count; i++)
        {
            var light = lights[i];
            if (!light.IsHovered)
                continue;
            if (best < 0 || light.CameraDistance < bestDistance)
            {
                best = i;
                bestDistance = light.CameraDistance;
            }
        }
        return best;
    }

    private static int NearestHovered(List<AdoptDisplayData> adopts)
    {
        int best = -1;
        float bestDistance = 0f;
        for (int i = 0; i < adopts.Count; i++)
        {
            var adopt = adopts[i];
            if (!adopt.IsHovered)
                continue;
            if (best < 0 || adopt.CameraDistance < bestDistance)
            {
                best = i;
                bestDistance = adopt.CameraDistance;
            }
        }
        return best;
    }

    private static bool AnyHovered(List<BoneDisplayData> bones)
    {
        for (int i = 0; i < bones.Count; i++)
            if (bones[i].IsHovered)
                return true;
        return false;
    }

    /// <summary>Tests each projected dot, plus bone bodies in octahedra mode.</summary>
    private void UpdateHoverState(List<BoneDisplayData> bones, Vector2 mousePos)
    {
        // The hit box is at least the reference dot plus its padding,
        // whatever size the dot is drawn at.
        var radius = MathF.Max(DotRadius, ReferenceDotRadius) * ImGuiHelpers.GlobalScale;
        var isOctahedraMode = Config.SkeletonViewMode == SkeletonViewMode.Octahedra;
        // The pointer and the window rect once, then plain arithmetic per
        // bone: the rect test was an interop call per bone per frame.
        float reach = radius + HoverPadding;
        var clipMin = ImGui.GetWindowPos();
        var clipMax = clipMin + ImGui.GetWindowSize();
        bool pointerInWindow = mousePos.X >= clipMin.X && mousePos.X <= clipMax.X
            && mousePos.Y >= clipMin.Y && mousePos.Y <= clipMax.Y;

        foreach (ref var bone in CollectionsMarshal.AsSpan(bones))
        {
            var hoveredByDot = pointerInWindow
                && MathF.Abs(mousePos.X - bone.ScreenPos.X) <= reach
                && MathF.Abs(mousePos.Y - bone.ScreenPos.Y) <= reach;

            if (isOctahedraMode && bone.ParentScreenPos != null && !hoveredByDot)
            {
                bone.IsHovered = IsPointInOctahedra(mousePos, bone.ParentScreenPos.Value, bone.ScreenPos);
            }
            else
            {
                bone.IsHovered = hoveredByDot;
            }
        }
    }

    private static bool IsHoveringDot(Vector2 pos, float radius)
    {
        return ImGui.IsMouseHoveringRect(
            new Vector2(pos.X - radius - HoverPadding, pos.Y - radius - HoverPadding),
            new Vector2(pos.X + radius + HoverPadding, pos.Y + radius + HoverPadding)
        );
    }

    private bool IsPointInOctahedra(Vector2 point, Vector2 start, Vector2 end)
    {
        var direction = end - start;
        var length = direction.Length();
        if (length < 1f) return false;

        var mid = (start + end) / 2;
        var perpendicular = Vector2.Normalize(new Vector2(-direction.Y, direction.X));
        var width = OctahedraWidth * ImGuiHelpers.GlobalScale;

        var left = mid + perpendicular * width;
        var right = mid - perpendicular * width;

        return PointInTriangle(point, start, left, end) || PointInTriangle(point, start, right, end);
    }

    private static bool PointInTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
    {
        var v0 = c - a;
        var v1 = b - a;
        var v2 = p - a;

        var dot00 = Vector2.Dot(v0, v0);
        var dot01 = Vector2.Dot(v0, v1);
        var dot02 = Vector2.Dot(v0, v2);
        var dot11 = Vector2.Dot(v1, v1);
        var dot12 = Vector2.Dot(v1, v2);

        var denom = dot00 * dot11 - dot01 * dot01;
        if (Math.Abs(denom) < 0.0001f) return false;

        var invDenom = 1f / denom;
        var u = (dot11 * dot02 - dot01 * dot12) * invDenom;
        var v = (dot00 * dot12 - dot01 * dot02) * invDenom;

        return u >= 0 && v >= 0 && u + v <= 1;
    }

    /// <summary>The hovered dots in skeleton order, as both references
    /// list them — never re-sorted, so a breathing actor cannot shuffle
    /// the list. The highlight index is Ktisis' ScrollIndex: it survives
    /// a changing cluster and only falls to zero when it runs past the
    /// end. A LOCKED cluster keeps its members while the pointer is still
    /// over any of them.</summary>
    private void UpdateHoveredBones(List<BoneDisplayData> bones)
    {
        if (_clusterLocked && _hoveredBones.Count > 0)
        {
            bool stillOver = false;
            for (int i = 0; !stillOver && i < bones.Count; i++)
                if (bones[i].IsHovered)
                    for (int j = 0; !stillOver && j < _hoveredBones.Count; j++)
                        stillOver = _hoveredBones[j].Id.Equals(bones[i].Id);
            if (stillOver)
                return;
            _clusterLocked = false;
        }
        _hoveredBones.Clear();
        _hoverLabels.Clear();
        for (int i = 0; i < bones.Count; i++)
        {
            if (!bones[i].IsHovered)
                continue;
            _hoveredBones.Add(bones[i]);
            _hoverLabels.Add(bones[i].Name);
        }
        if (_hoveredBones.Count == 0)
            _listWidth = null;
        if (_hoverIndex >= _hoveredBones.Count || _hoverIndex < 0)
            _hoverIndex = 0;
    }

    /// <summary>Whether this dot wears the hover colour: under Ktisis the
    /// one the list highlights, under Brio every hovered one.</summary>
    private bool HoverLit(in BoneDisplayData bone)
    {
        if (!bone.IsHovered || _hoveredBones.Count == 0)
            return false;
        if (!_bonePick.Active && Config.BonePickBehavior == BonePickBehavior.Brio)
            return true;
        return _hoveredBones[_hoverIndex].Id.Equals(bone.Id);
    }

    /// <summary>
    /// Ktisis' <c>ScrollIndex</c> step, exactly: the wheel notch is
    /// SUBTRACTED, so pushing the wheel away walks toward the front of the
    /// list, and an index that leaves either end lands on the opposite one
    /// rather than being clamped — a cluster of two is two entries the wheel
    /// alternates between, in both directions.
    ///
    /// <para>Ktisis' own wrap is a single test per side, so a burst that
    /// overshoots by more than one lands on the far end rather than walking
    /// modulo the count. That is reproduced, not corrected: the list is a
    /// handful of dots and "wheel hard, land at the end" is the behaviour a
    /// Ktisis user's hand already has.</para>
    ///
    /// <para>BOTH pick behaviours share this step, because the references
    /// agree on it: Brio's popup walks the same direction and wraps by the
    /// same single test per side
    /// (<c>PosingOverlayWindow.DrawPopup:428-442</c>). What they disagree
    /// about is what a notch COSTS, which is decided at the call site.</para>
    /// </summary>
    internal static int CycleHoverIndex(int index, int count, float wheel)
    {
        if (count <= 0)
            return 0;
        int next = index - (int)wheel;
        if (next >= count)
            return 0;
        if (next < 0)
            return count - 1;
        return next;
    }

    /// <summary>Overlay picking: a release over a bone hands it to the
    /// picker (Ctrl keeps a multi-pick going); a release over nothing, a
    /// right-click or Escape ends the pick. Nothing is selected.</summary>
    private void UpdateBonePick(SelectionId? target, bool pointerBlocked)
    {
        if (ImGui.IsKeyPressed(ImGuiKey.Escape)
            || ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            _bonePick.Cancel();
            _pressedWorldTarget = null;
            return;
        }
        if (pointerBlocked)
        {
            _pressedWorldTarget = null;
            return;
        }
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            _pressedWorldTarget = target;
        if (!ImGui.IsMouseReleased(ImGuiMouseButton.Left))
            return;
        if (_pressedWorldTarget is { } pressed
            && target is { } released
            && pressed.Equals(released)
            && released.Bone is { } bone)
            _bonePick.Take(bone, ImGui.GetIO().KeyCtrl);
        else if (_pressedWorldTarget == null && target == null)
            _bonePick.Cancel();
        _pressedWorldTarget = null;
    }

    private void UpdateGroupPress(Guid? target, bool pointerBlocked)
    {
        if (pointerBlocked || _manipulation.PointerOwned)
        {
            _pressedGroupTarget = null;
            return;
        }
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            _pressedGroupTarget = target;
        if (!ImGui.IsMouseReleased(ImGuiMouseButton.Left))
            return;
        if (_pressedGroupTarget is { } pressed
            && target is { } released
            && pressed == released
            && !Interactive.PointerOccluded(
                InteractionOwner.World, ImGui.GetMousePos())
            && _groups.Find(released) is { } group
            && new List<SelectionId>(_groups.Descendants(group)) is { Count: > 0 } everything)
        {
            _selection.Select(everything[0]);
            for (int i = 1; i < everything.Count; i++)
                _selection.Add(everything[i]);
            _groups.ActiveGroupId = group.Id;
        }
        _pressedGroupTarget = null;
    }

    /// <summary>Whether this member's handle hides behind its group — in a
    /// group, and the group not engaged this frame.</summary>
    private bool HiddenByGroup(SelectionId id) =>
        _groups.GroupOf(id) is { } group
        && !_engagedGroups.Contains(group.Id);

    /// <summary>A member's world position for the centroid, by kind; null
    /// for kinds without one here (a camera, an overlay).</summary>
    private Vector3? MemberWorldPosition(SelectionId id)
    {
        if (id is { Kind: SceneEntityKind.Actor, Actor: { } actor })
            return _viewport.GetActorTransform(actor) is { } actorAt
                ? actorAt.Position : null;
        if (id is { Kind: SceneEntityKind.Prop, Prop: { } prop })
            return _viewport.GetPropTransform(prop) is { } propAt
                ? propAt.Position : null;
        if (id is { Kind: SceneEntityKind.Light, Light: { } light })
            return _viewport.GetLightTransform(light) is { } lightAt
                ? lightAt.Position : null;
        if (id is { Kind: SceneEntityKind.WorldObject,
                WorldObject: { } worldObject })
            return _viewport.GetWorldObjectTransform(worldObject) is { } at
                ? at.Position : null;
        return null;
    }

    /// <summary>Index of the hovered group dot nearest the camera, or -1 —
    /// the NearestHovered rule for the group list.</summary>
    private static int NearestHoveredGroup(List<GroupDisplayData> groups)
    {
        int best = -1;
        float bestDistance = float.MaxValue;
        for (int i = 0; i < groups.Count; i++)
        {
            if (!groups[i].IsHovered
                || groups[i].CameraDistance >= bestDistance)
                continue;
            best = i;
            bestDistance = groups[i].CameraDistance;
        }
        return best;
    }

    private void UpdateWorldPress(
        SelectionId? target,
        bool pointerBlocked)
    {
        if (pointerBlocked || _manipulation.PointerOwned)
            return;
        // The PRESS selects, as both references do — nothing waits for the
        // release. Ktisis: Ctrl toggles and the highlighted entry is taken.
        // Poser also accepts Shift for bone selection in that mode, matching
        // the graphical bone controls and the overlap popup.
        // Brio: Shift toggles, the first hovered is taken, and a cluster
        // also opens the popup on it, frozen.
        if (!ImGui.IsMouseClicked(ImGuiMouseButton.Left) || target is not { } pressed)
            return;
        bool brioPress = Config.BonePickBehavior == BonePickBehavior.Brio;
        var io = ImGui.GetIO();
        bool additive = brioPress ? io.KeyShift : io.KeyCtrl || (pressed.Bone != null && io.KeyShift);
        SelectNow(pressed, additive);
        if (brioPress && pressed.Bone != null && _hoveredBones.Count > 1)
            OpenPopup(ImGui.GetMousePos());
    }

    // ── adoption handles ─────────────────────────────────────────────────
    // Ktisis' world overlay, in Poser's chrome: a hollow polygon for every
    // world thing the scene has not taken, one shape per class (SceneDraw.cs
    // draws a pentagon for an actor and a triangle for a light), shrinking
    // with distance and culled past the listing's range. Hollow and dim is the
    // whole visual argument — the scene's own handles are filled and accented,
    // so "not yours yet" reads before any tooltip does.

    /// <summary>Handle radius near the camera, before UI scale. It shrinks to
    /// AdoptFarScale at the listing range.</summary>
    private const float AdoptNearRadius = 7f;
    private const float AdoptFarScale = 0.6f;

    private static float AdoptRadius(float distanceFromPlayer)
    {
        float t = Math.Clamp(
            distanceFromPlayer / WorldAdoptionSource.RangeYalms, 0f, 1f);
        return AdoptNearRadius
            * float.Lerp(1f, AdoptFarScale, t)
            * ImGuiHelpers.GlobalScale;
    }

    /// <summary>Sides of the polygon that says which class a handle stands
    /// for: a CIRCLE for an actor (ruled 2026-09-01), three for a light,
    /// four for a map object (Ktisis' shapes, SceneDraw.cs), five for a
    /// world effect — four classes, four shapes.</summary>
    private static int AdoptSides(WorldAdoptionKind kind) => kind switch
    {
        WorldAdoptionKind.Light => 3,
        WorldAdoptionKind.WorldObject => 4,
        WorldAdoptionKind.Effect => 5,
        // Zero segments is ImGui's auto-tessellated round circle.
        _ => 0,
    };

    private void DrawAdoptionHandles(
        ImDrawListPtr drawList, List<AdoptDisplayData> adopts)
    {
        if (adopts.Count == 0)
            return;
        var theme = ActiveTheme;
        uint resting = ImGui.ColorConvertFloat4ToU32(theme.TextDim);
        uint engaged = ImGui.ColorConvertFloat4ToU32(theme.Accent);

        foreach (var adopt in adopts)
        {
            int sides = AdoptSides(adopt.Kind);
            float radius = adopt.IsHovered
                ? adopt.Radius + 2f * ImGuiHelpers.GlobalScale
                : adopt.Radius;
            uint stroke = adopt.IsHovered ? engaged : resting;
            // The fill is a hint of one, so the shape reads against a bright
            // background without ever looking like a scene handle.
            uint fill = SetAlpha(stroke, adopt.IsHovered ? 0.45f : 0.15f);

            drawList.AddCircleFilled(adopt.ScreenPos, radius, fill, sides);
            drawList.AddCircle(
                adopt.ScreenPos, radius + 1f * ImGuiHelpers.GlobalScale,
                OutlineColor, sides, 1f * ImGuiHelpers.GlobalScale);
            drawList.AddCircle(
                adopt.ScreenPos, radius, stroke, sides,
                (adopt.IsHovered ? 2f : 1.5f) * ImGuiHelpers.GlobalScale);
        }
    }

    /// <summary>Press and release on the same candidate queues adoption; dragging away cancels.</summary>
    private void UpdateAdoptPress(
        WorldAdoptionCandidate? target,
        bool pointerBlocked)
    {
        if (pointerBlocked || _manipulation.PointerOwned)
        {
            _pressedAdoptTarget = null;
            return;
        }

        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            _pressedAdoptTarget = target;

        if (!ImGui.IsMouseReleased(ImGuiMouseButton.Left))
            return;
        if (_pressedAdoptTarget is { } pressed
            && target is { } released
            && SameCandidate(pressed, released))
        {
            _pendingAdoption = new PendingAdoption(
                released, ImGui.GetMousePos());
        }
        _pressedAdoptTarget = null;
    }

    /// <summary>Rechecks the queued candidate and interface coverage before adoption.</summary>
    private void CommitPendingAdoption()
    {
        if (_pendingAdoption is not { } pending)
            return;
        _pendingAdoption = null;
        bool stillListed = false;
        var candidates = _adoption.Candidates;
        for (int i = 0; !stillListed && i < candidates.Count; i++)
            stillListed = SameCandidate(candidates[i], pending.Candidate);
        bool releaseOccluded = Interactive.PointerOccluded(
            InteractionOwner.World, pending.ReleasePoint);
        _log.Debug(
            $"[Overlay] adopt {pending.Candidate.Kind} "
            + $"'{pending.Candidate.Name}' listed={stillListed} "
            + $"occluded={releaseOccluded}");
        if (!stillListed || releaseOccluded)
            return;
        _adoption.Adopt(pending.Candidate);
    }

    /// <summary>Identity of an adoption row: the listing key alone. Position
    /// and distance drift between passes and say nothing about which thing
    /// this is.</summary>
    private static bool SameCandidate(
        in WorldAdoptionCandidate left, in WorldAdoptionCandidate right) =>
        left.Id == right.Id;

    /// <summary>The hover list, per reference, in the standard's own
    /// surface. Ktisis: it rides 20 px right of the pointer whenever a dot
    /// is hovered, one entry or many, the highlight is the persistent
    /// index and the click takes it. Brio: a preview at (+15, +10) that
    /// shows what is hovered and marks what is selected, taking no input;
    /// the popup, once open, replaces it. Both sit above the gizmo.</summary>
    private void DrawHoverList(Vector2 mousePos, bool brio)
    {
        if (_popupOpen)
        {
            DrawPopup();
            return;
        }
        if (_hoveredBones.Count == 0)
            return;
        float s = ImGuiHelpers.GlobalScale;
        float gap = ActiveTheme.Floating.AnchorGap;
        int marked = -1;
        if (brio)
            for (int i = 0; i < _hoveredBones.Count; i++)
                if (_selection.IsSelected(_hoveredBones[i].Id))
                    marked = i;
        var anchor = brio
            ? mousePos + new Vector2(MathF.Max(0f, 15f - gap), 10f) * s
            : mousePos + new Vector2(MathF.Max(0f, 20f - gap), 0f) * s;
        _listWidth ??= FloatingSurface.HoverListWidth(_hoverLabels);
        FloatingSurface.HoverList(
            HoverListOwnerId,
            anchor,
            _hoverLabels,
            brio ? marked : _hoverIndex,
            InteractionLayer.OverlaySurface,
            onTop: true,
            width: _listWidth);
    }

    private void OpenPopup(Vector2 at)
    {
        _popupItems.Clear();
        _popupLabels.Clear();
        for (int i = 0; i < _hoveredBones.Count; i++)
        {
            _popupItems.Add(_hoveredBones[i]);
            _popupLabels.Add(_hoverLabels[i]);
        }
        _popupAnchor = at;
        _popupWidth = FloatingSurface.HoverListWidth(_popupLabels);
        _popupOpen = true;
        _clusterLocked = false;
    }

    /// <summary>Brio's popup (PosingOverlayWindow.DrawPopup): the frozen
    /// cluster at the point it opened. A click on an entry selects it and
    /// closes; a click anywhere else closes; Escape closes. The wheel
    /// steps from the entry that is selected NOW — down the list on a
    /// pull, up on a push, wrapping — and selects what it lands on. Ctrl
    /// or Shift keep the selection additive.</summary>
    private void DrawPopup()
    {
        var io = ImGui.GetIO();
        if (_popupItems.Count == 0 || ImGui.IsKeyPressed(ImGuiKey.Escape))
        {
            _popupOpen = false;
            return;
        }
        int selectedIndex = -1;
        for (int i = 0; i < _popupItems.Count; i++)
            if (_selection.IsSelected(_popupItems[i].Id))
                selectedIndex = i;
        bool multi = io.KeyCtrl || io.KeyShift;
        int clicked = FloatingSurface.HoverList(
            HoverListOwnerId,
            _popupAnchor,
            _popupLabels,
            selectedIndex,
            InteractionLayer.OverlaySurface,
            onTop: true,
            width: _popupWidth);
        if (clicked >= 0 && clicked < _popupItems.Count)
        {
            SelectNow(_popupItems[clicked].Id, multi);
            _popupOpen = false;
            return;
        }
        bool inside = Interactive.TryGetOwnerBounds(
                HoverListOwnerId, out var listMin, out var listMax)
            && io.MousePos.X >= listMin.X && io.MousePos.X < listMax.X
            && io.MousePos.Y >= listMin.Y && io.MousePos.Y < listMax.Y;
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !inside)
        {
            _popupOpen = false;
            return;
        }
        if (io.MouseWheel != 0f)
        {
            if (io.MouseWheel < 0f)
            {
                selectedIndex++;
                if (selectedIndex >= _popupItems.Count)
                    selectedIndex = 0;
            }
            else
            {
                selectedIndex--;
                if (selectedIndex < 0)
                    selectedIndex = _popupItems.Count - 1;
            }
            SelectNow(_popupItems[selectedIndex].Id, multi);
            io.WantCaptureMouse = true;
            ImGui.SetNextFrameWantCaptureMouse(true);
        }
    }

    /// <summary>Selection, now: the press or the wheel decided.</summary>
    private void SelectNow(SelectionId id, bool additive)
    {
        if (additive)
            _selection.Toggle(id);
        else
            _selection.Select(id);
    }

    private float _plantHeight;
    private PlantDrag? _placing;
    private Vector2 _plantPixel;

    internal void StartPlant(BoneId endpoint)
    {
        StopPreview();
        _plantHeight = _ikCommands.PlantHeight(endpoint);
        _presentation.PlantPreview = endpoint;
    }

    private void StopPreview()
    {
        _presentation.PlantPreview = null;
        if (_placing is { } plant) _notices.Report(plant.Cancel(), "Plant", refusal: true);
        _placing = null;
        if (_sampling) _cameraService.SampleSurface(null);
        _sampling = false;
    }

    private void SlidePlant(ImDrawListPtr draw, Vector2 viewportPos, Vector2 pixel, PlantDrag plant)
    {
        if (plant.Contact is { } point && _cameraService.WorldToScreen(point, out var center))
            draw.AddCircleFilled(center + viewportPos, 2 * ImGuiHelpers.GlobalScale, ImGui.ColorConvertFloat4ToU32(ActiveTheme.Accent));
        if (pixel == _plantPixel || !ImGui.IsMouseDown(ImGuiMouseButton.Left) && !ImGui.IsMouseReleased(ImGuiMouseButton.Left))
            return;
        if (!_cameraService.TryGetProjection(out var view) || !Matrix4x4.Invert(view.ViewProjection, out var inverse)) return;
        var ndc = new Vector2(pixel.X / view.Center.X - 1, 1 - pixel.Y / view.Center.Y);
        if (ScreenProjection.Ray(inverse, ndc, _cameraService.GetCameraPosition()) is not { } ray) return;
        _plantPixel = pixel;
        plant.Move(ray.Origin, ray.Direction);
    }

    private void DrawPlantPreview(ImDrawListPtr draw, Vector2 viewportPos, Vector2 pixel, BoneId endpoint)
    {
        if (_scene.Snapshot.FindActor(endpoint.Skeleton.Actor) is not { } actor) return;
        foreach (var skeleton in actor.Skeletons)
        {
            if (skeleton.Id != endpoint.Skeleton) continue;
            var cache = CacheFor(skeleton);
            foreach (var limb in cache.LimbMarkers ??= IkCommands.LimbMarkers(skeleton.Bones))
            {
                if (skeleton.Bones[limb.End].Id != endpoint) continue;
                if (_viewport.GetSkeletonModelMatrix(endpoint) is not { } model ||
                    !Matrix4x4.Invert(model, out var inverse) ||
                    _viewport.GetBoneModelTransform(skeleton.Bones[limb.Root].Id) is not { } root ||
                    _viewport.GetBoneModelTransform(skeleton.Bones[limb.Bend].Id) is not { } joint ||
                    _viewport.GetBoneModelTransform(endpoint) is not { } tip) return;
                _sampling = true;
                if (_cameraService.SampleSurface(pixel) is not { } hit) return;
                var target = hit.PlantTarget(root.Position, joint.Position, tip.Position, inverse, _plantHeight);
                if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !Interactive.Blocked)
                {
                    if (target == null)
                    {
                        _notices.Report(Domain.Outcome.Fail("Choose a point within reach."), "Plant", refusal: true);
                        return;
                    }
                    _plantPixel = pixel;
                    _placing = _ikCommands.BeginPlant(endpoint, _cameraService.GetCameraPosition(), hit, target.Value);
                    if (_placing == null)
                    {
                        _notices.Report(Domain.Outcome.Fail("Select a hand or foot with Two Joint."), "Plant", refusal: true);
                        StopPreview();
                        return;
                    }
                    _cameraService.SampleSurface(null);
                    _sampling = false;
                    return;
                }
                var color = target != null ? ActiveTheme.Accent : ActiveTheme.Warning;
                var normal = hit.Normal;
                var tangent = Vector3.Normalize(Vector3.Cross(normal,
                    MathF.Abs(normal.Y) < .9f ? Vector3.UnitY : Vector3.UnitX));
                float radius = hit.UnitsPerPixel * _gizmo.LimbHandleRadius * 2;
                DrawWorldCircle(draw, viewportPos, hit.Point, tangent, Vector3.Cross(normal, tangent),
                    radius, 2 * ImGuiHelpers.GlobalScale, color);
                if (_cameraService.WorldToScreen(hit.Point, out var center))
                    draw.AddCircleFilled(center + viewportPos, 2 * ImGuiHelpers.GlobalScale, ImGui.ColorConvertFloat4ToU32(color));
                return;
            }
        }
    }

    private void SetSwivel(BoneId endpoint, float angle)
    {
        var target = TransformTargetId.ForBone(endpoint);
        if (_ikPort.Get(target) is { Enabled: true } config)
            _notices.Report(_ikPort.Adjust(target, config with { SwivelDegrees = angle }), "Swivel");
    }

    private bool DrawBendGuide(ImDrawListPtr draw, Limb limb, IReadOnlyList<BoneDescriptor> bones,
        Matrix4x4 model, Vector3 tip, float radius, bool canGrab)
    {
        var id = bones[limb.End].Id;
        if (_ikPort.Get(TransformTargetId.ForBone(id)) is not { Enabled: true,
                Solver: Domain.Posing.IkSolver.TwoJoint } config
            || _viewport.GetBoneModelTransform(bones[limb.Root].Id) is not { } root
            || _viewport.GetBoneModelTransform(bones[limb.Bend].Id) is not { } joint
            || !Matrix4x4.Invert(model, out var inverse)) return false;
        _bend = BendGuide.Fit(id, root.Position, joint.Position, Vector3.Transform(tip, inverse),
            Vector3.Transform(config.HingeAxis, joint.Rotation), config.SwivelDegrees, _bend);
        if (_bend is not { } guide) return false;
        var point = Vector3.Transform(joint.Position + guide.Offset, model);
        if (!_cameraService.TryGetProjection(out var view) || !view.Project(point, out var center)
            || !view.Project(Vector3.Transform(joint.Position, model), out var origin)) return false;
        center += ImGui.GetMainViewport().Pos;
        origin += ImGui.GetMainViewport().Pos;
        var mouse = ImGui.GetMousePos();
        bool hover = canGrab && Vector2.Distance(center, mouse) <= radius;
        uint tint = hover || _bendDrag != null ? HoveredBoneColor : SelectedBoneColor;
        draw.AddLine(origin, center, tint, ImGuiHelpers.GlobalScale);
        draw.AddCircleFilled(center, radius, OutlineColor, 4);
        draw.AddCircle(center, radius, tint, 4, 2 * ImGuiHelpers.GlobalScale);
        if (!hover && _bendDrag == null) return false;
        ImGui.GetIO().WantCaptureMouse = true;
        ImGui.SetNextFrameWantCaptureMouse(true);
        _manipulation.HoldPointer();
        if (hover && ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !Interactive.Blocked
            && Controls.WorldGizmoProjection.Create(_cameraService, ImGui.GetIO().DisplaySize, point, radius) is { } projection
            && projection.RayPlane(mouse, point, projection.ViewDirection) is { } grab)
        {
            _values.Seal();
            _bendDrag = new(guide, projection, grab, inverse);
        }
        return true;
    }

    private void DrawLimbHandle(ImDrawListPtr draw, BoneId bone, Vector2 center, float radius,
        bool selected, bool hovered)
    {
        var limb = Domain.Posing.IkChains.ForEndpoint(bone.CanonicalName)!;
        float scale = ImGuiHelpers.GlobalScale;
        uint color = hovered ? HoveredBoneColor : SelectedBoneColor;
        var extent = new Vector2(radius);
        float side = bone.CanonicalName.EndsWith("_l", StringComparison.Ordinal) ? -1 : 1;
        var edge = center + new Vector2(side * radius, 0);
        var tip = edge + new Vector2(side * radius * .55f, 0);
        void Outline(uint tint, float width)
        {
            if (limb.IsArm) draw.AddCircle(center, radius, tint, 24, width);
            else draw.AddRect(center - extent, center + extent, tint, radius * .35f, ImDrawFlags.None, width);
            draw.AddLine(edge, tip, tint, width);
        }
        Outline(OutlineColor, 4 * scale);
        Outline(color, 2 * scale);
        if (selected || hovered) draw.AddCircleFilled(center, radius * .5f, color);
    }

    private void EnsureScratch(int count)
    {
        if (_screenScratch.Length >= count)
            return;
        int size = Math.Max(count, _screenScratch.Length * 2);
        _screenScratch = new Vector2[size];
        _worldScratch = new Vector3[size];
        _placedScratch = new bool[size];
        _selectedScratch = new bool[size];
    }

    /// <summary>Canonical names of every member of an ARMED IK chain on this
    /// exact skeleton. Null when no chain on the skeleton is enabled. ONE port
    /// read per skeleton per frame: since CCD can be armed on any bone, asking
    /// bone by bone would be a probe of the whole skeleton.</summary>
    private HashSet<string>? CollectArmedIkBones(Domain.Identity.SkeletonId skeleton)
    {
        HashSet<string>? names = null;
        foreach (var chain in _ikPort.Chains(skeleton))
        {
            if (!chain.Config.Enabled)
                continue;
            names ??= new HashSet<string>();
            foreach (var bone in chain.Bones)
                names.Add(bone);
        }
        return names;
    }

    /// <summary>Flags the opposite-side partners of the selected bones so
    /// Mirror symmetry shows what a transform will also move. Partners are
    /// matched inside the selected bone's own skeleton, never across actors.</summary>
    private void MarkMirrorPartners(
        List<BoneDisplayData> bones, SymmetryMode globalMode)
    {
        var configuration = _configuration.Config;
        HashSet<(SkeletonId, string)>? partners = null;
        foreach (var bone in bones)
        {
            if (!bone.IsSelected || bone.Id.Bone is not { } boneId)
                continue;
            if (Domain.Posing.BoneSymmetry.EffectiveMode(
                    configuration.PerBoneSymmetry,
                    configuration.BoneSymmetryOverrides,
                    configuration.AutoLinkPairedBones,
                    globalMode,
                    boneId.CanonicalName) == SymmetryMode.Off)
                continue;
            if (Domain.Posing.PoseMath.GetMirrorBoneName(boneId.CanonicalName) is not { } mirror)
                continue;
            partners ??= new HashSet<(SkeletonId, string)>();
            partners.Add((boneId.Skeleton, mirror));
        }
        if (partners == null)
            return;

        foreach (ref var bone in CollectionsMarshal.AsSpan(bones))
        {
            if (bone.IsSelected || bone.Id.Bone is not { } boneId)
                continue;
            bone.IsMirrorPartner = partners.Contains(
                (boneId.Skeleton, boneId.CanonicalName));
        }
    }

    /// <summary>Flags the LINKED partners of the selected bones — the
    /// eye and Viera-ear same-delta groups — so Link shows what a
    /// transform will also move, exactly as Mirror shows its partners.
    /// The shared also-moves flag wears the mirrored color.</summary>
    private static void MarkLinkPartners(List<BoneDisplayData> bones)
    {
        HashSet<(SkeletonId, string)>? partners = null;
        foreach (var bone in bones)
        {
            if (!bone.IsSelected || bone.Id.Bone is not { } boneId)
                continue;
            foreach (var linked in global::Poser.Domain.Posing
                .BoneLinkCatalog.GetLinked(boneId.CanonicalName))
            {
                partners ??= new HashSet<(SkeletonId, string)>();
                partners.Add((boneId.Skeleton, linked));
            }
        }
        if (partners == null)
            return;
        foreach (ref var bone in CollectionsMarshal.AsSpan(bones))
        {
            if (bone.IsSelected || bone.Id.Bone is not { } boneId)
                continue;
            if (partners.Contains((boneId.Skeleton, boneId.CanonicalName)))
                bone.IsMirrorPartner = true;
        }
    }

    /// <summary>Color priority: selection, map hover, optional pointer hover,
    /// IK chain, mirror/link partner, then the supplied fallback.</summary>
    private uint ResolveBoneColor(BoneDisplayData bone, bool useHover, uint fallback)
    {
        if (bone.IsSelected)
            return SelectedBoneColor;
        if (bone.Id.Bone is { } hovered && hovered == _presentation.MapHoveredBone)
            return HoveredBoneColor;
        if (useHover && bone.IsHovered)
            return HoveredBoneColor;
        if (bone.IsIkChain)
            return IkChainColor;
        if (bone.IsMirrorPartner)
            return MirroredBoneColor;
        return fallback;
    }

    /// <summary>State that keeps a bone in the selected-only view and draws
    /// it above plain bones, with a thicker connector.</summary>
    private static bool IsPriorityBone(in BoneDisplayData bone) =>
        bone.IsSelected || bone.IsHovered || bone.IsIkChain
        || bone.IsMirrorPartner;

    private void DrawLines(ImDrawListPtr drawList, List<BoneDisplayData> bones, float opacity)
    {
        // Two passes: the plain skeleton first, then the bones that carry
        // state — selected, IK, mirror — so their colors are never buried
        // under white lines, and bolder so they read at a glance.
        DrawLinePass(drawList, bones, opacity, priority: false);
        DrawLinePass(drawList, bones, opacity, priority: true);
    }

    private void DrawLinePass(
        ImDrawListPtr drawList,
        List<BoneDisplayData> bones,
        float opacity,
        bool priority)
    {
        bool toCircle = LineToCircle;
        float radius = DotRadius;
        float thickness = priority ? LineThickness * 1.75f : LineThickness;
        float diameterSquared = 4f * radius * radius;
        bool Connects(in BoneDisplayData bone) =>
            bone.ParentScreenPos is { } parent && IsPriorityBone(bone) == priority
            && (!toCircle || Vector2.DistanceSquared(parent, bone.ScreenPos) >= diameterSquared);

        bool sprite = EnsureLineSprite();
        int count = 0;
        if (sprite)
        {
            foreach (ref readonly var bone in CollectionsMarshal.AsSpan(bones))
                if (Connects(bone))
                    count++;
            if (count == 0)
                return;
            drawList.PushTextureID(_lineSprite!.Handle);
            drawList.PrimReserve(count * 6, count * 4);
        }
        // The soft band is two of the sprite's eight rows on each side; the
        // quad is widened so that band lands about a pixel wide on screen.
        float halfWidth = thickness * 0.5f + 1f;

        foreach (var bone in bones)
        {
            if (!Connects(bone)) continue;
            var color = SetAlpha(
                ResolveBoneColor(bone, useHover: false, BoneColor),
                opacity * bone.Opacity);
            var from = bone.ParentScreenPos.GetValueOrDefault();
            var to = bone.ScreenPos;
            if (toCircle)
            {
                var shortened = ShrinkToCircles(from, to, radius - 1f);
                from = shortened.From;
                to = shortened.To;
            }
            if (!sprite)
            {
                drawList.AddLine(from, to, color, thickness);
                continue;
            }
            var direction = to - from;
            float length = direction.Length();
            if (length < 0.5f)
            {
                // A reserved slot must be filled: a degenerate quad draws nothing.
                drawList.PrimQuadUV(from, from, from, from, Vector2.Zero, Vector2.Zero, Vector2.Zero, Vector2.Zero, 0);
                continue;
            }
            var normal = new Vector2(-direction.Y, direction.X) * (halfWidth / length);
            drawList.PrimQuadUV(
                from - normal, to - normal, to + normal, from + normal,
                new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f),
                color);
        }
        if (sprite)
            drawList.PopTextureID();
    }

    /// <summary>Both ends of a segment pulled back by <paramref name="inset"/>
    /// along its own direction — Brio's <c>PointAlongLine</c> applied at each
    /// end, so a connector meets the two circles' edges instead of their
    /// centres. A degenerate segment is returned untouched.</summary>
    internal static (Vector2 From, Vector2 To) ShrinkToCircles(
        Vector2 from, Vector2 to, float inset)
    {
        var direction = to - from;
        float length = direction.Length();
        if (length < 1e-3f || inset <= 0f)
            return (from, to);
        var step = direction / length * inset;
        return (from + step, to - step);
    }

    private void DrawDots(ImDrawListPtr drawList, List<BoneDisplayData> bones)
    {
        // Same two passes as the lines: stateful dots paint over plain
        // ones. Paint order only — clicks resolve exactly as before.
        DrawDotPass(drawList, bones, priority: false);
        DrawDotPass(drawList, bones, priority: true);
    }

    private void DrawDotPass(
        ImDrawListPtr drawList, List<BoneDisplayData> bones, bool priority)
    {
        // Ktisis style: filled circle with bone color, black outline
        // Selected: radius +1, outline thickness 2.5
        // Normal: outline thickness 1.0
        if (!EnsureDotSprites())
        {
            DrawDotPassPolygons(drawList, bones, priority);
            return;
        }
        // Two batches — plain, then selected — each ONE texture push and
        // ONE reserve for every dot it holds, then a bare rectangle write
        // per bone. AddImage per bone did the push, the reserve and the
        // rectangle a thousand times a frame.
        DrawDotBatch(drawList, bones, priority, selected: false);
        DrawDotBatch(drawList, bones, priority, selected: true);
    }

    private void DrawDotBatch(
        ImDrawListPtr drawList, List<BoneDisplayData> bones, bool priority, bool selected)
    {
        int count = 0;
        var span = CollectionsMarshal.AsSpan(bones);
        foreach (ref readonly var bone in span)
            if (bone.IsSelected == selected && IsPriorityBone(bone) == priority)
                count++;
        if (count == 0)
            return;
        var sprite = selected ? _dotSelected! : _dotPlain!;
        float half = (DotRadius + (selected ? 1f : 0f)) * (DotSpriteSize * 0.5f / DotSpriteRadius);
        drawList.PushTextureID(sprite.Handle);
        drawList.PrimReserve(count * 6, count * 4);
        foreach (ref readonly var bone in span)
        {
            if (bone.IsSelected != selected || IsPriorityBone(bone) != priority)
                continue;
            var color = ResolveBoneColor(bone, useHover: HoverLit(bone), BoneColor);
            if (bone.Opacity < 1f)
                color = SetAlpha(color, GetAlpha(color) * bone.Opacity);
            drawList.PrimRectUV(
                new Vector2(bone.ScreenPos.X - half, bone.ScreenPos.Y - half),
                new Vector2(bone.ScreenPos.X + half, bone.ScreenPos.Y + half),
                Vector2.Zero, Vector2.One, color);
        }
        drawList.PopTextureID();
    }

    /// <summary>The tessellated dots, for when the sprites could not bake.</summary>
    private void DrawDotPassPolygons(
        ImDrawListPtr drawList, List<BoneDisplayData> bones, bool priority)
    {
        foreach (var bone in bones)
        {
            if (IsPriorityBone(bone) != priority) continue;
            var radius = DotRadius;
            float outlineThickness;
            var color = ResolveBoneColor(bone, useHover: HoverLit(bone), BoneColor);
            if (bone.Opacity < 1f)
                color = SetAlpha(color, GetAlpha(color) * bone.Opacity);
            if (bone.IsSelected)
            {
                radius += 1.0f;
                outlineThickness = 2.5f;
            }
            else
            {
                outlineThickness = 1.0f;
            }
            drawList.AddCircleFilled(bone.ScreenPos, radius, color, 16);
            drawList.AddCircle(bone.ScreenPos, radius, OutlineColor, 16, outlineThickness);
        }
    }

    private void DrawOctahedra(ImDrawListPtr drawList, List<BoneDisplayData> bones, float opacity)
    {
        foreach (var bone in bones)
        {
            if (bone.ParentScreenPos == null) continue;

            var color = ResolveBoneColor(bone, useHover: true, BoneColor);
            // Everything that is neither selected nor hovered stays faded,
            // tinted or not.
            if (!bone.IsSelected && !bone.IsHovered)
                color = SetAlpha(color, 0.6f);

            float bodyOpacity = opacity * bone.Opacity;
            var fillColor = SetAlpha(color, GetAlpha(color) * 0.5f * bodyOpacity);
            var edgeColor = SetAlpha(color, bodyOpacity);

            var start = bone.ParentScreenPos.Value;
            var end = bone.ScreenPos;
            var direction = end - start;
            var length = direction.Length();

            if (length < 1f) continue;

            var mid = (start + end) / 2;
            var perpendicular = Vector2.Normalize(new Vector2(-direction.Y, direction.X));
            var width = OctahedraWidth * ImGuiHelpers.GlobalScale;

            var left = mid + perpendicular * width;
            var right = mid - perpendicular * width;

            drawList.AddTriangleFilled(start, left, end, fillColor);
            drawList.AddTriangleFilled(start, right, end, fillColor);

            var lineThick = 1.5f * ImGuiHelpers.GlobalScale;
            drawList.AddLine(start, left, edgeColor, lineThick);
            drawList.AddLine(left, end, edgeColor, lineThick);
            drawList.AddLine(end, right, edgeColor, lineThick);
            drawList.AddLine(right, start, edgeColor, lineThick);
        }
    }

    private void DrawJoints(ImDrawListPtr drawList, List<BoneDisplayData> bones)
    {
        foreach (var bone in bones)
        {
            var radius = 8f * ImGuiHelpers.GlobalScale;
            var outlineThickness = 2f;

            var color = ResolveBoneColor(bone, useHover: true, BoneColor);
            if (bone.Opacity < 1f)
                color = SetAlpha(color, GetAlpha(color) * bone.Opacity);
            if (bone.IsSelected)
                radius += 2f * ImGuiHelpers.GlobalScale;

            drawList.AddCircleFilled(bone.ScreenPos, radius, color, 16);
            drawList.AddCircle(bone.ScreenPos, radius, OutlineColor, 16, outlineThickness * ImGuiHelpers.GlobalScale);
        }
    }

    // ── light handles and facing marks ───────────────────────────────────
    // A handle dot for every light plus one small directional mark. The mark
    // states FACING only: range, falloff and panel extents are the Light
    // tab's numbers, and drawing them in the world buried the handles.

    private void DrawLights(
        ImDrawListPtr drawList,
        Vector2 viewportPos,
        List<LightDisplayData> lights,
        float dotRadius)
    {
        foreach (var light in lights)
        {
            var color = LightColor(light);
            if (light.Live is { } live)
                DrawLightShape(drawList, viewportPos, light, live, color, dotRadius);

            float radius = light.IsSelected || light.IsHovered
                ? dotRadius + 2f
                : dotRadius;
            uint dot = light.IsSelected
                ? SelectedBoneColor
                : ImGui.ColorConvertFloat4ToU32(color);
            if (light.Reduced)
            {
                // Group-as-whole selected: the grouped-child middle
                // state, the same inner-ring-only form every kind wears.
                drawList.AddCircleFilled(
                    light.ScreenPos, radius * 0.45f, dot, 16);
                drawList.AddCircle(
                    light.ScreenPos, radius * 0.45f, OutlineColor, 16,
                    1f * ImGuiHelpers.GlobalScale);
                continue;
            }
            drawList.AddCircleFilled(light.ScreenPos, radius, dot, 20);
            drawList.AddCircle(
                light.ScreenPos, radius, OutlineColor, 20,
                2f * ImGuiHelpers.GlobalScale);
            // Use the same inner-ring shape as other entity handles.
            drawList.AddCircle(
                light.ScreenPos, radius * 0.45f, OutlineColor, 16,
                1f * ImGuiHelpers.GlobalScale);
        }
    }

    /// <summary>The light's own emission colour, tone-mapped the way the Light
    /// tab's colour well maps it — the native value is HDR and reaches far past
    /// white. An unresolved light falls back to the bone family.</summary>
    private Vector4 LightColor(LightDisplayData light)
    {
        if (light.Live is not { } live)
            return ColorToVector(BoneColor) with { W = light.IsSelected ? 1f : 0.6f };
        var raw = live.Color;
        return new Vector4(
            MathF.Sqrt(MathF.Max(0f, raw.X) / 6f),
            MathF.Sqrt(MathF.Max(0f, raw.Y) / 6f),
            MathF.Sqrt(MathF.Max(0f, raw.Z) / 6f),
            light.IsSelected ? 1f : 0.6f);
    }

    private static Vector4 ColorToVector(uint color) => new(
        (color & 0xFF) / 255f,
        ((color >> 8) & 0xFF) / 255f,
        ((color >> 16) & 0xFF) / 255f,
        ((color >> 24) & 0xFF) / 255f);

    /// <summary>The screen size of a light's facing mark, before UI scale —
    /// the world gizmo's handles span 80px, so a mark at this size sits under
    /// them rather than competing with them.</summary>
    private const float LightMarkPixels = 34f;

    /// <summary>The world length that projects to <paramref name="pixels"/> at
    /// this position's depth. Measured rather than derived from matrix cells:
    /// project a unit offset perpendicular to the view direction, read off
    /// pixels-per-world-unit, and divide — the same derivation as
    /// <see cref="Controls.WorldGizmoProjection.WorldScale"/>. Marks built as
    /// multiples of this keep a constant perceived size at any distance, so a
    /// light's mark neither balloons up close nor vanishes far away. Zero when
    /// the position or its offset will not project.</summary>
    private float MarkWorldLength(Vector3 position, float pixels)
    {
        var fromCamera = position - _cameraService.GetCameraPosition();
        if (fromCamera.LengthSquared() < 1e-8f)
            return 0f;
        var view = Vector3.Normalize(fromCamera);
        var reference = MathF.Abs(Vector3.Dot(view, Vector3.UnitY)) > 0.99f
            ? Vector3.UnitX
            : Vector3.UnitY;
        var lateral = Vector3.Normalize(Vector3.Cross(view, reference));
        if (!_cameraService.WorldToScreen(position, out var origin) ||
            !_cameraService.WorldToScreen(position + lateral, out var offset))
            return 0f;
        float pixelsPerWorldUnit = Vector2.Distance(origin, offset);
        return pixelsPerWorldUnit < 1e-3f ? 0f : pixels / pixelsPerWorldUnit;
    }

    /// <summary>The per-kind facing mark: one simple stroke figure along the
    /// beam (+Z of the light's rotation), sized in screen pixels. It says which
    /// way the light points and — for a spot — how wide the throw opens, and
    /// deliberately says nothing about range: extents are the Light tab's
    /// numbers. Selection thickens the mark; point lights also gain a ring.</summary>
    private void DrawLightShape(
        ImDrawListPtr drawList,
        Vector2 viewportPos,
        LightDisplayData light,
        LightViewportState live,
        Vector4 color,
        float dotRadius)
    {
        bool selected = light.IsSelected;
        var position = light.Transform.Position;
        var rotation = light.Transform.Rotation;
        var localX = Vector3.Transform(Vector3.UnitX, rotation);
        var localY = Vector3.Transform(Vector3.UnitY, rotation);
        var localZ = Vector3.Transform(Vector3.UnitZ, rotation);
        float uiScale = ImGuiHelpers.GlobalScale;
        float length = MarkWorldLength(position, LightMarkPixels * uiScale);
        if (length <= 0f)
            return;
        // A light that is switched off still says which way it faces, quietly.
        var stroke = live.IsOn ? color : color with { W = color.W * 0.35f };
        float thickness = (selected ? 2.5f : 1.5f) * uiScale;

        switch (live.Kind)
        {
            case LightKind.Directional:
                DrawWorldArrow(
                    drawList, viewportPos, position, localZ, localX, localY,
                    length, thickness, stroke);
                break;
            case LightKind.Point:
                // Omnidirectional: there is no facing to indicate, so the
                // handle dot is the whole mark. Selection adds one ring around
                // it, in screen space with the dot it belongs to — and a
                // REDUCED dot's ring shrinks with it, staying centred on
                // the smaller form.
                if (selected)
                    drawList.AddCircle(
                        light.ScreenPos,
                        light.Reduced
                            ? (dotRadius + 5f * uiScale) * 0.45f
                            : dotRadius + 5f * uiScale,
                        ImGui.ColorConvertFloat4ToU32(stroke), 24, thickness);
                break;
            case LightKind.Spot:
                // Fixed slant length keeps the outline compact even at a 180-degree opening.
                DrawWorldCone(
                    drawList, viewportPos, position, localX, localY, localZ,
                    0.5f * float.DegreesToRadians(live.SpotAngle),
                    length, thickness, stroke);
                break;
            case LightKind.Area:
            {
                // The panel's throw leans with its skew angles — Ktisis
                // composes AreaAngle into the facing before drawing, and a
                // skewed panel whose arrow ignored the skew would lie.
                var area = live.AreaAngle;
                // Native X is pitch about local X; native Y is yaw about local Y.
                // Ktisis's Euler overlay uses this order; CreateFromYawPitchRoll takes Y first.
                var skewed = Quaternion.Normalize(
                    rotation * Quaternion.CreateFromYawPitchRoll(
                        float.DegreesToRadians(area.Y),
                        float.DegreesToRadians(area.X),
                        0f));
                var throwZ = Vector3.Transform(Vector3.UnitZ, skewed);
                // An arrow with a crossbar for the panel it leaves. The bar is
                // struck on both side axes so it never collapses edge-on.
                DrawWorldArrow(
                    drawList, viewportPos, position, throwZ, localX, localY,
                    length, thickness, stroke);
                var barX = Vector3.Normalize(localX) * (length * 0.35f);
                var barY = Vector3.Normalize(localY) * (length * 0.35f);
                DrawWorldLine(
                    drawList, viewportPos,
                    position - barX, position + barX, thickness, stroke);
                DrawWorldLine(
                    drawList, viewportPos,
                    position - barY, position + barY, thickness, stroke);
                break;
            }
        }
    }

    private void DrawWorldLine(
        ImDrawListPtr drawList, Vector2 viewportPos,
        Vector3 start, Vector3 end, float thickness, Vector4 color)
    {
        if (_cameraService.WorldToScreen(start, out var startScreen) &&
            _cameraService.WorldToScreen(end, out var endScreen))
            drawList.AddLine(
                viewportPos + startScreen,
                viewportPos + endScreen,
                ImGui.ColorConvertFloat4ToU32(color),
                thickness);
    }

    /// <summary>A shaft with four barbs, two per side axis: an arrow drawn on
    /// one axis alone collapses to a line from half the angles a free camera
    /// can take, and the facing mark has to read from all of them.</summary>
    private void DrawWorldArrow(
        ImDrawListPtr drawList, Vector2 viewportPos, Vector3 origin,
        Vector3 direction, Vector3 sideOne, Vector3 sideTwo, float length,
        float thickness, Vector4 color)
    {
        var axis = Vector3.Normalize(direction);
        var tip = origin + axis * length;
        DrawWorldLine(drawList, viewportPos, origin, tip, thickness, color);

        float barb = length * 0.3f;
        var shoulder = tip - axis * barb;
        var spreadOne = Vector3.Normalize(sideOne) * (barb * 0.6f);
        var spreadTwo = Vector3.Normalize(sideTwo) * (barb * 0.6f);
        DrawWorldLine(drawList, viewportPos, tip, shoulder + spreadOne, thickness, color);
        DrawWorldLine(drawList, viewportPos, tip, shoulder - spreadOne, thickness, color);
        DrawWorldLine(drawList, viewportPos, tip, shoulder + spreadTwo, thickness, color);
        DrawWorldLine(drawList, viewportPos, tip, shoulder - spreadTwo, thickness, color);
    }

    private void DrawWorldCircle(
        ImDrawListPtr drawList, Vector2 viewportPos, Vector3 center,
        Vector3 axisOne, Vector3 axisTwo, float radius, float thickness,
        Vector4 color)
    {
        const int segments = 32;
        for (int i = 0; i <= segments; i++)
        {
            float angle = (float)i / segments * MathF.Tau;
            var point = center +
                (MathF.Cos(angle) * axisOne + MathF.Sin(angle) * axisTwo) * radius;
            // A point behind the camera simply contributes nothing; the path
            // connects the remaining projected points.
            if (_cameraService.WorldToScreen(point, out var screen))
                drawList.PathLineTo(viewportPos + screen);
        }
        drawList.PathStroke(ImGui.ColorConvertFloat4ToU32(color), ImDrawFlags.None, thickness);
        drawList.PathClear();
    }

    /// <summary>An open wire cone with fixed <paramref name="length"/> along its sides
    /// and four spokes back to the apex. Four spokes, because two would
    /// collapse to a single stroke from the angles a free camera takes.</summary>
    private void DrawWorldCone(
        ImDrawListPtr drawList, Vector2 viewportPos, Vector3 apex,
        Vector3 localX, Vector3 localY, Vector3 localZ, float angleRadians,
        float length, float thickness, Vector4 color)
    {
        const int spokes = 4;
        // Fixed axial height * tan(angle) diverges at a 180-degree opening.
        // Sine/cosine preserve the angle while bounding every rim point by length.
        float halfAngle = Math.Clamp(angleRadians, 0f, MathF.PI * 0.5f);
        float height = length * MathF.Max(0f, MathF.Cos(halfAngle));
        var rimCenter = apex + localZ * height;
        float radius = length * MathF.Sin(halfAngle);
        DrawWorldCircle(
            drawList, viewportPos, rimCenter, localX, localY, radius,
            thickness, color);

        for (int spoke = 0; spoke < spokes; spoke++)
        {
            float angle = (float)spoke / spokes * MathF.Tau;
            var rim = rimCenter +
                (MathF.Cos(angle) * localX + MathF.Sin(angle) * localY) * radius;
            DrawWorldLine(drawList, viewportPos, apex, rim, thickness, color);
        }
    }

    private static uint SetAlpha(uint color, float alpha)
    {
        var a = (uint)(Math.Clamp(alpha, 0f, 1f) * 255);
        return (color & 0x00FFFFFF) | (a << 24);
    }

    private static float GetAlpha(uint color)
    {
        return ((color >> 24) & 0xFF) / 255f;
    }
}
