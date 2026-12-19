using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using PlcIoPlanner.Services;

namespace PlcIoPlanner.Views;

/// <summary>What the window did: project definitions updated, definitions written to the library, assignments freed.</summary>
public record LibraryUpdateOutcome(int Updated, int Saved, List<string> Freed);

/// <summary>
/// "Update project from library" / "Save to library": lists the project's definitions that differ from the local
/// library, shows the differences and the effect on assignments, and applies the chosen action per row.
/// The rules are in LibraryUpdateService; this window shows them, collects the choices and writes the library file.
/// </summary>
public partial class UpdateFromLibraryWindow : Window
{
    private readonly LibraryUpdateService _service;
    private readonly string _libraryPath;
    private readonly List<DefUpdateItem> _items;

    public LibraryUpdateOutcome? Result { get; private set; }

    private UpdateFromLibraryWindow(LibraryUpdateService service, List<DefUpdateItem> items, string libraryPath, string? header)
    {
        InitializeComponent();
        _service = service;
        _libraryPath = libraryPath;
        _items = items;
        if (header != null) HeaderText.Text = header;
        foreach (var i in _items) i.PropertyChanged += (_, _) => UpdateSummary();
        ItemsGrid.ItemsSource = _items;
        if (_items.Count > 0) ItemsGrid.SelectedIndex = 0;
        UpdateSummary();
    }

    /// <summary>
    /// Shows the window for every differing definition, or only the one with key onlyKey (see LibrarySyncService.Key).
    /// Says so and returns null if there is nothing to show; also null if cancelled.
    /// </summary>
    public static LibraryUpdateOutcome? Show(Window owner, LibraryUpdateService service, DefinitionSetSource library, string? onlyKey = null, string? onlyName = null)
    {
        var items = service.Compare(library.Library);
        if (onlyKey != null) items = items.Where(i => i.Key == onlyKey).ToList();
        if (items.Count == 0)
        {
            Dialogs.Info(owner, "Update from library", onlyKey != null
                ? $"'{onlyName}' in this project is the same as in the library."
                : "Every definition in this project is the same as in the library.");
            return null;
        }
        var win = new UpdateFromLibraryWindow(service, items, library.Path,
            onlyKey != null ? $"'{onlyName}': project copy vs library" : null) { Owner = owner };
        win.ShowDialog();
        return win.Result;
    }

    private void ItemsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ItemsGrid.SelectedItem is not DefUpdateItem item) { PartsGrid.ItemsSource = null; EffectsText.Text = ""; return; }
        PartsGrid.ItemsSource = LibraryUpdateService.Diff(item.ProjectDef, item.LibraryDef);

        var sb = new StringBuilder();
        sb.AppendLine(item.UsedBy.Count == 0 ? "Not used by anything in the project." : $"Used by {item.UsedBy.Count}:");
        foreach (var u in item.UsedBy) sb.AppendLine("  " + u);
        if (!item.InLibrary)
        {
            sb.AppendLine().AppendLine("The library has no definition with this id. \"Add to library\" copies the project's version into it.");
        }
        else
        {
            sb.AppendLine().AppendLine("If the project is updated from the library:");
            if (item.FreedText.Count == 0 && item.UnverifiedText.Count == 0) sb.AppendLine("  every assignment is kept.");
            if (item.FreedText.Count > 0)
            {
                sb.AppendLine($"  {item.FreedText.Count} assignment(s) freed (connection/channel removed or no longer compatible):");
                foreach (var f in item.FreedText) sb.AppendLine("    " + f);
            }
            if (item.UnverifiedText.Count > 0)
            {
                sb.AppendLine($"  {item.UnverifiedText.Count} assignment(s) kept but no longer fully checked (Unverified):");
                foreach (var f in item.UnverifiedText) sb.AppendLine("    " + f);
            }
        }
        EffectsText.Text = sb.ToString();
    }

    private void Action_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSummary();

    private void UpdateSummary()
    {
        var updates = _items.Count(i => i.Action == DefUpdateAction.UpdateProject);
        var saves = _items.Count(i => i.Action == DefUpdateAction.SaveToLibrary);
        var freed = _items.Where(i => i.Action == DefUpdateAction.UpdateProject).Sum(i => i.Effects.Freed.Count);
        SummaryText.Text = $"{_items.Count} definition(s): {updates} to update in the project" +
                           (freed > 0 ? $" ({freed} assignment(s) freed)" : "") +
                           $", {saves} to save to the library, {_items.Count - updates - saves} skipped.";
        ApplyButton.IsEnabled = updates + saves > 0;
    }

    private void SkipAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var i in _items) i.Action = DefUpdateAction.Skip;
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        var updates = _items.Where(i => i.Action == DefUpdateAction.UpdateProject).ToList();
        var saves = _items.Where(i => i.Action == DefUpdateAction.SaveToLibrary).ToList();
        if (updates.Count + saves.Count == 0) return;

        var msg = new StringBuilder();
        if (updates.Count > 0) msg.AppendLine($"Update {updates.Count} definition(s) in the project from the library.");
        if (saves.Count > 0) msg.AppendLine($"Write {saves.Count} definition(s) from the project into the library file (saved straight away).");
        var freed = updates.SelectMany(i => i.FreedText).ToList();
        if (freed.Count > 0)
        {
            msg.AppendLine().AppendLine($"{freed.Count} assignment(s) will be freed:");
            foreach (var f in freed.Take(20)) msg.AppendLine("  " + f);
            if (freed.Count > 20) msg.AppendLine("  …");
        }
        if (updates.Count > 0) msg.AppendLine().Append("There is no undo for the project changes; reopen the saved file to go back.");
        if (!Dialogs.Confirm(this, "Apply", msg.ToString().TrimEnd())) return;

        // The library file first: if it can't be written, nothing has changed anywhere.
        if (saves.Count > 0)
        {
            var lib = FileService.LoadLibrary(_libraryPath);
            if (lib.Value == null)
            {
                Dialogs.Error(this, "Save to library", "The library file couldn't be read, so nothing was changed.\n\n" +
                                                       string.Join("\n", lib.Problems.Select(p => p.Message)));
                return;
            }
            LibraryUpdateService.SaveToLibrary(lib.Value, saves);
            try { FileService.SaveLibrary(lib.Value, _libraryPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Dialogs.Error(this, "Save to library", $"The library file couldn't be written ({ex.Message}). Nothing was changed.");
                return;
            }
        }

        var r = _service.Apply(updates);
        Result = new LibraryUpdateOutcome(r.Updated, saves.Count, r.Freed);
        DialogResult = true;
    }
}

/// <summary>The local library as loaded, plus where it lives (so the window can write it).</summary>
public record DefinitionSetSource(LibraryFile Library, string Path);
