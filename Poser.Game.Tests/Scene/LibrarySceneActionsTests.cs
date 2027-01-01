using System.Numerics;
using NSubstitute;
using Poser.Application.Library;
using Poser.Application.Scene;
using Poser.Domain.Operations;
using Poser.Domain.Scene;
using Poser.Domain.Library;

namespace Poser.Game.Tests.Scene;

public sealed class LibrarySceneActionsTests
{
    [Fact]
    public void Adding_entries_and_scenes_leaves_existing_actors_alone_even_when_full_loads_replace_the_scene()
    {
        var scene = Substitute.For<ISceneWorkflow>();
        var anchors = Substitute.For<IPlacementAnchorSource>();
        anchors.TryCurrentFor(ObjectPlacementMode.RelativeToCamera, out Arg.Any<Vector3>(),
            out Arg.Any<float>(), out Arg.Any<string?>()).Returns(call =>
        {
            call[1] = new Vector3(3, 4, 5); call[2] = 1.25f; call[3] = null; return true;
        });
        var preferences = new SceneLoadPreferences { Options = new() { ClearExistingScene = true } };
        var actions = new LibrarySceneActions(scene, preferences, anchors,
            Substitute.For<ISceneCreation>(), Substitute.For<IPendingSceneCreation>());
        foreach (var kind in new[] { PoseLibraryEntryKind.Group, PoseLibraryEntryKind.Prop, PoseLibraryEntryKind.Overlay })
        {
            string path = $"{kind}.xivs";
            actions.SpawnEntry(path, kind, ObjectPlacementMode.RelativeToCamera);
            scene.Received().BeginLoad(path, Arg.Is<SceneLoadOptions>(o =>
                !o.ClearExistingScene && !o.IncludeEnvironment && o.PlacementPosition == new Vector3(3, 4, 5)
                && o.PlacementYaw == 1.25f && (!o.IncludeActors || !o.ReuseExistingActors)
                && (!o.IncludeWorldObjects || o.SpawnWorldObjectCopies)));
        }
        actions.SpawnEntry("environment.xive", PoseLibraryEntryKind.Environment, ObjectPlacementMode.AsSaved);
        scene.Received().BeginLoad("environment.xive", Arg.Is<SceneLoadOptions>(o =>
            !o.ClearExistingScene && o.IncludeEnvironment && !o.IncludeActors && !o.IncludeProps));
        actions.AddScene("add.xivs", ObjectPlacementMode.RelativeToCamera);
        scene.Received().BeginLoad("add.xivs", Arg.Is<SceneLoadOptions>(o =>
            !o.ClearExistingScene && !o.ReuseExistingActors && !o.IncludeEnvironment &&
            !o.IncludeCameras && !o.IncludeWorldObjects && o.IncludeActors && o.IncludeOverlays &&
            o.IncludeProps && o.IncludeLights && o.PlacementPosition == new Vector3(3, 4, 5)));
        preferences.SetPlacement("missing.xivs", ObjectPlacementMode.RelativeToSelectedActor);
        Assert.False(actions.LoadScene("missing.xivs", ObjectPlacementMode.AsSaved).Success);
        scene.DidNotReceive().BeginLoad("missing.xivs", Arg.Any<SceneLoadOptions>());
        actions.LoadScene("scene.xivs", ObjectPlacementMode.AsSaved);
        scene.Received().BeginLoad("scene.xivs", Arg.Is<SceneLoadOptions>(o => o.ClearExistingScene && o.ReuseExistingActors && o.IncludeEnvironment && !o.SpawnWorldObjectCopies));
    }
}

