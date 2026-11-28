using System.Globalization;
using Poser.Documents.Library;

namespace Poser.Documents.AutoSave;

/// <summary>
/// Removes autosaves that older Poser versions wrote and nothing removes any
/// more. Only files those versions wrote are touched, by folder and name
/// pattern: anything else a person keeps in the same folders stays.
/// </summary>
public static class OldAutoSaves
{
    /// <summary>The whole-scene snapshot format before <c>.xivs</c>.</summary>
    public const string OldSceneExtension = ".poserscene";

    private const string PoseExtension = ".pose";
    private const string HealthFile = ".autosave-health.json";

    /// <summary>
    /// Deletes the old pose backups under <paramref name="root"/>: the
    /// <c>.pose</c> files in its dated backup folders, each folder once empty,
    /// and the backup writer's health file. Every failure is passed to
    /// <paramref name="error"/> and never stops the sweep.
    /// </summary>
    public static void RemovePoseBackups(string root, Action<string> error)
    {
        DirectoryInfo[] folders;
        try
        {
            var directory = new DirectoryInfo(root);
            if (!directory.Exists)
                return;
            folders = directory.GetDirectories();
        }
        catch (Exception ex)
        {
            error($"Old pose backups: could not list '{root}': {ex.Message}");
            return;
        }

        foreach (var folder in folders)
        {
            if (!AutoSaveLibraryReader.IsBackupFolderName(folder.Name))
                continue;
            try
            {
                foreach (var file in folder.EnumerateFiles("*" + PoseExtension))
                    file.Delete();
                if (!folder.EnumerateFileSystemInfos().Any())
                    folder.Delete();
            }
            catch (Exception ex)
            {
                error($"Old pose backups: could not clear '{folder.FullName}': {ex.Message}");
            }
        }

        try
        {
            File.Delete(Path.Combine(root, HealthFile));
        }
        catch (Exception ex)
        {
            error($"Old pose backups: could not delete the health file in '{root}': {ex.Message}");
        }
    }
}
