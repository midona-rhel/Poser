using System.Diagnostics;
using System.Numerics;
using System.Text.RegularExpressions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.Havok.Animation.Rig;
using Poser.Application.Integration;
using Poser.Application.Scene;
using Poser.Domain.Identity;
using Poser.Domain.Posing;
using Poser.Domain.Presentation;
using Poser.Domain.Transforms;
using Poser.Application.Lifecycle;
using Poser.Game.Core;
using Poser.Game.Entities;
using Poser.Game.Services;

namespace Poser.Game.Posing;

/// <summary>Read the live actor once. Mesh decoding and skinning use managed snapshots on a worker.</summary>
public sealed partial class ActorColliderCapture(
    IEntityBindings bindings, IIntegrationResolutionPort integration, IPenumbraPort penumbra, IDataManager data,
    Scene.SceneLifecycleHistory lifecycle, SceneGroups groups, IGPoseService gpose, IPluginLog log,
    Transforms.TransformParenting parenting, GroupSteps groupSteps) : Application.Posing.IActorColliderCapture
{
    private sealed record ModelSnapshot(string Path, string OriginalPath, ushort Race, uint Attributes, uint Shapes);
    private sealed record Snapshot(ModelSnapshot[] Models, Dictionary<string, Matrix4x4> Bones,
        Dictionary<string, ActorBodyColliderBuilder.Joint> Joints,
        Matrix4x4 World, Vector3 Origin, ushort Race, string DeformerPath,
        Dictionary<string, (BoneId Id, PoseTransform Frame)> Frames);

    public bool Busy { get; private set; }

    public async Task<Application.Posing.ActorColliderCaptureResult> CreateAsync(ActorId actorId, string name)
    {
        if (Busy) throw new InvalidOperationException("An actor collider is already being captured.");
        Busy = true;
        var timer = Stopwatch.StartNew();
        try
        {
            var snapshot = await integration.OnFrameworkThread(() => Capture(actorId));
            var (parts, warning) = await Task.Run(() => Build(snapshot));
            var states = parts.Select(part => new OverlayNodeState
            {
                Kind = OverlayNodeKind.Collider,
                Name = part.Name,
                Alpha = .15f,
                Collider = part.Collider with
                {
                    Transform = part.Collider.Transform with { Position = part.Collider.Transform.Position + snapshot.Origin },
                },
            }).ToArray();
            var pending = await integration.OnFrameworkThread(() =>
            {
                if (!gpose.IsGPosing || !bindings.Resolve(actorId).Success)
                    throw new InvalidOperationException("The actor left the scene during collider capture.");
                return lifecycle.BeginOverlayGroup(states);
            });
            // New colliders get their scene identities when the scene next
            // publishes; the group and the bone parenting need those.
            for (int attempt = 0; attempt < 120; attempt++)
            {
                await Task.Delay(16).ConfigureAwait(false);
                var group = await integration.OnFrameworkThread(() =>
                {
                    if (!gpose.IsGPosing || !bindings.Resolve(actorId).Success)
                    {
                        lifecycle.AbortOverlayGroup(pending);
                        throw new InvalidOperationException("The actor left the scene during collider capture.");
                    }
                    return lifecycle.TryCompleteOverlayGroup(pending, name + " colliders", groups, groupSteps,
                        node => bindings.GetOverlayId((IOverlayNode)node) is { } id ? SelectionId.ForOverlay(id) : null,
                        (child, index) =>
                        {
                            var frame = snapshot.Frames[parts[index].BoneName];
                            if (!parenting.Import(child, new(SelectionId.ForBone(frame.Id),
                                TransformParent.Local(states[index].Collider!.Transform, frame.Frame))))
                                throw new InvalidOperationException("The collider's parent bone is unavailable.");
                        });
                });
                if (group != null)
                {
                    log.Information($"Actor body collider fitted {parts.Length} capsule/sphere parts from {snapshot.Models.Length} models in {timer.ElapsedMilliseconds} ms.");
                    if (warning != null) log.Warning(warning);
                    return new(group, warning);
                }
            }
            await integration.OnFrameworkThread(() =>
            {
                lifecycle.AbortOverlayGroup(pending);
                return true;
            });
            throw new InvalidOperationException("The colliders did not join the scene.");
        }
        finally { Busy = false; }
    }

    private unsafe Snapshot Capture(ActorId id)
    {
        if (!gpose.IsGPosing || bindings.Resolve(id).Value?.Skeleton is not Skeleton skeleton || !skeleton.IsValid)
            throw new InvalidOperationException("Select an actor with a loaded skeleton in GPose.");
        var character = (CharacterBase*)skeleton.CharacterBaseAddress;
        if (character == null || character->Skeleton == null)
            throw new InvalidOperationException("The actor's model is not loaded.");

        var paths = penumbra.GetActorResourcePaths(id);
        var replacements = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (paths.Value is { } resources)
            foreach (var (actual, original) in resources)
                foreach (var path in original) replacements[ResourceKey(path)] = actual;

        var models = new List<ModelSnapshot>();
        foreach (var entry in character->ModelsSpan)
        {
            var model = entry.Value;
            if (model == null || model->ModelResourceHandle == null) continue;
            var resource = ResolveBodyModel(model->ModelResourceHandle->FileName.ToString(), paths.Value);
            if (resource == null) continue;
            models.Add(new(resource.Value.Path, resource.Value.Original, ModelRace(resource.Value.Original),
                model->EnabledAttributeIndexMask, model->EnabledShapeKeyIndexMask));
        }
        if (models.Count == 0) throw new InvalidOperationException("The actor has no loaded meshes.");

        var world = skeleton.GetModelMatrix();
        var origin = new Vector3(world.M41, world.M42, world.M43);
        var bones = new Dictionary<string, Matrix4x4>(StringComparer.Ordinal);
        var joints = new Dictionary<string, ActorBodyColliderBuilder.Joint>(StringComparer.Ordinal);
        var frames = new Dictionary<string, (BoneId, PoseTransform)>(StringComparer.Ordinal);
        foreach (var (bone, reference) in skeleton.CaptureReferencePose())
        {
            var partial = &character->Skeleton->PartialSkeletons[bone.PartialId];
            var pose = partial->GetHavokPose(0);
            if (pose == null) continue;
            var live = Poser.Game.Entities.NativePoseRead.Model(pose, bone.BoneIndex);
            if (live == null || !Matrix4x4.Invert(reference.ToMatrix(), out var inverseBind)) continue;
            var current = new global::Poser.Domain.Transforms.Transform
            {
                Position = new(live->Translation.X, live->Translation.Y, live->Translation.Z),
                Rotation = new(live->Rotation.X, live->Rotation.Y, live->Rotation.Z, live->Rotation.W),
                Scale = new(live->Scale.X, live->Scale.Y, live->Scale.Z),
            };
            // Row-vector skinning: bind-model -> bone-local -> posed-model -> world.
            // Read the native final pose, not demand-driven inspector caches or raw baselines.
            bones.TryAdd(bone.BoneName, inverseBind * current.ToMatrix() * world);
            var frame = global::Poser.Domain.Transforms.Transform.FromMatrix(current.ToMatrix() * world);
            joints.TryAdd(bone.BoneName, new(frame.Position - origin, bone.ParentBone?.BoneName, frame.Rotation));
            if (bindings.GetBoneId(bone) is { } boneId)
            {
                frames.TryAdd(bone.BoneName, (boneId, new(frame.Position, frame.Rotation, frame.Scale)));
            }
        }
        var human = GPoseObjectTable.AsHuman(character);
        ushort skeletonRace = human != null ? human->RaceSexId : (ushort)0;
        var deformerPath = replacements.GetValueOrDefault(ActorColliderDeformation.GamePath, ActorColliderDeformation.GamePath);
        return new(models.ToArray(), bones, joints, world, origin, skeletonRace, deformerPath, frames);
    }

    // Disk replacements can have arbitrary names. Race deformation belongs
    // to the original game resource, never to that replacement's filename.
    internal static ushort ModelRace(string gamePath)
    {
        var match = Regex.Match(Path.GetFileName(gamePath.Replace('\\', '/')), "^c([0-9]{4})", RegexOptions.CultureInvariant);
        return match.Success ? ushort.Parse(match.Groups[1].Value) : (ushort)0;
    }

    private static string ResourceKey(string path) => path[(path.LastIndexOf('|') + 1)..].Replace('\\', '/');

    internal static (string Path, string Original)? ResolveBodyModel(string nativePath,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? resources)
    {
        string key = ResourceKey(nativePath);
        var matches = resources?.Where(p => string.Equals(ResourceKey(p.Key), key, StringComparison.OrdinalIgnoreCase))
            .SelectMany(p => p.Value.Select(original => (Path: p.Key, Original: ResourceKey(original)))).ToArray() ?? [];
        // Native handles may name the original game resource or the resolved
        // physical file. Preserve both identities; a .dat filename has no race.
        if (matches.Length == 0 && resources != null)
            matches = resources.SelectMany(p => p.Value
                .Where(original => string.Equals(ResourceKey(original), key, StringComparison.OrdinalIgnoreCase))
                .Select(original => (Path: p.Key, Original: ResourceKey(original)))).ToArray();
        if (matches.Length == 0)
        {
            if (!key.StartsWith("chara/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Cannot identify the original game model for '{nativePath}'.");
            return IsBodyModelPath(key) ? (key, key) : null;
        }
        var supported = matches.Where(p => IsBodyModelPath(p.Original)).ToArray();
        if (supported.Length == 0) return null;
        if (supported.Length != matches.Length || supported.Select(p => ModelRace(p.Original)).Distinct().Count() != 1)
            throw new InvalidDataException($"Ambiguous body model identity for '{nativePath}'.");
        return supported[0];
    }

    internal static bool IsBodyModelPath(string path) =>
        !Regex.IsMatch(ResourceKey(path), @"(?:/hair/|_hir\.mdl$|/body/b0003/model/c\d{4}b0003_top\.mdl$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private (ActorBodyColliderBuilder.Fitted[] Parts, string? Warning) Build(Snapshot snapshot)
    {
        var vertices = new List<Vector3>();
        var indices = new List<int>();
        var influences = new List<ActorColliderMeshBuilder.BoneWeight[]>();
        var bodyBones = ActorBodyColliderBuilder.BodyBones(snapshot.Joints);
        var omissions = new ActorColliderMeshBuilder.Omissions();
        ReadModels(snapshot, (bytes, model, bones) =>
            ActorColliderMeshBuilder.Append(bytes, model.Attributes, model.Shapes,
                bones, snapshot.World, snapshot.Origin, vertices, indices, bodyBones: bodyBones, skinWeights: influences, omissions: omissions));
        var omittedRegions = new List<string>();
        var parts = ActorBodyColliderBuilder.Fit(snapshot.Joints, vertices, indices, influences, omittedRegions);
        var details = new List<string>();
        if (omissions.Triangles > 0)
            details.Add($"Skipped {omissions.Triangles} triangles with unavailable bones: {string.Join(", ", omissions.Bones.Order())}.");
        if (omittedRegions.Count > 0)
            details.Add($"No collider fitted for: {string.Join(", ", omittedRegions)}.");
        return (parts, details.Count > 0 ? "Body colliders have incomplete coverage. " + string.Join(" ", details) : null);
    }

    private void ReadModels(Snapshot snapshot, Action<byte[], ModelSnapshot, Dictionary<string, Matrix4x4>> append)
    {
        byte[] ReadFile(string path) => Path.IsPathRooted(path) ? File.ReadAllBytes(path)
            : data.GetFile(path)?.Data ?? throw new IOException("Could not load actor resource: " + path);
        byte[]? pbd = null;
        var raceBones = new Dictionary<ushort, Dictionary<string, Matrix4x4>>();
        foreach (var model in snapshot.Models)
        {
            var bytes = ReadFile(model.Path);
            try
            {
                var bones = snapshot.Bones;
                if (snapshot.Race != 0 && model.Race != 0 && snapshot.Race != model.Race)
                {
                    if (!raceBones.TryGetValue(model.Race, out bones))
                    {
                        pbd ??= ReadFile(snapshot.DeformerPath);
                        var deformer = ActorColliderDeformation.Read(pbd, snapshot.Race, model.Race);
                        bones = snapshot.Bones.ToDictionary(b => b.Key,
                            b => deformer.TryGetValue(b.Key, out var deform) ? deform * b.Value : b.Value);
                        raceBones.Add(model.Race, bones);
                    }
                }
                append(bytes, model, bones);
            }
            catch (InvalidDataException ex)
            {
                throw new InvalidDataException($"{Path.GetFileName(model.Path)}: {ex.Message}", ex);
            }
        }
    }
}
