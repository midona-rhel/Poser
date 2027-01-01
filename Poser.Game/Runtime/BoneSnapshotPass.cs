using System;
using System.Collections.Generic;
using System.Numerics;
using System.Linq;
using Dalamud.Game;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.Havok.Animation.Rig;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;
using FFXIVClientStructs.Havok.Common.Base.Math.Quaternion;
using FFXIVClientStructs.Havok.Common.Base.Math.Vector;
using Poser.Domain.Posing;
using Poser.Domain.Transforms;
using Poser.Domain.Identity;
using Poser.Application.Lifecycle;
using Poser.Game.Entities;
using Poser.Game.Services;

using GameSkeleton = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Skeleton;

namespace Poser.Game;

/// <summary>
/// The native finalize snapshot: the FinalizeSkeletons hook, which copies
/// the engine's final bone transforms into the caches readers use — only for
/// skeletons the apply pass visited or a reader registered, and only bones a
/// reader touched recently once a build has been seeded — and ends the
/// posing interval's transitive batches.
/// </summary>
internal sealed unsafe class BoneSnapshotPass : IDisposable
{
    private readonly IPluginLog _log;
    private readonly IGPoseService _gPoseService;
    private readonly ISkeletonService _skeletonService;
    private readonly IActorManager _actorManager;
    private readonly BoneApplyPass _apply;
    private readonly TransitiveActionScheduler _transitive;

    // Hook for finalizing skeletons before rendering (takes final snapshot)
    private delegate void FinalizeSkeletonsDelegate(nint a1);
    private Hook<FinalizeSkeletonsDelegate>? _finalizeSkeletonsHook;

    // Track which slot skeletons need cache updates (visible overlays, active gizmo, etc.)
    private readonly HashSet<SkeletonKey> _skeletonsToUpdateCache = new();

    // Reading a skeleton can change both live sets. Copy their union before the walk.
    private readonly HashSet<SkeletonKey> _requested = [];
    private bool _finalizeDetourFaultLogged;

    public BoneSnapshotPass(
        IPluginLog log,
        IGPoseService gPoseService,
        ISkeletonService skeletonService,
        IActorManager actorManager,
        BoneApplyPass apply,
        TransitiveActionScheduler transitive)
    {
        _log = log;
        _gPoseService = gPoseService;
        _skeletonService = skeletonService;
        _actorManager = actorManager;
        _apply = apply;
        _transitive = transitive;
    }

    /// <summary>Installs and enables the FinalizeSkeletons hook. Called once
    /// the owner has built everything the detour reads.</summary>
    public void InstallHook(IGameInteropProvider hooking, ISigScanner scanner)
    {
        // Hook FinalizeSkeletons - called before rendering, takes final snapshot
        try
        {
            var finalizeSkeletonsAddress = scanner.ScanText(Poser.Game.Natives.NativeSignatures.RenderManager_Render) /* Brio 0.8 sig; JMP in Framework.TaskRenderGraphicsRender */;
            _finalizeSkeletonsHook = hooking.HookFromAddress<FinalizeSkeletonsDelegate>(finalizeSkeletonsAddress, FinalizeSkeletonsDetour);
            _finalizeSkeletonsHook.Enable();
            _log.Debug("BonePosingService: FinalizeSkeletons hook initialized");
        }
        catch (Exception ex)
        {
            _log.Warning($"BonePosingService: Failed to hook FinalizeSkeletons: {ex.Message}");
        }
    }

    public void Register(SkeletonKey key) => _skeletonsToUpdateCache.Add(key);

    public void Unregister(SkeletonKey key) => _skeletonsToUpdateCache.Remove(key);

    public void ClearCacheRequests() => _skeletonsToUpdateCache.Clear();

