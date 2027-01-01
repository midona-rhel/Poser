using Poser.Application.Scene;
using Poser.Documents.Files;

namespace Poser.Application.Tests.Scene;

public sealed class ScenePortableAppearanceTests
{
    [Fact]
    public void Portable_save_counts_both_missing_and_unsealed_packages_and_keeps_the_portable_one()
    {
        var scene = new SceneFile();
        var reference = new SceneActorMcdf { Path = "actor.mcdf" };
        var portable = new SceneActorMcdf { PackageEntry = "appearance/actor.mcdf" };
        scene.Actors.AddRange([
            new() { Name = "Actor 1", AppearanceNotSaved = true, Mcdf = reference },
            new() { Name = "Actor 2", AppearanceNotSaved = true, Mcdf = portable },
            new() { Name = "Actor 3" },
        ]);
        var notes = new List<string>();
        var options = new SceneSaveOptions { IncludeModdedAppearance = true };

        Assert.Equal(2, SceneSavePolicy.Apply(scene, options, notes));
        Assert.Null(scene.Actors[0].Mcdf);
        Assert.True(scene.Actors[0].AppearanceNotSaved);
        Assert.Same(portable, scene.Actors[1].Mcdf);
        Assert.False(scene.Actors[1].AppearanceNotSaved);
        Assert.Contains(SceneSavePolicy.AppearanceNotSavedNote("Actor 1"), notes);
        Assert.DoesNotContain(SceneSavePolicy.AppearanceNotSavedNote("Actor 2"), notes);

        Assert.Equal(0, SceneSavePolicy.Apply(scene, options with { IncludeModdedAppearance = false }, notes));
        Assert.Null(scene.Actors[1].Mcdf);
    }
}
