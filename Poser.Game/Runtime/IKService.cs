using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Game;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.Havok.Animation.Rig;
using FFXIVClientStructs.Havok.Common.Base.Container.Array;
using FFXIVClientStructs.Havok.Common.Base.Math.Quaternion;
using FFXIVClientStructs.Havok.Common.Base.Math.Vector;
using Poser.Domain.Posing;
using Poser.Game.Core;
using Poser.Game.Entities;
using Poser.Game.Natives;

namespace Poser.Game;

/// <summary>
/// Native Havok IK solving, based on Brio's IKService. Every solve fully
/// re-initializes the shared native buffers from the request, so no gain,
/// index, axis, limit, enforcement, or target can leak from a previously
/// solved chain.
/// </summary>
public unsafe class IKService : IDisposable
{
    internal event Action? BeforeCollisions;

    /// <summary>Adds the bones that switched-on IK colliders are parented to. The apply
    /// pass poses those bones' skeletons before a chain that collides with them.
    /// Set by <see cref="Poser.Game.Transforms.ParentFollowTick"/>.</summary>
    internal Action<List<IBone>>? ColliderParentSource;
    private readonly IPluginLog _log;
    private readonly Overlays.OverlayNodeService _overlays;

    // Native function pointers
    private delegate* unmanaged<hkaCCDSolver*, int, float, void> _ccdSolverCtr;
    private delegate* unmanaged<hkaCCDSolver*, byte*, hkArray<CCDIKConstraint>*, hkaPose*, byte*> _ccdSolverSolve;
    private delegate* unmanaged<byte*, TwoJointIKSetup*, hkaPose*, byte*> _twoJointSolverSolve;

    // Allocated memory for solver structs
    private (nint Aligned, nint Unaligned) _solverAddr;
    private (nint Aligned, nint Unaligned) _ccdConstraintAddr;
    private (nint Aligned, nint Unaligned) _twoJointSetupAddr;

    private bool _initialized = false;

    // Per-solve chain scratch; see GetBonesToDepth for the reuse contract.
    private readonly List<IBone> _chainBuffer = new();

    public IKService(ISigScanner scanner, IPluginLog log, Overlays.OverlayNodeService overlays)
    {
        _overlays = overlays;
        _log = log;

        try
        {
            // Scan for native Havok IK solver functions. All three patterns are
            // Brio's verbatim (Brio/Game/Posing/IKService.cs:26-28): the CCD
            // solver constructor, its solve entry, and the two-joint solve.
            _ccdSolverCtr = (delegate* unmanaged<hkaCCDSolver*, int, float, void>)
                scanner.ScanText(Poser.Game.Natives.NativeSignatures.hkaCcdIkSolver_ctor);
            _ccdSolverSolve = (delegate* unmanaged<hkaCCDSolver*, byte*, hkArray<CCDIKConstraint>*, hkaPose*, byte*>)
                scanner.ScanText(Poser.Game.Natives.NativeSignatures.hkaCcdIkSolver_solve);
            _twoJointSolverSolve = (delegate* unmanaged<byte*, TwoJointIKSetup*, hkaPose*, byte*>)
                scanner.ScanText(Poser.Game.Natives.NativeSignatures.hkaTwoJointsIkSolver_solve);

            // Allocate aligned memory for solver structs (16-byte aligned for SIMD)
            _solverAddr = NativeHelpers.AllocateAlignedMemory(sizeof(hkaCCDSolver), 16);
            _ccdConstraintAddr = NativeHelpers.AllocateAlignedMemory(sizeof(CCDIKConstraint), 16);
            _twoJointSetupAddr = NativeHelpers.AllocateAlignedMemory(sizeof(TwoJointIKSetup), 16);

            // Initialize TwoJoint setup with defaults
            TwoJointIKSetup* setup = (TwoJointIKSetup*)_twoJointSetupAddr.Aligned;
            *setup = new TwoJointIKSetup();

            _initialized = true;
            _log.Debug("IKService: Initialized with native Havok solvers");
        }
        catch (Exception ex)
        {
            _log.Warning($"IKService: Failed to initialize - IK will be disabled. Error: {ex.Message}");
            _initialized = false;
        }
    }

