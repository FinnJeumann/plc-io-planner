using System.Windows;
using System.Windows.Media;
using PlcIoPlanner.Models;

namespace PlcIoPlanner.Views;

/// <summary>
/// One line in the PLC Hardware tree (a cabinet, hardware part, channel, supply bus or bus load).
/// The tree is rebuilt from the project after every change, so these are throw-away display objects.
/// Tag is the model object the line represents; selecting the line shows that object's details.
/// </summary>
public class HwItem : ModelBase
{
    public string Key { get; init; } = "";
    public string Text { get; init; } = "";
    public string Detail { get; init; } = "";
    public FontWeight Weight { get; init; } = FontWeights.Normal;
    public Brush Color { get; init; } = Brushes.Black;
    public object? Tag { get; init; }
    /// <summary>For channel lines: the device using it, so double-click can jump to it.</summary>
    public string? DeviceId { get; init; }
    public List<HwItem> Children { get; } = [];

    /// <summary>Called when the user expands/collapses, so the state survives the next rebuild.</summary>
    public Action<string, bool>? ExpandedChanged { get; init; }

    private bool _isExpanded;
    public bool IsExpanded
    {
        get => _isExpanded;
        set { if (Set(ref _isExpanded, value)) ExpandedChanged?.Invoke(Key, value); }
    }

    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    public IEnumerable<HwItem> SelfAndDescendants() => Children.SelectMany(c => c.SelfAndDescendants()).Prepend(this);
}
