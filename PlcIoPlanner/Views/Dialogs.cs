using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace PlcIoPlanner.Views;

/// <summary>
/// Small reusable dialogs, built in code so there is no XAML to keep in sync.
///   Dialogs.AskText(...)  - one text box.
///   Dialogs.Pick(...)     - a filterable list; returns the chosen item.
/// </summary>
public static class Dialogs
{
    public static string? AskText(Window owner, string title, string prompt, string initial = "")
    {
        var box = new TextBox { Text = initial, Margin = new Thickness(0, 6, 0, 10), MinWidth = 320 };
        var (win, ok) = MakeWindow(owner, title, new StackPanel
        {
            Children = { new TextBlock { Text = prompt }, box },
        });
        win.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return win.ShowDialog() == true && ok() ? box.Text.Trim() : null;
    }

    /// <summary>
    /// Shows a list to choose from. Typing in the filter box narrows the list.
    /// display: how each item is shown. Returns null if cancelled.
    /// </summary>
    public static T? Pick<T>(Window owner, string title, string prompt, IEnumerable<T> items, Func<T, string> display) where T : class
    {
        var all = items.Select(i => new PickItem<T>(i, display(i))).ToList();
        var filter = new TextBox { Margin = new Thickness(0, 6, 0, 6) };
        var list = new ListBox { Height = 360, MinWidth = 560, ItemsSource = all, DisplayMemberPath = nameof(PickItem<T>.Text) };
        if (all.Count > 0) list.SelectedIndex = 0;

        filter.TextChanged += (_, _) =>
        {
            var words = filter.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            list.ItemsSource = all.Where(p => words.All(w => p.Text.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
            if (list.Items.Count > 0) list.SelectedIndex = 0;
        };
        filter.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Down && list.Items.Count > 0) { list.Focus(); e.Handled = true; }
        };

        var (win, _) = MakeWindow(owner, title, new StackPanel
        {
            Children = { new TextBlock { Text = prompt }, new TextBlock { Text = "Filter:", Margin = new Thickness(0, 6, 0, 0) }, filter, list },
        });
        list.MouseDoubleClick += (_, _) => { if (list.SelectedItem != null) win.DialogResult = true; };
        win.Loaded += (_, _) => filter.Focus();

        return win.ShowDialog() == true ? (list.SelectedItem as PickItem<T>)?.Item : null;
    }

    private record PickItem<T>(T Item, string Text);