    /// <summary>
    /// Refreshes requested display caches after the original render callback.
    /// </summary>
    private void FinalizeSkeletonsDetour(nint a1)
    {
        _finalizeSkeletonsHook!.Original(a1);

        // Contain managed exceptions from the snapshot pass. The original
        // native call above and invalid-memory faults are outside this guard.
        try
        {
            FinalizeSkeletons();
        }
        catch (Exception ex)
        {
            if (!_finalizeDetourFaultLogged)
            {
                _finalizeDetourFaultLogged = true;
                _log.Error($"BonePosingService: finalize pass faulted (logged once): {ex}");
            }
        }
    }

    private void FinalizeSkeletons()
    {
        var success = false;
        try
        {
            if (!_gPoseService.IsGPosing)
                return;
            if (BoneSnapshotDemand.Wanted())
                CopyDisplayCaches();
            success = true;
        }
        finally
        {
            _transitive.EndTransitiveActions(success);
        }
    }

    private void CopyDisplayCaches()
    {
        _requested.Clear();
        foreach (var key in _apply.UpdateSet)
            _requested.Add(key);
        foreach (var key in _skeletonsToUpdateCache)
            _requested.Add(key);
        foreach (var key in _requested)
            UpdateSkeletonCache(key);
    }

    private void UpdateSkeletonCache(SkeletonKey slotKey)
    {
        var actor = BoneApplyPass.FindActor(_actorManager, slotKey.Actor);
        if (actor == null)
            return;

        var skeleton = _skeletonService.GetSkeleton(actor, slotKey.Slot) as Skeleton;
        if (skeleton == null || !skeleton.IsValid)
            return;

        var gameSkeleton = skeleton.GetGameSkeletonPointer();
        if (gameSkeleton == null)
            return;

        // Seed all bones once per build, then copy only those read recently.
        bool seedAll = skeleton.SnapshotRevision != skeleton.BuildRevision;

        for (int partialIdx = 0; partialIdx < gameSkeleton->PartialSkeletonCount; partialIdx++)
        {
            var partial = &gameSkeleton->PartialSkeletons[partialIdx];
            var pose = partial->GetHavokPose(0);
            if (pose == null)
                continue;

            var boneMap = skeleton.GetNativeBoneMap(partialIdx, pose);
            // The fallback resolves EVERY bone BY NAME, allocating a managed
            // copy of the native name per bone per frame — the
            // third-of-a-core in the profile if it is what actually runs.
            if (!boneMap.IsValid && _apply.FirstFallback(
                    (skeleton.BuildRevision, partialIdx)))
                _log.Debug(
                    $"Bone snapshot FALLBACK for {skeleton.Actor.Name} " +
                    $"{skeleton.Slot} partial {partialIdx} rev " +
                    $"{skeleton.BuildRevision}: the native map failed " +
                    "validation; resolving " +
                    $"{pose->Skeleton->Bones.Length} bones by name each frame.");
            var boneCount = pose->Skeleton->Bones.Length;
            for (int boneIdx = 0; boneIdx < boneCount; boneIdx++)
            {
                var bone = BoneApplyPass.ResolveNativeBone(skeleton, boneMap, pose, partialIdx, boneIdx);
                if (bone == null)
                    continue;
                if (!seedAll && !bone.TransformWanted)
                    continue;

                var modelSpace = NativePoseRead.Model(pose, boneIdx);
                if (modelSpace != null)
                {
                    bone.LastTransform = new Transform
                    {
                        Position = new Vector3(modelSpace->Translation.X, modelSpace->Translation.Y, modelSpace->Translation.Z),
                        Rotation = new Quaternion(modelSpace->Rotation.X, modelSpace->Rotation.Y, modelSpace->Rotation.Z, modelSpace->Rotation.W),
                        Scale = new Vector3(modelSpace->Scale.X, modelSpace->Scale.Y, modelSpace->Scale.Z)
                    };
                }
            }
        }
        skeleton.SnapshotRevision = skeleton.BuildRevision;
    }

    public void Dispose() => _finalizeSkeletonsHook?.Dispose();
}
