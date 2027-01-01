using System.Numerics;
using Poser.Domain;
using Poser.Domain.Identity;
using Poser.Domain.Scene;

namespace Poser.Application.Gaze;

public static class GazePoints
{
    public static GazeTargetType Target(this GazePart part) => part switch
    {
        GazePart.Eyes => GazeTargetType.Eyes,
        GazePart.Head => GazeTargetType.Head,
        GazePart.Body => GazeTargetType.Body,
        _ => GazeTargetType.None,
    };

    public static bool Includes(this GazeTargetType parts, GazePart part) =>
        part == GazePart.Anchor || (parts & part.Target()) != 0;
}

public readonly record struct GazeSettings(
    GazeTargetMode Mode, GazeTargetType TargetType,
    Vector3 Position, Vector3 EyesPosition, Vector3 HeadPosition, Vector3 BodyPosition,
    bool EyesLocked, bool HeadLocked, bool BodyLocked)
{
    public bool IsPartLocked(GazeTargetType part) =>
        ((part & GazeTargetType.Eyes) != 0 && EyesLocked) ||
        ((part & GazeTargetType.Head) != 0 && HeadLocked) ||
        ((part & GazeTargetType.Body) != 0 && BodyLocked);

    public Vector3 PartPosition(GazeTargetType part) => part switch
    {
        GazeTargetType.Eyes => EyesPosition,
        GazeTargetType.Head => HeadPosition,
        GazeTargetType.Body => BodyPosition,
        _ => Position,
    };
}

public sealed record GazeReading(
    GazeSettings Settings, ActorId? Target, bool Active, bool TargetStale);

/// <summary>UI-facing gaze control. Commands and history name exact actor generations.</summary>
public interface IGazeControl
{
    bool IsAvailable { get; }
    string? UnavailableDetail { get; }
    GazeReading? Read(ActorId actor);
    Outcome SetMode(ActorId actor, GazeTargetMode mode);
    Outcome SetParts(ActorId actor, GazeTargetType parts);
    Outcome SetTarget(ActorId actor, ActorId target);
    Outcome SetPartLock(ActorId actor, GazeTargetType part, bool locked);
    Outcome SnapPartToCamera(ActorId actor, GazeTargetType part);
    Outcome Reset(ActorId actor);
    Outcome SetGazePosition(ActorId actor, Vector3 position);
    Outcome SetPartPosition(ActorId actor, GazeTargetType part, Vector3 position);
    /// <summary>The actor's game target, which the game turns the head toward,
    /// matched against <paramref name="candidates"/>; null when it has none.</summary>
    GameTargetReading? ReadGameTarget(ActorId actor, IReadOnlyList<ActorId> candidates);
    /// <summary>Clears the actor's game target, as one undo step.</summary>
    Outcome ClearGameTarget(ActorId actor);
    void Seal();
}

/// <param name="Actor">The candidate the target names, or null when it names
/// no actor in the scene.</param>
public sealed record GameTargetReading(ActorId? Actor);
