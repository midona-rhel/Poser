using System.Collections.Generic;
using System.Numerics;

using Poser.Domain.Scene;
using Poser.Domain.Transforms;

namespace Poser.Game.WorldObjects;

/// <summary>
/// One background model or effect observed during a world-graph walk.
/// Carries its native address as a value, resource path, placement, and flags.
/// Adoption reads the current native state again before retaining a claim.
/// </summary>
public readonly record struct WorldObjectRow(
    nint Address,
    string Path,
    Transform Placement,
    byte Flags,
    bool IsEffect = false);

/// <summary>The native instance identity captured by a claim. Address alone
/// is not sufficient: the game can recycle an object slot while an old
/// handle is still in Poser's list.</summary>
public readonly record struct WorldObjectIncarnation(
    nint Address,
    long Generation,
    nint ResourceIdentity,
    bool IsVfx = false)
{
    public bool SameAllocation(WorldObjectIncarnation other) =>
        Address == other.Address && Generation == other.Generation && IsVfx == other.IsVfx
        && (!IsVfx || ResourceIdentity == other.ResourceIdentity);
}

public enum VfxPlaybackState
{
    Unavailable,
    Playing,
    Paused,
    Inactive,
}

public readonly record struct VfxStateSnapshot(
    System.Numerics.Vector4 Color,
    System.Numerics.Vector3 Intensity,
    float Speed,
    VfxPlaybackState Playback);

/// <summary>The walk of the world's scene graph: every BG object and effect
/// it holds as pointer-free rows, and its light nodes as bare addresses.</summary>
public interface IWorldGraphReader
{
    void Pump() { }

    /// <summary>Whether the world's scene graph can be reached at all right
    /// now. False makes <see cref="Enumerate"/> answer empty rather than walk
    /// a null root.</summary>
    bool IsAvailable { get; }

    /// <summary>Walks the world's scene graph and returns every BG object in
    /// it. The whole listing, unfiltered and unsorted — what is adoptable is
    /// the service's question, not the graph's.</summary>
    IReadOnlyList<WorldObjectRow> Enumerate();

    /// <summary>The same walk, filtered to the graph's LIGHT-typed nodes, as
    /// bare addresses.
    ///
    /// <para>The address is the graph node's own. Lights do not have BG model
    /// paths or culling state, and the light service reads them from these
    /// addresses.</para>
    /// </summary>
    IReadOnlyList<nint> EnumerateLights();
}

/// <summary>Per-address reads and writes every world node supports — BG
/// model, furniture layout or effect — plus spawn and teardown. Every member
/// is a no-op or a refusal for an address <see cref="IsAlive"/> rejects.</summary>
public interface IWorldNodeAccess
{
    /// <summary>Whether this address is still a world object Poser can
    /// address. An adopted object whose address has gone is inert, never
    /// written and never restored onto.</summary>
    bool IsAlive(nint address);

    /// <summary>Reads the current native incarnation. Implementations that
    /// cannot expose a resource identity may return a stable address token;
    /// the game-memory implementation gives its generation and resource.</summary>
    bool TryReadIncarnation(
        nint address, out WorldObjectIncarnation incarnation)
    {
        incarnation = new WorldObjectIncarnation(address, 0, nint.Zero);
        return IsAlive(address);
    }

    /// <summary>Reads one object's current placement. False leaves
    /// <paramref name="placement"/> at its default and means the address is
    /// not readable.</summary>
    bool TryRead(nint address, out Transform placement);

    /// <summary>Writes one object's placement and re-states the render and
    /// culling caches that hang off it.</summary>
    void Write(nint address, in Transform placement);

    /// <summary>Reads one object's draw flags — the byte that carries, among
    /// other things, whether it is drawn at all.</summary>
    bool TryReadFlags(nint address, out byte flags);

    /// <summary>Writes one object's draw flags back wholesale. The restore
    /// path's write: a captured byte goes back as it was read.</summary>
    void WriteFlags(nint address, byte flags);

