using Newtonsoft.Json;
using Poser.Application.Settings;
using Poser.Domain.Preferences;
using Poser.Documents.Config;

namespace Poser.Application.Tests.Settings;

public sealed class ConfigurationRecoveryTests
{
    [Fact]
    public void Recovery_preserves_the_original_and_never_prunes_with_default_limits()
    {
        foreach (var content in new[] { "{ broken", "{}", """{"Version":5,"UI":null}""",
            """{"Version":5,"Library":{"Sources":[null]}}""", """{"Version":999}""" })
        {
            using var file = new Files.StoreFixture("config.json");
            File.WriteAllText(file.Path, content);
            using (var settings = new ConfigurationService(new(file.Path)))
            {
                Assert.NotEmpty(settings.LoadFailure);
                Assert.False(settings.Config.AutoSave.Enabled);
                Assert.Equal(!content.Contains("999"), settings.Save(false));
            }
            var original = content.Contains("999") ? file.Path : Assert.Single(Directory.GetFiles(file.Root, "*.bak-*"));
            Assert.Equal(content, File.ReadAllText(original));
        }
    }

    [Fact]
    public void Legacy_type_metadata_dictionaries_and_collection_wrappers_load_without_Core()
    {
        using var file = new Files.StoreFixture("config.json");
        var config = new PoserConfiguration();
        config.UI.Bindings["Undo"] = new("Ctrl+OEM_4", "");
        config.UI.DetachedPlacements["Inspector"] = new(new(12, 34), new(350, 600));
        config.BoneSymmetryOverrides["j_te_l"] = Poser.Domain.Preferences.SymmetryMode.Mirror;
        config.Skeleton.BoneVisibilityPresets.Add(new() { Name = "Saved", Bones = ["j_te_l"] });
        var json = JsonConvert.SerializeObject(config, new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.All });
        json = json.Replace(", Poser.Documents", ", Poser.Core").Replace(", Poser.Domain", ", Poser.Core");
        File.WriteAllText(file.Path, json);
        var loaded = new ConfigurationFileStore(file.Path).Load();
        Assert.Empty(loaded.Failure);
        Assert.Equal("Ctrl+[", KeyChord.Parse(loaded.Configuration.UI.Bindings["Undo"].Primary).ToString());
        Assert.Equal(new System.Numerics.Vector2(12, 34), loaded.Configuration.UI.DetachedPlacements["Inspector"].Position);
        Assert.Equal(Poser.Domain.Preferences.SymmetryMode.Mirror, loaded.Configuration.BoneSymmetryOverrides["j_te_l"]);
        Assert.Contains(loaded.Configuration.Skeleton.BoneVisibilityPresets, p => p.Name == "Saved" && p.Bones.Contains("j_te_l"));
    }
}
