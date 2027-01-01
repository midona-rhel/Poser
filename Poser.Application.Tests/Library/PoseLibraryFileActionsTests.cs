using System;
using System.IO;
using Poser.Application.Library;
using Poser.Application.Settings;
using Poser.Documents.Config;
using Poser.Documents.Files;
using Poser.Documents.Library;
using Poser.Application.Tests.Files;

namespace Poser.Application.Tests.Library;

public sealed class PoseLibraryFileActionsTests : IDisposable
{
    private readonly StoreFixture _store = new();
    private readonly ConfigurationService _config;
    private readonly PoseLibraryService _library;
    private readonly LibraryFileOperations _actions;

    public PoseLibraryFileActionsTests()
    {
        _config = new(new ConfigurationFileStore(Path.Combine(_store.Root, "config.json")));
        _config.Config.Library.Sources = [new() { Kind = LibrarySourceKind.Custom, Path = _store.Root }];
        _library = new(_config);
        var backups = new AutoSaveLibrary(Path.Combine(_store.Root, "poses"), Path.Combine(_store.Root, "scenes"));
        _actions = new(_config, _library, backups);
    }

    public void Dispose()
    {
        _library.Dispose();
        Assert.True(SpinWait.SpinUntil(() => !_library.IsScanning, TimeSpan.FromSeconds(5)));
        _store.Dispose();
    }

    private string Write(string name, string contents)
    {
        var path = Path.Combine(_store.Root, name + ".pose");
        File.WriteAllText(path, contents);
        return path;
    }

    [Fact]
    public void Rename_and_move_refuse_existing_files_and_external_folders()
    {
        const string original = """{"Author":"Actor 1"}""";
        var path = Write("original", original);
        Assert.True(_actions.OpenMetadata(path, out _).Success);
        var taken = Write("taken", "existing data");
        var sub = Directory.CreateDirectory(Path.Combine(_store.Root, "sub")).FullName;

        var external = Directory.CreateDirectory(Path.Combine(sub, "external")).FullName;
        _config.Config.Library.Sources.Add(new() { Kind = LibrarySourceKind.Brio, Path = external });
        var protectedFile = Path.Combine(external, "protected.pose");
        File.Copy(path, protectedFile);
        Assert.False(_actions.OpenMetadata(protectedFile, out _).Success);
        Assert.False(_actions.Move(path, external).Succeeded);
        Assert.False(File.Exists(Path.Combine(external, "original.pose")));
        Assert.False(_actions.PrepareDelete([protectedFile], out _).Success);
        Assert.False(_actions.Rename(protectedFile, "other").Succeeded);
        Assert.False(_actions.Move(protectedFile, _store.Root).Succeeded);
        Assert.Equal(original, File.ReadAllText(protectedFile));
        Assert.False(_actions.Rename(path, "../other").Succeeded);
        Assert.False(_actions.Move(path, Path.Combine(sub, "missing")).Succeeded);
        Assert.False(_actions.Rename(path, "taken").Succeeded);
        Assert.Equal("existing data", File.ReadAllText(taken));
        Assert.Equal(original, File.ReadAllText(path));

        Assert.True(_actions.SetFavorite(path, true).Success);
        File.Delete(Path.Combine(_store.Root, "config.json"));
        Directory.CreateDirectory(Path.Combine(_store.Root, "config.json"));
        var renamed = _actions.Rename(path, " renamed ");
        Assert.True(renamed.Succeeded, renamed.Detail);
        var moved = _actions.Move(renamed.ResultPath!, sub);

        Assert.NotNull(renamed.Warning);
        Assert.True(moved.Succeeded, moved.Detail);
        Assert.NotNull(moved.Warning);
        Assert.True(SpinWait.SpinUntil(() => !_library.IsScanning, TimeSpan.FromSeconds(5)));
        Assert.Contains(_library.Snapshot.Entries, x => x.FilePath == moved.ResultPath);
        Assert.Equal(Path.Combine(sub, "renamed.pose"), moved.ResultPath);
        Assert.Equal(original, File.ReadAllText(moved.ResultPath!));
    }

    [Fact]
    public void Delete_refuses_the_whole_selection_when_a_file_was_replaced_during_confirmation()
    {
        var first = Write("first", "original data");
        var second = Write("second", "original data");
        var time = File.GetLastWriteTimeUtc(second);
        Assert.True(_actions.PrepareDelete([first, second], out var targets).Success);
        File.WriteAllText(second + ".tmp", "replaced data");
        File.Move(second + ".tmp", second, overwrite: true);
        File.SetLastWriteTimeUtc(second, time);
        Assert.False(Assert.Single(_actions.Delete(targets)).Succeeded);
        Assert.Equal("original data", File.ReadAllText(first));
        Assert.Equal("replaced data", File.ReadAllText(second));
        Assert.True(_actions.PrepareDelete([second], out targets).Success);
        Assert.True(Assert.Single(_actions.Delete(targets)).Succeeded);
        Assert.False(File.Exists(second));
    }

    [Fact]
    public void Editing_a_description_preserves_pose_data_and_refuses_a_stale_draft()
    {
        var original = PoseFilePersistenceTests.ValidPose();
        original.Author = "Actor 1";
        original.Tags = ["sample", "workflow"];
        original.Base64Image = "thumbnail";
        var path = _store.Path;
        Assert.True(AtomicPoseFileStore.Default.Write(original, path).Succeeded);
        Assert.True(_actions.OpenMetadata(path, out var draft).Success);
        Assert.NotNull(draft);
        Assert.Equal(original.Author, draft.Author);
        Assert.Equal("sample, workflow", draft.Tags);
        Assert.True(draft.HasImage);
        Assert.True(_actions.EditMetadata(draft, draft.Author, draft.Tags, "updated", PosePreviewImageEdit.Keep).Succeeded);

        var bytes = File.ReadAllBytes(path);
        Assert.False(_actions.EditMetadata(draft, "", "", "stale", PosePreviewImageEdit.Cleared).Succeeded);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        var read = AtomicPoseFileStore.Default.Read(path).Pose!;
        Assert.Equal("updated", read.Description);
        Assert.Equal(original.Bones["j_kao"].Position, read.Bones["j_kao"].Position);
        Assert.Equal(original.Bones["j_kao"].Rotation, read.Bones["j_kao"].Rotation);
        Assert.Equal(original.Author, read.Author);
        Assert.Equal(original.Tags, read.Tags);
        Assert.Equal(original.Base64Image, read.Base64Image);
    }

    [Fact]
    public void Quarantine_keeps_both_files_when_their_names_match()
    {
        var first = Write("broken", "{ one");
        Assert.False(_actions.OpenMetadata(first, out _).Success);
        var firstQuarantine = _actions.Quarantine(first);
        var second = Write("broken", "{ two");
        var secondQuarantine = _actions.Quarantine(second);

        Assert.True(firstQuarantine.Succeeded);
        Assert.True(secondQuarantine.Succeeded);
        Assert.Equal("{ one", File.ReadAllText(firstQuarantine.ResultPath!));
        Assert.Equal("{ two", File.ReadAllText(secondQuarantine.ResultPath!));
        Assert.False(File.Exists(second));
    }
}
