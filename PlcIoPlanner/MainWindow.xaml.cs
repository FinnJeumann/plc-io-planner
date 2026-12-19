using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using PlcIoPlanner.Models;
using PlcIoPlanner.Services;
using PlcIoPlanner.Views;

namespace PlcIoPlanner;

/// <summary>
/// The main window. Pattern used throughout:
///   1. an event handler reads what is selected,
///   2. calls a service (ProjectService / AssignmentService) to make the change,
///   3. calls Changed(), which marks the file dirty and rebuilds every derived view.
/// The window never edits assignments or counts itself.
/// </summary>
public partial class MainWindow : Window
{
    // ---- Current project and the services working on it ----
    private Project _project = null!;
    private ProjectService _ps = null!;
    private AssignmentService _assign = null!;
    private AnalysisService _analysis = null!;
    private CopyService _copy = null!;
    private LibraryUpdateService _libUpdate = null!;
    private string? _filePath;
    /// <summary>The project as YAML when it was last opened/saved. "Unsaved changes" = the YAML is different now.</summary>
    private string _savedYaml = "";
    private bool IsDirty => YamlFiles.ToYaml(_project) != _savedYaml;
    private bool _readOnly;
    private List<Problem> _loadProblems = [];

    // ---- Library ----
    private LibraryFile _library = new();
    private string _libraryPath = "";

    // ---- App folder, settings and library sync ----
    private readonly AppPaths _paths = AppPaths.ForApp();
    private AppSettings _settings = new();
    /// <summary>The last comparison with the remote library (null when offline or unavailable).</summary>
    private LibrarySyncSession? _syncSession;

    // ---- UI state ----
    /// <summary>What the details panel shows: a Node, HardwareInstance, SupplyBus or Cabinet.</summary>
    private object? _selected;
    private bool _rebuildingHardwareTree;
    private bool _fillingCombos;
    private readonly Dictionary<string, bool> _hwExpanded = [];

    private record CabinetChoice(string? Id, string Text);
    private record ChannelLine(string Label, string Type, string Attributes, string UsedBy);

    public MainWindow()
    {
        InitializeComponent();
        // Everything the app keeps lives in Data\ next to the exe, so the folder can be copied as-is.
        var startupProblems = _paths.EnsureDataFolder();
        var settings = FileService.LoadSettings(_paths.SettingsPath);
        _settings = settings.Value!;
        startupProblems.AddRange(settings.Problems);

        LoadLibrary(quiet: true);
        SetProject(ProjectService.NewProject(), null, []);

        Loaded += async (_, _) =>
        {
            for (var i = 0; i < startupProblems.Count; i++)
                ShowNotice($"startup-{i}", startupProblems[i].Message, warning: true);
            await CheckRemoteAsync();
        };

        // "PlcIoPlanner.exe some.ioproj.yaml" opens that file (also how Explorer passes a double-clicked file).
        var args = Environment.GetCommandLineArgs();
        if (args.Length > 1 && File.Exists(args[1]))
            Loaded += (_, _) => OpenFile(args[1]);
    }

    // =====================================================================
    // Project lifecycle
    // =====================================================================

    private void SetProject(Project project, string? path, List<Problem> loadProblems)
    {
        _project = project;
        _ps = new ProjectService(project);
        _assign = new AssignmentService(_ps);
        _analysis = new AnalysisService(_ps, _assign);
        _copy = new CopyService(_ps, _assign);
        _libUpdate = new LibraryUpdateService(_ps, _assign);
        _filePath = path;
        _loadProblems = loadProblems;
        _readOnly = loadProblems.Any(p => p.Severity == Severity.Error);
        _savedYaml = YamlFiles.ToYaml(project);
        _selected = null;
        _hwExpanded.Clear();
        MachineTree.ItemsSource = _project.Tree;
        RefreshAll();
    }

    /// <summary>Call after every change to the project: rebuilds all derived views.</summary>
    private void Changed() => RefreshAll();

    /// <summary>Recalculates everything derived from the project. Cheap enough to just do it every time.</summary>
    private void RefreshAll()
    {
        foreach (var n in _ps.AllNodes())
            n.Subtitle = n.IsDevice ? _ps.DeviceDef(n.DefinitionId)?.PartNumber ?? "(missing definition)" : "";

        CountsGrid.ItemsSource = _analysis.Counts();

        var problems = _loadProblems.Concat(_analysis.Problems()).ToList();
        ProblemsGrid.ItemsSource = problems;
        var errors = problems.Count(p => p.Severity == Severity.Error);
        var warnings = problems.Count(p => p.Severity == Severity.Warning);
        ProblemsTab.Header = $"Problems ({errors} errors, {warnings} warnings)";

        RebuildHardwareTree();
        ShowDetails();

        var enabled = !_readOnly;
        TreeToolbar.IsEnabled = HardwareToolbar.IsEnabled = DetailsArea.IsEnabled = ProjectMenu.IsEnabled = SaveMenu.IsEnabled = SaveAsMenu.IsEnabled = enabled;

        var file = _filePath == null ? "(unsaved)" : Path.GetFileName(_filePath);
        Title = $"PLC I/O Planner — {_project.Name} — {file}{(IsDirty ? " *" : "")}{(_readOnly ? "  [READ-ONLY: file has errors]" : "")}";

        var rows = _analysis.AllConnectionRows();
        var differ = _libUpdate.CountDifferences(_library);
        StatusText.Text = $"{_ps.AllDevices().Count()} devices · {_project.Hardware.Count} hardware parts · " +
                          $"{rows.Count(r => r.Status is not (ConnStatus.Unassigned or ConnStatus.Unsupplied))}/{rows.Count} connections assigned · " +
                          $"Library: {_library.Devices.Count} devices, {_library.Hardware.Count} hardware" +
                          (differ > 0 ? $" · {differ} project definition(s) differ from the library (Library → Update project from library)" : "");
    }

