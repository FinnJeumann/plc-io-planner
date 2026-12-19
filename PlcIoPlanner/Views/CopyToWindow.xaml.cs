using System.ComponentModel;
using System.Windows;
using PlcIoPlanner.Models;
using PlcIoPlanner.Services;

namespace PlcIoPlanner.Views;

/// <summary>One group that could be updated, in the top list of the Copy-to window.</summary>
public class CopyTargetRow : ModelBase
{
    public required Node Group { get; init; }
    public required string Path { get; init; }
    public bool Related { get; init; }
    public string RelatedText => Related ? "copy of the same original" : "";

    private bool _selected;
    public bool Selected { get => _selected; set => Set(ref _selected, value); }
    private string _find = "";
    public string Find { get => _find; set => Set(ref _find, value ?? ""); }
    private string _replace = "";
    public string Replace { get => _replace; set => Set(ref _replace, value ?? ""); }

    public NameMap Map => new(Find, Replace);
}

/// <summary>
/// "Copy to…": choose target groups, see every change (two-sided, like the library review window), untick what
/// shouldn't happen, Apply. All the rules are in CopyService; this window only shows the plan and collects ticks.
/// </summary>
public partial class CopyToWindow : Window
{
    private readonly CopyService _copy;
    private readonly Node _source;
    private readonly List<CopyTargetRow> _targets;
    private List<CopyChange> _changes = [];

    public CopyResult? Result { get; private set; }

    private CopyToWindow(CopyService copy, ProjectService ps, Node source)
    {
        InitializeComponent();
        _copy = copy;
        _source = source;
        HeaderText.Text = $"Copy '{ps.PathText(source)}' to other groups";

        _targets = ps.AllNodes()
            .Where(n => CopyService.WhyCantCopyTo(source, n) == null)
            .Select(n =>
            {
                var related = CopyService.IsRelated(source, n);
                var map = NameMap.Suggest(source.Name, n.Name);
                return new CopyTargetRow { Group = n, Path = ps.PathText(n), Related = related, Selected = related, Find = map.Find, Replace = map.Replace };
            })
            .OrderByDescending(r => r.Related)
            .ToList();
        foreach (var t in _targets) t.PropertyChanged += Target_PropertyChanged;
        TargetsGrid.ItemsSource = _targets;
        Recalculate();
    }

    /// <summary>Shows the window. Returns what was done, or null if cancelled / nothing to copy to.</summary>
    public static CopyResult? Show(Window owner, CopyService copy, ProjectService ps, Node source)
    {
        var win = new CopyToWindow(copy, ps, source) { Owner = owner };
        if (win._targets.Count == 0)
        {
            Dialogs.Info(owner, "Copy to", "There are no other groups to copy to. Use Duplicate to make a copy first.");
            return null;
        }
        win.ShowDialog();
        return win.Result;
    }

    private IReadOnlyList<(Node Target, NameMap Map)> SelectedTargets() =>
        _targets.Where(t => t.Selected).Select(t => (t.Group, t.Map)).ToList();

    private void Target_PropertyChanged(object? sender, PropertyChangedEventArgs e) => Recalculate();

    /// <summary>Rebuilds the change list, keeping the user's ticks on rows that are still there.</summary>
    private void Recalculate()
    {
        var ticks = _changes.ToDictionary(c => c.Key, c => c.Apply);
        var targets = SelectedTargets();
        var why = CopyService.WhyCantCopyTo(_source, targets.Select(t => t.Target).ToList());
        if (why != null)
        {
            _changes = [];
            ChangesGrid.ItemsSource = null;
            SummaryText.Text = $"Can't update these together: {why}";
            ApplyButton.IsEnabled = false;
            return;
        }

        _changes = _copy.Plan(_source, targets);
        foreach (var c in _changes)
            if (ticks.TryGetValue(c.Key, out var apply)) c.Apply = apply;
        ChangesGrid.ItemsSource = _changes;
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        var ticked = _changes.Where(c => c.Apply).ToList();
        if (SelectedTargets().Count == 0) SummaryText.Text = "Tick at least one group to update.";
        else if (_changes.Count == 0) SummaryText.Text = "The selected groups already match the source.";
        else SummaryText.Text = $"{ticked.Count} of {_changes.Count} change(s) ticked: " +
                                $"{ticked.Count(c => c.Category == "Add")} add, {ticked.Count(c => c.Category == "Change")} change/move, " +
                                $"{ticked.Count(c => c.Kind is CopyChangeKind.DeletedInSource or CopyChangeKind.OnlyInTarget)} remove.";
        ApplyButton.IsEnabled = ticked.Count > 0;
    }

    private void ChangeTick_Click(object sender, RoutedEventArgs e) => UpdateSummary();

    private void UntickAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var c in _changes) c.Apply = false;
        UpdateSummary();
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        ApplyButton.Focus();   // commits a Find/Replace edit still in progress (recalculates)
        var ticked = _changes.Where(c => c.Apply).ToList();
        if (ticked.Count == 0) return;
        var removes = ticked.Count(c => c.Kind is CopyChangeKind.DeletedInSource or CopyChangeKind.OnlyInTarget);
        var msg = $"Apply {ticked.Count} change(s) to {ticked.Select(c => c.TargetRoot).Distinct().Count()} group(s)?";
        if (removes > 0) msg += $"\n\n{removes} item(s) will be removed and their channels freed.";
        msg += "\n\nThere is no undo; reopen the saved file to go back.";
        if (!Dialogs.Confirm(this, "Copy to", msg)) return;

        Result = _copy.Apply(_source, SelectedTargets(), _changes);
        DialogResult = true;
    }
}
