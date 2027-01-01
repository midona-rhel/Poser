using System.Numerics;
using Poser.Application.Scene;
using Poser.Domain.Scene;
using Poser.Documents.Files;

namespace Poser.Application.Tests.Scene;

public sealed class SceneLoadPlacementTests
{
    private static SceneFile TwoProps() => new()
    {
        SceneId = Guid.NewGuid(),
        Props =
        [
            new SceneProp { Key = Guid.NewGuid(), Name = "A",
                Transform = new LightFile.TransformData { Position = new(10, 0, 0), Rotation = Quaternion.Identity, Scale = Vector3.One } },
            new SceneProp { Key = Guid.NewGuid(), Name = "B",
                Transform = new LightFile.TransformData { Position = new(20, 0, 0), Rotation = Quaternion.Identity, Scale = Vector3.One } },
        ],
    };

    [Fact]
    public void An_entry_without_a_saved_anchor_lands_its_centre_on_the_current_anchor()
    {
        var scene = TwoProps();
        scene.Cameras.Add(new SceneCamera
        {
            Key = Guid.NewGuid(), Camera = new CameraFile { OrbitPosition = new Vector3(15, 0, 0) },
        });
        var model = new SceneWorldObject { Transform = new LightFile.TransformData
            { Position = new(15, 0, 0), Rotation = Quaternion.Identity, Scale = Vector3.One } };
        scene.WorldObjects = [model];
        var pose = new PoseFile { ModelAbsoluteValues = new() { Position = new(15, 0, 0), Rotation = Quaternion.Identity } };
        scene.Actors.Add(new SceneActor { Pose = pose });
        Assert.Equal(new Vector3(15, 0, 0), SceneLoadPlacement.ContentCentroid(new SceneFile { Actors = scene.Actors }));
        var notes = new List<string>();
        var options = new SceneLoadOptions
        {
            SpawnWorldObjectCopies = true,
            Placement = ObjectPlacementMode.RelativeToSelectedActor,
            PlacementPosition = new Vector3(0, 0, 5),
        };

        Assert.Null(SceneLoadPlacement.Apply(scene, options, null, notes));

        Assert.Equal(new Vector3(0, 0, 5), pose.ModelAbsoluteValues.Position);
        Assert.True(model.Spawned);
        Assert.Equal(new Vector3(0, 0, 5), model.Transform.Position);
        Assert.Equal(new Vector3(-5, 0, 5), scene.Props[0].Transform.Position);
        Assert.Equal(new Vector3(5, 0, 5), scene.Props[1].Transform.Position);
        Assert.Equal(new Vector3(0, 0, 5), scene.Cameras[0].Camera!.OrbitPosition);
        Assert.Contains(notes, note => note.Contains("centre"));
    }

    [Fact]
    public void A_relative_load_with_nobody_to_place_against_refuses_and_moves_nothing()
    {
        var scene = TwoProps();
        scene.Origin = Vector3.Zero;
        var notes = new List<string>();

        var refusal = SceneLoadPlacement.Apply(
            scene, new SceneLoadOptions { PlaceRelativeToCurrentOrigin = true }, null, notes);

        Assert.NotNull(refusal);
        Assert.Equal(new Vector3(10, 0, 0), scene.Props[0].Transform.Position);
        Assert.Empty(notes);
    }

    [Fact]
    public void An_environment_without_spatial_entries_keeps_its_saved_time()
    {
        var scene = new SceneFile { SceneId = Guid.NewGuid(), Environment = new() { MinuteOfDay = 47 } };
        var notes = new List<string>();

        Assert.Null(SceneLoadPlacement.Apply(
            scene, new SceneLoadOptions { Placement = ObjectPlacementMode.InFrontOfCamera }, null, notes));

        Assert.Equal(47, scene.Environment.MinuteOfDay);
        Assert.Single(notes);
    }
}