    /// <summary>
    /// Solves the endpoint's chain toward the request. Returns early when
    /// initialization or pose resolution is unavailable. The pose comes from the
    /// endpoint's own slot skeleton, keeping raw pointers out of the public API.
    /// </summary>
    public void Solve(IBone endpoint, in IkSolveRequest request, Quaternion? handBeforeEdit = null)
    {
        if (!_initialized || !request.Config.Enabled)
            return;

        var pose = GetHavokPose(endpoint);
        if (pose == null)
        {
            _log.Debug($"IKService: No havok pose for bone {endpoint.BoneName} (partial {endpoint.PartialId})");
            return;
        }

        Quaternion? shoulderOffset = null;
        Quaternion carriedArm = default;
        Quaternion? wristOffset = null;
        Quaternion handInForearm = default;
        if (request.Config.Solver == IkSolver.Ccd)
            SolveCcd(pose, endpoint, request);
        else if (request.Config.Solver is IkSolver.Fabrik or IkSolver.Rope)
            SolveFabrik(pose, endpoint, request);
        else if (request.Chain.TwoJointAvailable)
        {
            var chain = request.Chain;
            // Measure changes from the authored pose. The hand may already
            // have turned in the pose stack before Two Joint runs.
            if (request.Config.EnforceEndRotation && chain.Wrist >= 0 &&
                ReadModelSpace(pose, chain.SecondJoint, out _, out var lower) &&
                ReadModelSpace(pose, chain.EndBone, out _, out var end) &&
                ReadModelSpace(pose, chain.Wrist, out _, out var original))
            {
                var inverse = Quaternion.Inverse(lower);
                handInForearm = inverse * (handBeforeEdit ?? end);
                wristOffset = inverse * original;
            }
            if (chain.Clavicle >= 0 &&
                ReadModelSpace(pose, chain.Clavicle, out var pivot, out var collar) &&
                ReadModelSpace(pose, chain.FirstJoint, out var shoulder, out var upper) &&
                ReadModelSpace(pose, chain.EndBone, out var hand, out _))
            {
                var swing = ArmReach.CollarTurn(pivot, shoulder, hand, request.Target);
                // Shoulder is a child of Arm on the character skeleton. Keep its
                // authored rotation relative to Arm before Havok turns the chain.
                if (chain.FirstTwist >= 0 && ReadModelSpace(pose, chain.FirstTwist, out _, out var helper))
                {
                    shoulderOffset = Quaternion.Inverse(upper) * helper;
                    carriedArm = swing * upper;
                }
                if (swing != Quaternion.Identity)
                    WriteModelSpace(pose, chain.Clavicle, pivot, Quaternion.Normalize(swing * collar));
            }
            SolveTwoJoint(pose, request);
        }
        else
            return;
        var approach = request.Config is { Solver: IkSolver.TwoJoint, EnforceEndRotation: true }
            ? request.Config.TargetMode == IkTargetMode.World
                ? request.Config.WorldAnchor?.Approach : request.Config.Surface?.Capture.Approach
            : null;
        if (request.Config is not { Solver: IkSolver.Fabrik or IkSolver.Rope, Fabrik: not null }
            && (approach != null || MathF.Abs(request.Config.SwivelDegrees) > 0.01f))
            ApplySwivel(pose, endpoint, request, approach);

        // Shoulder follows Arm through the whole bend. Remove half of the roll
        // that Arm acquired relative to the moving clavicle, including swivel.
        if (shoulderOffset is { } relative &&
            ReadModelSpace(pose, request.Chain.FirstJoint, out _, out var solvedArm) &&
            ReadModelSpace(pose, request.Chain.FirstTwist, out var joint, out _))
        {
            var unwind = HalfTwist(Quaternion.Inverse(solvedArm) * carriedArm);
            WriteModelSpace(pose, request.Chain.FirstTwist, joint, Quaternion.Normalize(solvedArm * unwind * relative));
        }

        // Wrist and Hand are children of Forearm. Let Wrist share hand roll
        // around the forearm axis while Hand keeps the entire bend.
        if (wristOffset is { } offset &&
            ReadModelSpace(pose, request.Chain.SecondJoint, out _, out var forearm) &&
            ReadModelSpace(pose, request.Chain.EndBone, out _, out var palm) &&
            ReadModelSpace(pose, request.Chain.Wrist, out var wrist, out _))
        {
            var turn = Quaternion.Inverse(handInForearm) * (Quaternion.Inverse(forearm) * palm);
            WriteModelSpace(pose, request.Chain.Wrist, wrist, Quaternion.Normalize(forearm * HalfTwist(turn) * offset));
        }
    }

