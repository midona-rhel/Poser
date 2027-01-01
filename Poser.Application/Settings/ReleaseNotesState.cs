namespace Poser.Application.Settings;

/// <summary>
/// Which release notes to show: after an update, the notes of every version
/// since the one last seen; from Settings, the whole history. Remembers the
/// last version seen in the settings once the notes were really shown.
/// </summary>
public sealed class ReleaseNotesState
{
    private readonly ConfigurationService _configuration;
    private bool _presented;
    private readonly IReadOnlyList<ReleaseNotesEntry> _history;

    /// <summary>The installed Poser version, such as "0.9.27.0".</summary>
    public string Version { get; }
    public bool IsOpen { get; private set; }
    public bool ShowingHistory { get; private set; }
    public int ViewRevision { get; private set; }
    public IReadOnlyList<ReleaseNotesEntry> Entries { get; private set; }

    public ReleaseNotesState(ConfigurationService configuration, Version version)
    {
        _configuration = configuration;
        Version = version.ToString();
        var current = Normalize(version);
        bool hasSeen = System.Version.TryParse(configuration.Config.LastSeenReleaseVersion, out var seen);
        var previous = hasSeen ? Normalize(seen!) : null;
        _history = ReleaseNotesHistory.Entries.Where(entry => Normalize(entry.Version) <= current)
            .OrderByDescending(entry => Normalize(entry.Version)).ToArray();
        // Chosen now, because MarkPresented changes the last version seen.
        Entries = _history.Where(entry => previous is null || Normalize(entry.Version) > previous).ToArray();
        IsOpen = previous is null || current > previous;
        _presented = !IsOpen;
    }

    // Called when the notes were drawn. Creating this class is not enough:
    // if Poser's windows are hidden, the notes must still show next time.
    public void MarkPresented()
    {
        if (_presented || !IsOpen) return;
        var previous = _configuration.Config.LastSeenReleaseVersion;
        _configuration.Config.LastSeenReleaseVersion = Version;
        if (!_configuration.Save(notify: false))
            _configuration.Config.LastSeenReleaseVersion = previous;
        // A failed write must not run again every frame. Reopening retries it.
        _presented = true;
    }

    public void Dismiss() => IsOpen = false;
    public void Open()
    {
        _presented = System.Version.TryParse(_configuration.Config.LastSeenReleaseVersion, out var seen)
            && Normalize(seen) >= Normalize(System.Version.Parse(Version));
        ShowingHistory = true;
        Entries = _history;
        ViewRevision++;
        IsOpen = true;
    }

    private static Version Normalize(Version version) => new(
        version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));
}
