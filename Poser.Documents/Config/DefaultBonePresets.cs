using System.Collections.Generic;
using Poser.Domain.Posing;

namespace Poser.Documents.Config;

/// <summary>
/// The built-in filters use the same bone categories as the sidebar.
/// </summary>
public static class DefaultBonePresets
{
    /// <summary>Increment this when a stock list changes.</summary>
    public const int Version = 7;

    public static IReadOnlyList<BoneVisibilityPreset> Build() =>
    [
        Preset("Body", Own("Spine"), ["j_kubi", "j_kao"], Own("CustomAbdomen")),
        Preset("Head", Own("Head"), Subtree("Hair"), Subtree("Ears")),
        Preset("Face", Subtree("Face")),
        Preset("Arms", Own("LeftArm"), Own("RightArm"), Own("CustomArms")),
        Preset("Hands", Own("LeftHand"), Own("LeftHandIvcs"), Own("RightHand"), Own("RightHandIvcs")),
        Preset("Legs", Own("LeftLeg"), Own("RightLeg"), Own("CustomLegs")),
        Preset("Feet", Own("LeftFoot"), Own("LeftFootIvcs"), Own("RightFoot"), Own("RightFootIvcs")),
        // The playable races' tail chain (Miqo'te, Au Ra, Hrothgar); not the creature j_tail.
        Preset("Tail", ["n_sippo_a", "n_sippo_b", "n_sippo_c", "n_sippo_d", "n_sippo_e"]),
        Preset("Breasts", Own("Breasts"), Own("BreastsIvcs")),
        Preset("Privates", Own("GenitalsIvcs"), Own("PenisIvcs"), Own("VaginaIvcs"), Own("BottomIvcs")),
    ];

    private static BoneVisibilityPreset Preset(string name, params IEnumerable<string>[] parts)
    {
        var bones = new List<string>();
        var seen = new HashSet<string>();
        foreach (var part in parts)
            foreach (var bone in part)
                if (seen.Add(bone))
                    bones.Add(bone);
        return new BoneVisibilityPreset { StockId = name, Name = name, Bones = bones };
    }

    /// <summary>A category's own bones, not its children's.</summary>
    private static IEnumerable<string> Own(string id) =>
        Find(id) is { } category ? category.Bones : [];

    /// <summary>A category's bones and every descendant's.</summary>
    private static IEnumerable<string> Subtree(string id)
    {
        if (Find(id) is not { } category)
            yield break;
        var stack = new Stack<KtisisBoneCategory>();
        stack.Push(category);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            foreach (var bone in current.Bones)
                yield return bone;
            foreach (var child in current.Children)
                stack.Push(child);
        }
    }

    private static KtisisBoneCategory? Find(string id)
    {
        var stack = new Stack<KtisisBoneCategory>(KtisisBoneCategories.Roots);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (current.Id == id)
                return current;
            foreach (var child in current.Children)
                stack.Push(child);
        }
        return null;
    }
}
