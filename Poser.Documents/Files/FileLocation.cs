namespace Poser.Documents.Files;

public static class FileLocation
{
    /// <summary>Check for changes during a background detail read. Writes use content checks instead.</summary>
    public static (long Length, DateTime Modified)? Version(string path)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists ? (file.Length, file.LastWriteTimeUtc) : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>Resolves every reparse point in a path, including
    /// intermediate directories, and restarts from each final target.</summary>
    public static string? ResolveRealPath(string fullPath)
    {
        var separators = new[]
        {
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar,
        };
        string path = fullPath;
        for (int pass = 0; pass < 8; pass++)
        {
            string? root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root))
                return null;
            string current = root;
            bool jumped = false;
            foreach (var segment in path[root.Length..]
                .Split(separators, StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, segment);
                FileSystemInfo info = Directory.Exists(current)
                    ? new DirectoryInfo(current)
                    : new FileInfo(current);
                if (info.LinkTarget == null)
                    continue;
                var resolved = info.ResolveLinkTarget(returnFinalTarget: true);
                if (resolved == null)
                    return null;
                var remainder = path[current.Length..].TrimStart('\\', '/');
                path = remainder.Length == 0
                    ? resolved.FullName
                    : Path.Combine(resolved.FullName, remainder);
                jumped = true;
                break;
            }
            if (!jumped)
                return path;
        }
        return null;
    }
}