    private static Quaternion HalfTwist(Quaternion turn)
    {
        // Both arms run along local X. A 180 degree bend has no unique twist.
        var twist = new Quaternion(turn.X, 0, 0, turn.W);
        return twist.LengthSquared() < 1e-10f ? Quaternion.Identity
            : Quaternion.Slerp(Quaternion.Identity, Quaternion.Normalize(twist), .5f);
    }

    // ── model-space access shared by the managed passes ─────────────────

    private static bool ReadModelSpace(hkaPose* pose, int boneIndex, out Vector3 position, out Quaternion rotation)
    {
        var entry = Poser.Game.Entities.NativePoseRead.Model(pose, boneIndex);
        if (entry == null)
        {
            position = default;
            rotation = Quaternion.Identity;
            return false;
        }
        position = new Vector3(entry->Translation.X, entry->Translation.Y, entry->Translation.Z);
        rotation = new Quaternion(entry->Rotation.X, entry->Rotation.Y, entry->Rotation.Z, entry->Rotation.W);
        return true;
    }

    /// <summary>Writes one bone's place and rotation, root to tip order:
    /// each write propagates, so what hangs off a chain bone but is not
    /// itself in the chain (a twist, the fingers past the hand) follows
    /// from its own local pose, and the next chain bone's own write then
    /// overrides what that propagation guessed for it.</summary>
    private static void WriteModelSpace(hkaPose* pose, int boneIndex, Vector3 position, Quaternion rotation)
    {
        var entry = pose->AccessBoneModelSpace(boneIndex, hkaPose.PropagateOrNot.Propagate);
        if (entry == null)
            return;
        entry->Translation = position.ToHavok();
        entry->Rotation = *(hkQuaternionf*)(&rotation);
    }

