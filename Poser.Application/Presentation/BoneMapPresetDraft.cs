using Poser.Domain.Identity;
using Poser.Domain.Posing;
using Poser.Domain.Scene;
using Poser.Documents.Config;
using Poser.Application.Settings;

namespace Poser.Application.Presentation;

/// <summary>
/// One bone map preset being edited: a Body or Face map's points, name,
/// background and template. Nothing changes in the saved presets until
/// <see cref="Save"/> or <see cref="Delete"/>, which also save the settings
/// file. Built-in templates can only be copied.
/// </summary>
public sealed class BoneMapPresetDraft
{
    private readonly List<BoneMapPoint> _initial;
    private readonly List<BoneMapPoint> _defaults;
    private readonly BoneMapPreset? _sourceSnapshot;
    public BoneMapKind Kind { get; }
    public string Name { get; set; }
    public string? Background { get; set; }
    public string? Template { get; set; }
    private readonly List<BoneMapPoint> _points;
    public IReadOnlyList<BoneMapPoint> Points => _points;
    public Guid? SourceId => _sourceSnapshot?.Id;
    public bool HasChanges => Name != (_sourceSnapshot?.Name ?? string.Empty)
        || Background != _sourceSnapshot?.Background || Template != _sourceSnapshot?.Template || !_points.SequenceEqual(_initial);

    public BoneMapPresetDraft(BoneMapKind kind, IEnumerable<BoneMapPoint> defaults,
        BoneMapPreset? preset = null, IEnumerable<BoneMapPoint>? initial = null)
    {
        if (preset != null && preset.Kind != kind)
            throw new ArgumentException("The preset belongs to another map.", nameof(preset));
        Kind = kind;
        Name = preset?.Name ?? string.Empty;
        Background = preset?.Background;
        Template = preset?.Template;
        _defaults = defaults.ToList();
        _initial = (initial ?? preset?.Points ?? _defaults).ToList();
        _points = _initial.ToList();
        _sourceSnapshot = preset == null ? null : Copy(preset);
    }

    public bool Contains(PortableBoneId bone) => _points.Any(point => point.Bone == bone);

    public void Add(PortableBoneId bone)
    {
        if (!bone.IsValid || Contains(bone)) return;
        var defaults = _defaults.Where(point => point.Bone == bone).ToArray();
        if (defaults.Length > 0) _points.AddRange(defaults);
        else _points.Add(new(bone, Kind == BoneMapKind.Body ? "body" : "face", 0.5f, 0.5f));
    }

    public void Remove(PortableBoneId bone) => _points.RemoveAll(point => point.Bone == bone);

    public void RemoveWithChildren(PortableBoneId bone, IReadOnlyDictionary<PortableBoneId, BoneDescriptor> available)
    {
        if (!available.TryGetValue(bone, out var root)) return;
        var children = available.Values.Where(item => item.Parent != null).ToLookup(item => item.Parent!.Value);
        var visited = new HashSet<BoneId>();
        var pending = new Stack<BoneId>();
        pending.Push(root.Id);
        while (pending.TryPop(out var current))
        {
            if (!visited.Add(current)) continue;
            Remove(PortableBoneId.From(current));
            foreach (var child in children[current]) pending.Push(child.Id);
        }
    }

    /// <summary>A new, unsaved preset with the map's default points, named
    /// "New preset" or the first free name after it.</summary>
    public static BoneMapPresetDraft New(
        BoneMapKind kind, IEnumerable<BoneMapPoint> defaults, IEnumerable<BoneMapPreset> store,
        string? template) =>
        new(kind, defaults)
        {
            Name = UniqueName(store, kind, "New preset"),
            Template = template,
        };

    /// <summary>A new, unsaved preset holding a copy of <paramref name="points"/>,
    /// named "name copy" or the first free name after it.</summary>
    public static BoneMapPresetDraft CopyOf(
        BoneMapKind kind, IEnumerable<BoneMapPoint> defaults, IEnumerable<BoneMapPreset> store,
        string name, IEnumerable<BoneMapPoint> points, string? background, string? template) =>
        new(kind, defaults, initial: points)
        {
            Name = UniqueName(store, kind, name + " copy"),
            Background = background,
            Template = template,
        };

    public static string UniqueName(IEnumerable<BoneMapPreset> store, BoneMapKind kind, string preferred)
    {
        var names = store.Where(item => item.Kind == kind).Select(item => item.Name)
            .Append("Default").ToHashSet(StringComparer.OrdinalIgnoreCase);
        string basis = preferred.Trim();
        if (basis.Length == 0) basis = "New preset";
        string candidate = basis;
        for (int suffix = 2; names.Contains(candidate); suffix++) candidate = $"{basis} {suffix}";
        return candidate;
    }

    public BoneMapPoint? PreviewMirror(PortableBoneId bone, string section,
        IReadOnlyDictionary<PortableBoneId, BoneDescriptor> available, float sectionCenter)
    {
        var source = _points.FirstOrDefault(point => point.Bone == bone && point.Section == section);
        if (source == null || !available.TryGetValue(bone, out var original)
            || Domain.Posing.PoseMath.GetMirrorBoneName(bone.CanonicalName) is not { } mirrorName
            || !available.TryGetValue(bone with { CanonicalName = mirrorName }, out var mirror)) return null;
        BoneMapPoint? Point(BoneId id) => _points.FirstOrDefault(point => point.Bone == PortableBoneId.From(id)
            && point.Section == section);
        BoneDescriptor? Parent(BoneDescriptor current) => current.Parent is { } parent
            && available.TryGetValue(PortableBoneId.From(parent), out var found) && found.Id == parent ? found : null;

        float center = sectionCenter;
        // Paired parents define the axis in hand/foot panels; a shared parent is the same case.
        if (original.Parent is { } leftParent && mirror.Parent is { } rightParent
            && Point(leftParent) is { } left && Point(rightParent) is { } right)
            center = (left.X + right.X) * 0.5f;
        else
        {
            var ancestors = new HashSet<BoneId>();
            for (var parent = Parent(original); parent != null && ancestors.Add(parent.Id); parent = Parent(parent)) { }
            var visited = new HashSet<BoneId>();
            for (var parent = Parent(mirror); parent != null && visited.Add(parent.Id); parent = Parent(parent))
                if (ancestors.Contains(parent.Id) && Point(parent.Id) is { } common)
                { center = common.X; break; }
        }
        float x = 2f * center - source.X;
        // A mirror point outside the map is refused rather than moved onto
        // the edge, which would no longer mirror the source; move the source
        // point instead.
        return float.IsFinite(x) && x is >= 0f and <= 1f
            ? new(PortableBoneId.From(mirror.Id), section, x, source.Y) : null;
    }

