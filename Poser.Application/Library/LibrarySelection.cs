using Poser.Domain.Identity;
using Poser.Domain.Scene;

namespace Poser.Application.Library;

public static class LibrarySelection
{
    public static bool CanApply(ActorDescriptor? actor, bool characterFile) =>
        actor != null && (characterFile || actor.CharacterSkeleton != null);

    // Only the automatic choice can fall back to another actor.
    public static ActorId? ApplyTarget(SceneSnapshot scene, ActorId? choice, ActorId? selected, bool characterFile)
    {
        if (choice is { } explicitId)
            return CanApply(scene.FindActor(explicitId), characterFile) ? explicitId : null;
        if (selected is { } id && CanApply(scene.FindActor(id), characterFile)) return id;
        foreach (var actor in scene.Actors)
            if (CanApply(actor, characterFile)) return actor.Id;
        return null;
    }

    public static IEnumerable<int> Range(IEnumerable<int> displayOrder, int anchor, int clicked)
    {
        var tiles = displayOrder.ToList();
        int start = tiles.IndexOf(anchor);
        int end = tiles.IndexOf(clicked);
        if (end < 0) return [];
        if (start < 0) return [clicked];
        return tiles.GetRange(Math.Min(start, end), Math.Abs(start - end) + 1);
    }

    public static List<int> Targets(IEnumerable<int> displayOrder, IReadOnlySet<int> selected, int clicked)
    {
        if (!selected.Contains(clicked)) return displayOrder.Contains(clicked) ? [clicked] : [];
        var targets = displayOrder.Where(selected.Contains).ToList();
        return targets.Contains(clicked) ? targets : [];
    }
}
