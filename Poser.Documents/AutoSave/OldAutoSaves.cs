using System.Globalization;

namespace Poser.Documents.AutoSave;

/// <summary>
/// Removes autosaves that older Poser versions wrote and nothing removes any
/// more. Pose backups are matched by folder and file name, so poses a person
/// saved into a date-named folder of their own stay.
/// </summary>
public static class OldAutoSaves
{
    /// <summary>The whole-scene snapshot format before <c>.xivs</c>.</summary>
    public const string OldSceneExtension = ".poserscene";

    private const string PoseExtension = ".pose";
    // The backup writer kept a day per folder and named each file
    // "HH-mm-ss Actor.pose". Builds before it used one folder per save,
    // named by its UTC time, which nobody names a folder of their own.
    private const string DayFolderFormat = "yyyy-MM-dd";
    private const string SaveFolderFormat = "yyyy-MM-dd HH-mm-ss'Z'";
    private const string TimePrefixFormat = "HH-mm-ss";
    // Matches the health file and the temporary copies its writer left behind.
    private const string HealthFilePattern = "*autosave-health.json*";

    /// <summary>
    /// Deletes the old pose backups under <paramref name="root"/>: the backup
    /// files in its dated folders, each folder once empty, and the backup
    /// writer's health file. Every failure is passed to <paramref name="error"/>
    /// and never stops the sweep.
    /// </summary>
    public static void RemovePoseBackups(string root, Action<string> error)
    {
        DirectoryInfo directory;
        DirectoryInfo[] folders;
        try
        {
            directory = new DirectoryInfo(root);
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
            bool saveFolder = Parses(folder.Name, SaveFolderFormat);
            if (!saveFolder && !Parses(folder.Name, DayFolderFormat))
                continue;
            try
            {
                foreach (var file in folder.EnumerateFiles("*" + PoseExtension))
                    if (saveFolder || IsDayBackup(file.Name))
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
            foreach (var file in directory.EnumerateFiles(HealthFilePattern))
                file.Delete();
        }
        catch (Exception ex)
        {
            error($"Old pose backups: could not delete the health file in '{root}': {ex.Message}");
        }
    }

    private static bool IsDayBackup(string fileName) =>
        fileName.Length > TimePrefixFormat.Length + 1
        && fileName[TimePrefixFormat.Length] == ' '
        && Parses(fileName[..TimePrefixFormat.Length], TimePrefixFormat);

    private static bool Parses(string text, string format) =>
        DateTime.TryParseExact(text, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
}
