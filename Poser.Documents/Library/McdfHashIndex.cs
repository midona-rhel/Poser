using System;
using System.IO;
using System.Threading;
using Poser.Documents.Files;
using Poser.Documents.Mcdf;

namespace Poser.Documents.Library;

/// <summary>Scene loads look up MCDF packages by the digest saved in the scene.</summary>
public interface IMcdfHashIndex
{
    string? Find(string contentHash, CancellationToken cancellation = default);
}

public sealed class McdfHashIndex(Func<string> root) : IMcdfHashIndex
{
    // A previous digest can rule out an unchanged file. Always read a possible match.
    private readonly Dictionary<string, (string Revision, string Hash)> _known = new(StringComparer.OrdinalIgnoreCase);

    public string? Find(string contentHash, CancellationToken cancellation = default)
    {
        try { return FindFile(root(), "*.mcdf", contentHash, cancellation, this); }
        catch (Exception) { return null; }
    }

    // Replacing a package can preserve both its length and its modification time.
    internal static string? FindFile(string directory, string pattern, string contentHash,
        CancellationToken cancellation, McdfHashIndex? index = null)
    {
        if (contentHash is not { Length: 64 } || !Directory.Exists(directory))
            return null;
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, pattern, SearchOption.AllDirectories))
            {
                if (cancellation.IsCancellationRequested)
                    break;
                var digest = index == null ? FileDigest.TryHashFile(file) : index.HashCandidate(file, contentHash);
                if (contentHash.Equals(digest, StringComparison.OrdinalIgnoreCase))
                    return file;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return null;
    }

    private string? HashCandidate(string path, string wanted)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var revision = OperatingSystem.IsWindows() ? McdfPlatformFileOwnership.Revision(stream.SafeFileHandle) : null;
            if (revision == null) return FileDigest.Sha256Hex(stream);
            lock (_known)
                if (_known.TryGetValue(path, out var item) && item.Revision == revision
                    && !wanted.Equals(item.Hash, StringComparison.OrdinalIgnoreCase))
                    return null;

            string hash = FileDigest.Sha256Hex(stream);
            lock (_known)
            {
                if (_known.Count >= PoseLibraryLimits.MaxFiles) _known.Clear();
                _known[path] = (revision, hash);
            }
            return hash;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }
}
