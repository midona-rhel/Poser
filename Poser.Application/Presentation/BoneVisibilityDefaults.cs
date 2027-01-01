using Poser.Application.Settings;
using Poser.Domain.Scene;
using Poser.Domain;
using Poser.Domain.Identity;
using Poser.Documents.Config;

namespace Poser.Application.Presentation;

public static class BoneVisibilityDefaults
{
    /// <summary>Older files have no stock identifiers. Never overwrite a list based on its name alone.</summary>
    public static bool Upgrade(SkeletonConfiguration settings)
    {
        if (settings.DefaultBonePresetsVersion >= DefaultBonePresets.Version) return false;
        var presets = settings.BoneVisibilityPresets;
        foreach (var stock in DefaultBonePresets.Build())
        {
            if (presets.Find(item => item.StockId == stock.StockId) is { } existing)
                existing.Bones = stock.Bones;
            else if (!presets.Exists(item => item.Name.Equals(stock.Name, StringComparison.OrdinalIgnoreCase)))
                presets.Add(stock);
        }
        settings.DefaultBonePresetsVersion = DefaultBonePresets.Version;
        return true;
    }

    public static BoneId[] All(ActorDescriptor actor) =>
        actor.Skeletons.SelectMany(skeleton => skeleton.Bones).Select(bone => bone.Id).ToArray();

    public static BoneId[] Match(IEnumerable<BoneId> scope, IEnumerable<string> names)
    {
        var wanted = names.ToHashSet(StringComparer.Ordinal);
        return scope.Where(bone => wanted.Contains(bone.CanonicalName)).ToArray();
    }

    public static Outcome Save(ConfigurationService settings, string name, ActorDescriptor actor, Func<BoneId, bool> visible)
    {
        name = name.Trim();
        if (name.Length == 0) return Outcome.Fail("Name the preset first.");
        if (settings.Config.Skeleton.BoneVisibilityPresets.Exists(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            return Outcome.Fail("A preset with this name already exists.");
        var bones = All(actor).Where(visible).Select(bone => bone.CanonicalName).Distinct().Order(StringComparer.Ordinal).ToList();
        if (bones.Count == 0) return Outcome.Fail("Nothing is shown on this actor to save.");

        var draft = settings.Draft();
        var presets = draft.Skeleton.BoneVisibilityPresets;
        presets.Add(new() { Name = name, Bones = bones });
        presets.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name));
        return settings.TrySave(draft) ? Outcome.Ok() : Outcome.Fail(settings.SaveFailure);
    }

    public static Outcome Delete(ConfigurationService settings, string name)
    {
        var draft = settings.Draft();
        draft.Skeleton.BoneVisibilityPresets.RemoveAll(item => item.Name == name);
        return settings.TrySave(draft) ? Outcome.Ok() : Outcome.Fail(settings.SaveFailure);
    }

    public static bool CanApply(SkeletonConfiguration settings, IReadOnlyList<BoneId> scope)
    {
        foreach (var preset in settings.BoneVisibilityPresets)
            if (preset.ShowByDefault)
                foreach (var bone in scope)
                    if (preset.Bones.Contains(bone.CanonicalName)) return true;
        return false;
    }
}
