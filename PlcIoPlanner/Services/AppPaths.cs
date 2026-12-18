using System.IO;

namespace PlcIoPlanner.Services;

/// <summary>
/// Where the app keeps its own files: a "Data" folder next to the exe, so the whole
/// application folder can be copied (e.g. on a flash drive) and run anywhere.
///
///   PlcIoPlanner.exe
///   Library\sample.iolib.yaml     shipped with the build; seeds the local library on first run
///   Data\library.iolib.yaml       the local library the app uses
///   Data\settings.yaml            remote library path, last project folder
///   Data\sync-base.iolib.yaml     the remote library as of the last sync (for telling who changed what)
///   Data\Projects\                default folder for project Open/Save dialogs
/// </summary>
public class AppPaths
{
    public string Root { get; }

    public AppPaths(string root) => Root = Path.GetFullPath(root);

    /// <summary>The folder the running exe is in.</summary>
    public static AppPaths ForApp() => new(AppContext.BaseDirectory);

    public string DataDir => Path.Combine(Root, "Data");
    public string LibraryPath => Path.Combine(DataDir, "library" + FileService.LibraryExtension);
    public string SettingsPath => Path.Combine(DataDir, "settings.yaml");
    public string SyncBasePath => Path.Combine(DataDir, "sync-base" + FileService.LibraryExtension);
    public string ProjectsDir => Path.Combine(DataDir, "Projects");
    public string SampleLibraryPath => Path.Combine(Root, "Library", "sample" + FileService.LibraryExtension);

    /// <summary>
    /// Creates the Data folders and, on first run, the local library (copied from the sample).
    /// Never throws: a read-only app folder comes back as a warning.
    /// </summary>
    public List<Problem> EnsureDataFolder()
    {
        try
        {
            Directory.CreateDirectory(ProjectsDir);
            if (!File.Exists(LibraryPath))
            {
                if (File.Exists(SampleLibraryPath)) File.Copy(SampleLibraryPath, LibraryPath);
                else FileService.SaveLibrary(new LibraryFile(), LibraryPath);
            }
            // Prove we can write here (a folder can exist but be read-only, e.g. on a share).
            var probe = Path.Combine(DataDir, $".write-test-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [Problem.Warning($"The app's Data folder can't be written to ({DataDir}): {ex.Message} " +
                                    "Library changes, sync and settings won't be saved.")];
        }
    }

    /// <summary>Paths inside the app folder are stored relative to it, so they still work after the folder is copied elsewhere.</summary>
    public string ToStored(string path)
    {
        var full = Path.GetFullPath(path);
        var rel = Path.GetRelativePath(Root, full);
        return rel.StartsWith("..") || Path.IsPathRooted(rel) ? full : rel;
    }

    public string FromStored(string stored) =>
        Path.IsPathRooted(stored) ? stored : Path.GetFullPath(Path.Combine(Root, stored));
}
