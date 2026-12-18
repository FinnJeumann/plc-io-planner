using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PlcIoPlanner.Services;

namespace PlcIoPlanner.Views;

/// <summary>
/// Review window for a library sync (or an import from a file): local and remote side by side,
/// one row per item, coloured by where the change came from, with an action chosen per row.
/// All the rules live in LibrarySyncSession / LibrarySyncService; this only shows and collects choices.
/// </summary>
public partial class LibrarySyncWindow : Window
{
    private readonly LibrarySyncSession _s;

    /// <summary>True if anything was written, so the caller should reload the local library.</summary>
    public bool Applied { get; private set; }

    public LibrarySyncWindow(LibrarySyncSession session)
    {
        InitializeComponent();
        _s = session;
        if (_s.RemoteWritable)
        {
            HeaderText.Text = $"Local:  {_s.LocalPath}\nRemote: {_s.RemotePath}\n" +
                              "Blue = changed on the remote, green = changed locally, red = changed on both sides. " +
                              "Choose an action per row, then Apply. Rows left on Ignore come back next time.";
        }
        else
        {
            Title = "Import from library file";
            HeaderText.Text = $"Local:  {_s.LocalPath}\nImport from: {_s.RemotePath}  (this file is not changed)\n" +
                              "Choose what to copy into your local library, then Apply.";
            TakeLocalButton.Visibility = Visibility.Collapsed;
        }
        Bind();
    }

    private void Bind()
    {
        foreach (var item in _s.Items)
        {
            item.PropertyChanged -= Item_PropertyChanged;
            item.PropertyChanged += Item_PropertyChanged;
        }
        ItemsGrid.ItemsSource = _s.Items.Where(i => ShowSameBox.IsChecked == true || i.IsDifferent).ToList();
        if (ItemsGrid.Items.Count > 0) ItemsGrid.SelectedIndex = 0;
        UpdateSummary();
    }

    private List<SyncItem> Selected => ItemsGrid.SelectedItems.Cast<SyncItem>().ToList();

    private void Item_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not SyncItem item || e.PropertyName != nameof(SyncItem.Action)) return;
        // Choosing "Merge…" in a row's dropdown opens the merge window (after the dropdown has closed).
        if (item.Action == SyncAction.Merge && item.Merged == null)
            Dispatcher.BeginInvoke(() => OpenMerge(item));
        UpdateSummary();
    }

    private void OpenMerge(SyncItem item)
    {
        var w = new MergeWindow(item) { Owner = this };
        if (w.ShowDialog() == true && w.Result != null)
        {
            item.Merged = w.Result;
            item.Action = SyncAction.Merge;
        }
        else if (item.Merged == null)
        {
            item.Action = SyncAction.Ignore;
        }
        ShowDetails();
        UpdateSummary();
    }

    private void SetAction(SyncAction action)
    {
        foreach (var item in Selected.Where(i => i.Options.Any(o => o.Action == action)))
            item.Action = action;
    }

    private void TakeRemote_Click(object sender, RoutedEventArgs e) => SetAction(SyncAction.TakeRemote);
    private void TakeLocal_Click(object sender, RoutedEventArgs e) => SetAction(SyncAction.TakeLocal);
    private void Ignore_Click(object sender, RoutedEventArgs e) => SetAction(SyncAction.Ignore);

    private void Suggested_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in Selected)
        {
            item.Merged = null;
            item.Action = LibrarySyncService.DefaultAction(item.State, _s.RemoteWritable);
        }
    }

    private void Merge_Click(object sender, RoutedEventArgs e)
    {
        var item = Selected.FirstOrDefault();
        if (item == null || item.Local == null || item.Remote == null)
        {
            Dialogs.Info(this, "Merge", "Select one item that exists on both sides to merge it.");
            return;
        }
        item.Merged = null; // start the merge fresh
        OpenMerge(item);
    }

    private void ItemsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Selected is [{ Local: not null, Remote: not null, IsDifferent: true } item])
        {
            item.Merged = null;
            OpenMerge(item);
        }
    }

    private void ShowSame_Changed(object sender, RoutedEventArgs e) => Bind();

    private void ItemsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowDetails();

    private void ShowDetails()
    {
        var item = Selected.Count == 1 ? Selected[0] : null;
        DetailsGrid.ItemsSource = item == null ? null : LibrarySyncService.MergeRows(item);
        DetailsBox.Header = item == null ? "Differences in the selected item"
            : $"{item.KindText} '{item.Id}': {item.StateText}" + (item.Action == SyncAction.Merge && item.Merged != null ? "   (merged version prepared)" : "");
    }

    private void UpdateSummary()
    {
        var diffs = _s.Items.Where(i => i.IsDifferent).ToList();
        int Count(SyncAction a) => diffs.Count(i => i.Action == a);
        SummaryText.Text = diffs.Count == 0
            ? "Local and remote libraries are identical."
            : $"{diffs.Count} difference(s):  {Count(SyncAction.TakeRemote)} to local,  " +
              (_s.RemoteWritable ? $"{Count(SyncAction.TakeLocal)} to remote,  " : "") +
              $"{Count(SyncAction.Merge)} merged,  {Count(SyncAction.Ignore)} ignored";
        ApplyButton.IsEnabled = diffs.Any(i => i.Action != SyncAction.Ignore);
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        var chosen = _s.Items.Where(i => i.IsDifferent && i.Action != SyncAction.Ignore).ToList();
        var deletes = chosen.Count(i =>
            (i.Action == SyncAction.TakeRemote && i.Remote == null) || (i.Action == SyncAction.TakeLocal && i.Local == null));
        var msg = $"Apply {chosen.Count} change(s)?" +
                  (deletes > 0 ? $"\n\n{deletes} of them DELETE an item." : "") +
                  (_s.RemoteWritable && chosen.Any(i => i.Action is SyncAction.TakeLocal or SyncAction.Merge)
                      ? "\n\nThe shared remote library will be written (a .bak copy of it is kept)." : "");
        if (!Dialogs.Confirm(this, "Apply library changes", msg)) return;

        SyncApplyResult result;
        Cursor = Cursors.Wait;
        try { result = _s.Apply(); }
        finally { Cursor = null; }

        switch (result.Status)
        {
            case SyncApplyStatus.Ok:
                Applied = true;
                Bind();
                Dialogs.Info(this, "Library sync", result.Message);
                break;
            case SyncApplyStatus.RemoteChangedDuringReview:
                ShowSameBox.IsChecked = false;
                Bind();
                Dialogs.Error(this, "Remote library changed", result.Message + "\n\n" +
                    string.Join("\n", result.ChangedItems.Select(i => $"  • {i.KindText} '{i.Id}': {i.StateText}")));
                break;
            default:
                Bind();
                Dialogs.Error(this, "Library sync", result.Message);
                break;
        }
    }

    private void Recheck_Click(object sender, RoutedEventArgs e)
    {
        Cursor = Cursors.Wait;
        SyncOpenResult r;
        try { r = _s.Reload(); }
        finally { Cursor = null; }
        if (r.Status != SyncOpenStatus.Ok) Dialogs.Error(this, "Re-check failed", r.Message);
        Bind();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
