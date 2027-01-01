using System.IO;
using Poser.Documents.Files;

namespace Poser.Application.Tests.Files;

public sealed class AtomicFileTests
{
    [Fact]
    public void A_failed_disk_flush_keeps_the_old_pose_and_removes_the_temporary_file()
    {
        using var fixture = new StoreFixture();
        File.WriteAllText(fixture.Path, "original");
        var store = new AtomicPoseFileStore(new FlushFailingFileSystem());

        var result = store.Write(PoseFilePersistenceTests.ValidPose(), fixture.Path);

        Assert.Equal(PoseFileStoreFailureKind.TemporaryFlush, result.Failure!.Kind);
        Assert.Equal("original", File.ReadAllText(fixture.Path));
        Assert.Single(Directory.GetFiles(fixture.Root));
    }

    [Fact]
    public void A_failed_settings_replacement_leaves_no_unreported_recovery_file()
    {
        using var fixture = new StoreFixture();
        var path = Path.Combine(fixture.Root, "settings.json");
        File.WriteAllText(path, "original");

        // Settings use the default cleanup policy. Pose saves retain recovery files.
        var result = AtomicFile.Write(new SystemAtomicFileSystem(), path, "replacement"u8.ToArray(),
            new AtomicWriteOptions
            {
                Subject = "configuration",
                BeforePhase = (phase, _) =>
                {
                    if (phase == AtomicWritePhase.ReplaceDestination)
                        throw new IOException("replacement refused");
                },
            });

        Assert.Equal(AtomicWritePhase.ReplaceDestination, result.Phase);
        Assert.False(result.Committed);
        Assert.Equal("original", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(fixture.Root));
    }

    private sealed class FlushFailingFileSystem : IAtomicFileSystem
    {
        private readonly SystemAtomicFileSystem _inner = new();
        public Stream OpenRead(string path) => _inner.OpenRead(path);
        public Stream CreateNew(string path) => _inner.CreateNew(path);
        public void FlushToDisk(Stream stream) => throw new IOException("injected flush failure");
        public bool Exists(string path) => _inner.Exists(path);
        public void Replace(string source, string destination, string backup) =>
            _inner.Replace(source, destination, backup);
        public void Move(string source, string destination) => _inner.Move(source, destination);
        public void Delete(string path) => _inner.Delete(path);
    }
}
