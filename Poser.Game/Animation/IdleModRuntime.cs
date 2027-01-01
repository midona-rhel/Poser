using System.Collections.Immutable;
using System.Numerics;
using System.Text.RegularExpressions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using Poser.Application.Animation;
using Poser.Application.Integration;
using Poser.Application.Posing;
using Poser.Documents.Animation;
using Poser.Domain.Identity;
using Poser.Domain.Transforms;
using Poser.Game.Bindings;
using Poser.Game.Core;
using Poser.Game.Posing;
using Poser.Game.Entities;
using Poser.Game.Services;

namespace Poser.Game.Animation;

public sealed class IdleModRuntime(
    IFramework framework, IDataManager data, ISigScanner scanner,
    StableBindingRegistry bindings, ISkeletonService skeletons, PoseExportCapture capture,
    IPenumbraPort integration) : IIdleModRuntime
{
    private readonly IdleHavokEncoder _encoder = new(scanner);

    private static readonly string[] RaceNames = ["Midlander", "Highlander", "Elezen", "Miqo'te", "Roegadyn", "Lalafell", "Au Ra", "Hrothgar", "Viera"];
    public Task<IdleModChoices> DescribeAsync(ActorId actorId) => framework.RunOnFrameworkThread(() =>
    {
        var actor = bindings.Resolve(actorId).Value ?? throw new InvalidOperationException("The actor is unavailable.");
        var skeleton = skeletons.GetSkeletons(actor).SingleOrDefault(s => s.Slot == PoseSlot.Character)
            ?? throw new InvalidOperationException("The actor has no character skeleton.");
        int race = Race(skeleton);
        var targets = Enumerable.Range(1, 18).Select(n => new IdleModTarget(n * 100 + 1,
            RaceNames[(n - 1) / 2] + (n % 2 == 1 ? " male" : " female"),
            Enumerable.Range(1, 6).Where(slot => data.FileExists(BodyPath(n * 100 + 1, slot, "start"))
                && data.FileExists(BodyPath(n * 100 + 1, slot, "loop"))).ToImmutableArray())).ToImmutableArray();
        return new IdleModChoices("Static pose", race, targets);
    });

    private static string BodyPath(int race, int slot, string clip) =>
        $"chara/human/c{race:0000}/animation/a0001/bt_common/emote/pose{slot:00}_{clip}.pap";
    private static unsafe int Race(ISkeleton skeleton)
    {
        var model = (CharacterBase*)skeleton.CharacterBaseAddress;
        var human = GPoseObjectTable.AsHuman(model);
        if (human == null || model->Skeleton == null)
            throw new InvalidOperationException("Idle export currently supports humanoid actors only.");
        return human->RaceSexId;
    }

    private sealed record Captured(int Race, string Face, IdleHavokEncoder.SkeletonLayout BodyLayout,
        IdleHavokEncoder.SkeletonLayout FaceLayout, IdleSkeletonPose Body, IdleSkeletonPose Expression);

    public async Task<IdleModPackage> CaptureAsync(ActorId actorId, IdleModOptions options)
    {
        var completion = new TaskCompletionSource<Captured>(TaskCreationOptions.RunContinuationsAsynchronously);
        await framework.RunOnFrameworkThread(() =>
        {
            var actor = bindings.Resolve(actorId).Value ?? throw new InvalidOperationException("The actor is unavailable.");
            var slots = skeletons.GetSkeletons(actor);
            var character = slots.SingleOrDefault(s => s.Slot == PoseSlot.Character)
                ?? throw new InvalidOperationException("The actor has no character skeleton.");
            var revision = character.BuildRevision;
            Exception? error = null;
            var started = capture.Begin(slots, _ =>
            {
                try
                {
                    if (!ReferenceEquals(bindings.Resolve(actorId).Value, actor) || !character.IsValid || character.BuildRevision != revision)
                        throw new InvalidOperationException("The actor changed during idle capture.");
                    completion.TrySetResult(Capture(actorId, character, options.Slot));
                    return true;
                }
                catch (Exception ex) { error = ex; return false; }
            }, ok =>
            {
                if (!ok) completion.TrySetException(error ?? new InvalidOperationException("The pose did not finish refreshing."));
            });
            if (!started.Success) throw new InvalidOperationException(started.Detail);
        });
        var captured = await completion.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var files = new List<IdleModFile>();
        // The pose is captured once. Each race and face is then built from that copy
        // on the game's main thread, one at a time, so the game is never held up long
        // and nothing holds on to live bones.
        foreach (int race in options.Races)
        {
            var faces = race == captured.Race ? new[] { captured.Face } : Enumerable.Range(1, 8)
                .Select(i => $"f{i:0000}").Where(face => data.FileExists(FaceSkeletonPath(race, face))
                    && data.FileExists(FacePath(race, face, "nonresident/emot/joy"))
                    && data.FileExists(FacePath(race, face, "resident/face"))).ToArray();
            if (faces.Length == 0) throw new InvalidDataException($"No supported face skeletons for c{race:0000}.");
            var body = await framework.RunOnFrameworkThread(() => BuildBody(captured, race, options.Slot));
            foreach (string face in faces)
            {
                var template = new PapAnimationDocument(Read(FacePath(race, face, "nonresident/emot/joy")));
                if (face == faces[0])
                    files.AddRange(IdlePapBuilder.BodyFiles($"c{race:0000}", options.Slot, body.Start, body.Loop,
                        template.FaceClip.Name, body.Entry, body.Hold, body.Start.DurationFrames, body.Loop.DurationFrames));
                files.AddRange(await framework.RunOnFrameworkThread(() => BuildFace(captured, race, face, options.Slot,
                    template, body.Start.DurationFrames, body.Loop.DurationFrames)));
                await Task.Delay(1);
            }
        }
        return new(options.Name, $"Standing /cpose {options.Slot} replacement with baked body and expression. " +
            "Other races use experimental bone-name retargeting; proportions and contact may differ. " +
            "The source race requires the same face, skeleton mods and Customize+ profile. " +
            "Entry is sine-eased; exit uses the game's normal blend-out.", files);
    }

    private Captured Capture(ActorId id, ISkeleton skeleton, int slot)
    {
        int race = Race(skeleton);
        string raceName = $"c{race:0000}";
        var paths = integration.GetActorResourcePaths(id);
        var facePaths = paths.Value?.Values.SelectMany(p => p)
            .Where(p => Regex.IsMatch(p, $@"^chara/human/{raceName}/skeleton/face/f[0-9]{{4}}/skl_{raceName}f[0-9]{{4}}\.sklb$"))
            .Distinct(StringComparer.Ordinal).ToArray();
        if (facePaths is not { Length: 1 })
            throw new InvalidOperationException("Could not determine this actor's exact face skeleton from Penumbra resources.");
        string facePath = facePaths[0];
        string face = facePath.Split('/')[5];
        string basePath = $"chara/human/{raceName}/skeleton/base/b0001/skl_{raceName}b0001.sklb";
        var bodySkeleton = Read(basePath);
        var faceSkeleton = Read(facePath);
        byte[] ReadLoaded(string path)
        {
            var resolved = paths.Value!.Where(entry => entry.Value.Contains(path, StringComparer.Ordinal))
                .Select(entry => entry.Key).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (resolved.Length != 1) throw new InvalidOperationException("The loaded skeleton path is ambiguous: " + path);
            return Path.IsPathFullyQualified(resolved[0]) ? File.ReadAllBytes(resolved[0]) : Read(resolved[0]);
        }
        var vanillaBodyLayout = _encoder.ReadSkeleton(bodySkeleton);
        var vanillaFaceLayout = _encoder.ReadSkeleton(faceSkeleton);
        var bodyLayout = _encoder.ReadSkeleton(ReadLoaded(basePath));
        var faceLayout = _encoder.ReadSkeleton(ReadLoaded(facePath));
        // The actor's own race may not be one of the export targets, and may have
        // fewer /cpose slots. Its start animation only gives a reference pose to
        // measure from; each target race uses its own slot.
        int sourceSlot = data.FileExists(BodyPath(race, slot, "start")) ? slot : 1;
        var start = new PapAnimationDocument(Read(BodyPath(race, sourceSlot, "start")));
        var neutral = new PapAnimationDocument(Read($"chara/human/{raceName}/animation/{face}/resident/face.pap"));
        int neutralIndex = neutral.Clips.Single(c => c.Name == "cfxf_base").BindingIndex;
        var bodyIdle = _encoder.SampleStart(start.HavokBytes, bodySkeleton, start.BodyClip.BindingIndex);
        var faceIdle = _encoder.SampleStart(neutral.HavokBytes, faceSkeleton, neutralIndex);
        var facePartial = skeleton.Bones.Where(b => b.BoneName.StartsWith("j_f_", StringComparison.Ordinal))
            .Select(b => b.PartialId).Distinct().ToArray();
        if (facePartial.Length != 1) throw new InvalidOperationException("The actor does not have one identifiable face skeleton.");
        var bodyPose = Tracks(bodyLayout, RemapIdle(vanillaBodyLayout, bodyIdle, bodyLayout), 0);
        var expression = Tracks(faceLayout, RemapIdle(vanillaFaceLayout, faceIdle, faceLayout), facePartial[0]);
        return new(race, face, bodyLayout, faceLayout, bodyPose, expression);

        IdleSkeletonPose Tracks(IdleHavokEncoder.SkeletonLayout layout, PoseTransform[] idle, int partial)
        {
            var source = skeleton.Bones.Where(b => b.PartialId == partial).ToDictionary(b => b.BoneName, StringComparer.Ordinal);
            if (!source.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(layout.Bones))
                throw new InvalidOperationException("The actor's loaded skeleton changed; redraw it before exporting.");
            var tracks = ImmutableArray.CreateBuilder<IdleBoneTrack>(layout.Bones.Length);
            for (short i = 0; i < layout.Bones.Length; i++)
            {
                // The bone sets match (checked above), so every layout bone and parent is present.
                var bone = source[layout.Bones[i]];
                // LastRawTransform is the pose before Customize+ changes it for
                // drawing. Using it keeps Customize+ from being baked in twice.
                Transform? parentTransform = null;
                if (layout.Parents[i] >= 0)
                    parentTransform = source[layout.Bones[layout.Parents[i]]].LastRawTransform;
                else if (partial != 0)
                {
                    // The game attaches the face skeleton's root to the head itself.
                    // Keep the root from the animation, not the live head position
                    // the game has already applied to it.
                    tracks.Add(new(i, idle[i], idle[i]));
                    continue;
                }
                tracks.Add(new(i, idle[i], IdlePoseLocalTransform.FromModel(
                    bone.BoneName, bone.LastRawTransform, parentTransform)));
            }
            return new(layout.Name, layout.Bones.Length, tracks.MoveToImmutable());
        }
    }

    private static string FaceSkeletonPath(int race, string face) => $"chara/human/c{race:0000}/skeleton/face/{face}/skl_c{race:0000}{face}.sklb";
    private static string FacePath(int race, string face, string clip) => $"chara/human/c{race:0000}/animation/{face}/{clip}.pap";
    private byte[] Read(string path) => data.GetFile(path)?.Data ?? throw new FileNotFoundException("Unsupported idle resource: " + path);

    private (PapAnimationDocument Start, PapAnimationDocument Loop, byte[] Entry, byte[] Hold) BuildBody(Captured source, int race, int slot)
    {
        var start = new PapAnimationDocument(Read(BodyPath(race, slot, "start")));
        var loop = new PapAnimationDocument(Read(BodyPath(race, slot, "loop")));
        var body = source.Body;
        if (race != source.Race)
        {
            var bodyBytes = Read($"chara/human/c{race:0000}/skeleton/base/b0001/skl_c{race:0000}b0001.sklb");
            body = IdlePoseRetargeter.Retarget(source.BodyLayout, source.Body, _encoder.ReadSkeleton(bodyBytes),
                _encoder.SampleStart(start.HavokBytes, bodyBytes, start.BodyClip.BindingIndex));
        }
        var samples = IdleAnimationSamples.Create(body, start.DurationFrames / 30f);
        return (start, loop,
            _encoder.Encode(_encoder.Extract(start.HavokBytes, start.BodyClip.BindingIndex), 0, samples, samples.Entry),
            _encoder.Encode(_encoder.Extract(loop.HavokBytes, loop.BodyClip.BindingIndex), 0, samples, samples.Hold with { DurationSeconds = loop.DurationFrames / 30f }));
    }

    private IdleModFile[] BuildFace(Captured source, int race, string face, int slot,
        PapAnimationDocument template, int entryFrames, int holdFrames)
    {
        var expression = source.Expression;
        if (race != source.Race)
        {
            var faceBytes = Read(FaceSkeletonPath(race, face));
            var neutral = new PapAnimationDocument(Read(FacePath(race, face, "resident/face")));
            expression = IdlePoseRetargeter.Retarget(source.FaceLayout, source.Expression, _encoder.ReadSkeleton(faceBytes),
                _encoder.SampleStart(neutral.HavokBytes, faceBytes, neutral.Clips.Single(c => c.Name == "cfxf_base").BindingIndex));
            // The face root follows the head. Exporting a rotation for it would turn
            // the head a second time.
            expression = expression with { Tracks = expression.Tracks.Select(t => t.BoneIndex == 0 ? t with { Posed = t.Idle } : t).ToImmutableArray() };
        }
        var samples = IdleAnimationSamples.Create(expression, entryFrames / 30f);
        return IdlePapBuilder.FaceFiles($"c{race:0000}", slot, face, template,
            _encoder.Encode(_encoder.Extract(template.HavokBytes, template.FaceClip.BindingIndex), 0, samples, samples.Entry),
            _encoder.Encode(_encoder.Extract(template.HavokBytes, template.FaceClip.BindingIndex), 0, samples, samples.Hold with { DurationSeconds = holdFrames / 30f }),
            entryFrames, holdFrames);
    }

    private static PoseTransform[] RemapIdle(IdleHavokEncoder.SkeletonLayout vanilla, PoseTransform[] idle,
        IdleHavokEncoder.SkeletonLayout destination)
    {
        var source = vanilla.Bones.Select((name, index) => (name, index)).ToDictionary(x => x.name, x => x.index);
        return destination.Bones.Select((name, i) =>
        {
            if (!source.TryGetValue(name, out int original)) return destination.ReferencePose[i];
            string? Parent(IdleHavokEncoder.SkeletonLayout layout, int bone) =>
                layout.Parents[bone] < 0 ? null : layout.Bones[layout.Parents[bone]];
            if (Parent(vanilla, original) != Parent(destination, i))
                throw new InvalidOperationException("The custom skeleton reparents a standard bone; this idle layout is not supported.");
            return idle[original];
        }).ToArray();
    }
}
