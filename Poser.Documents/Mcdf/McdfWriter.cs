using System.ComponentModel;
using System.Text;
using System.Text.Json;
using K4os.Compression.LZ4.Legacy;
using Microsoft.Win32.SafeHandles;
using Poser.Domain.Integration;

namespace Poser.Documents.Mcdf;

/// <summary>
/// The export side: inspects Penumbra's resolved sources into observations,
/// then writes a package to an owned temporary and commits it over the
/// destination only while every source and the destination still match
/// what was observed.
/// </summary>
internal static class McdfWriter
{
    public static IntegrationValue<McdfExportInspection> InspectCandidates(
        string modRoot,
        IReadOnlyDictionary<string, IReadOnlyList<string>> resources,
        CancellationToken cancellation)
    {
        string realRoot;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            string fullRoot = Path.GetFullPath(modRoot);
            if (!Directory.Exists(fullRoot))
                return IntegrationValue<McdfExportInspection>.Fail(
                    "Penumbra's mod directory is missing or inaccessible.");
            using var entries = Directory.EnumerateFileSystemEntries(fullRoot).GetEnumerator();
            // Advance once so an ACL failure is observed by the boundary.
            _ = entries.MoveNext();
            using var rootHandle =
                McdfPlatformFileOwnership.OpenDirectoryForInspection(fullRoot);
            realRoot =
                McdfPlatformFileOwnership.GetRequiredFinalPath(rootHandle);
            if (realRoot.Length == 0 || !Directory.Exists(realRoot))
                return IntegrationValue<McdfExportInspection>.Fail(
                    "Penumbra's mod directory could not be resolved to a real path.");
        }
        catch (OperationCanceledException)
        {
            return IntegrationValue<McdfExportInspection>.Fail(
                "The export inspection was cancelled.");
        }
        catch (Exception)
        {
            return IntegrationValue<McdfExportInspection>.Fail(
                "Penumbra's mod directory is missing or inaccessible.");
        }

