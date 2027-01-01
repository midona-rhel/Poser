using Poser.Application.Settings;
using Poser.Documents.Files;
using Poser.Documents.Library;
using Poser.Domain;

namespace Poser.Application.Library;

public sealed record LibraryMetadata(string Path, string Hash, string Author, string Tags, string Description, bool HasImage);

public sealed class LibraryFileOperations(ConfigurationService config, IPoseLibraryService library,
    AutoSaveLibrary backups)
{
    private const string ReadOnly = "This folder is read-only in the Library.";

    public PoseLibraryFileActionResult Probe(string path)
    {
        var result = PoseLibraryFileActions.Probe(path);
        library.RequestScan();
        return result;
    }

    public PoseLibraryFileActionResult Rename(string path, string name) =>
        Change(path, PoseLibraryFileActionKind.Rename, () => PoseLibraryFileActions.Rename(path, name));

    public PoseLibraryFileActionResult Move(string path, string directory) =>
        Change(path, PoseLibraryFileActionKind.Move, () => PoseLibraryFileActions.Move(path, directory), directory);

    public Outcome PrepareDelete(IEnumerable<string> paths, out Dictionary<string, string> revisions)
    {
        revisions = new(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            if (!Writable(path, delete: true)) return Outcome.Fail(ReadOnly);
            if (PoseLibraryFileActions.Revision(path) is not { } revision)
                return Outcome.Fail("A file could not be checked. Refresh the Library and try again.");
            revisions[path] = revision;
        }
        return Outcome.Ok();
    }

    public IEnumerable<PoseLibraryFileActionResult> Delete(IReadOnlyDictionary<string, string> revisions)
    {
        const PoseLibraryFileActionKind kind = PoseLibraryFileActionKind.Delete;
        if (revisions.Any(pair => !Writable(pair.Key, delete: true)
            || PoseLibraryFileActions.Revision(pair.Key) != pair.Value))
        {
            yield return new() { Kind = kind, Succeeded = false, Detail = "The files changed. Select them again." };
            yield break;
        }
        foreach (var (path, revision) in revisions)
            yield return Change(path, kind, () => PoseLibraryFileActions.Delete(path, revision));
    }

    public PoseLibraryFileActionResult Quarantine(string path) =>
        Change(path, PoseLibraryFileActionKind.Quarantine, () => PoseLibraryFileActions.Quarantine(path),
            Path.Combine(Path.GetDirectoryName(path)!, PoseLibraryFileActions.QuarantineFolderName));

    public Outcome OpenMetadata(string path, out LibraryMetadata? draft)
    {
        draft = null;
        if (!Writable(path)) return Outcome.Fail(ReadOnly);
        var read = AtomicPoseFileStore.Default.ReadForEdit(path, out var hash);
        if (hash == null || read.Pose is not { } pose)
            return Outcome.Fail(read.Failure?.Detail ?? "The pose could not be read.");
        draft = new(path, hash, pose.Author ?? "", string.Join(", ", pose.Tags ?? []),
            pose.Description ?? "", !string.IsNullOrEmpty(pose.Base64Image));
        return Outcome.Ok();
    }

    public PoseLibraryFileActionResult EditMetadata(LibraryMetadata draft, string author, string tags,
        string description, PosePreviewImageEdit image) =>
        Change(draft.Path, PoseLibraryFileActionKind.EditMetadata, () =>
            PoseLibraryFileActions.EditMetadata(draft.Path, draft.Hash,
                author == draft.Author ? null : author, tags == draft.Tags ? null : tags,
                description == draft.Description ? null : description, image));

    public Outcome SetFavorite(string path, bool favorite)
    {
        var favorites = config.Config.Library.Favorites;
        if (favorite ? favorites.Add(path) : favorites.Remove(path))
        {
            if (!config.Save(notify: true))
            {
                if (favorite) favorites.Remove(path);
                else favorites.Add(path);
                return Outcome.Fail("The favorite could not be saved.");
            }
        }
        return Outcome.Ok();
    }

    private bool Writable(string path, bool delete = false)
    {
        var settings = config.Config.Library;
        try
        {
            if (FileLocation.ResolveRealPath(Path.GetFullPath(path)) is not { } target) return false;
            bool allowed = delete && backups.Contains(path) && backups.Contains(target);
            foreach (var source in settings.Sources)
            {
                if (string.IsNullOrWhiteSpace(source.Path) || !Path.IsPathFullyQualified(source.Path)) continue;
                var kind = settings.Classify(source);
                bool inside = CharacterFileLibrary.IsInside(source.Path, path);
                if (kind is LibrarySourceKind.Brio or LibrarySourceKind.Anamnesis)
                {
                    if (inside || FileLocation.ResolveRealPath(Path.GetFullPath(source.Path)) is not { } external
                        || CharacterFileLibrary.IsInside(external, target)) return false;
                }
                else if (source.Enabled && inside
                    && FileLocation.ResolveRealPath(Path.GetFullPath(source.Path)) is { } root)
                    allowed |= CharacterFileLibrary.IsInside(root, target);
            }
            return allowed;
        }
        catch (Exception) { return false; }
    }

    private PoseLibraryFileActionResult Change(string path, PoseLibraryFileActionKind kind,
        Func<PoseLibraryFileActionResult> change, string? destination = null)
    {
        if (!Writable(path, kind == PoseLibraryFileActionKind.Delete)
            || destination != null && !Writable(destination))
            return new() { Kind = kind, Succeeded = false, Detail = ReadOnly };
        var result = change();
        if (!result.Succeeded) return result;
        library.RequestScan();
        var favorites = config.Config.Library.Favorites;
        if (kind == PoseLibraryFileActionKind.EditMetadata || !favorites.Remove(path))
            return result;
        if (result.ResultPath != null && kind != PoseLibraryFileActionKind.Quarantine)
            favorites.Add(result.ResultPath);
        if (!config.Save(notify: true))
        {
            return result with { Warning = "The file changed, but the updated favorites could not be saved." };
        }
        return result;
    }
}
