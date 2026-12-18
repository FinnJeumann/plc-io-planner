using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.Win32;
using PlcIoPlanner.Models;
using PlcIoPlanner.Services;

namespace PlcIoPlanner.Views;

/// <summary>
/// Edits the local library file. Works on an in-memory copy; Save writes it (safe save with .bak).
/// Grid cells edit the definitions directly through the row wrappers in LibraryRows.cs; the rules
/// (ids, adding/removing, checks) are in LibraryEditService. After any edit, the checks, the list
/// and the title are refreshed.
/// </summary>
public partial class LibraryEditorWindow : Window, INotifyPropertyChanged
{
    private readonly string _path;
    private readonly LibraryFile _lib;
    private string _savedYaml;
    private IDefinition? _current;
    private bool _refreshingList;

    /// <summary>True if the library file was written, so the caller should reload it.</summary>
    public bool Saved { get; private set; }

    // ---- Lists the grids' dropdowns bind to ----
    public string[] Types { get; } = InterfaceTypes.All;
    public string[] VoltageSuggestions { get; } = AttributeKeys.Suggestions(AttributeKeys.Voltage);
    public string[] SignalRangeSuggestions { get; } = AttributeKeys.Suggestions(AttributeKeys.SignalRange);
    public string[] MotorTypeSuggestions { get; } = AttributeKeys.Suggestions(AttributeKeys.MotorType);
    public string[] FeedbackSuggestions { get; } = AttributeKeys.Suggestions(AttributeKeys.Feedback);
    public List<string> Categories { get => _categories; private set { _categories = value; Raise(nameof(Categories)); } }
    public List<string> ConnectorTypes { get => _connectorTypes; private set { _connectorTypes = value; Raise(nameof(ConnectorTypes)); } }
    public List<Choice> ConnectorChoices { get => _connectorChoices; private set { _connectorChoices = value; Raise(nameof(ConnectorChoices)); } }
    public List<Choice> SuppliedByChoices { get => _suppliedByChoices; private set { _suppliedByChoices = value; Raise(nameof(SuppliedByChoices)); } }
    private List<string> _categories = [], _connectorTypes = [];
    private List<Choice> _connectorChoices = [], _suppliedByChoices = [];

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private LibraryEditorWindow(string path, LibraryFile lib)
    {
        InitializeComponent();
        _path = path;
        _lib = lib;
        _savedYaml = YamlFiles.ToYaml(_lib);

        // Any edit ends with a control losing focus: refresh the checks/list/title then.
        AddHandler(LostFocusEvent, new RoutedEventHandler((_, _) => Dispatcher.BeginInvoke(AfterEdit, System.Windows.Threading.DispatcherPriority.Background)), true);
        // Clicking into a cell's text box selects its row, so ▲ ▼ Remove act on it.
        PortsGrid.PreviewGotKeyboardFocus += (_, e) => { if (e.NewFocus is FrameworkElement { DataContext: PortRow r }) PortsGrid.SelectedItem = r; };
        ConnectorsGrid.PreviewGotKeyboardFocus += (_, e) => { if (e.NewFocus is FrameworkElement { DataContext: ConnectorDefinition c }) ConnectorsGrid.SelectedItem = c; };

        RefreshList();
        AfterEdit();
        Loaded += (_, _) => Select(_lib.Devices.FirstOrDefault());
    }

    /// <summary>Opens the editor on a library file. A file that can't be read at all is reported instead.</summary>
    public static LibraryEditorWindow? Open(Window owner, string path)
    {
        var r = FileService.LoadLibrary(path);
        if (r.Value == null)
        {
            Dialogs.Error(owner, "Can't edit the library", "The library file could not be read:\n\n" +
                string.Join("\n", r.Problems.Select(p => p.Message)) + $"\n\nFile: {path}");
            return null;
        }
        return new LibraryEditorWindow(path, r.Value) { Owner = owner };
    }

