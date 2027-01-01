using Poser.Application.Scene;
using Poser.Domain.Identity;

namespace Poser.Application.Posing;

/// <summary>Both the actor menu and shortcuts select the generated group after capture.</summary>
public sealed class ActorColliderCommand(IActorColliderCapture capture, SceneSession scene, SceneGroups groups,
    Settings.ConfigurationService configuration, Presentation.IUserNotices notices)
{
    public bool CanCreate(ActorId actor) =>
        !capture.Busy && scene.Snapshot.FindActor(actor)?.CharacterSkeleton != null;

    public async void Create(ActorId actor, string control)
    {
        if (scene.Snapshot.FindActor(actor) is not { } target || !CanCreate(actor))
        {
            notices.Refused($"{control} needs an available actor with a skeleton and no capture in progress.");
            return;
        }
        try
        {
            var result = await capture.CreateAsync(actor, configuration.GetDisplayName(actor.LogicalId, target.Name));
            var group = result.Group;
            scene.Selection.Select(group.Members[0]);
            foreach (var member in group.Members.Skip(1)) scene.Selection.Add(member);
            groups.ActiveGroupId = group.Id;
            if (result.Warning != null) notices.Note(result.Warning);
        }
        catch (Exception ex)
        {
            notices.Failed($"{control} failed. {ex.Message}");
        }
    }
}
