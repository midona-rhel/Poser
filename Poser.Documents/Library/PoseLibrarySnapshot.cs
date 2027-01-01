using Poser.Domain.Library;

namespace Poser.Documents.Library;

/// <summary>
/// A scanned Library file. Search keys and display labels are prepared during
/// the scan to avoid repeatedly formatting them while drawing or filtering.
/// </summary>
public sealed record PoseLibraryEntry
{
    public required PoseLibraryEntryKind Kind { get; init; }
    public Domain.Scene.WorldAssetKind WorldKind { get; init; }

    /// <summary>Absolute path of the file.</summary>
    public required string FilePath { get; init; }

    /// <summary>File name without its extension.</summary>
    public required string Name { get; init; }

    /// <summary>Invariant lowercase copy of <see cref="Name"/> for search.</summary>
    public required string NameLower { get; init; }

    /// <summary>Last write time pre-formatted through
    /// <see cref="LibraryStamp.DateTimeFormat"/>.</summary>
    public required string ModifiedText { get; init; }

    public required DateTime Modified { get; init; }

    /// <summary>File size and UTC write time for reusing a thumbnail between scans.</summary>
    public (long Length, DateTime Modified)? FileVersion { get; init; }

    /// <summary>Index into the owning snapshot's <c>Folders</c> list.</summary>
    public required int Folder { get; init; }

    /// <summary>Null for a name-only scan. The selected tile can read these details later.</summary>
    public LibraryDetails? Details { get; init; }

    /// <summary>An Anamnesis <c>.cmp</c> file; carries no metadata.</summary>
    public bool IsLegacy { get; init; }

    /// <summary>The file format can contain a preview image.</summary>
    public bool HasThumbnail { get; init; }
}

/// <summary>
/// Result of a Library scan. Collections are copied before the result is shared
/// so readers can use the snapshot while another scan runs.
/// </summary>
public sealed record PoseLibrarySnapshot
{
    public required int Revision { get; init; }

    /// <summary>
    /// Scan request number used to reject results from an older scan.
    /// </summary>
    public required long Generation { get; init; }

    public required PoseLibraryScanResult TerminalResult { get; init; }

    /// <summary>
    /// Configured sources omitted because the scan reached its source limit.
    /// </summary>
    public int SkippedSourceCount { get; init; }

    /// <summary>Sorted by folder order, then <c>NameLower</c> ordinal.</summary>
    private IReadOnlyList<PoseLibraryEntry> _entries = Array.Empty<PoseLibraryEntry>();
    private IReadOnlyList<PoseLibraryFolder> _folders = Array.Empty<PoseLibraryFolder>();
    private IReadOnlyList<PoseLibrarySourceSnapshot> _sources =
        Array.Empty<PoseLibrarySourceSnapshot>();

    public required IReadOnlyList<PoseLibraryEntry> Entries
    {
        get => _entries;
        init => _entries = Freeze(value);
    }

    /// <summary>Flattened depth-first in display order.</summary>
    public required IReadOnlyList<PoseLibraryFolder> Folders
    {
        get => _folders;
        init => _folders = Freeze(value);
    }

    /// <summary>Configured sources in their persisted order, including
    /// disabled and invalid entries.</summary>
    public required IReadOnlyList<PoseLibrarySourceSnapshot> Sources
    {
        get => _sources;
        init => _sources = Freeze(value);
    }

    private static IReadOnlyList<T> Freeze<T>(IReadOnlyList<T>? values) =>
        Array.AsReadOnly((values ?? Array.Empty<T>()).ToArray());
}