    /// <summary>Returns false if the user cancelled.</summary>
    private bool ConfirmDiscardChanges()
    {
        if (!IsDirty) return true;
        var r = MessageBox.Show(this, "Save changes to the current project?", "Unsaved changes", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return r switch
        {
            MessageBoxResult.Yes => Save(),
            MessageBoxResult.No => true,
            _ => false,
        };
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        if (ConfirmDiscardChanges()) SetProject(ProjectService.NewProject(), null, []);
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscardChanges()) return;
        var dlg = new OpenFileDialog
        {
            Filter = "I/O Planner project (*.ioproj.yaml)|*.ioproj.yaml|YAML files (*.yaml;*.yml)|*.yaml;*.yml|All files (*.*)|*.*",
            InitialDirectory = ProjectFolder(),
        };
        if (dlg.ShowDialog(this) == true) OpenFile(dlg.FileName);
    }

    private void OpenFile(string path)
    {
        var result = FileService.LoadProject(path);
        if (result.Value == null)
        {
            Dialogs.Error(this, "Can't open project",
                $"{Path.GetFileName(path)} could not be read. The file has not been changed.\n\n" +
                string.Join("\n", result.Problems.Select(p => p.Message)));
            return;
        }
        SetProject(result.Value, path, result.Problems);
        RememberProjectFolder(path);
        if (_readOnly)
        {
            LeftTabs.SelectedItem = ProblemsTab;
            Dialogs.Error(this, "Project has errors",
                "The file was read, but it contains errors (see the Problems tab).\n\n" +
                "It is open READ-ONLY so the original file is not overwritten. Fix the file in a text editor and reopen it.");
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e) => Save();
    private void SaveAs_Click(object sender, RoutedEventArgs e) => SaveAs();

    private bool Save()
    {
        if (_readOnly) { Dialogs.Error(this, "Read-only", "This project has load errors and can't be saved."); return false; }
        if (_filePath == null) return SaveAs();
        try
        {
            FileService.SaveProject(_project, _filePath);
            _savedYaml = YamlFiles.ToYaml(_project);
            RefreshAll();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.Error(this, "Save failed", $"Could not save: {ex.Message}\n\nThe previous file (if any) is unchanged.");
            return false;
        }
    }

    private bool SaveAs()
    {
        if (_readOnly) return Save();
        var dlg = new SaveFileDialog
        {
            Filter = "I/O Planner project (*.ioproj.yaml)|*.ioproj.yaml",
            FileName = _filePath != null ? Path.GetFileName(_filePath) : _project.Name + FileService.ProjectExtension,
            AddExtension = false,
            InitialDirectory = _filePath != null ? Path.GetDirectoryName(_filePath) : ProjectFolder(),
        };
        if (dlg.ShowDialog(this) != true) return false;
        var path = dlg.FileName;
        if (!path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))
            path += FileService.ProjectExtension;
        _filePath = path;
        var saved = Save();
        if (saved) RememberProjectFolder(path);
        return saved;
    }

    /// <summary>Where project dialogs start: the last folder used, else Data\Projects next to the exe.</summary>
    private string ProjectFolder()
    {
        if (!string.IsNullOrWhiteSpace(_settings.LastProjectFolder))
        {
            var last = _paths.FromStored(_settings.LastProjectFolder);
            if (Directory.Exists(last)) return last;
        }
        return _paths.ProjectsDir;
    }

    private void RememberProjectFolder(string filePath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (dir == null) return;
        var stored = _paths.ToStored(dir);
        if (stored == _settings.LastProjectFolder) return;
        _settings.LastProjectFolder = stored;
        SaveSettings();
    }

    private void SaveSettings()
    {
        try { FileService.SaveSettings(_settings, _paths.SettingsPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowNotice("settings", $"Settings couldn't be saved ({ex.Message}). They apply until the app is closed.", warning: true);
        }
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!ConfirmDiscardChanges()) e.Cancel = true;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        switch (e.Key)
        {
            case Key.S: Save(); e.Handled = true; break;
            case Key.O: Open_Click(sender, e); e.Handled = true; break;
            case Key.N: New_Click(sender, e); e.Handled = true; break;
        }
    }

    private void RenameProject_Click(object sender, RoutedEventArgs e)
    {
        var name = Dialogs.AskText(this, "Rename project", "Machine / project name:", _project.Name);
        if (string.IsNullOrEmpty(name)) return;
        _project.Name = name;
        Changed();
    }

    // =====================================================================
    // Library
    // =====================================================================

    private void LoadLibrary(bool quiet)
    {
        _libraryPath = _paths.LibraryPath;
        var r = FileService.LoadLibrary(_libraryPath);
        if (r.Value != null) _library = r.Value;
        if (r.Problems.Count > 0 && (!quiet || r.HasErrors))
            Dialogs.Error(this, "Library problems",
                (r.Value == null ? "The library could not be loaded.\n\n" : "The library loaded with problems:\n\n") +
                string.Join("\n", r.Problems.Select(p => p.ToString())) + $"\n\nFile: {_libraryPath}");
    }

    private void ReloadLibrary_Click(object sender, RoutedEventArgs e)
    {
        LoadLibrary(quiet: false);
        RefreshAll();
        if (RemotePath != null) _ = CheckRemoteAsync();
    }

    private void OpenLibraryFolder_Click(object sender, RoutedEventArgs e) =>
        Process.Start("explorer.exe", $"/select,\"{_libraryPath}\"");

    /// <summary>
    /// The library editor only edits the local library. After a save we reload it and re-check the remote,
    /// so the "differences" notice offers to push the edits to the shared library.
    /// </summary>
    private void EditLibrary_Click(object sender, RoutedEventArgs e)
    {
        var w = LibraryEditorWindow.Open(this, _libraryPath);
        if (w == null) return;
        w.ShowDialog();
        if (w.Saved) AfterLibraryWrite();
    }

    private void UpdateFromLibrary_Click(object sender, RoutedEventArgs e) => UpdateFromLibrary(null, null);