    /// <summary>Whether one object is drawn. Stated in its own right rather
    /// than read out of a bit of <see cref="TryReadFlags"/>: which bit of the
    /// flags byte carries it is the game's business, and callers
    /// must not have to know it.</summary>
    bool TryReadVisible(nint address, out bool visible);

    /// <summary>Shows or hides one object, leaving every other draw flag as it
    /// was.</summary>
    void WriteVisible(nint address, bool visible);

    /// <summary>Reads one object's outline byte — the game's own
    /// selection-highlight state, the same mark a quest interactable wears.
    /// </summary>
    bool TryReadOutline(nint address, out byte outline);

    /// <summary>Writes one object's outline byte. Paired with
    /// <see cref="TryReadOutline"/> and never with a literal restore value:
    /// the byte carries more than the colour, so what a hover puts back is
    /// what the hover found.</summary>
    void WriteOutline(nint address, byte outline);

    /// <summary>Creates a new model (.mdl), furniture piece (.sgb) or effect
    /// (.avfx) at <paramref name="placement"/>, the way Brio spawns by path.
    /// A spawned object is Poser's own: it is destroyed, never restored.
    /// Returns zero when the game refuses. <paramref name="identity"/> is set
    /// as soon as the game has made the object, so it is non-zero whenever
    /// the address is. When the spawn fails after that, a non-zero identity
    /// names an object that still exists and has to be torn down.</summary>
    nint Spawn(string path, in Transform placement, out WorldObjectIncarnation identity);

    /// <summary>Writes the drawn opacity, 1 fully drawn through 0 gone: a
    /// VFX's alpha, a BG object's dither transparency.</summary>
    void WriteOpacity(nint address, float opacity);

    bool TryReadOpacity(nint address, out float opacity);

    /// <summary>Destroys an owned model, furniture layout, or effect using its
    /// native lifetime mechanism. Borrowed map objects must be restored instead.</summary>
    void Destroy(nint address);

    /// <summary>Reports whether teardown actually completed. The default
    /// keeps the older version without a result for the test stand-in.</summary>
    bool TryDestroy(nint address)
    {
        Destroy(address);
        return true;
    }
}

/// <summary>BG-model and furniture-only state: dye, day/night dressing,
/// animation speed and the instance tail the pause hold freezes.</summary>
public interface IWorldModelAccess : IWorldNodeAccess
{
    bool WriteFurnitureColor(nint address, byte stain, Vector3? tint) => true;
    IReadOnlyList<FurnitureLightState> ReadFurnitureLights(nint address) => [];
    void WriteFurnitureLights(nint address, IReadOnlyList<FurnitureLightState> lights) { }

    /// <summary>Saves the exact stain on the first write. Null restores it.
    /// Returns false while the model has no stain buffer.</summary>
    bool WriteBgTint(nint address, Vector3? tint, ref uint? initialStain);

    /// <summary>Whether a BG object's model has fully streamed in.</summary>
    bool IsBgReady(nint address);

    /// <summary>Whether the BG model can take dye (its stain buffer
    /// exists); null while it is still streaming.</summary>
    bool? CanDyeBg(nint address);

    /// <summary>Reads day/night dressing; true means night. Null for effects.</summary>
    bool? ReadBgNightState(nint address);

    /// <summary>Sets an animated BG object's playback speed; false until
    /// its skeleton's controls exist.</summary>
    bool WriteBgAnimationSpeed(nint address, float speed);

    bool TryReadBgTail(nint address, byte[] into);

    void WriteBgTailHeld(nint address, byte[] values);

    void WriteBgNightState(nint address, bool night);
}

/// <summary>World-effect-only state: playback, speed, colour, intensity, and
/// the exact-incarnation teardown and claim release an effect needs.</summary>
public interface IWorldEffectAccess : IWorldNodeAccess
{
    /// <summary>Writes and refreshes a VFX transform without an implicit
    /// replay. Playback commands are separate so a drag cannot restart a
    /// playing effect; paused and inactive effects remain stopped.</summary>
    void WriteVfxTransform(nint address, in Transform placement) =>
        Write(address, placement);

    bool TryWriteVfxTransform(nint address, in Transform placement)
    {
        WriteVfxTransform(address, placement);
        return true;
    }

