using System.Numerics;
using Poser.Domain.Collections;
using Poser.Domain.Companions;
using Poser.Domain.Identity;
using Poser.Domain.Presentation;

namespace Poser.Domain.Scene;

public sealed record BoneDescriptor(
    BoneId Id,
    string DisplayName,
    BoneId? Parent,
    bool IsHidden = false);

public sealed record SkeletonDescriptor(
    SkeletonId Id,
    IReadOnlyList<BoneDescriptor> Bones)
{
    /// <summary>Stored as a <see cref="ValueList{T}"/> so record equality
    /// compares bones by content.</summary>
    public IReadOnlyList<BoneDescriptor> Bones { get; init => field = ValueList.From(value); } =
        ValueList.From(Bones);

    public PoseSlot Slot => Id.Slot;
}

/// <summary>
/// Actor information for the scene list, including attached skeletons.
/// OwnerActor and AttachmentKind identify a companion's attachment when known.
/// IsAdopted identifies a borrowed world actor; IsOwned controls eligibility to export appearance.
/// </summary>
public sealed record ActorDescriptor(
    ActorId Id,
    string Name,
    IReadOnlyList<SkeletonDescriptor> Skeletons,
    bool IsPlayer = false,
    bool IsCompanion = false,
    bool IsHidden = false,
    ActorId? OwnerActor = null,
    CompanionKind? AttachmentKind = null,
    bool IsOwned = true,
    bool IsAdopted = false)
{
    /// <summary>Stored as a <see cref="ValueList{T}"/> so record equality
    /// compares skeletons by content.</summary>
    public IReadOnlyList<SkeletonDescriptor> Skeletons { get; init => field = ValueList.From(value); } =
        ValueList.From(Skeletons);

    /// <summary>
    /// The body skeleton, or null if absent. Use GetSkeleton for weapon and other slots.
    /// </summary>
    public SkeletonDescriptor? CharacterSkeleton =>
        GetSkeleton(PoseSlot.Character);

    public SkeletonDescriptor? GetSkeleton(PoseSlot slot)
    {
        foreach (var skeleton in Skeletons)
        {
            if (skeleton.Id.Slot == slot)
                return skeleton;
        }
        return null;
    }
}

public enum LightKind
{
    Directional,
    Point,
    Spot,
    Area,
}

public enum LightOwnership
{
    /// <summary>Plugin-created and eligible for native destruction.</summary>
    Spawned,
    /// <summary>Borrowed from the GPose lighting setup.</summary>
    GPose,
    /// <summary>Captured from the world and restored on release.</summary>
    World,
}

/// <summary>
/// Light information for the scene list, with an optional bone attachment.
/// </summary>
public sealed record LightDescriptor(
    LightId Id,
    string Name,
    LightKind Kind,
    bool IsOn = true,
    LightOwnership Ownership = LightOwnership.Spawned,
    BoneId? AttachedBone = null);

public enum CameraKind
{
    /// <summary>Uses the game's orbit camera.</summary>
    Game,
    /// <summary>Owns a free-camera view.</summary>
    Free,
}

/// <summary>
/// Camera identity and state for the scene list.
/// </summary>
public sealed record CameraDescriptor(
    CameraId Id,
    string Name,
    CameraKind Kind,
    bool IsLive = false,
    bool IsDefault = false,
    bool IsLocked = false);

/// <summary>
/// Prop name and visibility for the scene list.
/// </summary>
public sealed record PropDescriptor(
    PropId Id,
    string Name,
    bool Visible = true);

/// <summary>
/// World-object information for the scene list. Path identifies its game asset
/// without retaining a game-memory address.
/// </summary>
public sealed record WorldObjectDescriptor(
    WorldObjectId Id,
    string Name,
    string Path,
    bool Visible = true,
    bool Spawned = false,
    bool VfxPaused = false,
    bool AnimPaused = false,
    bool Night = false);

/// <summary>
/// Overlay name, type, and visibility for the scene list.
/// Text, colors, and placement are stored separately in the overlay editor state.
/// </summary>
public sealed record OverlayDescriptor(
    OverlayId Id,
    string Name,
    OverlayNodeKind Kind,
    bool Visible = true);

/// <summary>
/// Scene information shared with application readers, without native pointers.
/// Lists use ValueList so record equality compares their contents rather than list objects.
/// </summary>
public sealed record SceneSnapshot
{
    public SceneSnapshot(
        ulong Revision,
        IReadOnlyList<ActorDescriptor> Actors,
        IReadOnlyList<LightDescriptor> Lights,
        IReadOnlyList<CameraDescriptor> Cameras,
        IReadOnlyList<PropDescriptor> Props,
        IReadOnlyList<OverlayDescriptor>? Overlays = null,
        IReadOnlyList<WorldObjectDescriptor>? WorldObjects = null)
    {
        ArgumentNullException.ThrowIfNull(Actors);
        ArgumentNullException.ThrowIfNull(Lights);
        ArgumentNullException.ThrowIfNull(Cameras);
        ArgumentNullException.ThrowIfNull(Props);

        this.Revision = Revision;
        this.Actors = Actors;
        this.Lights = Lights;
        this.Cameras = Cameras;
        this.Props = Props;
        this.Overlays = Overlays ?? Array.Empty<OverlayDescriptor>();
        this.WorldObjects =
            WorldObjects ?? Array.Empty<WorldObjectDescriptor>();
    }

    public ulong Revision { get; init; }

    /// <summary>The actor with this exact id, or null.</summary>
    public ActorDescriptor? FindActor(ActorId id)
    {
        foreach (var actor in Actors)
            if (actor.Id.Equals(id))
                return actor;
        return null;
    }

    /// <summary>
    /// Finds the logical actor regardless of its current game-object version.
    /// </summary>
    public ActorDescriptor? FindActor(Guid lineage)
    {
        foreach (var actor in Actors)
            if (actor.Id.LogicalId == lineage)
                return actor;
        return null;
    }

    public IReadOnlyList<ActorDescriptor> Actors
    {
        get;
        init => field = Freeze(value.Select(actor =>
            actor ?? throw new ArgumentNullException(nameof(Actors))));
    }

    public IReadOnlyList<LightDescriptor> Lights
    {
        get;
        init => field = Freeze(value);
    }

    public IReadOnlyList<CameraDescriptor> Cameras
    {
        get;
        init => field = Freeze(value);
    }

    public IReadOnlyList<PropDescriptor> Props
    {
        get;
        init => field = Freeze(value);
    }

    /// <summary>
    /// Scene overlays. Omitted constructor input becomes an empty list.
    /// </summary>
    public IReadOnlyList<OverlayDescriptor> Overlays
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = Freeze(value);
        }
    }

    /// <summary>
    /// World objects in the scene. Omitted constructor input becomes an empty list.
    /// </summary>
    public IReadOnlyList<WorldObjectDescriptor> WorldObjects
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = Freeze(value);
        }
    }

    /// <summary>
    /// Compares revision and all stored content with record equality, without numeric tolerances.
    /// </summary>
    public bool ContentEquals(SceneSnapshot? other) =>
        other is not null && Revision == other.Revision && Equals(other);

    public static SceneSnapshot Empty { get; } =
        new(
            0,
            Array.Empty<ActorDescriptor>(),
            Array.Empty<LightDescriptor>(),
            Array.Empty<CameraDescriptor>(),
            Array.Empty<PropDescriptor>());

    private static IReadOnlyList<T> Freeze<T>(IEnumerable<T> values) =>
        ValueList.From(values);
}
