using System;
using System.Collections.Generic;
using System.IO;
using Poser.Domain.Library;
using Poser.Documents.Files;
using Poser.Documents.Mcdf;

namespace Poser.Documents.Library;

/// <summary>What a library file action was asked to do.</summary>
public enum PoseLibraryFileActionKind : byte
{
    Rename,
    Move,
    Delete,
    Quarantine,
    Probe,
    EditMetadata,
}

/// <summary>
/// What a metadata edit does to a pose's stored preview image. The default is
/// "leave it alone", so a caller that shows no image control cannot erase one
/// by omission — the same rule the description follows.
/// </summary>
public readonly record struct PosePreviewImageEdit(bool Remove, string? Base64)
{
    /// <summary>Leave whatever the file already carries.</summary>
    public static PosePreviewImageEdit Keep => default;

    /// <summary>Drop the stored image.</summary>
    public static PosePreviewImageEdit Cleared => new(true, null);

    /// <summary>Store this base64 image, adding or replacing.</summary>
    public static PosePreviewImageEdit Set(string base64) => new(false, base64);
}

/// <summary>A file change can succeed even when saving the updated favorites fails.</summary>
public sealed record PoseLibraryFileActionResult
{
    public required PoseLibraryFileActionKind Kind { get; init; }

    public string? Warning { get; init; }

    public required bool Succeeded { get; init; }

    /// <summary>Where the file lives after a successful rename, move,
    /// or quarantine; null for the other kinds and for refusals.
    /// </summary>
    public string? ResultPath { get; init; }

    /// <summary>The refusal reason, or a short success note. Never null.
    /// </summary>
    public string Detail { get; init; } = string.Empty;

    /// <summary>Probe only: the re-read's typed metadata status.</summary>
    public PoseLibraryMetadataStatus? ProbeStatus { get; init; }
}

/// <summary>Reads or changes one file. LibraryFileOperations checks folder permissions and requests a rescan.</summary>
public static class PoseLibraryFileActions
{
    /// <summary>The per-directory folder quarantined files move into. The
    /// library scan skips folders of this name, which is what takes a
    /// quarantined file out of the browser without deleting the evidence.
    /// </summary>
    public const string QuarantineFolderName = ".quarantine";

    /// <summary>Collision suffix attempts before a quarantine gives
    /// up; matches the auto-save collision convention (" (2)", " (3)"…).
    /// </summary>
    private const int MaxCollisionSuffix = 100;

    /// <summary>Maps a metadata read to the library's typed entry status —
    /// the ONE mapping the scan and the retry probe both answer with.
    /// </summary>
    public static (PoseLibraryMetadataStatus Status, string Detail) Classify(
        PoseFileMetadataReadOutcome metadata)
    {
        // Only the FORMAT version decides Future. `Version` is the author's
        // free-text pose version (Anamnesis FileBase, Brio JsonDocumentBase)
        // and says nothing about whether this build can read the file.
        if (metadata.Succeeded)
        {
            return metadata.FileVersion <= PoseFile.CurrentFileVersion
                ? (PoseLibraryMetadataStatus.Valid, string.Empty)
                : (PoseLibraryMetadataStatus.Future,
                    $"The pose was saved in format version {metadata.FileVersion}; " +
                    $"this build reads up to {PoseFile.CurrentFileVersion}.");
        }

        return (
            metadata.Failure?.Kind == PoseFileStoreFailureKind.SizeLimit
                ? PoseLibraryMetadataStatus.Oversized
                : PoseLibraryMetadataStatus.Corrupt,
            metadata.Failure?.Detail ?? "The pose metadata could not be read.");
    }

    /// <summary>The same mapping for a SCENE, which is a different document
    /// read by a different codec — the ONE mapping the scan and the retry
    /// probe both answer an <c>.xivs</c> scene with.</summary>
    public static (PoseLibraryMetadataStatus Status, string Detail) Classify(
        SceneMetadataReadOutcome metadata)
    {
        if (metadata.Succeeded)
            return (PoseLibraryMetadataStatus.Valid, string.Empty);

        var status = metadata.Status switch
        {
            SceneEntryStatus.Future => PoseLibraryMetadataStatus.Future,
            SceneEntryStatus.Oversized => PoseLibraryMetadataStatus.Oversized,
            _ => PoseLibraryMetadataStatus.Corrupt,
        };
        return (status, metadata.Failure?.Detail ?? "The scene could not be read.");
    }