    /// <summary>Sets a spawned VFX's playback speed. A no-op on anything
    /// that is not a live VFX.</summary>
    void SetVfxSpeed(nint address, float speed);

    bool TrySetVfxSpeed(nint address, float speed)
    {
        SetVfxSpeed(address, speed);
        return true;
    }

    /// <summary>Writes effect RGB while preserving alpha. Does nothing for models;
    /// their dye operations are exposed separately by IWorldModelAccess.</summary>
    void WriteVfxTint(nint address, System.Numerics.Vector3 tint);

    /// <summary>One uniform brightness on the effect's intensity triple.
    /// </summary>
    void SetVfxIntensity(nint address, float intensity);

    /// <summary>Freezes the effect mid-frame (pause native + speed 0).
    /// </summary>
    void PauseVfx(nint address);

    bool TryPauseVfx(nint address)
    {
        PauseVfx(address);
        return true;
    }

    /// <summary>Plays a paused effect again at the stated speed.</summary>
    void ResumeVfx(nint address, float speed);

    bool TryResumeVfx(nint address, float speed)
    {
        ResumeVfx(address, speed);
        return true;
    }

    /// <summary>Whether the effect is still playing.</summary>
    bool IsVfxActive(nint address);

    /// <summary>Captures the effect state an adoption may edit.</summary>
    bool TryReadVfxState(
        nint address,
        out System.Numerics.Vector4 color,
        out System.Numerics.Vector3 intensity,
        out float speed);

    /// <summary>Reads the complete state needed for exact VFX rollback.
    /// Returning false means playback is not safely observable.</summary>
    bool TryReadVfxSnapshot(
        nint address, out VfxStateSnapshot snapshot)
    {
        snapshot = default;
        if (!TryReadVfxState(address, out var color, out var intensity,
                out var speed)
            || !TryReadVfxPlayback(address, out var playback))
            return false;
        snapshot = new VfxStateSnapshot(color, intensity, speed, playback);
        return true;
    }

    /// <summary>Reads Playing, Paused or Inactive separately. Unavailable is
    /// returned as false because it is a refusal to capture.</summary>
    bool TryReadVfxPlayback(
        nint address, out VfxPlaybackState playback)
    {
        playback = VfxPlaybackState.Unavailable;
        return false;
    }

    /// <summary>Puts a captured effect state back on release.</summary>
    void RestoreVfxState(
        nint address,
        System.Numerics.Vector4 color,
        System.Numerics.Vector3 intensity,
        float speed,
        bool resume);

    /// <summary>Exact rollback including inactive/paused state. The legacy
    /// method remains for implementations that only report true or false.
    /// </summary>
    bool TryRestoreVfxState(
        nint address, VfxStateSnapshot snapshot)
    {
        RestoreVfxState(address, snapshot.Color, snapshot.Intensity,
            snapshot.Speed, snapshot.Playback == VfxPlaybackState.Playing);
        return true;
    }

    /// <summary>Destroys only the exact VFX incarnation named by a claim.
    /// A replacement at the same address must never be destroyed.</summary>
    bool TryDestroyVfx(WorldObjectIncarnation incarnation)
    {
        if (!TryReadIncarnation(incarnation.Address, out var current)
            || current != incarnation)
            return false;
        return TryDestroy(incarnation.Address);
    }

    /// <summary>Releases an exact VFX claim after its native object vanished,
    /// without touching a replacement at the same address.</summary>
    bool TryReleaseVfxClaim(WorldObjectIncarnation incarnation) => false;
}

/// <summary>
/// Combines graph discovery with operations for models, furniture, and effects.
/// Callers validate native identity before editing a retained handle. Borrowed
/// objects are restored on release; spawned objects are destroyed. Hover
/// feedback may write an outline before adoption.
/// </summary>
public interface IWorldObjectAccess : IWorldGraphReader, IWorldModelAccess, IWorldEffectAccess
{
    /// <summary>Only a complete walk can establish that a borrowed object is gone.</summary>
    bool GraphComplete { get; }
}
