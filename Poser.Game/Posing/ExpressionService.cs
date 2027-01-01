using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Poser.Domain;
using Poser.Application.Posing;
using System.Text.Json;
using Dalamud.Plugin.Services;
using Poser.Domain.Posing;
using Poser.Domain.Transforms;
using Poser.Domain.Identity;
using Poser.Application.Events;
using Poser.Game.Entities;
using Poser.Game.Services;
using Poser.Documents.Files;

namespace Poser.Game;

/// <summary>Blends expression weights into one parent-relative layer without changing manual face edits.</summary>
public sealed class ExpressionService : IExpressionRuntimePort, IDisposable
{
    private readonly IEntityBindings _bindings;
    private const string ExpressionLayer = "expression";

    private sealed class ActionUnit
    {
        public string Id { get; set; } = "";
        public string Label { get; set; } = "";
        public Dictionary<byte, Dictionary<string, TransformJson>> Faces { get; set; } = new();
        public Dictionary<string, TransformJson> Bones { get; set; } = new();

        public ActionUnit ForFace(byte face) => new()
        {
            Id = Id, Label = Label,
            Bones = Faces.Count == 0 ? Bones : Faces.GetValueOrDefault(face)
                ?? Faces.OrderBy(pair => pair.Key).First().Value,
        };
    }

    private sealed class TransformJson
    {
        public Vector3 Position { get; set; }
        public Vector4 Rotation { get; set; } = new(0, 0, 0, 1);
        public Vector3 Scale { get; set; } = Vector3.One;
    }

    private sealed class CatalogJson
    {
        public List<GroupJson> Groups { get; set; } = new();
    }

    private sealed class GroupJson
    {
        public string Name { get; set; } = "";
        public List<ActionUnit> Units { get; set; } = new();
    }

    private sealed class Session
    {
        public string CatalogKey = "";
        public readonly Dictionary<string, float> Weights = new();
    }

    private readonly IPluginLog _log;
    private readonly ISkeletonService _skeletons;
    private readonly IBonePosingService _posing;
    private readonly IEventBus _events;
    private readonly Dictionary<string, List<ActionUnit>> _catalogs = new();
    private readonly Dictionary<EntityId, Session> _sessions = new();

    public bool IsAvailable => _catalogs.Count > 0;

    public ExpressionService(IPluginLog log, ISkeletonService skeletons, IBonePosingService posing, IEventBus events, IEntityBindings bindings)
    {
        _bindings = bindings;
        _log = log;
        _skeletons = skeletons;
        _posing = posing;
        _events = events;
        // Pose stacks (and with them every expression layer) clear on GPose
        // exit; the weight sessions must not outlive their layers.
        _events.Subscribe<GPoseStateChangedEvent>(OnGPoseStateChanged);
        LoadCatalogs();
    }

    public void Dispose() =>
        _events.Unsubscribe<GPoseStateChangedEvent>(OnGPoseStateChanged);

    private void OnGPoseStateChanged(GPoseStateChangedEvent evt)
    {
        if (!evt.IsGPosing)
            _sessions.Clear();
    }

