using Poser.Application.Integration;
using Poser.Application.Settings;
using Poser.Documents.Files;
using Poser.Documents.Library;
using Poser.Domain;

namespace Poser.Application.Library;

/// <summary>Copies a character file only when the Library has no matching file in that format.</summary>
public sealed class CharacterFileLibrary(
    ConfigurationService config, IMcdfHashIndex index, IPoseLibraryService library)
{
    public Task<Outcome> AddAsync(AppliedCharacterFile file, CancellationToken cancellation = default) =>
        Task.Run(() => Add(file.Path, file.Digest, cancellation), cancellation);

    private Outcome Add(string path, string hash, CancellationToken cancellation)
    {
        string root = config.Config.Library.ResolveMcdfRoot();
        if (!LibraryConfiguration.TryEnsureDirectory(root, out var unavailable))
            return Outcome.Fail($"The MCDF library folder is unavailable: {unavailable}");

        string source = Path.GetFullPath(path);
        if (IsInside(root, source))
            return new Outcome(true, "The character file is already in your library.");

        var existing = Path.GetExtension(source).Equals(".chara", StringComparison.OrdinalIgnoreCase)
            ? McdfHashIndex.FindFile(root, "*.chara", hash, cancellation)
            : index.Find(hash, cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (existing != null)
            return new Outcome(true, $"Your library already has this character file: {Path.GetFileName(existing)}.");

        string target = FreeName(root, Path.GetFileName(source));
        string temporary = Path.Combine(root, $".{Path.GetFileName(target)}.{Guid.NewGuid():N}.tmp");
        try
        {
            // Copy beside the target first, so the library never lists half a file.
            File.Copy(source, temporary);
            if (FileDigest.TryHashFile(temporary) != hash)
                throw new IOException("The file changed after it was read for import.");
            File.Move(temporary, target);
        }
        catch (Exception ex)
        {
            try { File.Delete(temporary); } catch { }
            return Outcome.Fail($"The character file could not be copied into your library: {ex.Message}");
        }
        library.RequestScan();
        return new Outcome(true, $"Added {Path.GetFileName(target)} to your library.");
    }

    internal static bool IsInside(string root, string path)
    {
        string relative = Path.GetRelativePath(Path.GetFullPath(root), path);
        return relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !Path.IsPathRooted(relative);
    }

    /// <summary>The file name, or "name (2).mcdf" and so on when it is taken.</summary>
    private static string FreeName(string root, string fileName)
    {
        string stem = Path.GetFileNameWithoutExtension(fileName);
        string extension = Path.GetExtension(fileName);
        string candidate = Path.Combine(root, fileName);
        for (int n = 2; File.Exists(candidate); n++)
            candidate = Path.Combine(root, $"{stem} ({n}){extension}");
        return candidate;
    }
}