    /// <summary>Renames the file in place, keeping its extension. The new
    /// name must be a bare file name; an empty, invalid, or taken name is
    /// refused and the source stays untouched.</summary>
    public static PoseLibraryFileActionResult Rename(string path, string newName)
    {
        const PoseLibraryFileActionKind kind = PoseLibraryFileActionKind.Rename;
        var trimmed = (newName ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            return Refused(kind, "A name is required.");
        if (Files.FileNamePolicy.HasInvalidCharacters(trimmed))
            return Refused(kind, "The name contains characters a file cannot carry.");

        try
        {
            var directory = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(directory))
                return Refused(kind, "The file has no parent folder.");
            if (!File.Exists(path))
                return Refused(kind, "The file no longer exists.");

            var destination = Path.Combine(
                directory, trimmed + Path.GetExtension(path));
            if (string.Equals(destination, path, StringComparison.OrdinalIgnoreCase))
                return Succeeded(kind, path);
            if (File.Exists(destination))
                return Refused(kind, "That name already exists here.");

            File.Move(path, destination);
            return Succeeded(kind, destination);
        }
        catch (Exception ex)
        {
            return Refused(kind, $"Renaming failed: {ex.Message}");
        }
    }

    /// <summary>Moves the file into another existing folder under its own
    /// name. A missing destination folder or a taken name is refused and the
    /// source stays untouched.</summary>
    public static PoseLibraryFileActionResult Move(string path, string destinationDirectory)
    {
        const PoseLibraryFileActionKind kind = PoseLibraryFileActionKind.Move;
        try
        {
            if (!File.Exists(path))
                return Refused(kind, "The file no longer exists.");
            if (!Directory.Exists(destinationDirectory))
                return Refused(kind, "The destination folder no longer exists.");

            var destination = Path.Combine(
                destinationDirectory, Path.GetFileName(path));
            if (string.Equals(destination, path, StringComparison.OrdinalIgnoreCase))
                return Succeeded(kind, path);
            if (File.Exists(destination))
                return Refused(kind, "A file of that name already exists there.");

            File.Move(path, destination);
            return Succeeded(kind, destination);
        }
        catch (Exception ex)
        {
            return Refused(kind, $"Moving failed: {ex.Message}");
        }
    }

    public static string? Revision(string path)
    {
        try
        {
            using var handle = File.OpenHandle(path);
            return McdfPlatformFileOwnership.Revision(handle);
        }
        catch (Exception) { return null; }
    }

