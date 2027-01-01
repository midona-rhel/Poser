using Poser.Application.Settings;
using Poser.Documents.Config;

namespace Poser.Application.Tests.Settings;

public sealed class ReleaseNotesStateTests
{
    [Fact]
    public void Notes_are_remembered_only_after_a_successful_write()
    {
        using var file = new Files.StoreFixture("config.json");
        using var settings = new ConfigurationService(new ConfigurationFileStore(file.Path));
        var version = new Version(0, 9, 10, 0);
        var notes = new ReleaseNotesState(settings, version);
        Assert.True(notes.IsOpen);
        File.Delete(file.Path);
        Directory.CreateDirectory(file.Path);
        notes.MarkPresented();
        Assert.Null(settings.Config.LastSeenReleaseVersion);
        Directory.Delete(file.Path);
        notes.Open();
        notes.MarkPresented();
        Assert.False(new ReleaseNotesState(settings, version).IsOpen);
        Assert.True(new ReleaseNotesState(settings, new(0, 9, 11, 0)).IsOpen);
    }
}
