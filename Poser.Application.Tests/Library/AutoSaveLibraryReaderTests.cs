using Poser.Application.Tests.Files;
using System.IO;
using Poser.Documents.Files;
using Poser.Documents.Library;
using Poser.Application.Library;

namespace Poser.Application.Tests.Library;

/// <summary>The Auto-saves tab's listing of scene and old pose autosave folders.</summary>
public sealed class AutoSaveLibraryReaderTests
{
    [Fact]
    public void Browsing_lists_scenes_without_a_pose_folder_and_leaves_legacy_backups_intact()
    {
        using var fixture = new StoreFixture();
        var scenes = Path.Combine(fixture.Root, "scenes");
        var store = new Poser.Documents.AutoSave.SceneAutoSaveStore(scenes, _ => { });
        var scene = new SceneFile { SceneId = Guid.NewGuid() };
        var now = new DateTime(2026, 1, 2, 3, 4, 5);
        var (path, result) = store.Write(scene, now);
        Assert.True(result.Succeeded);
        var legacy = Path.Combine(fixture.Root, "legacy");
        var library = new AutoSaveLibrary(legacy, scenes);
        library.RequestScan();
        List<AutoSaveFolder>? scan = null;
        Assert.True(SpinWait.SpinUntil(() => (scan = library.TakeLatest()) != null, TimeSpan.FromSeconds(5)));
        Assert.Equal(path, Assert.Single(Assert.Single(scan!).Entries).FilePath);
        Assert.False(Directory.Exists(legacy));

        var day = Directory.CreateDirectory(Path.Combine(legacy, "2026-01-01 01-02-03Z"));
        var backup = Path.Combine(day.FullName, "01-02-03 Actor 1.pose");
        File.WriteAllText(backup, "original");
        var old = Path.Combine(scenes, "backup.poserscene");
        File.WriteAllText(old, "scene");
        library.RequestScan();
        Assert.True(SpinWait.SpinUntil(() => (scan = library.TakeLatest()) != null, TimeSpan.FromSeconds(5)));
        Assert.Contains(scan!.SelectMany(folder => folder.Entries), item => item.FilePath == backup);
        var unrelated = Path.Combine(Path.GetDirectoryName(path)!, "manual.xivs");
        File.WriteAllText(unrelated, "manual save");
        var (latest, saved) = store.Write(scene, now);
        Assert.True(saved.Succeeded);
        Assert.NotEqual(path, latest);
        File.SetLastWriteTimeUtc(latest, DateTime.UtcNow.AddMinutes(1));
        store.Prune(1);
        Assert.False(File.Exists(path));
        Assert.True(File.Exists(latest));
        Assert.Equal("manual save", File.ReadAllText(unrelated));
        Assert.Equal("original", File.ReadAllText(backup));
        Assert.Equal("scene", File.ReadAllText(old));
    }
}