    private void UpdateDeviceFromLibrary_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedNode is not { IsDevice: true } node || _ps.DeviceDef(node.DefinitionId) is not { } def) return;
        UpdateFromLibrary(LibrarySyncService.Key(DefKind.Device, def.Id), def.DisplayName);
    }

    /// <summary>Opens the project-vs-library window (all definitions, or just one), then refreshes and reports.</summary>
    private void UpdateFromLibrary(string? onlyKey, string? onlyName)
    {
        if (_readOnly) { Dialogs.Error(this, "Read-only", "This project has load errors and can't be changed."); return; }
        var r = UpdateFromLibraryWindow.Show(this, _libUpdate, new DefinitionSetSource(_library, _libraryPath), onlyKey, onlyName);
        if (r == null) return;
        if (r.Saved > 0) AfterLibraryWrite(); else Changed();
        var msg = $"Updated {r.Updated} definition(s) in the project, saved {r.Saved} to the library.";
        if (r.Freed.Count > 0) msg += $"\n\n{r.Freed.Count} assignment(s) freed:\n" + string.Join("\n", r.Freed.Take(30)) + (r.Freed.Count > 30 ? "\n…" : "");
        Dialogs.Info(this, "Update from library", msg);
    }

    /// <summary>
    /// After a delete: offer to drop the project's copies of definitions nothing uses any more,
    /// so adding the part again later takes a fresh copy from the library.
    /// </summary>
    private void OfferToRemoveUnusedDefinitions(IEnumerable<string> deviceDefIds, IEnumerable<string> hardwareDefIds)
    {
        var unused = _ps.UnusedDefinitions(deviceDefIds, hardwareDefIds);
        if (unused.Count == 0) return;
        var msg = unused.Count == 1
            ? $"Nothing in the project uses '{unused[0].DisplayName}' any more.\n\nRemove its definition from the project too? Adding it again later will take a fresh copy from the library."
            : "Nothing in the project uses these definitions any more:\n\n" + string.Join("\n", unused.Select(d => "  " + d.DisplayName)) +
              "\n\nRemove them from the project too? Adding them again later will take fresh copies from the library.";
        if (!Dialogs.Confirm(this, "Remove unused definition", msg)) return;
        foreach (var d in unused) _ps.RemoveDefinition(d);
        Changed();
    }

    /// <summary>Adding a part whose definition the project already has uses the project's copy; say so if it differs from the library.</summary>
    private void WarnIfProjectCopyDiffers(IDefinition libraryDef)
    {
        IDefinition? projectDef = libraryDef switch
        {
            DeviceDefinition d => _ps.DeviceDef(d.Id),
            HardwareDefinition h => _ps.HardwareDef(h.Id),
            _ => null,
        };
        if (projectDef == null || !_libUpdate.DiffersFromLibrary(projectDef, _library)) return;
        Dialogs.Info(this, "Project copy used",
            $"This project already has its own copy of '{projectDef.DisplayName}', and it differs from the library.\n\n" +
            "The new item uses the project's copy, like the others already placed. To use the library's version, " +
            "run Library → Update project from library.");
    }

    private const string LibraryFilter = "I/O Planner library (*.iolib.yaml)|*.iolib.yaml|YAML files (*.yaml;*.yml)|*.yaml;*.yml|All files (*.*)|*.*";

    private void ExportLibrary_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Filter = LibraryFilter, FileName = "library" + FileService.LibraryExtension, AddExtension = false,
            Title = "Export library",
        };
        if (dlg.ShowDialog(this) != true) return;
        var path = dlg.FileName;
        if (!path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))
            path += FileService.LibraryExtension;
        if (string.Equals(Path.GetFullPath(path), Path.GetFullPath(_libraryPath), StringComparison.OrdinalIgnoreCase))
        {
            Dialogs.Error(this, "Export library", "That is the local library file itself. Choose another location.");
            return;
        }
        try
        {
            // A straight copy of the file, so comments in it are kept.
            File.Copy(_libraryPath, path, overwrite: true);
            Dialogs.Info(this, "Export library", $"Library exported ({_library.Devices.Count} devices, {_library.Hardware.Count} hardware) to:\n{path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.Error(this, "Export failed", ex.Message);
        }
    }

    private void ImportLibrary_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = LibraryFilter, Title = "Import from library file" };
        if (dlg.ShowDialog(this) != true) return;
        var r = LibrarySyncSession.OpenImport(_libraryPath, dlg.FileName);
        if (r.Session == null) { Dialogs.Error(this, "Can't import", r.Message); return; }
        if (r.Session.DifferenceCount == 0) { Dialogs.Info(this, "Import", "That file has nothing your local library doesn't already have."); return; }

        var w = new LibrarySyncWindow(r.Session) { Owner = this };
        w.ShowDialog();
        if (w.Applied) AfterLibraryWrite();
    }

    // ---- Remote ("sync") library ----

    private string? RemotePath =>
        string.IsNullOrWhiteSpace(_settings.RemoteLibraryPath) ? null : _paths.FromStored(_settings.RemoteLibraryPath.Trim());

    /// <summary>
    /// Compares the local library with the remote one (in the background: a network path can be slow)
    /// and shows the outcome as a notice. Never changes either library.
    /// </summary>
    private async Task CheckRemoteAsync()
    {
        var remote = RemotePath;
        ClearNotice("sync");
        _syncSession = null;
        if (remote == null)
        {
            SyncStatusText.Text = "Library: offline (no remote library set)";
            return;
        }
        SyncStatusText.Text = "Checking remote library…";
        var local = _libraryPath;
        var basePath = _paths.SyncBasePath;
        ShowSyncResult(await Task.Run(() => LibrarySyncSession.OpenSync(local, remote, basePath)));
    }

    private void ShowSyncResult(SyncOpenResult r)
    {
        ClearNotice("sync");
        _syncSession = r.Session;
        if (r.Session == null)
        {
            SyncStatusText.Text = r.Status == SyncOpenStatus.LocalError ? "Library: local library has errors" : "Remote library: unavailable";
            var buttons = new List<(string, Action)>();
            if (r.CanCreateRemote) buttons.Add(("Create it from my library", () => CreateRemoteLibrary(RemotePath!)));
            buttons.Add(("Fix path…", () => SyncSettings_Click(this, new RoutedEventArgs())));
            buttons.Add(("Retry", () => _ = CheckRemoteAsync()));
            ShowNotice("sync", "Remote library unavailable. Working from the local library only.\n" + r.Message, warning: true, [.. buttons]);
            return;
        }
        var n = r.Session.DifferenceCount;
        if (n == 0)
        {
            SyncStatusText.Text = "Library: in sync with remote";
            return;
        }
        SyncStatusText.Text = $"Remote library: {n} difference(s)";
        ShowNotice("sync", $"The remote library and your local library have {n} difference(s).", warning: false,
            ("Review…", ReviewSync));
    }

    private async void CheckRemote_Click(object sender, RoutedEventArgs e)
    {
        if (RemotePath == null) { Dialogs.Info(this, "Remote library", "No remote library is set (offline). Set one under Library → Remote library settings."); return; }
        await CheckRemoteAsync();
        if (_syncSession is { DifferenceCount: 0 }) Dialogs.Info(this, "Remote library", "Your local library is in sync with the remote library.");
    }

    private void ReviewSync_Click(object sender, RoutedEventArgs e) => ReviewSync();

    private async void ReviewSync()
    {
        if (RemotePath == null) { Dialogs.Info(this, "Remote library", "No remote library is set (offline). Set one under Library → Remote library settings."); return; }
        if (_syncSession == null) await CheckRemoteAsync();
        if (_syncSession == null) return; // the notice says why

        var w = new LibrarySyncWindow(_syncSession) { Owner = this };
        w.ShowDialog();
        if (w.Applied) LoadLibrary(quiet: true);
        RefreshAll();
        ShowSyncResult(new SyncOpenResult { Status = SyncOpenStatus.Ok, Session = _syncSession });
    }

    private async void SyncSettings_Click(object sender, RoutedEventArgs e)
    {
        var path = Dialogs.AskPath(this, "Remote library",
            "Shared library file to sync with, e.g. on a network drive. At start-up the app compares it with your local library " +
            "and lets you review the differences; nothing is changed without your OK.\n\nLeave it empty to work offline (local library only).",
            _settings.RemoteLibraryPath, LibraryFilter);
        if (path == null) return;

        if (path != "" && string.Equals(_paths.FromStored(path), Path.GetFullPath(_libraryPath), StringComparison.OrdinalIgnoreCase))
        {
            Dialogs.Error(this, "Remote library", "That is the local library itself. Choose the shared library file.");
            return;
        }
        var changed = path != _settings.RemoteLibraryPath;
        _settings.RemoteLibraryPath = path;
        SaveSettings();
        if (changed) TryDelete(_paths.SyncBasePath); // the sync base belongs to the old remote

        if (path != "" && !File.Exists(_paths.FromStored(path)) && Directory.Exists(Path.GetDirectoryName(_paths.FromStored(path))) &&
            Dialogs.Confirm(this, "Remote library", $"There is no library at\n{path}\n\nCreate it now as a copy of your local library?"))
        {
            CreateRemoteLibrary(_paths.FromStored(path));
            return;
        }
        await CheckRemoteAsync();
    }

    private async void CreateRemoteLibrary(string path)
    {
        try
        {
            if (File.Exists(path)) { Dialogs.Error(this, "Remote library", $"A file already exists at\n{path}"); return; }
            File.Copy(_libraryPath, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.Error(this, "Couldn't create the remote library", ex.Message);
            return;
        }
        await CheckRemoteAsync();
    }

    /// <summary>After the local library file was changed by an import: reload it and recompare with the remote.</summary>
    private async void AfterLibraryWrite()
    {
        LoadLibrary(quiet: true);
        RefreshAll();
        if (RemotePath != null) await CheckRemoteAsync();
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // ---- Notices: coloured bars under the menu, each with optional buttons and a close (×) ----

    private void ShowNotice(string key, string text, bool warning, params (string label, Action action)[] buttons)
    {
        ClearNotice(key);
        // [× at the far right]  message  [buttons right after the message]
        var bar = new DockPanel { Margin = new Thickness(6, 4, 6, 0) };
        var close = new Button { Content = "×", Padding = new Thickness(6, 0, 6, 0), ToolTip = "Hide", VerticalAlignment = VerticalAlignment.Center };
        close.Click += (_, _) => ClearNotice(key);
        DockPanel.SetDock(close, Dock.Right);
        bar.Children.Add(close);
        var content = new WrapPanel();
        content.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        foreach (var (label, action) in buttons)
        {
            var b = new Button { Content = label, VerticalAlignment = VerticalAlignment.Center };
            b.Click += (_, _) => action();
            content.Children.Add(b);
        }
        bar.Children.Add(content);

        NoticePanel.Children.Add(new Border
        {
            Tag = key, Child = bar, Padding = new Thickness(0, 0, 0, 4), Margin = new Thickness(0, 0, 0, 1),
            Background = new SolidColorBrush(warning ? Color.FromRgb(0xFF, 0xF1, 0xC6) : Color.FromRgb(0xE3, 0xEE, 0xFF)),
        });
    }

    private void ClearNotice(string key)
    {
        foreach (var old in NoticePanel.Children.OfType<Border>().Where(b => (string)b.Tag == key).ToList())
            NoticePanel.Children.Remove(old);
    }

    // =====================================================================
    // Machine tree
    // =====================================================================

    private Node? SelectedNode => _selected as Node;

    /// <summary>Where "+ Group"/"+ Device" put the new node: the selected group, or the parent of a selected device.</summary>
    private Node? ParentForNewNode() => SelectedNode switch
    {
        null => null,
        { IsDevice: true } device => _ps.FindParent(device),
        var group => group,
    };

    private void SelectNode(Node node)
    {
        foreach (var n in _ps.PathTo(node)) n.IsExpanded = true;
        node.IsSelected = true;
        LeftTabs.SelectedIndex = 0;
        _selected = node;
        ShowDetails();
    }

    private void AddGroup_Click(object sender, RoutedEventArgs e)
    {
        var parent = ParentForNewNode();
        var name = Dialogs.AskText(this, "Add group", $"Name of the new group under '{parent?.Name ?? "(top level)"}':");
        if (string.IsNullOrEmpty(name)) return;
        var node = _ps.AddGroup(parent, name);
        Changed();
        SelectNode(node);
    }

    private void AddDevice_Click(object sender, RoutedEventArgs e)
    {
        if (_library.Devices.Count == 0)
        {
            Dialogs.Info(this, "Library is empty", $"Add device definitions to the library first:\n{_libraryPath}");
            return;
        }
        var parent = ParentForNewNode();
        var def = Dialogs.Pick(this, "Add device", $"Choose a device from the library to place under '{parent?.Name ?? "(top level)"}':",
            _library.Devices.OrderBy(d => d.Category ?? "~").ThenBy(d => d.DisplayName),
            d => $"[{d.Category ?? "-"}]   {d.DisplayName}   —   {d.Description}{(d.Verified == null ? "   (not verified)" : "")}");
        if (def == null) return;
        var name = Dialogs.AskText(this, "Add device", "Name for this device (e.g. 'Y Homing Sensor'):", def.PartNumber);
        if (string.IsNullOrEmpty(name)) return;
        WarnIfProjectCopyDiffers(def);
        var node = _ps.AddDevice(parent, def, name);
        Changed();
        SelectNode(node);
    }

    private void RenameNode_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedNode is not { } node) return;
        var name = Dialogs.AskText(this, "Rename", "New name:", node.Name);
        if (string.IsNullOrEmpty(name)) return;
        node.Name = name;
        Changed();
    }

    private void DeleteNode_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedNode is not { } node) return;
        var devices = node.IsDevice ? [node] : _ps.AllDevices().Where(d => _ps.PathTo(d).Contains(node)).ToList();
        var deviceIds = devices.Select(d => d.Id).ToHashSet();
        var assignments = _project.Assignments.Count(a => deviceIds.Contains(a.DeviceId));
        var msg = node.IsDevice
            ? $"Delete device '{node.Name}'?"
            : $"Delete group '{node.Name}' and everything in it ({devices.Count} devices)?";
        if (assignments > 0) msg += $"\n\n{assignments} assigned connection(s) will be removed and their channels freed.";
        if (!Dialogs.Confirm(this, "Delete", msg)) return;

        _ps.DeleteNode(node);
        _selected = null;
        Changed();
        OfferToRemoveUnusedDefinitions(devices.Select(d => d.DefinitionId).OfType<string>(), []);
    }

    /// <summary>Groups: deep copy with find/replace on names. A single device: a new device with the same definition.</summary>
    private void DuplicateNode_Click(object sender, RoutedEventArgs e)
    {
        if (_readOnly || SelectedNode is not { } node) return;
        Node copy;
        if (node.IsDevice)
        {
            var name = Dialogs.AskText(this, "Duplicate device", "Name for the copy (channel assignments are not copied):", node.Name + " (copy)");
            if (string.IsNullOrEmpty(name)) return;
            copy = _copy.Duplicate(node, NameMap.None, name);
        }
        else
        {
            var nodes = ProjectService.Subtree(node).ToList();
            var devices = nodes.Count(n => n.IsDevice);
            var map = Dialogs.AskNameMap(this, "Duplicate group",
                $"Copy '{node.Name}' and everything in it ({devices} device(s)). Channel and supply assignments are not copied.\n" +
                "Find / replace renames the copies, e.g. Left → Right. Names that come out unchanged at the top get \" (copy)\".",
                m => nodes.Select((n, i) =>
                {
                    var newName = m.Apply(n.Name);
                    if (i == 0 && newName == n.Name) newName += " (copy)";
                    return $"{new string(' ', 4 * (_ps.PathTo(n).Count - _ps.PathTo(node).Count))}{n.Name}   →   {newName}";
                }));
            if (map == null) return;
            copy = _copy.Duplicate(node, map);
        }
        Changed();
        SelectNode(copy);
    }

    private void CopyTo_Click(object sender, RoutedEventArgs e)
    {
        if (_readOnly || SelectedNode is not { } node) return;
        if (node.IsDevice)
        {
            Dialogs.Info(this, "Copy to", "Copy to works on groups: select the group whose contents should be copied.");
            return;
        }
        if (CopyToWindow.Show(this, _copy, _ps, node) is not { } r) return;
        Changed();
        var msg = $"Added {r.Added}, moved {r.Moved}, changed definition of {r.Changed}, removed {r.Removed}.";
        if (r.Freed.Count > 0) msg += $"\n\n{r.Freed.Count} assignment(s) freed:\n" + string.Join("\n", r.Freed.Take(30)) + (r.Freed.Count > 30 ? "\n…" : "");
        Dialogs.Info(this, "Copy to", msg);
    }

    /// <summary>Right-click selects the node under the mouse, so the context menu acts on it.</summary>
    private void MachineTree_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject)?.DataContext is Node node)
        {
            node.IsSelected = true;
            _selected = node;
            ShowDetails();
        }
    }

    private void MachineTree_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        foreach (var item in MachineTree.ContextMenu.Items.OfType<MenuItem>())
            item.IsEnabled = !_readOnly && (item != CopyToMenu || SelectedNode is { IsDevice: false })
                                        && (item != UpdateDeviceMenu || SelectedNode is { IsDevice: true })
                                        && (SelectedNode != null || item == AddGroupMenu);
    }

    private void NodeUp_Click(object sender, RoutedEventArgs e) { if (SelectedNode is { } n) { _ps.Reorder(n, -1); n.IsSelected = true; Changed(); } }
    private void NodeDown_Click(object sender, RoutedEventArgs e) { if (SelectedNode is { } n) { _ps.Reorder(n, +1); n.IsSelected = true; Changed(); } }

    private void MachineTree_KeyDown(object sender, KeyEventArgs e)
    {
        if (_readOnly) return;
        if (e.Key == Key.Delete) DeleteNode_Click(sender, e);
        else if (e.Key == Key.F2) RenameNode_Click(sender, e);
    }

    private void MachineTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is Node node)
        {
            _selected = node;
            ShowDetails();
        }
    }

    private void Reviewed_Click(object sender, RoutedEventArgs e) => Changed();

    // ---- Drag and drop to move nodes ----
    private Point _dragStart;
    private Node? _dragNode;

    private void MachineTree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(null);
        _dragNode = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject)?.DataContext as Node;
        // Clicking the node that is already selected in this tree (after looking at hardware) should show it again.
        if (_dragNode != null && _dragNode == MachineTree.SelectedItem && _selected != _dragNode)
        {
            _selected = _dragNode;
            ShowDetails();
        }
    }

    private void MachineTree_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_readOnly || _dragNode == null || e.LeftButton != MouseButtonState.Pressed) return;
        var d = e.GetPosition(null) - _dragStart;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var node = _dragNode;
        _dragNode = null;
        DragDrop.DoDragDrop(MachineTree, node, DragDropEffects.Move);
    }

    private void MachineTree_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(Node)) is not Node node) return;
        var target = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject)?.DataContext as Node;
        if (target == node) return;
        try
        {
            if (target == null) _ps.MoveNode(node, null);            // dropped on empty space: top level
            else if (target.IsDevice) _ps.MoveNodeAfter(node, target); // dropped on a device: next to it
            else _ps.MoveNode(node, target);                         // dropped on a group: into it
        }
        catch (InvalidOperationException ex)
        {
            Dialogs.Error(this, "Can't move", ex.Message);
            return;
        }
        Changed();
        SelectNode(node);
    }

    private static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null && d is not T)
            d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    // =====================================================================
    // PLC hardware, cabinets, supply buses
    // =====================================================================

    private void RebuildHardwareTree()
    {
        _rebuildingHardwareTree = true;
        try
        {
            var roots = new List<HwItem>();
            var cabinets = _project.Cabinets.Select(c => (id: (string?)c.Id, name: c.Name, tag: (object?)c)).ToList();
            if (_project.Hardware.Any(h => h.CabinetId == null) || _project.SupplyBuses.Any(b => b.CabinetId == null))
                cabinets.Add((null, "(no cabinet)", null));

            foreach (var (cabId, cabName, cabTag) in cabinets)
            {
                var cabItem = Item($"cab:{cabId}", cabName, "", cabTag, FontWeights.Bold, expandedByDefault: true);
                roots.Add(cabItem);

                foreach (var hw in _ps.HardwareIn(cabId))
                {
                    var def = _ps.HardwareDef(hw.DefinitionId);
                    var channels = def?.Channels ?? [];
                    var used = channels.Count(c => _assign.OnChannel(hw.Id, c.Id).Count > 0);
                    var hwItem = Item($"hw:{hw.Id}", hw.Designation,
                        def == null ? "(missing definition)" : $"{def.Description}   [{used}/{channels.Count} used]", hw, FontWeights.SemiBold);
                    cabItem.Children.Add(hwItem);

                    foreach (var ch in channels)
                    {
                        var users = _assign.OnChannel(hw.Id, ch.Id);
                        var usedBy = string.Join(", ", users.Select(DescribeUser));
                        hwItem.Children.Add(new HwItem
                        {
                            Key = $"ch:{hw.Id}:{ch.Id}", Tag = hw,
                            Text = $"ch {ch.Label}  {ch.Type}{(ch.Shared ? " (shared)" : "")}",
                            Detail = users.Count == 0 ? "(free)" : "→ " + usedBy,
                            Color = users.Count == 0 ? Brushes.Gray : Brushes.Black,
                            DeviceId = users.FirstOrDefault()?.DeviceId,
                        });
                    }
                }

                foreach (var bus in _project.SupplyBuses.Where(b => b.CabinetId == cabId))
                {
                    var loads = _assign.OnSupplyBus(bus.Id);
                    var busItem = Item($"bus:{bus.Id}", $"⚡ {bus.Name} ({bus.Voltage})", BusSummary(bus), bus, FontWeights.SemiBold);
                    cabItem.Children.Add(busItem);
                    foreach (var a in loads)
                        busItem.Children.Add(new HwItem { Key = $"load:{a.DeviceId}:{a.ConnectionId}", Tag = bus, Text = DescribeUser(a), DeviceId = a.DeviceId });
                }
            }

            // Keep the current selection highlighted after the rebuild.
            foreach (var item in roots.SelectMany(r => r.SelfAndDescendants()))
                if (_selected != null && item.Tag == _selected && item.Key.Split(':')[0] is "cab" or "hw" or "bus")
                    item.IsSelected = true;

            HardwareTree.ItemsSource = roots;
        }
        finally { _rebuildingHardwareTree = false; }
    }

    private HwItem Item(string key, string text, string detail, object? tag, FontWeight weight, bool expandedByDefault = false)
    {
        var item = new HwItem
        {
            Key = key, Text = text, Detail = detail, Tag = tag, Weight = weight,
            ExpandedChanged = (k, v) => { if (!_rebuildingHardwareTree) _hwExpanded[k] = v; },
        };
        item.IsExpanded = _hwExpanded.TryGetValue(key, out var v) ? v : expandedByDefault;
        return item;
    }

    private string DescribeUser(Assignment a)
    {
        var node = _ps.FindNode(a.DeviceId);
        var conn = node == null ? null : _assign.Connection(node, a.ConnectionId);
        return node == null ? a.DeviceId : $"{_ps.PathText(node)} : {conn?.Name ?? a.ConnectionId}";
    }

    private string BusSummary(SupplyBus bus)
    {
        var count = _assign.OnSupplyBus(bus.Id).Count;
        var (mA, unknown) = _analysis.BusLoad(bus);
        var text = $"{count} conn., {mA:0.#} mA";
        if (unknown > 0) text += $" (+{unknown} unknown)";
        if (bus.Capacity_mA is { } cap) text += $" of {cap:0.#} mA capacity";
        return text;
    }

    private void HardwareTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_rebuildingHardwareTree) return;
        if (e.NewValue is HwItem { Tag: not null } item)
        {
            _selected = item.Tag;
            ShowDetails();
        }
    }

    private void HardwareTree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Same as the machine tree: re-clicking the selected line shows its details again.
        var item = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject)?.DataContext as HwItem;
        if (item?.Tag != null && item == HardwareTree.SelectedItem && _selected != item.Tag)
        {
            _selected = item.Tag;
            ShowDetails();
        }
    }

    private void HardwareTree_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Double-click a used channel or a bus load to jump to the device.
        if (HardwareTree.SelectedItem is HwItem { DeviceId: { } id } && _ps.FindNode(id) is { } node)
        {
            SelectNode(node);
            e.Handled = true;
        }
    }

    /// <summary>The cabinet new hardware/buses go into: the one the selection is in, or ask.</summary>
    private string? CabinetForNewItem(string what)
    {
        var id = _selected switch
        {
            Cabinet c => c.Id,
            HardwareInstance h => h.CabinetId,
            SupplyBus b => b.CabinetId,
            Node n => _ps.EffectiveCabinetId(n),
            _ => null,
        };
        if (id != null) return id;
        if (_project.Cabinets.Count == 1) return _project.Cabinets[0].Id;
        return Dialogs.Pick(this, what, "Which cabinet?", _project.Cabinets, c => c.Name)?.Id;
    }

    private void AddHardware_Click(object sender, RoutedEventArgs e)
    {
        if (_library.Hardware.Count == 0)
        {
            Dialogs.Info(this, "Library is empty", $"Add hardware definitions to the library first:\n{_libraryPath}");
            return;
        }
        var cabId = CabinetForNewItem("Add hardware");
        var def = Dialogs.Pick(this, "Add hardware", $"Choose a part to add to '{_ps.CabinetName(cabId)}' (it goes at the end of the E-bus order):",
            _library.Hardware.OrderBy(h => h.PartNumber),
            h => $"{h.PartNumber}   —   {h.Description}   ({h.Channels.Count} ch){(h.Verified == null ? "   (not verified)" : "")}");
        if (def == null) return;
        WarnIfProjectCopyDiffers(def);
        var hw = _ps.AddHardware(def, cabId);
        _selected = hw;
        _hwExpanded[$"cab:{cabId}"] = true;
        Changed();
    }

    private void DeleteHardware_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not HardwareInstance hw) { Dialogs.Info(this, "Delete", "Select a hardware part first."); return; }
        var count = _project.Assignments.Count(a => a.HardwareId == hw.Id);
        var msg = $"Delete {hw.Designation}?";
        if (count > 0) msg += $"\n\n{count} connection(s) assigned to it will become unassigned.";
        if (!Dialogs.Confirm(this, "Delete hardware", msg)) return;
        _ps.DeleteHardware(hw);
        _selected = null;
        Changed();
        OfferToRemoveUnusedDefinitions([], [hw.DefinitionId]);
    }

    private void HardwareUp_Click(object sender, RoutedEventArgs e) { if (_selected is HardwareInstance hw) { _ps.ReorderHardware(hw, -1); Changed(); } }
    private void HardwareDown_Click(object sender, RoutedEventArgs e) { if (_selected is HardwareInstance hw) { _ps.ReorderHardware(hw, +1); Changed(); } }

    private void AddCabinet_Click(object sender, RoutedEventArgs e)
    {
        var name = Dialogs.AskText(this, "Add cabinet", "Cabinet name (e.g. 'UFF Cabinet'):");
        if (string.IsNullOrEmpty(name)) return;
        _selected = _ps.AddCabinet(name);
        Changed();
    }

    private void DeleteCabinet_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not Cabinet cab) return;
        var why = _ps.WhyCantDeleteCabinet(cab);
        if (why != null) { Dialogs.Error(this, "Can't delete cabinet", $"'{cab.Name}' can't be deleted: {why}."); return; }
        if (!Dialogs.Confirm(this, "Delete cabinet", $"Delete cabinet '{cab.Name}'?")) return;
        _ps.DeleteCabinet(cab);
        _selected = null;
        Changed();
    }

    private void AddSupplyBus_Click(object sender, RoutedEventArgs e)
    {
        var cabId = CabinetForNewItem("Add supply bus");
        var name = Dialogs.AskText(this, "Add supply bus", $"Name of the new supply bus in '{_ps.CabinetName(cabId)}' (e.g. 'UFF 5V'):");
        if (string.IsNullOrEmpty(name)) return;
        var voltage = Dialogs.AskText(this, "Add supply bus", "Voltage (e.g. 24V, 5V, 48V):", "24V");
        if (string.IsNullOrEmpty(voltage)) return;
        _selected = _ps.AddSupplyBus(name, voltage, cabId);
        Changed();
    }

    private void DeleteBus_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not SupplyBus bus) return;
        var count = _assign.OnSupplyBus(bus.Id).Count;
        var msg = $"Delete supply bus '{bus.Name}'?";
        if (count > 0) msg += $"\n\n{count} connection(s) tied to it will become unsupplied.";
        if (!Dialogs.Confirm(this, "Delete supply bus", msg)) return;
        _ps.DeleteSupplyBus(bus);
        _selected = null;
        Changed();
    }

    // =====================================================================
    // Details panel
    // =====================================================================

    private void ShowDetails()
    {
        foreach (UIElement child in DetailsArea.Children) child.Visibility = Visibility.Collapsed;

        // The selection may have been deleted (or come from an old project).
        if (_selected is Node n0 && _ps.FindNode(n0.Id) != n0) _selected = null;
        if (_selected is HardwareInstance h0 && !_project.Hardware.Contains(h0)) _selected = null;
        if (_selected is SupplyBus b0 && !_project.SupplyBuses.Contains(b0)) _selected = null;
        if (_selected is Cabinet c0 && !_project.Cabinets.Contains(c0)) _selected = null;

        _fillingCombos = true;
        try
        {
            switch (_selected)
            {
                case Node { IsDevice: true } device: ShowDevice(device); break;
                case Node group: ShowGroup(group); break;
                case HardwareInstance hw: ShowHardware(hw); break;
                case SupplyBus bus: ShowBus(bus); break;
                case Cabinet cab: CabinetPanel.DataContext = cab; CabinetPanel.Visibility = Visibility.Visible; break;
                default: NothingSelected.Visibility = Visibility.Visible; break;
            }
        }
        finally { _fillingCombos = false; }
    }

    /// <summary>Fills a cabinet combo: "(inherit ...)" first, then each cabinet.</summary>
    private void FillNodeCabinetCombo(ComboBox combo, Node node)
    {
        var parent = _ps.FindParent(node);
        var inherited = parent == null ? null : _ps.EffectiveCabinetId(parent);
        var choices = new List<CabinetChoice> { new(null, $"(inherit: {(inherited == null ? "none" : _ps.CabinetName(inherited))})") };
        choices.AddRange(_project.Cabinets.Select(c => new CabinetChoice(c.Id, c.Name)));
        combo.ItemsSource = choices;
        combo.SelectedItem = choices.FirstOrDefault(c => c.Id == node.CabinetId) ?? choices[0];
    }

    private void ShowGroup(Node group)
    {
        GroupPanel.DataContext = group;
        FillNodeCabinetCombo(GroupCabinet, group);
        GroupPanel.Visibility = Visibility.Visible;
    }

    private void ShowDevice(Node device)
    {
        DevicePanel.DataContext = device;
        var def = _ps.DeviceDef(device.DefinitionId);
        DevicePart.Text = def == null ? $"(missing definition '{device.DefinitionId}')" : $"{def.DisplayName} — {def.Description}";
        DeviceDatasheetButton.Visibility = string.IsNullOrWhiteSpace(def?.Datasheet) ? Visibility.Collapsed : Visibility.Visible;
        FillNodeCabinetCombo(DeviceCabinet, device);
        var keep = ConnectionsGrid.SelectedIndex;
        ConnectionsGrid.ItemsSource = _analysis.ConnectionRows(device);
        if (keep >= 0 && keep < ConnectionsGrid.Items.Count) ConnectionsGrid.SelectedIndex = keep;
        DevicePanel.Visibility = Visibility.Visible;
    }

    private void DeviceDatasheet_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is Node n) LibraryEditorWindow.OpenDatasheet(this, _ps.DeviceDef(n.DefinitionId)?.Datasheet);
    }

    private void ShowHardware(HardwareInstance hw)
    {
        HardwarePanel.DataContext = hw;
        var def = _ps.HardwareDef(hw.DefinitionId);
        HardwarePart.Text = def == null ? $"(missing definition '{hw.DefinitionId}')" : def.DisplayName;
        var choices = _project.Cabinets.Select(c => new CabinetChoice(c.Id, c.Name)).ToList();
        HardwareCabinet.ItemsSource = choices;
        HardwareCabinet.SelectedItem = choices.FirstOrDefault(c => c.Id == hw.CabinetId);
        ChannelsGrid.ItemsSource = (def?.Channels ?? []).Select(ch => new ChannelLine(
            ch.Label, ch.Type + (ch.Shared ? " (shared)" : ""),
            string.Join(", ", ch.Attributes.Select(a => $"{a.Key}={a.Value}")),
            string.Join(", ", _assign.OnChannel(hw.Id, ch.Id).Select(DescribeUser)))).ToList();
        HardwarePanel.Visibility = Visibility.Visible;
    }

    private void ShowBus(SupplyBus bus)
    {
        BusPanel.DataContext = bus;
        BusLoadText.Text = BusSummary(bus);
        BusLoads.ItemsSource = _assign.OnSupplyBus(bus.Id).Select(a =>
        {
            var node = _ps.FindNode(a.DeviceId);
            var conn = node == null ? null : _assign.Connection(node, a.ConnectionId);
            var mA = conn?.CurrentDraw_mA is { } v ? $"{v:0.#} mA" : conn?.Type == InterfaceTypes.Supply ? "? mA" : "";
            return $"{DescribeUser(a)}   {mA}";
        }).ToList();
        BusPanel.Visibility = Visibility.Visible;
    }

    private void NodeCabinet_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingCombos || _selected is not Node node || ((ComboBox)sender).SelectedItem is not CabinetChoice choice) return;
        if (node.CabinetId == choice.Id) return;
        node.CabinetId = choice.Id;
        Changed();
    }

    private void HardwareCabinet_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingCombos || _selected is not HardwareInstance hw || HardwareCabinet.SelectedItem is not CabinetChoice choice) return;
        if (hw.CabinetId == choice.Id) return;
        hw.CabinetId = choice.Id;
        _hwExpanded[$"cab:{choice.Id}"] = true;
        Changed();
    }

    /// <summary>Text boxes write straight into the model through binding; when one loses focus, refresh what depends on it.</summary>
    private void AnyEdit_LostFocus(object sender, RoutedEventArgs e) => Changed();

    // ---- Assigning connections ----

    private void Assign_Click(object sender, RoutedEventArgs e)
    {
        if (ConnectionsGrid.SelectedItem is not ConnectionRow row)
        {
            Dialogs.Info(this, "Assign", "Select a connection in the list first.");
            return;
        }
        var targets = _assign.Targets(row.Device, row.Connection.Id);
        if (targets.Count == 0)
        {
            var hint = InterfaceTypes.IsPower(row.Type) ? " or a supply bus with a matching voltage" : "";
            Dialogs.Info(this, "Nothing available",
                $"No free, compatible place for {row.Name} ({row.Type} {row.AttributesText}).\n\n" +
                $"Add hardware with free {row.Type} channels{hint}.");
            return;
        }
        var target = Dialogs.Pick(this, "Assign",
            $"Assign '{row.Device.Name} / {row.Name}' ({row.Type}{(row.AttributesText == "" ? "" : ", " + row.AttributesText)}) to:\n" +
            "Only free, compatible targets are listed. Same-cabinet targets first.",
            targets, t => t.Description);
        if (target == null) return;

        try
        {
            if (target.SupplyBus != null) _assign.AssignToSupplyBus(row.Device, row.Connection.Id, target.SupplyBus);
            else _assign.AssignToChannel(row.Device, row.Connection.Id, target.Hardware!, target.Channel!.Id);
        }
        catch (InvalidOperationException ex)
        {
            Dialogs.Error(this, "Can't assign", ex.Message);
            return;
        }
        Changed();
    }

    private void Unassign_Click(object sender, RoutedEventArgs e)
    {
        if (ConnectionsGrid.SelectedItem is not ConnectionRow row || row.Assignment == null) return;
        _assign.Unassign(row.Device.Id, row.Connection.Id);
        Changed();
    }

    private void ConnectionsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (!_readOnly && ConnectionsGrid.SelectedItem is ConnectionRow) Assign_Click(sender, e);
    }

    // =====================================================================
    // Problems tab
    // =====================================================================

    private void ProblemsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ProblemsGrid.SelectedItem is not Problem p) return;
        if (p.NodeId != null && _ps.FindNode(p.NodeId) is { } node) SelectNode(node);
        else if (p.HardwareId != null && _ps.FindHardware(p.HardwareId) is { } hw)
        {
            _selected = hw;
            RebuildHardwareTree();
            ShowDetails();
        }
    }
}
