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