        // Each file is read once here, several at a time, for the MCDF payload
        // hash. The writer reuses that hash for the header and checks it again
        // while copying, so it never has to read a file just to hash it.
        var listed = resources.ToArray();
        var results = new InspectedResource[listed.Length];
        try
        {
            Parallel.For(0, listed.Length, new ParallelOptions
            {
                CancellationToken = cancellation,
                MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 1, 4),
            }, i => results[i] = InspectResource(realRoot, listed[i].Key, listed[i].Value, cancellation));
        }
        catch (OperationCanceledException)
        {
            return IntegrationValue<McdfExportInspection>.Fail(
                "The export inspection was cancelled.");
        }

        var candidates = new List<McdfExportCandidate>();
        var skipped = new List<string>();
        foreach (var result in results)
        {
            if (result.Fatal != null)
                return IntegrationValue<McdfExportInspection>.Fail(result.Fatal);
            if (result.Candidate != null)
                candidates.Add(result.Candidate);
            if (result.Skipped != null)
                skipped.Add(result.Skipped);
        }

        return IntegrationValue<McdfExportInspection>.Ok(
            new McdfExportInspection(candidates, skipped));
    }

    private readonly record struct InspectedResource(
        McdfExportCandidate? Candidate, string? Skipped, string? Fatal);

    private static InspectedResource InspectResource(
        string realRoot, string actualRaw, IReadOnlyList<string> gamePathsRaw,
        CancellationToken cancellation)
    {
        // A drive-letter path is a file replacement; anything else is a game path.
        if (actualRaw.Length <= 1 || actualRaw[1] != ':')
            return new(new McdfExportCandidate(
                actualRaw, gamePathsRaw.ToArray(),
                McdfExportCandidateKind.GamePath, null, 0), null, null);

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(actualRaw);
        }
        catch
        {
            return new(null, $"{actualRaw} (not a usable path)", null);
        }

        try
        {
            using var stream = new FileStream(
                fullPath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            string finalPath = McdfPlatformFileOwnership.GetRequiredFinalPath(stream.SafeFileHandle);
            if (EscapesRoot(Path.GetRelativePath(realRoot, finalPath)))
                return new(null, $"{actualRaw} (changed or outside the Penumbra mod directory)", null);
            long length = stream.Length;
            string hash = HashPayload(stream, cancellation);
            string? identity = McdfPlatformFileOwnership.TryGetIdentity(stream.SafeFileHandle);
            var source = new McdfExportSourceObservation(
                finalPath, realRoot, length, hash, identity);
            return new(new McdfExportCandidate(
                actualRaw, gamePathsRaw.ToArray(),
                McdfExportCandidateKind.LocalFile, finalPath, length, source), null, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (UnauthorizedAccessException)
        {
            return new(null, $"{actualRaw} (not readable)", null);
        }
        catch (FileNotFoundException)
        {
            return new(null, $"{actualRaw} (missing on disk)", null);
        }
        catch (DirectoryNotFoundException)
        {
            return new(null, $"{actualRaw} (missing on disk)", null);
        }
        catch (Win32Exception)
        {
            return new(null, null,
                "A source file's final handle path or identity could not be verified.");
        }
        catch (IOException)
        {
            return new(null, $"{actualRaw} (metadata could not be read)", null);
        }
        catch
        {
            return new(null, $"{actualRaw} (could not resolve the real path)", null);
        }
    }

    public static IntegrationValue<McdfWriteStats> Write(
        string destination,
        McdfExportContent content, McdfLimits limits, bool createOnly,
        Action<McdfProgressStep> progress,
        CancellationToken cancellation)
    {
        string temporary = string.Empty;
        bool moved = false;
        FileStream? ownedOutput = null;
        SafeFileHandle? destinationHandle = null;
        string? destinationBackupPath = null;
        bool destinationBackedUp = false;
        bool cancelled = false;
        IntegrationValue<McdfWriteStats> result =
            IntegrationValue<McdfWriteStats>.Fail(
                "Writing the package failed unexpectedly.");
        string fullDestination = string.Empty;
        try
        {
            fullDestination = Path.GetFullPath(destination);
            if (File.Exists(fullDestination))
            {
                if (createOnly)
                    throw new WriteFailureException("A file already exists at the export destination.");
                destinationHandle = McdfPlatformFileOwnership.OpenDestinationForCommit(fullDestination);
                if (McdfPlatformFileOwnership.Revision(destinationHandle) == null)
                    throw new WriteFailureException("The existing destination could not be verified.");
            }
            // Pass 1 — the header lists every payload before the payloads
            // themselves, deduplicated by their MCDF hash (BLAKE3, as current
            // Lightless/Brio write it) with every game path kept. Inspected files
            // already carry that hash; only a file given without one is read here.
            var byHash = new Dictionary<string, (
                McdfWireFile Entry, string LocalPath, McdfExportSourceObservation Source)>(
                StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            foreach (var file in content.Files)
            {
                cancellation.ThrowIfCancellationRequested();
                var source = file.Source ?? CaptureSource(file.LocalPath, cancellation);
                // McdfWireFile.Length is the format's int32 length field.
                if (source.Length > int.MaxValue)
                    throw new WriteFailureException(
                        $"{file.LocalPath} is too large for the MCDF format.");
                string digest = source.ContentHash;
                if (byHash.TryGetValue(digest, out var existing))
                {
                    foreach (var gamePath in file.GamePaths)
                        if (!existing.Entry.GamePaths.Contains(gamePath))
                            existing.Entry.GamePaths.Add(gamePath);
                }
                else
                {
                    byHash[digest] = (new McdfWireFile
                    {
                        GamePaths = file.GamePaths.ToList(),
                        Length = (int)source.Length,
                        Hash = digest,
                    }, file.LocalPath, source);
                    order.Add(digest);
                }
            }

            var swapEntries = content.Swaps
                .GroupBy(pair => pair.Value, StringComparer.Ordinal)
                .Select(group => new McdfWireSwap
                {
                    GamePaths = group.Select(pair => pair.Key).ToList(),
                    FileSwapPath = group.Key,
                })
                .ToList();

            var data = new McdfWireData
            {
                Description = content.Description,
                GlamourerData = content.GlamourerData,
                CustomizePlusData = content.CustomizePlusData,
                ManipulationData = content.ManipulationData,
                Files = order.Select(digest => byHash[digest].Entry).ToList(),
                FileSwaps = swapEntries,
            };
            if (McdfPackageValidator.Validate(data, limits, out long totalBytes) is { } refusal)
                throw new WriteFailureException(refusal);
            var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(data, McdfWire.JsonOptions);
            if (jsonBytes.Length > McdfWire.MaxJsonBytes)
                throw new WriteFailureException("The package header is too large to import.");

            // Pass 2 — claim a unique same-directory temp path exclusively,
            // then write header + payloads before the atomic destination step.
            ownedOutput = CreateOwnedTemporary(
                fullDestination, out temporary);
            // Normal LZ4: high compression is several times slower and barely
            // shrinks game files, whose textures are already compressed. Readers
            // decode both the same way.
            using (var lz4 = LZ4Legacy.Encode(
                ownedOutput, highCompression: false, blockSize: 1024 * 1024, leaveOpen: true))
            using (var writer = new BinaryWriter(lz4, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write((byte)'M');
                writer.Write((byte)'C');
                writer.Write((byte)'D');
                writer.Write((byte)'F');
                writer.Write(McdfFormat.Version);
                writer.Write(jsonBytes.Length);
                writer.Write(jsonBytes);

                long written = 0;
                long reported = 0;
                int done = 0;
                var chunk = new byte[McdfWire.ChunkSize];
                foreach (var digest in order)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var source = byHash[digest].Source;
                    using var input = OpenValidatedSource(
                        byHash[digest].LocalPath, source, cancellation, out string? sourceError);
                    if (input == null)
                        throw new WriteFailureException(
                            sourceError ?? $"{byHash[digest].LocalPath} changed while exporting.");
                    // Hash while copying: a file that changed since it was hashed
                    // fails the export, and the unfinished package is discarded.
                    using var copied = new McdfPayloadHash();
                    long fileWritten = 0;
                    int got;
                    while ((got = input.Read(chunk, 0, chunk.Length)) > 0)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        copied.Append(chunk.AsSpan(0, got));
                        writer.Write(chunk, 0, got);
                        written += got;
                        fileWritten += got;
                        if (written - reported >= ProgressBytes)
                        {
                            reported = written;
                            progress(new McdfProgressStep(
                                McdfPhase.WritingPackage, done, order.Count, written, totalBytes));
                        }
                    }
                    if (fileWritten != byHash[digest].Entry.Length
                        || !string.Equals(copied.Finish(), digest, StringComparison.OrdinalIgnoreCase))
                        throw new WriteFailureException(
                            $"{byHash[digest].LocalPath} changed while exporting.");
                    done++;
                    progress(new McdfProgressStep(
                        McdfPhase.WritingPackage, done, order.Count, written, totalBytes));
                }

                writer.Flush();
            }

            ownedOutput.Flush(flushToDisk: true);
            // After the first rename, finish the replacement or restore the original.
            cancellation.ThrowIfCancellationRequested();
            if (destinationHandle != null)
            {
                destinationBackupPath = CreateDestinationBackupPath(fullDestination);
                McdfPlatformFileOwnership.CommitExactHandle(
                    destinationHandle, destinationBackupPath, replaceExisting: false);
                destinationBackedUp = true;
            }
            McdfPlatformFileOwnership.CommitExactHandle(
                ownedOutput.SafeFileHandle, fullDestination, replaceExisting: false);
            moved = true;
            ownedOutput.Dispose();
            ownedOutput = null;
            result = IntegrationValue<McdfWriteStats>.Ok(
                new McdfWriteStats(order.Count, totalBytes));
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (WriteFailureException ex)
        {
            result = IntegrationValue<McdfWriteStats>.Fail(ex.Message);
        }
        catch (Exception ex)
        {
            result = IntegrationValue<McdfWriteStats>.Fail(
                $"Writing the package failed: {ex.Message}");
        }
        finally
        {
            if (destinationBackedUp && destinationHandle != null)
            {
                try
                {
                    if (moved)
                        McdfPlatformFileOwnership.MarkDeleteOnClose(destinationHandle);
                    else
                        McdfPlatformFileOwnership.CommitExactHandle(
                            destinationHandle, fullDestination, replaceExisting: false);
                }
                catch (Exception ex)
                {
                    string detail = moved
                        ? "The export completed but the backup could not be removed."
                        : $"{result.Detail} The original could not be restored.";
                    result = IntegrationValue<McdfWriteStats>.Fail(
                        $"{detail} The previous file remains at {destinationBackupPath}. {ex.Message}");
                }
            }
            if (!moved && ownedOutput != null)
            {
                try
                {
                    McdfPlatformFileOwnership.MarkDeleteOnClose(ownedOutput.SafeFileHandle);
                }
                catch (Exception cleanupError)
                {
                    string? original = cancelled ? "The export was cancelled." : result.Detail;
                    cancelled = false;
                    result = IntegrationValue<McdfWriteStats>.Fail(
                        $"{original} Exact temporary cleanup also failed: "
                        + $"{cleanupError.Message} The owned temporary file "
                        + $"was retained at {temporary} for manual cleanup.");
                }
            }
            ownedOutput?.Dispose();
            destinationHandle?.Dispose();
        }
        if (cancelled)
            throw new OperationCanceledException(cancellation);
        return result;
    }

    /// <summary>Progress is reported per file and about every 8 MB copied,
    /// not after every read.</summary>
    private const long ProgressBytes = 8L * 1024 * 1024;

    private sealed class WriteFailureException(string message)
        : IOException(message);

    private static string CreateDestinationBackupPath(string destination)
    {
        string directory = Path.GetDirectoryName(destination)
            ?? throw new IOException("The destination directory could not be resolved.");
        string name = Path.GetFileName(destination);
        return Path.Combine(
            directory,
            $".{name}.mcdf-backup-{Guid.NewGuid():N}");
    }

    private static FileStream CreateOwnedTemporary(string destination, out string temporary)
    {
        string directory = Path.GetDirectoryName(destination)
            ?? throw new IOException("The destination directory could not be resolved.");
        string name = Path.GetFileName(destination);
        for (int attempt = 0; attempt < 8; attempt++)
        {
            temporary = Path.Combine(
                directory, $".{name}.{Guid.NewGuid():N}.tmp");
            try
            {
                return McdfPlatformFileOwnership.CreateExclusiveTemporary(temporary);
            }
            catch (IOException) when (attempt < 7)
            {
                // CreateNew is the ownership proof. A stale or concurrent
                // same-name temp is never opened, overwritten, or deleted.
            }
        }

        temporary = string.Empty;
        throw new IOException("A unique temporary export file could not be allocated.");
    }

    private static FileStream? OpenValidatedSource(
        string localPath,
        McdfExportSourceObservation expected,
        CancellationToken cancellation,
        out string? error)
    {
        error = null;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            string fullPath = Path.GetFullPath(localPath);
            string? realPath = Files.FileLocation.ResolveRealPath(fullPath);
            if (realPath == null || !McdfPlatformFileOwnership.PathsEqual(realPath, expected.CanonicalPath))
            {
                error = $"{localPath} changed its canonical path while exporting.";
                return null;
            }
            if (expected.CanonicalRoot.Length > 0
                && EscapesRoot(Path.GetRelativePath(expected.CanonicalRoot, realPath)))
            {
                error = $"{localPath} is outside the inspected mod directory.";
                return null;
            }

            var input = new FileStream(
                realPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            string finalPath = McdfPlatformFileOwnership.GetRequiredFinalPath(input.SafeFileHandle);
            if (!McdfPlatformFileOwnership.PathsEqual(finalPath, expected.CanonicalPath))
            {
                input.Dispose();
                error = $"{localPath} changed its canonical handle path while exporting.";
                return null;
            }
            string? identity = McdfPlatformFileOwnership.TryGetIdentity(input.SafeFileHandle);
            if (expected.Identity != null
                && (identity == null
                    || !string.Equals(
                        expected.Identity, identity, StringComparison.Ordinal)))
            {
                input.Dispose();
                error = $"{localPath} changed its file identity while exporting.";
                return null;
            }
            if (input.Length != expected.Length)
            {
                input.Dispose();
                error = $"{localPath} changed while exporting.";
                return null;
            }
            return input;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            error = $"{localPath} could not be opened for export: {ex.Message}";
            return null;
        }
    }

    private static McdfExportSourceObservation CaptureSource(
        string localPath, CancellationToken cancellation)
    {
        string fullPath = Path.GetFullPath(localPath);
        string realPath = Files.FileLocation.ResolveRealPath(fullPath)
            ?? throw new IOException($"{localPath} could not be resolved for export.");
        using var input = new FileStream(
            realPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        string finalPath = McdfPlatformFileOwnership.GetRequiredFinalPath(input.SafeFileHandle);
        if (!McdfPlatformFileOwnership.PathsEqual(finalPath, realPath))
            throw new IOException($"{localPath} changed while being opened.");
        long length = input.Length;
        string hash = HashPayload(input, cancellation);
        return new McdfExportSourceObservation(
            finalPath, string.Empty, length, hash,
            McdfPlatformFileOwnership.TryGetIdentity(input.SafeFileHandle));
    }

    private static string HashPayload(Stream stream, CancellationToken cancellation)
    {
        using var hash = new McdfPayloadHash();
        var chunk = new byte[McdfWire.ChunkSize];
        int got;
        while ((got = stream.Read(chunk, 0, chunk.Length)) > 0)
        {
            cancellation.ThrowIfCancellationRequested();
            hash.Append(chunk.AsSpan(0, got));
        }
        cancellation.ThrowIfCancellationRequested();
        return hash.Finish();
    }

    private static bool EscapesRoot(string relative) =>
        Path.IsPathRooted(relative)
        || relative == ".."
        || relative.StartsWith(".." + Path.DirectorySeparatorChar,
            StringComparison.Ordinal)
        || relative.StartsWith("../", StringComparison.Ordinal);
}
