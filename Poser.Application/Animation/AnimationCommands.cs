using Poser.Domain;
using Poser.Domain.Animation;
using Poser.Domain.Identity;

namespace Poser.Application.Animation;

public static class AnimationCommands
{
    public static Outcome SetPlaying(this IAnimationPlayback animation, ActorId actor, bool playing) =>
        playing ? animation.Resume(actor) : animation.Pause(actor);

    public static Outcome TogglePlayback(this IAnimationPlayback animation, ActorId actor) =>
        animation.SetPlaying(actor, !animation.AnyPlaying(actor));

    public static Outcome SetAdvanced(this IAnimationPlayback animation, ActorId actor, bool enabled, IExpressionPreview expressions) =>
        animation.Tracked(actor, enabled ? "Advanced animation on" : "Advanced animation off",
            () => SetAdvancedCore(animation, actor, enabled, expressions));

    private static Outcome SetAdvancedCore(IAnimationPlayback animation, ActorId actor, bool enabled, IExpressionPreview expressions)
    {
        if (!enabled)
        {
            var expression = expressions.Reset(actor);
            if (!expression.Success) return expression;
            var reset = ResetLayers(animation, actor);
            if (!reset.Success) return reset;
        }
        // Entering only exposes the existing layers. Leaving keeps the prior
        // layer changes if a later reset fails; Basic is selected only after success.
        animation.SetAdvancedState(actor, enabled);
        animation.ForgetGeneral(actor);
        return Outcome.Ok();
    }

    /// <summary>The General section's Apply. Plays the chosen animation in the
    /// version for how the actor is now, which for a sitting or mounted actor can
    /// be another emote on another layer. When the last General animation played
    /// on a different layer, that layer is reset first, so only one plays. The
    /// exception is a Full body animation that the actor sits or lies in: the
    /// seated version of the next emote plays on top of it.</summary>
    public static Outcome ApplyGeneral(this IAnimationPlayback animation, ActorId actor, TimelineEntry chosen, bool playFromStart) =>
        animation.Tracked(actor, "Apply animation", () => ApplyGeneralCore(animation, actor, chosen, playFromStart));

    private static Outcome ApplyGeneralCore(IAnimationPlayback animation, ActorId actor, TimelineEntry chosen, bool playFromStart)
    {
        var previous = animation.GeneralFor(actor)?.Played;
        if (animation.PostureEntry(actor, chosen, out var refusal) is not { } entry)
            return Outcome.Fail(refusal!);
        bool keepsPosture = entry.TimelineId != chosen.TimelineId;
        if (previous is { } played && played.Slot != entry.Slot
            && !(keepsPosture && played.Slot == AnimationSlot.Base))
        {
            var cleared = animation.ResetSlot(actor, played.Slot);
            if (!cleared.Success)
                return cleared;
        }
        var selected = animation.ChooseSlot(actor, entry.Slot, (ushort)entry.TimelineId);
        if (!selected.Success)
            return selected;
        animation.SetGeneral(actor, new GeneralChoice(chosen, entry));
        return animation.PlaySelectedSlot(actor, entry.Slot, entry, playFromStart);
    }

    /// <summary>The General section's Reset: puts back what the actor did before
    /// the first Apply, on the layer the General animation played on.</summary>
    public static Outcome ResetGeneral(this IAnimationPlayback animation, ActorId actor)
    {
        var slot = animation.GeneralFor(actor)?.Played?.Slot ?? AnimationSlot.Base;
        return animation.Tracked(actor, "Reset animation", () =>
        {
            var reset = animation.ResetSlot(actor, slot);
            if (!reset.Success) return reset;
            animation.ForgetGeneral(actor);
            return slot != AnimationSlot.Base && animation.LoopWantedFor(actor, AnimationSlot.Base)
                ? animation.SetSlotLoop(actor, AnimationSlot.Base, 0, false)
                : reset;
        });
    }

    /// <summary>Restores outgoing advanced layers in their existing order.
    /// A failed restore leaves earlier successes intact and keeps the mode unchanged.</summary>
    private static Outcome ResetLayers(IAnimationPlayback animation, ActorId actor)
    {
        foreach (var slot in new[] { AnimationSlot.Base, AnimationSlot.UpperBody,
                     AnimationSlot.Facial, AnimationSlot.Additive, AnimationSlot.Lips })
        {
            var reset = animation.ResetSlot(actor, slot);
            if (!reset.Success)
                return reset;
        }
        return Outcome.Ok();
    }
}