    /// <summary>Several labelled text fields. Returns the values (trimmed) in order, or null if cancelled.</summary>
    public static string[]? AskFields(Window owner, string title, string[] labels, string[] initial)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
        var boxes = new List<TextBox>();
        for (var i = 0; i < labels.Length; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = labels[i], VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 10, 3) };
            var box = new TextBox { Text = i < initial.Length ? initial[i] : "", Margin = new Thickness(0, 3, 0, 3) };
            Grid.SetRow(label, i); Grid.SetRow(box, i); Grid.SetColumn(box, 1);
            grid.Children.Add(label); grid.Children.Add(box);
            boxes.Add(box);
        }
        var (win, _) = MakeWindow(owner, title, new StackPanel { Children = { grid } });
        win.Loaded += (_, _) => (boxes.FirstOrDefault(b => b.Text == "") ?? boxes[0]).Focus();
        return win.ShowDialog() == true ? boxes.Select(b => b.Text.Trim()).ToArray() : null;
    }

    /// <summary>
    /// Find/replace for names, with a live "old → new" list. <paramref name="preview"/> turns a map into the lines shown.
    /// Returns the map (possibly empty), or null if cancelled.
    /// </summary>
    public static Services.NameMap? AskNameMap(Window owner, string title, string prompt, Func<Services.NameMap, IEnumerable<string>> preview)
    {
        var find = new TextBox { Width = 180, Margin = new Thickness(0, 0, 12, 0) };
        var replace = new TextBox { Width = 180 };
        var list = new ListBox { Height = 300, MinWidth = 520, Margin = new Thickness(0, 8, 0, 0) };
        void Update() => list.ItemsSource = preview(new Services.NameMap(find.Text, replace.Text)).ToList();
        find.TextChanged += (_, _) => Update();
        replace.TextChanged += (_, _) => Update();
        Update();

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        row.Children.Add(new TextBlock { Text = "Find:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        row.Children.Add(find);
        row.Children.Add(new TextBlock { Text = "Replace with:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        row.Children.Add(replace);

        var (win, _) = MakeWindow(owner, title, new StackPanel
        {
            Children = { new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap, MaxWidth = 560 }, row, list },
        });
        win.Loaded += (_, _) => find.Focus();
        return win.ShowDialog() == true ? new Services.NameMap(find.Text, replace.Text) : null;
    }

    public record ChannelSpec(int Count, string Type, int FirstLabel, string Voltage, string SignalRange, bool Shared);

    /// <summary>The library editor's "Add channels…": N numbered channels of one type.</summary>
    public static ChannelSpec? AskChannels(Window owner, int nextLabel)
    {
        var count = new TextBox { Text = "8", Width = 60 };
        var type = new ComboBox { ItemsSource = Models.InterfaceTypes.All, SelectedItem = Models.InterfaceTypes.DigitalInput, Width = 200 };
        var first = new TextBox { Text = nextLabel.ToString(), Width = 60 };
        var voltage = new ComboBox { IsEditable = true, Text = "24V", Width = 100, ItemsSource = Models.AttributeKeys.Suggestions(Models.AttributeKeys.Voltage) };
        var range = new ComboBox { IsEditable = true, Text = "", Width = 100, ItemsSource = Models.AttributeKeys.Suggestions(Models.AttributeKeys.SignalRange) };
        var shared = new CheckBox { Content = "Shared (can take many connections)" };

        var grid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        (string, FrameworkElement)[] rows =
        [
            ("How many", count), ("Type", type), ("First label", first), ("Voltage", voltage), ("Signal range (analog)", range), ("", shared),
        ];
        for (var i = 0; i < rows.Length; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = rows[i].Item1, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 10, 3) };
            var ctl = rows[i].Item2;
            ctl.Margin = new Thickness(0, 3, 0, 3);
            ctl.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetRow(label, i); Grid.SetRow(ctl, i); Grid.SetColumn(ctl, 1);
            grid.Children.Add(label); grid.Children.Add(ctl);
        }
        var (win, _) = MakeWindow(owner, "Add channels", new StackPanel
        {
            Children =
            {
                new TextBlock { Text = "Adds numbered channels, e.g. 16 × DigitalInput 24V labelled 1-16.", Margin = new Thickness(0, 0, 0, 8) },
                grid,
            },
        });
        win.Loaded += (_, _) => { count.Focus(); count.SelectAll(); };
        if (win.ShowDialog() == true)
        {
            if (int.TryParse(count.Text, out var n) && n is > 0 and <= 256 && int.TryParse(first.Text, out var f) && type.SelectedItem is string t)
                return new ChannelSpec(n, t, f, voltage.Text.Trim(), range.Text.Trim(), shared.IsChecked == true);
            Error(owner, "Add channels", "'How many' must be 1-256 and 'First label' a whole number.");
            return null;
        }
        return null;
    }

    /// <summary>
    /// A file path with Browse… and Clear buttons. Returns the path ("" if cleared), or null if cancelled.
    /// </summary>
    public static string? AskPath(Window owner, string title, string prompt, string initial, string filter)
    {
        var box = new TextBox { Text = initial, MinWidth = 520, Margin = new Thickness(0, 0, 6, 0) };
        var browse = new Button { Content = "Browse…", Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 6, 0) };
        var clear = new Button { Content = "Clear", Padding = new Thickness(8, 2, 8, 2) };
        browse.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = filter, CheckFileExists = false, Title = title };
            try
            {
                var dir = System.IO.Path.GetDirectoryName(box.Text);
                if (!string.IsNullOrEmpty(dir) && System.IO.Directory.Exists(dir)) dlg.InitialDirectory = dir;
            }
            catch (ArgumentException) { }
            if (dlg.ShowDialog(owner) == true) box.Text = dlg.FileName;
        };
        clear.Click += (_, _) => box.Text = "";

        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 10) };
        DockPanel.SetDock(clear, Dock.Right);
        DockPanel.SetDock(browse, Dock.Right);
        row.Children.Add(clear);
        row.Children.Add(browse);
        row.Children.Add(box);

        var (win, _) = MakeWindow(owner, title, new StackPanel
        {
            Children = { new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap, MaxWidth = 700 }, row },
        });
        win.Loaded += (_, _) => box.Focus();
        return win.ShowDialog() == true ? box.Text.Trim().Trim('"') : null;
    }

    public static bool Confirm(Window owner, string title, string message) =>
        MessageBox.Show(owner, message, title, MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;

    public static void Info(Window owner, string title, string message) =>
        MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Information);

    public static void Error(Window owner, string title, string message) =>
        MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Warning);

    private static (Window win, Func<bool> ok) MakeWindow(Window owner, string title, Panel content)
    {
        var okButton = new Button { Content = "OK", Width = 80, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancelButton = new Button { Content = "Cancel", Width = 80, IsCancel = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(okButton);
        buttons.Children.Add(cancelButton);
        content.Children.Add(buttons);

        var win = new Window
        {
            Title = title, Owner = owner, Content = new Border { Padding = new Thickness(12), Child = content },
            SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
        };
        okButton.Click += (_, _) => win.DialogResult = true;
        return (win, () => true);
    }
}