    public bool PlaceMirror(PortableBoneId bone, string section,
        IReadOnlyDictionary<PortableBoneId, BoneDescriptor> available, float sectionCenter)
    {
        if (PreviewMirror(bone, section, available, sectionCenter) is not { } point) return false;
        int at = _points.FindIndex(item => item.Bone == point.Bone && item.Section == point.Section);
        if (at < 0) _points.Add(point);
        else _points[at] = point;
        return true;
    }

    public void Move(PortableBoneId bone, string section, float x, float y)
    {
        if (!float.IsFinite(x) || !float.IsFinite(y)) return;
        int at = _points.FindIndex(point => point.Bone == bone && point.Section == section);
        if (at >= 0) _points[at] = _points[at] with
            { X = Math.Clamp(x, 0f, 1f), Y = Math.Clamp(y, 0f, 1f) };
    }

    public bool CanReset(PortableBoneId bone, string section, bool toDefault) =>
        (toDefault ? _defaults : _initial).Any(point => point.Bone == bone && point.Section == section);

    public void Reset(PortableBoneId bone, string section, bool toDefault)
    {
        var source = (toDefault ? _defaults : _initial)
            .FirstOrDefault(point => point.Bone == bone && point.Section == section);
        int at = _points.FindIndex(point => point.Bone == bone && point.Section == section);
        if (source != null && at >= 0) _points[at] = source;
    }

    /// <summary>Saves the preset into the settings and writes the settings
    /// file. Returns why it was refused, or null when it was saved.</summary>
    public string? Save(ConfigurationService settings, out BoneMapPreset? saved)
    {
        saved = null;
        if (SourceId is { } source && BoneMapTemplates.IsBuiltIn(source)) return "Built-in templates are locked. Create a copy first.";
        string name = Name.Trim();
        if (name.Length == 0) return "Name the preset first.";
        if (string.Equals(name, "Default", StringComparison.OrdinalIgnoreCase))
            return "Default is reserved for the built-in map.";
        if (_points.Any(point => !point.Bone.IsValid || string.IsNullOrWhiteSpace(point.Section)
            || !float.IsFinite(point.X) || !float.IsFinite(point.Y)
            || point.X is < 0f or > 1f || point.Y is < 0f or > 1f)
            || _points.Select(point => (point.Bone, point.Section)).Distinct().Count() != _points.Count)
            return "The layout contains invalid or duplicate points.";
        var draft = settings.Draft();
        var store = draft.Skeleton.BoneMapPresets;
        int index = CurrentIndex(store);
        if (_sourceSnapshot != null && index < 0) return Changed;
        if (store.Any(item => item.Kind == Kind && item.Id != SourceId
            && string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)))
            return "A preset with this name already exists for this map.";
        var preset = new BoneMapPreset
        {
            Id = SourceId ?? Guid.NewGuid(), Name = name, Kind = Kind, Background = Background, Template = Template, Points = _points.ToList(),
        };
        if (index < 0) store.Add(preset);
        else store[index] = preset;
        if (!settings.TrySave(draft)) return "Could not save this preset. Try again.";
        saved = preset;
        return null;
    }

    private const string Changed = "This preset changed in another window. Reopen it before editing.";

    private int CurrentIndex(List<BoneMapPreset> store) => _sourceSnapshot is not { } original ? -1 :
        store.FindIndex(item => item.Id == original.Id && item.Kind == original.Kind
            && item.Name == original.Name && item.Background == original.Background
            && item.Template == original.Template && item.Points.SequenceEqual(original.Points));

    private static BoneMapPreset Copy(BoneMapPreset preset) => new()
        { Id = preset.Id, Name = preset.Name, Kind = preset.Kind, Background = preset.Background, Template = preset.Template, Points = preset.Points.ToList() };

    /// <summary>Deletes the saved preset this draft was opened from and
    /// writes the settings file. Returns why it was refused, or null.</summary>
    public string? Delete(ConfigurationService settings)
    {
        if (SourceId is not { } id || BoneMapTemplates.IsBuiltIn(id))
            return "Only saved custom presets can be deleted.";
        var draft = settings.Draft();
        var store = draft.Skeleton.BoneMapPresets;
        int index = CurrentIndex(store);
        if (index < 0) return Changed;
        store.RemoveAt(index);
        return settings.TrySave(draft) ? null : "Could not delete this preset. Try again.";
    }

    public static IReadOnlyDictionary<PortableBoneId, BoneDescriptor> Available(ActorDescriptor actor)
    {
        // A bone name that appears twice on the actor can't be told apart,
        // so neither copy is offered.
        return actor.Skeletons.SelectMany(skeleton => skeleton.Bones)
            .GroupBy(bone => PortableBoneId.From(bone.Id))
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single());
    }
}
