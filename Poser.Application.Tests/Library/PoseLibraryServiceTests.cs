using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Poser.Domain.Library;
using Poser.Documents.Files;
using Poser.Documents.Library;
using Poser.Application.Library;
using Poser.Application.Settings;
using Poser.Application.Tests.Files;
using Poser.Application.Tests.Fixtures;

namespace Poser.Application.Tests.Library;

public sealed class PoseLibraryServiceTests
{
    [Fact]
    public void A_failed_source_does_not_hide_healthy_sources()
    {
        using var fixture = new StoreFixture();
        var healthy = Path.Combine(fixture.Root, "healthy");
        var brokenRoot = Path.Combine(fixture.Root, "broken-root");
        var broken = Path.Combine(brokenRoot, "broken");
        var missing = Path.Combine(fixture.Root, "missing");
        Directory.CreateDirectory(healthy);
        Directory.CreateDirectory(broken);
        var pose = PoseFilePersistenceTests.ValidPose();
        pose.Author = "Actor 1";
        pose.PlaceName = "Place";
        pose.Tags = ["Sitting"];
        var path = Path.Combine(healthy, "sent.pose");
        Assert.True(AtomicPoseFileStore.Default.Write(pose, path).Succeeded);
        File.Copy(path, Path.Combine(broken, "hidden.pose"));

        using var config = new ConfigurationService(new Documents.Config.ConfigurationFileStore(fixture.Path));
        config.Config.Library.Sources =
        [
            new() { Name = "Healthy A", Path = healthy },
            new() { Name = "Broken B", Path = brokenRoot },
            new() { Name = "Missing C", Path = missing },
        ];
        var scanner = new LibraryScanner(directory => directory == broken
            ? throw new IOException("injected subtree failure")
            : Directory.Exists(directory));
        using var service = new PoseLibraryService(config, scanner);
        service.RequestScan();
        WaitForScan(service);
        Assert.Null(Assert.Single(service.Snapshot.Entries).Details);
        service.IndexMode = LibraryIndexMode.Browse;
        service.RequestScan();
        WaitForScan(service);
        Assert.Null(Assert.Single(service.Snapshot.Entries).Details);
        service.IndexMode = LibraryIndexMode.SearchPoses;
        service.RequestScan();
        WaitForScan(service);

        Assert.Equal(PoseLibraryScanResult.PartialFailure, service.Snapshot.TerminalResult);
        var indexed = Assert.Single(service.Snapshot.Entries);
        Assert.Equal("sent", indexed.Name);
        Assert.Equal("Actor 1", indexed.Details?.Author);
        Assert.Equal("Place", indexed.Details!.PosePlace);
        Assert.Contains("Sitting", indexed.Details.Tags);
        Assert.Equal(PoseLibrarySourceHealth.Failed,
            service.Snapshot.Sources.Single(item => item.Name == "Broken B").Health);
        Assert.Equal(PoseLibrarySourceHealth.Missing,
            service.Snapshot.Sources.Single(item => item.Name == "Missing C").Health);
    }

    [Fact]
    public async Task Adding_a_character_file_refuses_a_blocked_folder_and_skips_duplicate_content()
    {
        using var fixture = new StoreFixture();
        using var config = new ConfigurationService(new Documents.Config.ConfigurationFileStore(fixture.Path));
        var root = Path.Combine(fixture.Root, "characters");
        config.Config.Library.Sources = [new() { Kind = LibrarySourceKind.PoserMcdfs, Path = root }];
        using var service = new PoseLibraryService(config);
        var files = new CharacterFileLibrary(config, new McdfHashIndex(() => root), service);
        var source = Path.Combine(fixture.Root, "actor.chara");
        const string original = """{ "Height": 51 }""";
        File.WriteAllText(source, original);
        var read = new Poser.Documents.Appearance.CharacterAppearanceFiles().Read(source);
        Assert.NotNull(read.Value);
        var token = TestContext.Current.CancellationToken;
        var applied = new Poser.Application.Integration.AppliedCharacterFile(source, read.Value.Digest);
        File.WriteAllText(root, "blocked");
        Assert.False((await files.AddAsync(applied, token)).Success);
        Assert.Equal("blocked", File.ReadAllText(root));
        File.Delete(root);
        File.WriteAllText(source, original.Replace("51", "52"));
        Assert.False((await files.AddAsync(applied, token)).Success);
        Assert.Empty(Directory.GetFiles(root));
        File.WriteAllText(source, original);
        Assert.True((await files.AddAsync(applied, token)).Success);
        var renamed = Path.Combine(fixture.Root, "copy.chara");
        File.Move(source, renamed);
        Assert.True((await files.AddAsync(applied with { Path = renamed }, token)).Success);
        Assert.Equal(original, File.ReadAllText(Assert.Single(Directory.GetFiles(root))));
        WaitForScan(service);
    }

    private static void WaitForScan(PoseLibraryService service)
    {
        Assert.True(
            SpinWait.SpinUntil(() => !service.IsScanning, TimeSpan.FromSeconds(10)),
            "The library scan did not finish.");
    }
}