    private bool IsDirty => YamlFiles.ToYaml(_lib) != _savedYaml;
    private bool ShowingDevices => KindTabs.SelectedIndex != 1;
    private IEnumerable<IDefinition> CurrentKind => ShowingDevices ? _lib.Devices : _lib.Hardware;

    // =====================================================================
    // Definition list
    // =====================================================================

    /// <summary>Rebuilds the left list (grouped by category, filtered) and keeps the selection, without reloading the details.</summary>
    private void RefreshList()
    {
        _refreshingList = true;
        try
        {
            var words = FilterBox.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var items = CurrentKind.Select(d => new DefinitionItem(d))
                .Where(i => words.All(w => SearchText(i.Definition).Contains(w, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(i => i.Category == "(no category)" ? 1 : 0).ThenBy(i => i.Category, StringComparer.OrdinalIgnoreCase)
                .ThenBy(i => i.Text, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var view = new ListCollectionView(items);
            view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(DefinitionItem.Category)));
            DefList.ItemsSource = view;
            DefList.SelectedItem = items.FirstOrDefault(i => i.Definition == _current);

            // Only replace dropdown lists when they really change: replacing a list can reset a dropdown.
            var categories = LibraryEditService.Categories(CurrentKind,
                ShowingDevices ? LibraryEditService.DefaultDeviceCategories : LibraryEditService.DefaultHardwareCategories);
            if (!categories.SequenceEqual(Categories)) Categories = categories;
            var connectorTypes = LibraryEditService.ConnectorTypes(_lib);
            if (!connectorTypes.SequenceEqual(ConnectorTypes)) ConnectorTypes = connectorTypes;
        }
        finally { _refreshingList = false; }
    }

    private static string SearchText(IDefinition d) =>
        $"{d.Manufacturer} {d.PartNumber} {d.Description} {d.Category} {d.OrderCode} {d.Notes}";

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e) { if (IsLoaded) RefreshList(); }

    private void KindTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != KindTabs || !IsLoaded) return;
        Select(CurrentKind.FirstOrDefault());
    }

    private void DefList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingList) return;
        ShowDefinition((DefList.SelectedItem as DefinitionItem)?.Definition);
    }

    /// <summary>Switches to the right tab, clears a filter that hides it, and shows the definition.</summary>
    private void Select(IDefinition? def)
    {
        _current = def;
        if (def != null)
        {
            var tab = def is DeviceDefinition ? 0 : 1;
            if (KindTabs.SelectedIndex != tab) { _refreshingList = true; KindTabs.SelectedIndex = tab; _refreshingList = false; }
            if (!SearchText(def).Contains(FilterBox.Text.Trim(), StringComparison.OrdinalIgnoreCase)) FilterBox.Text = "";
        }
        RefreshList();
        ShowDefinition(def);
        DefList.ScrollIntoView(DefList.SelectedItem);
    }

    // =====================================================================
    // Details of the selected definition
    // =====================================================================

    private void ShowDefinition(IDefinition? def)
    {
        _current = def;
        // Drop the old rows before the dropdown lists change, so their dropdowns can't write into the old definition.
        PortsGrid.ItemsSource = null;
        ConnectorsGrid.ItemsSource = null;
        NothingSelected.Visibility = def == null ? Visibility.Visible : Visibility.Collapsed;
        DetailsPanel.Visibility = def == null ? Visibility.Collapsed : Visibility.Visible;
        HeaderForm.DataContext = null;
        HeaderForm.DataContext = def;
        if (def == null) return;

        VerifiedBox.IsChecked = def.Verified != null;
        var isDevice = def is DeviceDefinition;
        PortsBox.Header = isDevice ? "Connections (what the device needs connected)" : "Channels (what the part offers)";
        AddPortButton.Content = isDevice ? "+ Connection" : "+ Channel";
        AddChannelsButton.Visibility = isDevice ? Visibility.Collapsed : Visibility.Visible;
        NameColumn.Visibility = CurrentColumn.Visibility = SuppliedByColumn.Visibility = isDevice ? Visibility.Visible : Visibility.Collapsed;
        LabelColumn.Visibility = SharedColumn.Visibility = isDevice ? Visibility.Collapsed : Visibility.Visible;

        RefreshConnectors();
        RefreshPorts();
    }

    private void RefreshConnectors()
    {
        if (_current == null) return;
        ConnectorsGrid.ItemsSource = null;
        ConnectorsGrid.ItemsSource = _current.Connectors;
        UpdateChoices();
    }

    private void RefreshPorts(object? select = null)
    {
        if (_current == null) return;
        List<PortRow> rows = _current switch
        {
            DeviceDefinition d => d.Connections.Select(c => (PortRow)new ConnectionEditRow(c)).ToList(),
            HardwareDefinition h => h.Channels.Select(c => (PortRow)new ChannelEditRow(c)).ToList(),
            _ => [],
        };
        PortsGrid.ItemsSource = rows;
        if (select != null)
        {
            var row = rows.FirstOrDefault(r => r.Port == select);
            PortsGrid.SelectedItem = row;
            if (row != null) PortsGrid.ScrollIntoView(row);
        }
        UpdateChoices();
    }

    /// <summary>Dropdown entries for "Connector" and "Supplied by" (only rebuilt when they actually change).</summary>
    private void UpdateChoices()
    {
        if (_current == null) return;
        var connectors = new List<Choice> { new("", "") };
        connectors.AddRange(_current.Connectors.Select(c => new Choice(c.Id, c.Name == "" ? c.Id : c.Name)));
        if (!connectors.SequenceEqual(ConnectorChoices)) ConnectorChoices = connectors;

        var supplied = new List<Choice> { new("", "") };
        if (_current is DeviceDefinition d)
            supplied.AddRange(d.Connections.Where(c => !InterfaceTypes.IsPower(c.Type)).Select(c => new Choice(c.Id, c.Name == "" ? c.Id : c.Name)));
        if (!supplied.SequenceEqual(SuppliedByChoices)) SuppliedByChoices = supplied;
    }

    /// <summary>After any edit: checks, list text, dropdown entries, title.</summary>
    private void AfterEdit()
    {
        var issues = LibraryEditService.Check(_lib);
        IssuesGrid.ItemsSource = issues;
        var errors = issues.Count(i => i.Severity == Severity.Error);
        var warnings = issues.Count(i => i.Severity == Severity.Warning);
        var unverified = _lib.Devices.Cast<IDefinition>().Concat(_lib.Hardware).Count(d => d.Verified == null);
        IssuesBox.Header = $"Checks: {errors} error(s) (must be fixed before saving), {warnings} warning(s)   ·   {unverified} definition(s) not verified yet";

        // Part number / category may have changed: rebuild the list (keeps the selection, leaves the details alone).
        RefreshList();
        UpdateChoices();

        Title = $"Library editor{(IsDirty ? " *" : "")}";
        FileText.Text = $"{_path}   ·   {_lib.Devices.Count} devices, {_lib.Hardware.Count} hardware" + (IsDirty ? "   ·   unsaved changes" : "");
    }

    // =====================================================================
    // Definition actions
    // =====================================================================

    private void New_Click(object sender, RoutedEventArgs e)
    {
        var what = ShowingDevices ? "device" : "hardware part";
        var values = Dialogs.AskFields(this, $"New {what}",
            ["Manufacturer", "Part number", "Category"],
            [ShowingDevices ? "" : "Beckhoff", "", ""]);
        if (values == null) return;
        if (values[1].Trim() == "") { Dialogs.Error(this, $"New {what}", "A part number is needed."); return; }

        IDefinition def = ShowingDevices
            ? LibraryEditService.NewDevice(_lib, values[0], values[1], values[2])
            : LibraryEditService.NewHardware(_lib, values[0], values[1], values[2]);
        Select(def);
        AfterEdit();
    }

    private void Duplicate_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) return;
        Select(LibraryEditService.Duplicate(_lib, _current));
        AfterEdit();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) return;
        if (!Dialogs.Confirm(this, "Delete definition",
                $"Delete '{_current.DisplayName}' from the local library?\n\n" +
                "Projects that already use it keep their own copy. If you sync with a shared library, " +
                "the deletion is offered there as 'Deleted in local' and only happens if you choose it."))
            return;
        var list = CurrentKind.ToList();
        var idx = list.IndexOf(_current);
        LibraryEditService.Delete(_lib, _current);
        var next = CurrentKind.ElementAtOrDefault(Math.Min(idx, CurrentKind.Count() - 1));
        Select(next);
        AfterEdit();
    }

    private void VerifiedBox_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) return;
        _current.Verified = VerifiedBox.IsChecked == true
            ? new VerifiedInfo { By = "", Date = DateTime.Today.ToString("yyyy-MM-dd") }
            : null;
        HeaderForm.DataContext = null;
        HeaderForm.DataContext = _current;
        if (_current.Verified != null) VerifiedByBox.Focus();
        AfterEdit();
    }

    private void BrowseDatasheet_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) return;
        var dlg = new OpenFileDialog { Filter = "PDF files (*.pdf)|*.pdf|All files (*.*)|*.*", Title = "Datasheet" };
        if (dlg.ShowDialog(this) != true) return;
        _current.Datasheet = dlg.FileName;
        DatasheetBox.Text = dlg.FileName;
        AfterEdit();
    }

    private void OpenDatasheet_Click(object sender, RoutedEventArgs e) => OpenDatasheet(this, _current?.Datasheet);

    /// <summary>Opens a datasheet URL or file with whatever Windows uses for it.</summary>
    public static void OpenDatasheet(Window owner, string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) { Dialogs.Info(owner, "Datasheet", "No datasheet is set."); return; }
        try { Process.Start(new ProcessStartInfo(target.Trim()) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            Dialogs.Error(owner, "Can't open the datasheet", $"{target}\n\n{ex.Message}");
        }
    }

    // =====================================================================
    // Connectors
    // =====================================================================

    private void AddConnector_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) return;
        var n = _current.Connectors.Count + 1;
        while (_current.Connectors.Any(c => c.Name.Equals($"X{n}", StringComparison.OrdinalIgnoreCase))) n++;
        var c = LibraryEditService.AddConnector(_current, $"X{n}", null);
        RefreshConnectors();
        ConnectorsGrid.SelectedItem = c;
        AfterEdit();
    }

    private void RemoveConnector_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null || ConnectorsGrid.SelectedItem is not ConnectorDefinition c) return;
        var used = LibraryEditService.Ports(_current).Count(p => p.Connector == c.Id);
        if (used > 0 && !Dialogs.Confirm(this, "Remove connector",
                $"{used} connection(s)/channel(s) are on {c.Name}. They keep their pins but will no longer point at a connector. Remove it?"))
            return;
        LibraryEditService.RemoveConnector(_current, c);
        RefreshConnectors();
        RefreshPorts();
        AfterEdit();
    }

    // =====================================================================
    // Connections / channels
    // =====================================================================

    private PortRow? SelectedPort => PortsGrid.SelectedItem as PortRow;

    private void AddPort_Click(object sender, RoutedEventArgs e)
    {
        switch (_current)
        {
            case DeviceDefinition d:
            {
                var name = Dialogs.AskText(this, "New connection", "Name (e.g. \"Signal\", \"+24V\", \"Motor\"):");
                if (string.IsNullOrWhiteSpace(name)) return;
                var type = (SelectedPort?.Type is { Length: > 0 } t) ? t : InterfaceTypes.DigitalInput;
                RefreshPorts(LibraryEditService.AddConnection(d, name, type));
                break;
            }
            case HardwareDefinition h:
            {
                var last = h.Channels.LastOrDefault();
                var next = last != null && int.TryParse(last.Label, out var n) ? (n + 1).ToString() : (h.Channels.Count + 1).ToString();
                var c = LibraryEditService.AddChannel(h, next, last?.Type ?? InterfaceTypes.DigitalInput);
                if (last != null) c.Attributes = new Dictionary<string, string>(last.Attributes);
                RefreshPorts(c);
                break;
            }
        }
        AfterEdit();
    }

    private void AddChannels_Click(object sender, RoutedEventArgs e)
    {
        if (_current is not HardwareDefinition h) return;
        var spec = Dialogs.AskChannels(this, h.Channels.Count + 1);
        if (spec == null) return;
        var added = LibraryEditService.GenerateChannels(h, spec.Count, spec.Type, spec.FirstLabel,
            new Dictionary<string, string> { [AttributeKeys.Voltage] = spec.Voltage == "" ? "" : AttributeKeys.TidyVoltage(spec.Voltage), [AttributeKeys.SignalRange] = spec.SignalRange },
            spec.Shared);
        RefreshPorts(added.FirstOrDefault());
        AfterEdit();
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e) => MovePort(-1);
    private void MoveDown_Click(object sender, RoutedEventArgs e) => MovePort(+1);

    private void MovePort(int delta)
    {
        var row = SelectedPort;
        if (row == null) return;
        switch (_current)
        {
            case DeviceDefinition d: LibraryEditService.Move(d.Connections, (ConnectionDefinition)row.Port, delta); break;
            case HardwareDefinition h: LibraryEditService.Move(h.Channels, (ChannelDefinition)row.Port, delta); break;
        }
        RefreshPorts(row.Port);
        AfterEdit();
    }

    private void RemovePort_Click(object sender, RoutedEventArgs e)
    {
        var row = SelectedPort;
        if (row == null) return;
        var idx = PortsGrid.SelectedIndex;
        switch (_current)
        {
            case DeviceDefinition d: LibraryEditService.RemoveConnection(d, (ConnectionDefinition)row.Port); break;
            case HardwareDefinition h: h.Channels.Remove((ChannelDefinition)row.Port); break;
        }
        var remaining = LibraryEditService.Ports(_current!).ToList();
        RefreshPorts(remaining.ElementAtOrDefault(Math.Min(idx, remaining.Count - 1)));
        AfterEdit();
    }

    // =====================================================================
    // Checks, save, close
    // =====================================================================

    private void IssuesGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (IssuesGrid.SelectedItem is LibraryIssue issue) Select(issue.Definition);
    }

    private void Save_Click(object sender, RoutedEventArgs e) => Save();

    private bool Save()
    {
        SaveButton.Focus(); // commits the cell being edited
        AfterEdit();
        var errors = LibraryEditService.Check(_lib).Where(i => i.Severity == Severity.Error).ToList();
        if (errors.Count > 0)
        {
            Dialogs.Error(this, "Can't save yet", "Fix these first (they are listed under Checks):\n\n" +
                string.Join("\n", errors.Take(10).Select(i => $"• {i.Where}: {i.Message}")));
            return false;
        }
        try
        {
            FileService.SaveLibrary(_lib, _path);
            _savedYaml = YamlFiles.ToYaml(_lib);
            Saved = true;
            AfterEdit();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.Error(this, "Save failed", $"Could not save the library: {ex.Message}\n\nThe file on disk is unchanged.");
            return false;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        SaveButton.Focus();
        if (!IsDirty) return;
        var r = MessageBox.Show(this, "Save changes to the library?", "Unsaved changes", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (r == MessageBoxResult.Cancel || (r == MessageBoxResult.Yes && !Save())) e.Cancel = true;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.S) { Save(); e.Handled = true; }
    }
}
