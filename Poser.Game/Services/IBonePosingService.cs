using System;
using System.Collections.Generic;
using Poser.Domain.Identity;
using Poser.Domain.Posing;
using Poser.Domain.Transforms;
using Poser.Game.Entities;

namespace Poser.Game.Services;

/// <summary>
/// One bone carrying stored IK configuration, with the bones its solver moves
/// — the endpoint's declared joints and twists for Two Joint, or the parents
/// CCD walks into at the configured depth.
/// </summary>
public readonly record struct IkConfiguredChain(
    IBone Endpoint,
    Poser.Domain.Posing.IkChainConfig Config,
    IReadOnlyList<string> Bones);

/// <summary>
/// Stores and applies bone transform changes and inverse-kinematics configuration.
/// </summary>
public interface IBonePosingService : IDisposable
{
    void SetIkImportSuppressed(string actorKey, bool suppressed);
    /// <summary>
    /// Get the pose info for a skeleton.
    /// </summary>
    SkeletonPoseInfo GetPoseInfo(ISkeleton skeleton);

    /// <summary>
    /// Apply a transform to a bone. Calculates delta from original and stacks it.
    /// </summary>
    /// <param name="bone">The bone to transform.</param>
    /// <param name="newTransform">The new absolute transform.</param>
    /// <param name="originalTransform">The original transform before modification.</param>
    void ApplyTransform(IBone bone, Transform newTransform, Transform originalTransform);

    /// <summary>Limit a translation step to the active FABRIK/Rope span's reach.
    /// Authored writes also remove any existing excess; UI steps start at the reachable position.</summary>
    System.Numerics.Vector3 ClampIkTranslation(IBone bone, System.Numerics.Vector3 delta,
        bool fromAuthoredBaseline = false, System.Numerics.Vector3? inputPosition = null) => delta;

    /// <summary>Convert a displayed model-space target to the native pre-reparent apply frame.</summary>
    Transform ToApplySpace(IBone bone, Transform visible) => visible;

    /// <summary>
    /// Check if a bone has any pose modifications.
    /// </summary>
    bool HasModifications(IBone bone);

    /// <summary>
    /// Get the current transform modification for a bone (if any).
    /// </summary>
    Transform? GetModification(IBone bone);

    /// <summary>Captures the complete ordered pose stack for transform history.</summary>
    IReadOnlyList<BonePoseTransformInfo> CapturePoseStacks(IBone bone);

    /// <summary>
    /// Restores interactive stacks from a historical snapshot without replacing
    /// current named layers such as expression blending.
    /// </summary>
    void RestorePoseStacks(IBone bone, IReadOnlyList<BonePoseTransformInfo> stacks);

    /// <summary>The bone's current chain configuration (stored value or its
    /// defaults); null when IK cannot be armed here at all — a virtual bone,
    /// or a bone with no parent for CCD to walk into.</summary>
    Poser.Domain.Posing.IkChainConfig? GetIkConfiguration(IBone bone);
    Poser.Domain.Posing.HeldTarget? CaptureWorldTarget(IBone bone);
    Poser.Domain.Posing.FabrikTarget? CaptureFabrikTarget(IBone endpoint,
        Poser.Domain.Posing.IkTargetMode mode, BoneId? bone = null, SelectionId? entity = null) => null;
    Poser.Domain.Posing.IkChainConfig PrepareIkConfiguration(IBone endpoint, Poser.Domain.Posing.IkChainConfig config) => config;
    Poser.Domain.Posing.IkChainConfig? SnapshotFabrik(IBone endpoint, bool modelSpace = false) => GetIkConfiguration(endpoint);
    string? RestoreFabrik(IBone endpoint, Poser.Domain.Posing.IkChainConfig config) => SetIkConfiguration(endpoint, config);

    /// <summary>Every bone of the skeleton that carries stored IK
    /// configuration, armed or not, each with the bones its solver moves.
    /// One enumeration per skeleton is what keeps the overlay and any
    /// all-on/all-off control off a per-bone probe now that CCD can be armed
    /// on any bone.</summary>
    IReadOnlyList<IkConfiguredChain> GetIkChains(ISkeleton skeleton);

    /// <summary>Validates and stores the chain configuration; returns null
    /// on success or the rejection reason. Entering Fixed mode or enabling
    /// a Fixed chain captures the current effective target; disabling
    /// retains tuning but clears the capture.</summary>
    string? SetIkConfiguration(IBone bone, Poser.Domain.Posing.IkChainConfig config);

    /// <summary>Whether the endpoint's mandatory Two Joint chain resolves
    /// exactly on its own skeleton and partial.</summary>
    bool IsIkTwoJointAvailable(IBone bone);

    /// <summary>Points the chain at another bone (Bone mode): the endpoint
    /// keeps the offset it has from that bone now and follows it. Null on
    /// success, else the refusal.</summary>
    string? SetIkBoneTarget(IBone endpoint, IBone target);

    /// <summary>The bone a Bone-mode chain follows, if one was picked.</summary>
    IBone? GetIkBoneTarget(IBone endpoint);

    string? SetIkEntityTarget(IBone endpoint, SelectionId target);
    SelectionId? GetIkEntityTarget(IBone endpoint);

    /// <summary>Disables and clears every chain configuration of the
    /// skeleton (Reset All).</summary>
    void ClearIkConfigurations(ISkeleton skeleton);

    /// <summary>
    /// True when any bone on the skeleton has IK enabled (used to guard the
    /// post-import face reconcile, which would fight live IK).
    /// </summary>
    bool HasEnabledIk(ISkeleton skeleton);

    /// <summary>
    /// Register a skeleton for cache updates in the FinalizeSkeletons hook.
    /// Call this for skeletons with visible overlays or active gizmo manipulation.
    /// </summary>
    void RegisterSkeletonForCacheUpdate(ISkeleton skeleton);

    /// <summary>
    /// Keeps a skeleton in the APPLY pass for one frame so that
    /// <see cref="IBone.LastRawTransform"/> is refreshed for every one of its
    /// bones. Only the apply pass writes that cache, and the pass only visits
    /// skeletons that already carry a stack, an armed chain, or a registered
    /// batch — so a skeleton nobody has posed yet reports the value it was
    /// built with, forever. An operation that reads a raw basis across several
    /// frames (a bake settling) re-requests every tick it waits.
    ///
    /// The lease is one frame, and holds nothing: no stack is created, no
    /// action is queued, and the skeleton drops straight back out when the
    /// requests stop.
    /// </summary>
    void RequestRawTransformRefresh(ISkeleton skeleton);

    /// <summary>Runs after each bone's transforms are refreshed. A null action
    /// requests just the refresh. Completion runs inside the hook and can only
    /// record the result or queue work. Set byName only for actions that find
    /// each bone by partial and name after a redraw.</summary>
    void RegisterTransitiveAction(ISkeleton skeleton, Action<IBone, BonePoseInfo>? action,
        Action<bool>? completed = null, bool byName = false);

    /// <summary>
    /// Linked bones (Anamnesis parity): posing one bone in a link set (both
    /// eyes; Viera ear-variant chains) applies the same delta to the others.
    /// Default on; per-session toggle.
    /// </summary>
    bool LinkedBonesEnabled { get; }
    bool LinkedBonesSuppressed { get; set; }

}