    internal static Quaternion FromTo(Vector3 from, Vector3 to)
    {
        float fl = from.Length(), tl = to.Length();
        if (fl < 1e-6f || tl < 1e-6f)
            return Quaternion.Identity;
        from /= fl;
        to /= tl;
        float dot = Math.Clamp(Vector3.Dot(from, to), -1f, 1f);
        if (dot > 0.99999f)
            return Quaternion.Identity;
        if (dot < -0.99999f)
        {
            var any = MathF.Abs(from.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY;
            var perpendicular = Vector3.Normalize(Vector3.Cross(from, any));
            return Quaternion.CreateFromAxisAngle(perpendicular, MathF.PI);
        }
        var axis = Vector3.Normalize(Vector3.Cross(from, to));
        return Quaternion.CreateFromAxisAngle(axis, MathF.Acos(dot));
    }

    // ── FABRIK ──────────────────────────────────────────────────────────

    /// <summary>Apply authored spans around the selected handle. FABRIK bends
    /// them; Rope hangs them. Both write in native parent-first order.</summary>
    private void SolveFabrik(hkaPose* pose, IBone endpoint, in IkSolveRequest request)
    {
        if (request.Config.Fabrik is { } control && request.RootTarget is { } rootTarget)
            SolveFabrikControl(pose, endpoint, request, control, rootTarget);
    }

    private void SolveFabrikControl(hkaPose* pose, IBone endpoint, in IkSolveRequest request,
        FabrikControl control, Vector3 root)
    {
        var bones = control.Bones.Select(b => endpoint.Skeleton.Bones.FirstOrDefault(
            live => live.PartialId == b.Partial && live.BoneName == b.Name)).ToArray();
        if (bones.Any(b => b == null) || request.TipTarget is not { } tip) return;
        var source = control.Bones.Select(b => b.Position).ToArray();
        var positions = request.Config.Solver == IkSolver.Rope ? source.ToArray()
            : FabrikSolver.Solve(source, control.HandleIndex, root, tip, request.Target,
                request.Config.CcdIterations);
        if (request.Config.Solver == IkSolver.Rope)
        {
            var handle = FabrikSolver.ClampHandle(source, control.HandleIndex, root, tip, request.Target);
            var down = WorldDownInModelSpace(endpoint);
            if (control.HandleIndex > 0)
                RopeSolver.Solve(source.Take(control.HandleIndex + 1).ToArray(), root, handle, down)
                    .CopyTo(positions, 0);
            if (control.HandleIndex < source.Length - 1)
            {
                var children = RopeSolver.Solve(source.Skip(control.HandleIndex).Reverse().ToArray(), tip, handle, down);
                Array.Reverse(children);
                children.CopyTo(positions, control.HandleIndex);
            }
        }
        var swivel = request.Config.SwivelDegrees;
        void Swivel(Vector3[] values, int first, int last)
        {
            var axis = values[last] - values[first];
            var spin = axis.LengthSquared() < 1e-10f ? Quaternion.Identity :
                Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis),
                    (swivel - control.SwivelBaseline) * MathF.PI / 180f);
            for (int i = first + 1; i < last; i++)
                values[i] = values[first] + Vector3.Transform(values[i] - values[first], spin);
        }
        Swivel(positions, 0, control.HandleIndex);
        Swivel(positions, control.HandleIndex, positions.Length - 1);
        bool collisionSolved = false;
        if (request.Config.Collisions && endpoint.Skeleton is Skeleton collisionSkeleton)
        {
            try { BeforeCollisions?.Invoke(); }
            catch (Exception error) { _log.Error(error, "Could not update collider parents before IK"); }
            var colliders = _overlays.Nodes.Where(n => n.IsValid && n.State.Collider is { Enabled: true })
                .Select(n => (n.Id, n.State.Collider!)).ToArray();
            var model = collisionSkeleton.GetModelMatrix();
            if (Matrix4x4.Invert(model, out var inverse))
            {
                var world = positions.Select(p => Vector3.Transform(p, model)).ToArray();
                var restWorld = source.Select(p => Vector3.Transform(p, model)).ToArray();
                // Swivel is an authored change, so a new collision continuation
                // starts from that rotated route, not the pre-swivel capture.
                Swivel(restWorld, 0, control.HandleIndex);
                Swivel(restWorld, control.HandleIndex, restWorld.Length - 1);
                request.CollisionState?.Solve(world, control.HandleIndex, colliders,
                    request.Config.CollisionRadius,
                    request.Config.Solver == IkSolver.Rope ? -Vector3.UnitY : null, restWorld);
                collisionSolved = request.CollisionState != null && colliders.Length > 0;
                for (int i = 0; i < positions.Length; i++) positions[i] = Vector3.Transform(world[i], inverse);
            }
        }
        for (int i = 0; i < positions.Length; i++)
        {
            var rotation = i == control.HandleIndex && request.Config.TargetMode == IkTargetMode.Actor
                ? request.TargetRotation : control.Bones[i].Rotation;
            if (i < positions.Length - 1)
                rotation = collisionSolved
                    ? request.CollisionState!.ResolveRotation(i, source[i + 1] - source[i], positions[i + 1] - positions[i], rotation)
                    : Quaternion.Normalize(FromTo(source[i + 1] - source[i], positions[i + 1] - positions[i]) * rotation);
            if (i == control.HandleIndex && request.Config.TargetMode != IkTargetMode.Actor && request.Config.HoldRotation)
                rotation = request.TargetRotation;
            WriteModelSpace(pose, bones[i]!.BoneIndex, positions[i], rotation);
        }
    }

    // ── the rope ────────────────────────────────────────────────────────

    /// <summary>World down in the skeleton's model space: the actor's draw
    /// object rotation undone. Model −Y when the actor cannot be read.</summary>
    private static Vector3 WorldDownInModelSpace(IBone endpoint)
    {
        var charaBase = SlotCharacterBases.Resolve(
            endpoint.Skeleton.Actor.Address, endpoint.Skeleton.Slot);
        if (charaBase == null)
            return -Vector3.UnitY;
        var raw = charaBase->DrawObject.Object.Rotation;
        var rotation = new Quaternion(raw.X, raw.Y, raw.Z, raw.W);
        float length = rotation.LengthSquared();
        if (!float.IsFinite(length) || length < 1e-6f)
            return -Vector3.UnitY;
        return Vector3.Normalize(Vector3.Transform(
            -Vector3.UnitY, Quaternion.Inverse(Quaternion.Normalize(rotation))));
    }

    // ── the swivel ──────────────────────────────────────────────────────

    /// <summary>Spins the solved chain about the line from its first joint
    /// to its tip: the tip stays put, the bones between swing round it —
    /// the pole angle of an elbow or knee, or of any chain. The tip keeps
    /// the rotation the solver enforced, else it turns with the rest.</summary>
    private void ApplySwivel(hkaPose* pose, IBone endpoint, in IkSolveRequest request, Vector3? approach)
    {
        List<IBone> bones;
        if (request.Config.Solver == IkSolver.TwoJoint)
        {
            bones = _chainBuffer;
            bones.Clear();
            var current = endpoint;
            while (current != null && bones.Count < 8)
            {
                bones.Add(current);
                if (current.BoneIndex == request.Chain.FirstJoint)
                    break;
                current = current.ParentBone;
            }
            if (bones.Count < 2 || bones[^1].BoneIndex != request.Chain.FirstJoint)
                return;
        }
        else
        {
            bones = GetBonesToDepth(endpoint, request.Config.CcdDepth, true);
            if (bones.Count < 2)
                return;
        }
        int count = bones.Count;
        int startIndex = bones[count - 1].BoneIndex;
        int endIndex = bones[0].BoneIndex;
        if (!ReadModelSpace(pose, startIndex, out var start, out _)
            || !ReadModelSpace(pose, endIndex, out var end, out _))
            return;
        var axis = end - start;
        if (axis.LengthSquared() < 1e-10f)
            return;
        axis = Vector3.Normalize(axis);
        float angle = request.Config.SwivelDegrees * MathF.PI / 180f;
        if (approach is { } local && ReadModelSpace(pose, request.Chain.SecondJoint, out var elbow, out _))
        {
            // Rotating the elbow about shoulder-to-wrist keeps the palm in place. Match the
            // forearm direction chosen at placement first, then add the user's Swivel.
            var forearm = Vector3.Cross(axis, end - elbow);
            var desired = Vector3.Cross(axis, Vector3.Transform(local, request.TargetRotation));
            if (forearm.LengthSquared() > 1e-8f && desired.LengthSquared() > 1e-8f)
                angle += MathF.Atan2(Vector3.Dot(axis, Vector3.Cross(forearm, desired)), Vector3.Dot(forearm, desired));
        }
        var spin = Quaternion.CreateFromAxisAngle(axis, angle);
        bool keepEndRotation = request.Config.Solver == IkSolver.TwoJoint && request.Config.EnforceEndRotation;
        // The whole chain is read BEFORE anything is written: a write
        // propagates, so a child read afterwards comes back already spun
        // by its parent and would be spun again (compounded down the
        // chain, 2026-09-02).
        Span<int> indices = count <= 8 ? stackalloc int[count] : new int[count];
        Span<Vector3> positions = count <= 8 ? stackalloc Vector3[count] : new Vector3[count];
        Span<Quaternion> rotations = count <= 8 ? stackalloc Quaternion[count] : new Quaternion[count];
        for (int i = 0; i < count; i++)
        {
            indices[i] = bones[i].BoneIndex;
            if (!ReadModelSpace(pose, indices[i], out positions[i], out rotations[i]))
                return;
        }
        // Root to tip.
        for (int i = count - 1; i >= 0; i--)
        {
            var swung = i == count - 1
                ? positions[i]
                : start + Vector3.Transform(positions[i] - start, spin);
            var turned = i == 0 && keepEndRotation
                ? rotations[i]
                : Quaternion.Normalize(spin * rotations[i]);
            WriteModelSpace(pose, indices[i], swung, turned);
        }
    }

    /// <summary>
    /// Resolves the havok pose that owns the given bone through its OWN slot
    /// skeleton (slot-exact — an armed weapon bone solves against the weapon
    /// skeleton, never the Character skeleton). Pose 0 matches
    /// BonePosingService's usage.
    /// </summary>
    private static hkaPose* GetHavokPose(IBone bone)
    {
        var charaBase = SlotCharacterBases.Resolve(
            bone.Skeleton.Actor.Address,
            bone.Skeleton.Slot);
        if (charaBase == null)
            return null;

        var gameSkeleton = charaBase->Skeleton;
        if (gameSkeleton == null || bone.PartialId >= gameSkeleton->PartialSkeletonCount)
            return null;

        return gameSkeleton->PartialSkeletons[bone.PartialId].GetHavokPose(0);
    }

    private void SolveCcd(hkaPose* pose, IBone endpoint, in IkSolveRequest request)
    {
        // CCD walks same-slot parents from the endpoint; depth clamps to
        // the available chain.
        var boneList = GetBonesToDepth(endpoint, request.Config.CcdDepth, true);
        if (boneList.Count <= 1)
            return;

        var startBone = (short)boneList[^1].BoneIndex;
        var endBone = (short)boneList[0].BoneIndex;

        // The solver receives the CONFIGURED gain; the constraint buffer is
        // fully rewritten so nothing leaks from a previous solve.
        hkaCCDSolver* ccdSolver = (hkaCCDSolver*)_solverAddr.Aligned;
        _ccdSolverCtr(ccdSolver, request.Config.CcdIterations, request.Config.CcdGain);

        CCDIKConstraint* constraint = (CCDIKConstraint*)_ccdConstraintAddr.Aligned;
        *constraint = default;
        constraint->StartBone = startBone;
        constraint->EndBone = endBone;
        constraint->Target.X = request.Target.X;
        constraint->Target.Y = request.Target.Y;
        constraint->Target.Z = request.Target.Z;
        constraint->Target.W = 0f;

        var constraints = new hkArray<CCDIKConstraint>
        {
            Length = 1,
            CapacityAndFlags = 1,
            Data = constraint
        };

        byte notSure = 0;
        _ccdSolverSolve(ccdSolver, &notSure, &constraints, pose);
    }

    private void SolveTwoJoint(hkaPose* pose, in IkSolveRequest request)
    {
        var config = request.Config;
        var chain = request.Chain;

        // EVERY field is re-initialized per solve (indices, twists, gains,
        // hinge cosines, axis, targets, enforcement) — the shared buffer can
        // never carry a previous chain's values.
        TwoJointIKSetup* setup = (TwoJointIKSetup*)_twoJointSetupAddr.Aligned;
        *setup = new TwoJointIKSetup();
        setup->FirstJointIdx = chain.FirstJoint;
        setup->SecondJointIdx = chain.SecondJoint;
        setup->EndBoneIdx = chain.EndBone;
        setup->FirstJointTwistIdx = chain.FirstTwist;
        setup->SecondJointTwistIdx = chain.SecondTwist;
        setup->FirstJointIkGain = config.FirstJointGain;
        setup->SecondJointIkGain = config.SecondJointGain;
        setup->EndJointIkGain = config.EndJointGain;
        // Havok stores hinge limits as cosines: cos(min°) and cos(max°) —
        // the 0..180° defaults produce the native 1/-1 defaults exactly.
        setup->CosineMinHingeAngle = MathF.Cos(config.HingeMinDegrees * MathF.PI / 180f);
        setup->CosineMaxHingeAngle = MathF.Cos(config.HingeMaxDegrees * MathF.PI / 180f);
        setup->HingeAxisLS = new Vector4(config.HingeAxis, 0);
        setup->EndTargetMS = new Vector4(request.Target, 0);
        setup->EndTargetRotationMS = request.TargetRotation;
        setup->EnforceEndPosition = true;
        setup->EnforceEndRotation = config.EnforceEndRotation;

        byte notSure = 0;
        _twoJointSolverSolve(&notSure, setup, pose);
    }

    /// <summary>
    /// Gets a list of bones going up the hierarchy from the given bone.
    /// </summary>
    private List<IBone> GetBonesToDepth(IBone bone, int depth, bool includeSelf)
    {
        // Reused by CCD and swivel. Callers must finish reading it before
        // another solve; concurrent or re-entrant solves are unsupported.
        var result = _chainBuffer;
        result.Clear();
        if (includeSelf)
            result.Add(bone);

        var current = bone.ParentBone;
        while (current != null && result.Count < depth + 1)
        {
            // Native indices belong to the endpoint's one Havok pose.
            if (current.PartialId != bone.PartialId || !ReferenceEquals(current.Skeleton, bone.Skeleton)) break;
            result.Add(current);
            current = current.ParentBone;
        }
        return result;
    }

    public void Dispose()
    {
        // Refuse later solves before freeing. This flag does not wait for a
        // solve already in progress; the owner must stop native callbacks first.
        var wasInitialized = _initialized;
        _initialized = false;

        if (wasInitialized)
        {
            NativeHelpers.FreeAlignedMemory(_solverAddr);
            NativeHelpers.FreeAlignedMemory(_ccdConstraintAddr);
            NativeHelpers.FreeAlignedMemory(_twoJointSetupAddr);
        }
        GC.SuppressFinalize(this);
    }

    // Native struct definitions

    [StructLayout(LayoutKind.Explicit, Size = 0x18)]
    private struct hkaCCDSolver
    {
        [FieldOffset(NativeFields.HkaCcdSolver_Vtbl)] public nint vtbl;
        [FieldOffset(NativeFields.HkaCcdSolver_Iterations)] public uint Iterations;
        [FieldOffset(NativeFields.hkaCCDSolver_Gain)] public float Gain;
    }

    [StructLayout(LayoutKind.Explicit, Size = 0x20)]
    private struct CCDIKConstraint
    {
        [FieldOffset(NativeFields.HkaCcdConstraint_StartBone)] public short StartBone;
        [FieldOffset(NativeFields.CCDIKConstraint_EndBone)] public short EndBone;
        [FieldOffset(NativeFields.CCDIKConstraint_Target)] public hkVector4f Target;
    }

    [StructLayout(LayoutKind.Explicit, Size = 0x82)]
    private struct TwoJointIKSetup
    {
        [FieldOffset(NativeFields.HkaTwoJointsSetup_FirstJointIdx)] public short FirstJointIdx;
        [FieldOffset(NativeFields.TwoJointIKSetup_SecondJointIdx)] public short SecondJointIdx;
        [FieldOffset(NativeFields.TwoJointIKSetup_EndBoneIdx)] public short EndBoneIdx;
        [FieldOffset(NativeFields.TwoJointIKSetup_FirstJointTwistIdx)] public short FirstJointTwistIdx;
        [FieldOffset(NativeFields.TwoJointIKSetup_SecondJointTwistIdx)] public short SecondJointTwistIdx;
        [FieldOffset(NativeFields.TwoJointIKSetup_HingeAxisLS)] public Vector4 HingeAxisLS;
        [FieldOffset(NativeFields.TwoJointIKSetup_CosineMaxHingeAngle)] public float CosineMaxHingeAngle;
        [FieldOffset(NativeFields.TwoJointIKSetup_CosineMinHingeAngle)] public float CosineMinHingeAngle;
        [FieldOffset(NativeFields.TwoJointIKSetup_FirstJointIkGain)] public float FirstJointIkGain;
        [FieldOffset(NativeFields.TwoJointIKSetup_SecondJointIkGain)] public float SecondJointIkGain;
        [FieldOffset(NativeFields.TwoJointIKSetup_EndJointIkGain)] public float EndJointIkGain;
        [FieldOffset(NativeFields.TwoJointIKSetup_EndTargetMS)] public Vector4 EndTargetMS;
        [FieldOffset(NativeFields.TwoJointIKSetup_EndTargetRotationMS)] public Quaternion EndTargetRotationMS;
        [FieldOffset(NativeFields.TwoJointIKSetup_EndBoneOffsetLS)] public Vector4 EndBoneOffsetLS;
        [FieldOffset(NativeFields.TwoJointIKSetup_EndBoneRotationOffsetLS)] public Quaternion EndBoneRotationOffsetLS;
        [FieldOffset(NativeFields.TwoJointIKSetup_EnforceEndPosition)] public bool EnforceEndPosition;
        [FieldOffset(NativeFields.TwoJointIKSetup_EnforceEndRotation)] public bool EnforceEndRotation;

        public TwoJointIKSetup()
        {
            FirstJointIdx = -1;
            SecondJointIdx = -1;
            EndBoneIdx = -1;
            FirstJointTwistIdx = -1;
            SecondJointTwistIdx = -1;
            HingeAxisLS = Vector4.Zero;
            CosineMaxHingeAngle = -1f;
            CosineMinHingeAngle = 1f;
            FirstJointIkGain = 1f;
            SecondJointIkGain = 1f;
            EndJointIkGain = 1f;
            EndTargetMS = Vector4.Zero;
            EndTargetRotationMS = Quaternion.Identity;
            EndBoneOffsetLS = Vector4.Zero;
            EndBoneRotationOffsetLS = Quaternion.Identity;
            EnforceEndPosition = true;
            EnforceEndRotation = false;
        }
    }
}
