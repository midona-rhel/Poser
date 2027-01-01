using Poser.Application.Scene;
using Poser.Domain.Scene;

namespace Poser.Application.Tests.Scene;

public sealed class ScenePlacementPreferencesTests
{
    [Fact]
    public void The_picker_and_load_resolve_the_same_map_default_until_a_file_has_an_explicit_choice()
    {
        var preferences = new SceneLoadPreferences();
        const ObjectPlacementMode fallback = ObjectPlacementMode.InFrontOfCamera;
        preferences.SetPlacement("other.xivs", ObjectPlacementMode.RelativeToCamera);
        foreach (var (saved, current, expected) in new[]
        {
            (10u, 10u, ObjectPlacementMode.AsSaved), (10u, 11u, fallback),
            (0u, 0u, fallback), (0u, 10u, fallback),
        })
        {
            var shown = preferences.PlacementFor("scene.xivs", saved, current, fallback);
            var options = preferences.ForLoad("scene.xivs", current, fallback);
            var resolved = SceneLoadPreferences.ResolveDefault(options, saved);
            Assert.Equal((saved, current, expected, expected), (saved, current, shown, resolved.Placement));
            Assert.False(resolved.PlaceRelativeToCurrentOrigin);
            Assert.Equal(expected, SceneLoadPreferences.ResolveDefault(resolved, 10).Placement);
        }

        var chosen = preferences.ForLoad("other.xivs", 10, fallback);
        Assert.Equal(ObjectPlacementMode.RelativeToCamera, SceneLoadPreferences.ResolveDefault(chosen, 10).Placement);
    }
}
