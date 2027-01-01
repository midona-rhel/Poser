using Poser.Application.Presentation;
using Poser.Documents.Config;

namespace Poser.Application.Tests.Presentation;

public sealed class BoneVisibilityDefaultsTests
{
    [Fact]
    public void Stock_upgrade_keeps_custom_names_and_refreshes_only_built_in_lists()
    {
        var settings = new SkeletonConfiguration();
        var presets = settings.BoneVisibilityPresets;
        presets.Add(new() { Name = "Body", Bones = ["custom"] });
        Assert.True(BoneVisibilityDefaults.Upgrade(settings));
        var stock = presets.Single(p => p.Name == "Head");
        stock.Name = "Renamed";
        stock.ShowByDefault = false;
        stock.Bones.Clear();
        settings.DefaultBonePresetsVersion--;
        Assert.True(BoneVisibilityDefaults.Upgrade(settings));
        Assert.NotEmpty(stock.Bones);
        Assert.False(stock.ShowByDefault);
        Assert.Equal("Renamed", stock.Name);
        Assert.Equal("custom", Assert.Single(presets.Single(p => p.Name == "Body").Bones));
    }
}
