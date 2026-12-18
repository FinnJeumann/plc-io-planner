using System.IO;
using PlcIoPlanner.Models;

namespace PlcIoPlanner.Services;

/// <summary>A library file (.iolib.yaml): reusable device and hardware definitions.</summary>
public class LibraryFile : DefinitionSet
{
    public int SchemaVersion { get; set; } = 1;
}

/// <summary>Opening and saving project and library files. Never throws for a bad file: problems are returned instead.</summary>
public static class FileService
{
    public const string ProjectExtension = ".ioproj.yaml";
    public const string LibraryExtension = ".iolib.yaml";

    public static LoadResult<Project> LoadProject(string path)
    {
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception ex) { return new LoadResult<Project> { Problems = [Problem.Error($"Can't read file: {ex.Message}")] }; }

        var result = YamlFiles.FromYaml<Project>(text, "project file");
        if (result.Value == null) return result;

        ValidationService.Normalize(result.Value);
        return new LoadResult<Project> { Value = result.Value, Problems = ValidationService.Validate(result.Value) };
    }

    public static void SaveProject(Project project, string path) =>
        YamlFiles.WriteAtomic(path, YamlFiles.ToYaml(project));

    public static LoadResult<LibraryFile> LoadLibrary(string path)
    {
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception ex) { return new LoadResult<LibraryFile> { Problems = [Problem.Error($"Can't read library: {ex.Message}")] }; }

        var result = YamlFiles.FromYaml<LibraryFile>(text, "library file");
        if (result.Value == null) return result;

        ValidationService.Normalize(result.Value);
        return new LoadResult<LibraryFile> { Value = result.Value, Problems = ValidationService.ValidateDefinitions(result.Value, Path.GetFileName(path)) };
    }

    public static void SaveLibrary(LibraryFile library, string path) =>
        YamlFiles.WriteAtomic(path, YamlFiles.ToYaml(library));

    /// <summary>
    /// The user's working library: %APPDATA%\PlcIoPlanner\library.iolib.yaml.
    /// On first run it is created from the sample library shipped next to the exe.
    /// </summary>
    public static string UserLibraryPath()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PlcIoPlanner");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "library" + LibraryExtension);
        if (!File.Exists(path))
        {
            var sample = Path.Combine(AppContext.BaseDirectory, "Library", "sample" + LibraryExtension);
            if (File.Exists(sample)) File.Copy(sample, path);
            else SaveLibrary(new LibraryFile(), path);
        }
        return path;
    }
}