    public static PoseLibraryFileActionResult Delete(string path, string revision)
    {
        const PoseLibraryFileActionKind kind = PoseLibraryFileActionKind.Delete;
        try
        {
            using var handle = McdfPlatformFileOwnership.OpenDestinationForCommit(path);
            if (McdfPlatformFileOwnership.Revision(handle) != revision)
                return Refused(kind, "The file changed. Select it again.");
            McdfPlatformFileOwnership.MarkDeleteOnClose(handle);
            return Succeeded(kind, resultPath: null);
        }
        catch (Exception ex)
        {
            return Refused(kind, $"Deleting failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Moves the file into its directory's <see cref="QuarantineFolderName"/>
    /// folder, out of the scan's sight but preserved as evidence. A name
    /// collision takes a numeric suffix rather than overwriting what an
    /// earlier quarantine put there.
    /// </summary>
    public static PoseLibraryFileActionResult Quarantine(string path)
    {
        const PoseLibraryFileActionKind kind = PoseLibraryFileActionKind.Quarantine;
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(directory))
                return Refused(kind, "The file has no parent folder.");
            if (!File.Exists(path))
                return Refused(kind, "The file no longer exists.");

            var quarantine = Path.Combine(directory, QuarantineFolderName);
            Directory.CreateDirectory(quarantine);
            if (UniqueDestination(quarantine, Path.GetFileName(path))
                is not { } destination)
                return Refused(kind, "The quarantine folder is full of that name.");

            File.Move(path, destination);
            return Succeeded(kind, destination);
        }
        catch (Exception ex)
        {
            return Refused(kind, $"Quarantining failed: {ex.Message}");
        }
    }

    public static PoseLibraryFileActionResult Probe(string path)
    {
        var details = LibraryScanner.ReadDetails(path, LibraryScanner.KindOf(path));
        return new()
        {
            Kind = PoseLibraryFileActionKind.Probe,
            Succeeded = true,
            Detail = details.Detail,
            ProbeStatus = details.Status,
        };
    }

    /// <summary>Preserves unknown fields and refuses to replace a pose that changed during editing.</summary>
    public static PoseLibraryFileActionResult EditMetadata(
        string path,
        string expectedHash,
        string? author,
        string? tags,
        string? description,
        PosePreviewImageEdit image)
    {
        const PoseLibraryFileActionKind kind = PoseLibraryFileActionKind.EditMetadata;
        try
        {
            var read = AtomicPoseFileStore.Default.Read(path);
            if (!read.Succeeded)
                return Refused(
                    kind,
                    read.Failure?.Detail ?? "The pose file could not be read.");

            var pose = read.Pose!;
            if (pose.FileVersion > PoseFile.CurrentFileVersion)
                return Refused(
                    kind,
                    $"The pose was saved in format version {pose.FileVersion}, " +
                    "newer than this build reads, so the file is not rewritten.");

            if (author != null)
                pose.Author = string.IsNullOrWhiteSpace(author) ? null : author.Trim();
            if (tags != null)
            {
                var cleaned = NormalizeTags(tags.Split(','));
                pose.Tags = cleaned.Count == 0 ? null : cleaned;
            }
            if (description is not null)
            {
                var trimmed = description.Trim();
                pose.Description =
                    string.IsNullOrEmpty(trimmed) ? null : trimmed;
            }

            if (image.Remove)
                pose.Base64Image = null;
            else if (image.Base64 is { Length: > 0 } encoded)
                pose.Base64Image = encoded;

            var write = AtomicPoseFileStore.Default.Write(pose, path, expectedHash);
            return write.Succeeded
                ? Succeeded(kind, path)
                : Refused(
                    kind,
                    write.Failure?.Detail ?? "The pose file could not be written.");
        }
        catch (Exception ex)
        {
            return Refused(kind, $"Editing the metadata failed: {ex.Message}");
        }
    }

    /// <summary>
    /// The largest source image an edit will encode into a pose document. A
    /// preview is a thumbnail; a multi-megabyte source would inflate by a
    /// third in base64 and ride inside every read of that pose from then on.
    /// </summary>
    public const long MaxPreviewImageBytes = 2L * 1024 * 1024;

    /// <summary>
    /// Reads an image off disk as the base64 a pose document stores, or
    /// refuses with a reason fit to show. The bytes are never inspected beyond
    /// their size: the format the file claims is the viewer's problem, and
    /// pretending to validate one here would be theatre.
    /// </summary>
    public static PoseLibraryFileActionResult ReadPreviewImage(
        string path, out string? base64)
    {
        const PoseLibraryFileActionKind kind =
            PoseLibraryFileActionKind.EditMetadata;
        base64 = null;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
                return Refused(kind, "The image no longer exists.");
            if (info.Length > MaxPreviewImageBytes)
                return Refused(
                    kind,
                    $"The image is {info.Length / 1024} KB; a pose preview is " +
                    $"limited to {MaxPreviewImageBytes / 1024} KB.");
            base64 = Convert.ToBase64String(File.ReadAllBytes(path));
            return Succeeded(kind, path);
        }
        catch (Exception ex)
        {
            return Refused(kind, $"The image could not be read: {ex.Message}");
        }
    }

    private static List<string> NormalizeTags(IReadOnlyList<string> tags)
    {
        var cleaned = new List<string>(tags.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in tags)
        {
            var trimmed = tag?.Trim();
            if (string.IsNullOrEmpty(trimmed) || !seen.Add(trimmed))
                continue;
            cleaned.Add(trimmed);
        }
        return cleaned;
    }

    /// <summary>The destination path for a file landing in
    /// <paramref name="directory"/>: the bare name, else the first free
    /// numeric suffix, else null when the convention is exhausted.</summary>
    private static string? UniqueDestination(string directory, string fileName)
    {
        var bare = Path.Combine(directory, fileName);
        if (!File.Exists(bare))
            return bare;

        var name = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        for (var i = 2; i <= MaxCollisionSuffix; i++)
        {
            var candidate = Path.Combine(directory, $"{name} ({i}){extension}");
            if (!File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    private static PoseLibraryFileActionResult Succeeded(
        PoseLibraryFileActionKind kind, string? resultPath) =>
        new()
        {
            Kind = kind,
            Succeeded = true,
            ResultPath = resultPath,
        };

    private static PoseLibraryFileActionResult Refused(
        PoseLibraryFileActionKind kind, string detail) =>
        new()
        {
            Kind = kind,
            Succeeded = false,
            Detail = detail,
        };
}
