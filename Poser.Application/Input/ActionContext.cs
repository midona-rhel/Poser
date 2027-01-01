using Poser.Application.Animation;
using Poser.Application.Presentation;
using Poser.Application.Scene;
using Poser.Application.Posing;
using Poser.Documents.Config;
using Poser.Domain.Identity;
using Poser.Domain;

namespace Poser.Application.Input;

/// <summary>One menu frame or shortcut press uses the same scene selection for every command.</summary>
public sealed class ActionContext(SceneSession scene, ICameraControl cameras,
    IAnimationPlayback animation, ILightControl lights, IkCommands ik, Func<ActorId, bool> canPose, Func<ActorId, bool> canCapture)
{
    private static readonly Dictionary<string, KeybindAction> Commands =
        KeybindRegistry.Commands.ToDictionary(action => action.Id);

    public ActorId? Actor { get; } = scene.Selection.PrimaryActor is { } actor
        && scene.Selection.Selected.All(item => item.OwningActor == actor)
        && scene.Snapshot.FindActor(actor) != null ? actor : null;

    public static IReadOnlyList<string> CameraTools { get; } = [KeybindRegistry.Dolly, KeybindRegistry.Portrait];
    public static IReadOnlyList<string> ActorTools { get; } = [KeybindRegistry.Playback, KeybindRegistry.GeneratePhysics, KeybindRegistry.Center];
    public static IReadOnlyList<string> IkTools { get; } = [KeybindRegistry.EnableIk, KeybindRegistry.BakeIk];
    public static IReadOnlyList<string> LightTools { get; } = [KeybindRegistry.Light, KeybindRegistry.Shadows, KeybindRegistry.Reflections];
    private static readonly string[] MixedTools = ["Deselect"];

    public IReadOnlyList<string> SelectionTools => scene.Selection.Selected.Count > 1
        ? MixedTools
        : scene.Selection.Primary?.Kind switch
        {
            SceneEntityKind.Actor => ActorTools,
            SceneEntityKind.Bone => IkTools,
            SceneEntityKind.Light => LightTools,
            SceneEntityKind.Camera when scene.Selection.Primary?.Camera == Live?.Id => CameraTools,
            null => CameraTools,
            _ => MixedTools,
        };

    private readonly Lazy<CameraReading?> _live = new(() =>
        scene.Snapshot.Cameras.FirstOrDefault(camera => camera.IsLive) is { } live
            ? cameras.Read(live.Id) : null);
    public CameraReading? Live => _live.Value;
    private bool? _posable;

    private readonly Lazy<LightReading?> _light = new(() =>
        scene.Selection.Selected.Count == 1 && scene.Selection.Primary?.Light is { } id ? lights.Read(id) : null);
    private IReadOnlyList<TransformTargetId>? _targets;
    private IReadOnlyList<TransformTargetId> BakeTargets =>
        _targets ??= Actor is { } actor ? ik.BakeTargets(actor) : [];
    private TransformTargetId? Endpoint => scene.Selection.Selected.Count == 1 && scene.Selection.Primary?.Bone is { } bone
        ? TransformTargetId.ForBone(bone) : null;

    // UI-only commands open a picker or start a drag. These commands edit the scene directly.
    public static IReadOnlyDictionary<string, Func<ActionContext, Outcome>> Edits { get; } =
        new Dictionary<string, Func<ActionContext, Outcome>>
        {
            [KeybindRegistry.BakeIk] = context => context.Bake(),
            [KeybindRegistry.EnableIk] = context => context.EnableIk(),
            [KeybindRegistry.Light] = context => context.ToggleLight(LightProperties.IsOn),
            [KeybindRegistry.Shadows] = context => context.ToggleLight(LightProperties.CastsDynamicShadows),
            [KeybindRegistry.Reflections] = context => context.ToggleLight(LightProperties.HasReflection),
            [KeybindRegistry.Playback] = context => context.TogglePlayback(),
            [KeybindRegistry.Portrait] = context => context.TogglePortrait(),
            [KeybindRegistry.Physics] = context => context.TogglePhysics(),
        };

    private Outcome Bake() => ik.Bake(BakeTargets);
    private Outcome EnableIk() => ik.SetEnabled([Endpoint!.Value], true);

    public bool Active(string id) => id switch
    {
        KeybindRegistry.Light => _light.Value?.IsOn == true,
        KeybindRegistry.Shadows => _light.Value?.CastsDynamicShadows == true,
        KeybindRegistry.Reflections => _light.Value?.HasReflection == true,
        KeybindRegistry.Portrait => Live?.IsPortraitMode == true,
        KeybindRegistry.Physics => !animation.IsPhysicsFrozen,
        KeybindRegistry.Playback => Actor is { } actor && animation.IsSupported(actor) && animation.AnyPlaying(actor),
        _ => false,
    };

    private Outcome ToggleLight(EntityProperty<LightId, bool> property)
    {
        lights.Seal();
        return lights.Update(_light.Value!.Id, property, on => !on);
    }

    private Outcome TogglePhysics() => animation.SetScenePhysicsFrozen(!animation.IsPhysicsFrozen);
    private Outcome TogglePortrait() => cameras.SetPortrait(Live!.Id, !Live.IsPortraitMode);

    private Outcome TogglePlayback()
    {
        var actor = Actor!.Value;
        return animation.TogglePlayback(actor);
    }

    public bool Allows(string id) => Commands.TryGetValue(id, out var action) && Allows(action);

    public bool Allows(KeybindAction action) => action.Id switch
    {
        KeybindRegistry.BakeIk => BakeTargets.Count > 0,
        KeybindRegistry.EnableIk => Endpoint is { } endpoint && ik.CanEnable(endpoint),
        KeybindRegistry.Light or KeybindRegistry.Shadows or KeybindRegistry.Reflections =>
            _light.Value is { Available: true },
        KeybindRegistry.GeneratePhysics => Actor is { } target && canCapture(target),
        KeybindRegistry.Dolly => Live is { CanDollyZoom: true },
        KeybindRegistry.Portrait => Live is { IsLive: true, IsLocked: false },
        KeybindRegistry.Center => Actor.HasValue && Live is { IsLive: true, IsLocked: false },
        KeybindRegistry.Playback => Actor is { } id && animation.IsSupported(id),
        "Deselect" or "Undo selected entity" or "Redo selected entity" => scene.Selection.Primary != null,
        "Next camera" or "Previous camera" => scene.Snapshot.Cameras.Count > 1,
        "Freeze all actors" or "Resume all actors" => scene.Snapshot.Actors.Count > 0,
        _ when action.Group == KeybindRegistry.GroupPose => _posable ??= Actor is { } id && canPose(id),
        _ => true,
    };
}