    private void LoadCatalogs()
    {
        // Read embedded catalogs from the Game assembly.
        var assembly = typeof(Poser.Game.Files.PoseFileService).Assembly;
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, IncludeFields = true, TypeInfoResolver = PoserJsonContracts.TypeInfo };
        foreach (var name in assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith("Poser.Data.Expressions.") || !name.EndsWith(".json"))
                continue;
            try
            {
                using var stream = assembly.GetManifestResourceStream(name)!;
                var catalog = JsonSerializer.Deserialize<CatalogJson>(stream, options);
                if (catalog == null) continue;
                var key = name["Poser.Data.Expressions.".Length..^".json".Length];
                var units = catalog.Groups.SelectMany(g => g.Units).ToList();
                _catalogs[key] = units.Select(u => u.ForFace(0)).ToList();
                foreach (var face in units.SelectMany(u => u.Faces.Keys).Distinct())
                    _catalogs[$"{key}.{face}"] = units.Select(u => u.ForFace(face)).ToList();
            }
            catch (Exception ex)
            {
                _log.Warning($"ExpressionService: failed to load {name}: {ex.Message}");
            }
        }
        _log.Info($"ExpressionService: {_catalogs.Count} race/face catalogs loaded (Ktisis 847f3673 data)");
    }

    // A row of sliders reads the same face repeatedly. Reuse its resolved catalog key.
    private (byte, byte, byte, byte)? _lastFace;
    private string? _lastCatalog;

    /// <summary>Race/tribe/gender/face → catalog key. A combination
    /// without a catalog — or unreadable customize data — returns null: the UI
    /// shows a quiet unavailable state and no other race's face data is ever
    /// applied destructively.</summary>
    private unsafe string? CatalogKeyFor(IActor actor)
    {
        try
        {
            var chara = (FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)actor.Address;
            if (chara == null)
                return null;

            var customize = chara->DrawData.CustomizeData;
            var face = (customize.Race, customize.Tribe, customize.Sex, customize.Face);
            if (_lastFace == face) return _lastCatalog;
            byte race = customize.Race;
            byte sex = customize.Sex;      // 0 masculine, 1 feminine
            byte tribe = customize.Tribe;
            string gender = sex == 1 ? "Feminine" : "Masculine";
            string key = (race, tribe) switch
            {
                (1, 2) => $"Hyur_{gender}_Highlander",
                (1, _) => $"Hyur_{gender}_Midlander",
                (2, _) => $"Elezen_{gender}",
                (3, _) => $"Lalafell_{gender}",
                (4, _) => $"Miqote_{gender}",
                (5, 10) => $"Roegadyn_{gender}_Hellsguard",
                (5, _) => $"Roegadyn_{gender}_SeaWolf",
                (6, _) => $"AuRa_{gender}",
                (7, _) => $"Hrothgar_{gender}",
                (8, _) => $"Viera_{gender}",
                _ => "",
            };
            var faceKey = $"{key}.{customize.Face}";
            _lastFace = face;
            return _lastCatalog = _catalogs.ContainsKey(faceKey) ? faceKey : _catalogs.ContainsKey(key) ? key : null;
        }
        catch
        {
            return null;
        }
    }

    // The units' availability changes only when the skeleton is rebuilt,
    // yet the inspector asked every frame and each ask built a name lookup
    // of every bone (profiled 2026-09-03).
    private ISkeleton? _unitsSkeleton;
    private long _unitsRevision = -1;
    private string? _unitsKey;
    private IReadOnlyList<(string Id, string Label, bool Bidirectional, bool Available)>? _units;

    public IReadOnlyList<(string Id, string Label, bool Bidirectional, bool Available)> GetUnits(ActorId id)
    {
        if (_bindings.Resolve(id).Value is not { } actor || CatalogKeyFor(actor) is not { } key)
            return Array.Empty<(string, string, bool, bool)>();

        var units = _catalogs[key];
        var skeleton = _skeletons.GetSkeleton(actor);
        if (skeleton is not { IsValid: true })
            return units.Select(u => (u.Id, u.Label, false, false)).ToList();
        if (_units is not null && ReferenceEquals(_unitsSkeleton, skeleton)
            && _unitsRevision == skeleton.BuildRevision && _unitsKey == key)
            return _units;
        _unitsSkeleton = skeleton;
        _unitsRevision = skeleton.BuildRevision;
        _unitsKey = key;
        return _units = ComputeUnits(units, skeleton);
    }

    private static List<(string Id, string Label, bool Bidirectional, bool Available)> ComputeUnits(
        List<ActionUnit> units, ISkeleton skeleton)
    {
        var byName = BuildBoneLookup(skeleton);
        return units
            .Select(u => (
                u.Id,
                u.Label,
                false,
                u.Bones.Keys.Any(name => ResolveExpressionBones(byName, name).Count > 0)))
            .ToList();
    }

    /// <summary>All bone instances per canonical name, by complete identity.</summary>
    private static Dictionary<string, List<IBone>> BuildBoneLookup(ISkeleton skeleton)
    {
        var byName = new Dictionary<string, List<IBone>>(StringComparer.Ordinal);
        foreach (var bone in skeleton.Bones)
        {
            if (!byName.TryGetValue(bone.BoneName, out var list))
                byName[bone.BoneName] = list = new List<IBone>();
            list.Add(bone);
        }
        return byName;
    }

    /// <summary>
    /// Resolves the instances an expression delta targets. The game evaluates
    /// face data on the face/accessory partials (partial id ≥ 1);
    /// <c>ISkeleton.GetBone(name)</c> is first-writer-wins across ascending
    /// partials and can silently bind a partial-0 duplicate that the
    /// evaluated face partial never reads — the "Jaw Open does nothing"
    /// defect. Every evaluated-partial instance participates with its
    /// complete bone identity; partial 0 is used only when no higher-partial
    /// instance exists.
    /// </summary>
    private static List<IBone> ResolveExpressionBones(
        Dictionary<string, List<IBone>> byName, string boneName)
    {
        if (!byName.TryGetValue(boneName, out var instances))
            return new List<IBone>();
        var evaluated = instances.FindAll(bone => bone.PartialId > 0);
        return evaluated.Count > 0 ? evaluated : instances;
    }

    public bool HasActor(ActorId id) => _bindings.Resolve(id).Value != null;

    private Session? Current(ActorId id) =>
        _bindings.Resolve(id).Value is { } actor && _sessions.TryGetValue(actor.Id, out var session)
        && session.CatalogKey == CatalogKeyFor(actor) ? session : null;

    public float GetWeight(ActorId actor, string unitId) => Current(actor)?.Weights.GetValueOrDefault(unitId) ?? 0f;

    public bool HasActiveExpression(ActorId actor) =>
        Current(actor)?.Weights.Values.Any(w => MathF.Abs(w) > 0.001f) == true;

    public Outcome Write(ActorId id, IReadOnlyList<(string Id, float Weight)> weights, bool reset)
    {
        if (_bindings.Resolve(id).Value is not { } actor)
            return Outcome.Fail("The actor is no longer available.");
        var skeleton = _skeletons.GetSkeleton(actor);
        if (weights.Count == 0)
        {
            if (reset && _sessions.Remove(actor.Id, out var previous) && skeleton is { IsValid: true })
                RemoveLayers(skeleton, _catalogs[previous.CatalogKey]);
            return Outcome.Ok();
        }
        if (skeleton is not { IsValid: true } || CatalogKeyFor(actor) is not { } key)
            return Outcome.Fail("The actor's face is unavailable.");

        var units = _catalogs[key];
        var lookup = BuildBoneLookup(skeleton);
        // Check the whole gesture before changing either side of a linked pair.
        foreach (var (unitId, weight) in weights)
        {
            if (!float.IsFinite(weight))
                return Outcome.Fail("Expression weights must be finite.");
            var unit = units.Find(candidate => candidate.Id == unitId);
            if (unit == null || !unit.Bones.Keys.Any(name => lookup.ContainsKey(name)))
                return Outcome.Fail("The selected expression is unavailable on this face.");
        }
        if (!_sessions.TryGetValue(actor.Id, out var session) || session.CatalogKey != key)
        {
            if (session != null) RemoveLayers(skeleton, _catalogs[session.CatalogKey]);
            _sessions[actor.Id] = session = new Session { CatalogKey = key };
        }
        if (reset) session.Weights.Clear();
        foreach (var (unitId, weight) in weights)
        {
            if (MathF.Abs(weight) < 0.0001f) session.Weights.Remove(unitId);
            else session.Weights[unitId] = weight;
        }
        Blend(skeleton, session, units, lookup);
        if (session.Weights.Count == 0) _sessions.Remove(actor.Id);
        return Outcome.Ok();
    }

    /// <summary>
    /// Replaces parent-local deltas in catalog priority order. The native pass
    /// supplies the live parent frame; no posed parent is captured here.
    /// </summary>
    private void Blend(ISkeleton skeleton, Session session, List<ActionUnit> units, Dictionary<string, List<IBone>> byName)
    {
        var affected = new HashSet<string>(StringComparer.Ordinal);
        var blended = new Dictionary<string, Transform>(StringComparer.Ordinal);

        foreach (var unit in units)
        {
            foreach (var boneName in unit.Bones.Keys)
                affected.Add(boneName);

            if (!session.Weights.TryGetValue(unit.Id, out var weight))
                continue;

            foreach (var (boneName, json) in unit.Bones)
            {
                var source = new Transform
                {
                    Position = json.Position,
                    Rotation = new Quaternion(json.Rotation.X, json.Rotation.Y, json.Rotation.Z, json.Rotation.W),
                    Scale = json.Scale
                };
                var weighted = PoseMath.WeightExpressionDelta(source, weight);
                if (blended.TryGetValue(boneName, out var current))
                {
                    var combined = BonePoseInfo.Combine(current, weighted);
                    combined.Scale = (Vector3.One + weighted.Scale) * (Vector3.One + current.Scale) - Vector3.One;
                    blended[boneName] = combined;
                }
                else blended[boneName] = weighted;
            }
        }

        var poseInfo = _posing.GetPoseInfo(skeleton);
        foreach (var boneName in affected)
        {
            foreach (var bone in ResolveExpressionBones(byName, boneName))
            {
                var info = poseInfo.GetPoseInfo(bone.BoneName, bone.PartialId);
                if (blended.TryGetValue(boneName, out var delta) && !TransformMath.IsIdentityDeltaByLength(delta))
                    info.SetLayerTransform(ExpressionLayer, delta, TransformComponents.All, TransformFrame.ParentRelative);
                else info.RemoveLayer(ExpressionLayer);
            }
        }
    }

    private void RemoveLayers(ISkeleton skeleton, IEnumerable<ActionUnit> units)
    {
        var byName = BuildBoneLookup(skeleton);
        var poseInfo = _posing.GetPoseInfo(skeleton);
        foreach (var boneName in units.SelectMany(unit => unit.Bones.Keys).Distinct(StringComparer.Ordinal))
            foreach (var bone in ResolveExpressionBones(byName, boneName))
            {
                var info = poseInfo.GetPoseInfo(bone.BoneName, bone.PartialId);
                info.RemoveLayer(ExpressionLayer);
            }
    }
}
