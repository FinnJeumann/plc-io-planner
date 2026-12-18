using System.ComponentModel;
using System.Windows;
using PlcIoPlanner.Services;

namespace PlcIoPlanner.Views;

/// <summary>
/// Builds a merged version of one library item from its local and remote versions, field by field
/// (each connection/channel counts as one field). Fields changed on one side only are pre-decided;
/// fields changed on both sides start undecided (red) and must be chosen.
/// </summary>
public partial class MergeWindow : Window
{
    private readonly SyncItem _item;
    private readonly List<MergeRow> _rows;

    public MergeChoice[] ChoiceOptions { get; } = [MergeChoice.Local, MergeChoice.Remote];

    /// <summary>The merged definition, when the user pressed OK.</summary>
    public object? Result { get; private set; }

    public MergeWindow(SyncItem item)
    {
        InitializeComponent();
        DataContext = this;
        _item = item;
        _rows = LibrarySyncService.MergeRows(item);
        foreach (var r in _rows) r.PropertyChanged += Row_PropertyChanged;

        Title = $"Merge {item.KindText.ToLower()} '{item.Id}'";
        HeaderText.Text = $"{item.LocalName}  —  {item.StateText}\n" +
                          "Choose which version of each field to keep. Fields changed on one side only are already chosen; " +
                          "red rows were changed on both sides and need a decision. The merged version goes to both libraries when you Apply.";
        ShowSameBox.IsChecked = false;
        Fill();
    }

    private void Fill()
    {
        RowsGrid.ItemsSource = _rows.Where(r => ShowSameBox.IsChecked == true || r.IsDifferent).ToList();
        UpdateStatus();
    }

    private void Row_PropertyChanged(object? sender, PropertyChangedEventArgs e) => UpdateStatus();

    private void UpdateStatus()
    {
        var open = _rows.Count(r => r.Choice == MergeChoice.Undecided);
        StatusText.Text = open == 0 ? "All differences decided." : $"{open} field(s) still to decide.";
        OkButton.IsEnabled = open == 0;
    }

    private void SetUndecided(MergeChoice choice)
    {
        foreach (var r in _rows.Where(r => r.Choice == MergeChoice.Undecided)) r.Choice = choice;
    }

    private void AllLocal_Click(object sender, RoutedEventArgs e) => SetUndecided(MergeChoice.Local);
    private void AllRemote_Click(object sender, RoutedEventArgs e) => SetUndecided(MergeChoice.Remote);
    private void ShowSame_Changed(object sender, RoutedEventArgs e) => Fill();

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        Result = LibrarySyncService.BuildMerged(_item, _rows);
        DialogResult = true;
    }
}
