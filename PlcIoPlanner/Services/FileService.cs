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
        return ParseLibrary<LibraryFile>(text, Path.GetFileName(path));
    }

    /// <summary>Parses and checks library text. T is LibraryFile, or a type derived from it (the sync base).</summary>
    public static LoadResult<T> ParseLibrary<T>(string text, string name) where T : LibraryFile
    {
        var result = YamlFiles.FromYaml<T>(text, "library file");
        if (result.Value == null) return result;

        ValidationService.Normalize(result.Value);
        return new LoadResult<T> { Value = result.Value, Problems = ValidationService.ValidateDefinitions(result.Value, name) };
    }

    public static void SaveLibrary(LibraryFile library, string path) =>
        YamlFiles.WriteAtomic(path, YamlFiles.ToYaml(library));

    /// <summary>Missing file = default settings. A broken file also gives defaults, plus a warning; it is never fatal.</summary>
    public static LoadResult<AppSettings> LoadSettings(string path)
    {
        if (!File.Exists(path)) return new LoadResult<AppSettings> { Value = new AppSettings() };
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception ex) { return new LoadResult<AppSettings> { Value = new AppSettings(), Problems = [Problem.Warning($"Can't read settings ({ex.Message}); using defaults.")] }; }

        var r = YamlFiles.FromYaml<AppSettings>(text, "settings file");
        if (r.Value != null) return r;
        return new LoadResult<AppSettings>
        {
            Value = new AppSettings(),
            Problems = r.Problems.Select(p => Problem.Warning($"Settings file {path}: {p.Message} Using defaults.")).ToList(),
        };
    }

    public static void SaveSettings(AppSettings settings, string path) =>
        YamlFiles.WriteAtomic(path, YamlFiles.ToYaml(settings));
}
