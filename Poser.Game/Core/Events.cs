using System.Collections.Generic;
using System.Linq;
using Poser.Domain.Identity;
using Poser.Application.Events;
using Poser.Game.Entities;

namespace Poser.Game.Core;

/// <summary>One present actor, as a value: what presence subscribers prune
/// their state against. Never the wrapper itself.</summary>
public readonly record struct ActorPresence(EntityId Id, nint Address);

/// <summary>
/// Published when the actor list changes (actors added/removed from GPose, or
/// a row field such as visibility). The payload is a copy taken at publish
/// time: a subscriber that refreshes the list during dispatch cannot change
/// what later subscribers see.
/// </summary>
public record ActorListChangedEvent(IReadOnlyList<ActorPresence> Actors) : IEvent
{
    public static ActorListChangedEvent Of(IEnumerable<IActor> actors) =>
        new(actors.Select(actor => new ActorPresence(actor.Id, actor.Address)).ToArray());
}

/// <summary>Requests a refresh of scene bindings on the next framework update.</summary>
public sealed record SceneBindingsChangedEvent : IEvent;
