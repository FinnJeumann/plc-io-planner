namespace PlcIoPlanner.Models;

/// <summary>Per-installation settings, kept in Data\settings.yaml next to the exe (so they travel with the folder).</summary>
public class AppSettings
{
    /// <summary>The shared library to sync with, e.g. on a network drive. Empty = offline: only the local library is used.</summary>
    public string RemoteLibraryPath { get; set; } = "";

    /// <summary>Folder the project Open/Save dialogs start in. Stored relative to the app folder when inside it.</summary>
    public string? LastProjectFolder { get; set; }
}
