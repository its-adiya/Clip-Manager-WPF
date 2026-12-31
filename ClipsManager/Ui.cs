using Microsoft.Win32;
using System.Diagnostics;
using System.Windows.Automation;
using System.Windows.Data;

namespace VideoTrayApp;

internal interface IPresetView { void ApplyPreset(ActionPreset preset); }

internal static class Ui
{
    internal static string Duration(TimeSpan value) => $"{(long)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}";
    internal static string FormatSize(long bytes) => bytes >= 1_000_000_000 ? $"{bytes / 1_000_000_000d:0.00} GB" : $"{bytes / 1_000_000d:0.00} MB";
    internal static void Open(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) throw new IOException("This path is unavailable. " + path);
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }
    internal static void Copy(string text) { if (text.Length > 0) Clipboard.SetText(text); }
    internal static Button Button(string text, Action click, bool primary = false)
    {
        var button = new Button { Content = text, Margin = new(0, 0, 8, 4) };
        if (primary) button.SetResourceReference(FrameworkElement.StyleProperty, "Primary");
        button.Click += (_, _) => { try { click(); } catch (Exception e) { Error(e.Message); } };
        return button;
    }
    internal static TextBlock Text(string text, double size = 14, string brush = "Text", bool bold = false)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return block;
    }
    internal static TextBox Input(string value = "", double width = double.NaN) => new() { Text = value, Width = width };
    internal static StackPanel Stack(params UIElement[] children) => Fill(new StackPanel(), children);
    internal static WrapPanel Row(params UIElement[] children) => Fill(new WrapPanel(), children);
    private static T Fill<T>(T panel, UIElement[] children) where T : Panel
    { foreach (var child in children) panel.Children.Add(child); return panel; }
    internal static Border Card(UIElement child)
    {
        var border = new Border { Child = child, Padding = new(18), Margin = new(0, 0, 0, 12), BorderThickness = new(1), CornerRadius = new(12) };
        border.SetResourceReference(Border.BackgroundProperty, "Surface");
        border.SetResourceReference(Border.BorderBrushProperty, "Line");
        return border;
    }
    internal static FrameworkElement Field(string label, FrameworkElement control)
    {
        var caption = Text(label, 13, "Muted", true);
        caption.Margin = new(0, 0, 0, 5);
        AutomationProperties.SetName(control, label);
        var stack = Stack(caption, control);
        stack.Margin = new(0, 0, 10, 10);
        return stack;
    }
    internal static FrameworkElement PathField(string label, TextBox box, bool file = false)
    {
        var browse = Button("Browse…", () =>
        {
            var result = file ? BrowseFile() : BrowseFolder(box.Text);
            if (result != null) box.Text = result;
        });
        var dock = new DockPanel();
        browse.Margin = new(7, 0, 0, 0);
        DockPanel.SetDock(browse, Dock.Right);
        dock.Children.Add(browse);
        if (!file)
        {
            var recent = Button("⌄", () => { });
            recent.Margin = new(6, 0, 0, 0);
            recent.ToolTip = "Recent folders";
            AutomationProperties.SetName(recent, "Recent folders");
            recent.Click += (_, _) =>
            {
                var menu = new ContextMenu { PlacementTarget = recent, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
                if (Application.Current.MainWindow is MainWindow host)
                    foreach (var path in host.Preferences.RecentPaths.Prepend(host.WorkingFolder).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        var item = new MenuItem { Header = path.Replace("_", "__") };
                        item.Click += (_, _) => box.Text = path;
                        menu.Items.Add(item);
                    }
                if (!menu.HasItems) menu.Items.Add(new MenuItem { Header = "No recent folders", IsEnabled = false });
                menu.IsOpen = true;
            };
            DockPanel.SetDock(recent, Dock.Right);
            dock.Children.Add(recent);
        }
        dock.Children.Add(box);
        AutomationProperties.SetName(box, label);
        box.AllowDrop = true;
        box.PreviewDragOver += (_, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effects = DragDropEffects.Copy; e.Handled = true; } };
        box.PreviewDrop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths)
            {
                if (file ? VideoFiles.IsMp4(paths[0]) : Directory.Exists(paths[0])) box.Text = paths[0];
                e.Handled = true;
            }
        };
        var result = Field(label, dock);
        result.Margin = new(0, 0, 0, 12);
        return result;
    }
    internal static string? BrowseFolder(string initial = "")
    {
        var dialog = new OpenFolderDialog();
        if (Directory.Exists(initial)) dialog.InitialDirectory = initial;
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }
    internal static string? BrowseFile()
    {
        var dialog = new OpenFileDialog { Filter = "MP4 video|*.mp4", CheckFileExists = true };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
    internal static CheckBox Check(string label, bool value = false) => new()
    { Content = label, IsChecked = value, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 6, 14, 8) };
    internal static DataGrid Table() => new()
    {
        AutoGenerateColumns = false,
        CanUserAddRows = false,
        CanUserDeleteRows = false,
        IsReadOnly = true,
        SelectionMode = DataGridSelectionMode.Single,
        SelectionUnit = DataGridSelectionUnit.FullRow,
        HeadersVisibility = DataGridHeadersVisibility.Column,
        EnableRowVirtualization = true,
        EnableColumnVirtualization = true,
        CanUserResizeRows = false,
        GridLinesVisibility = DataGridGridLinesVisibility.Horizontal
    };
    internal static DataGridTextColumn Column(string header, string path, double width = 0) => new()
    {
        Header = header,
        Binding = new Binding(path) { Mode = BindingMode.OneWay },
        SortMemberPath = path,
        Width = width > 0 ? new(width) : new(1, DataGridLengthUnitType.Star),
        MinWidth = 50
    };
    internal static ScrollViewer Scroll(UIElement child) => new()
    { Content = child, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    internal static Grid Split(UIElement top, UIElement fill)
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(fill, 1); grid.Children.Add(top); grid.Children.Add(fill);
        return grid;
    }
    internal static Window Dialog(string title, double width, double height)
    {
        var owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive);
        var window = new Window
        {
            Owner = owner,
            Title = title,
            Width = Math.Min(width, SystemParameters.WorkArea.Width),
            Height = Math.Min(height, SystemParameters.WorkArea.Height),
            WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            ShowInTaskbar = owner is null,
            MinHeight = 200,
            MinWidth = 360
        };
        window.SetResourceReference(Control.BackgroundProperty, "Canvas");
        window.SetResourceReference(Control.ForegroundProperty, "Text");
        return window;
    }
    internal static bool Confirm(string title, string details, string accept = "Continue")
    {
        var dialog = Dialog(title, 820, 570);
        var body = Input(details);
        body.IsReadOnly = true; body.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; body.TextWrapping = TextWrapping.Wrap;
        body.VerticalContentAlignment = VerticalAlignment.Top; body.Margin = new(0, 14, 0, 16); body.Padding = new(14);
        var cancel = Button("Cancel", () => dialog.DialogResult = false);
        cancel.IsCancel = true;
        var actions = Row(cancel, Button(accept, () => dialog.DialogResult = true, true));
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        var content = new DockPanel { Margin = new(22) };
        DockPanel.SetDock(actions, Dock.Bottom); content.Children.Add(actions);
        content.Children.Add(Split(Text(title, 21, bold: true), body));
        dialog.Content = content;
        dialog.Loaded += (_, _) => cancel.Focus();
        return dialog.ShowDialog() == true;
    }
    internal static string? Prompt(string title, string label, string value = "")
    {
        var dialog = Dialog(title, 490, 230);
        dialog.SizeToContent = SizeToContent.Height;
        var box = Input(value);
        var ok = Button("Save", () => dialog.DialogResult = true, true);
        ok.IsDefault = true;
        var cancel = Button("Cancel", () => dialog.DialogResult = false); cancel.IsCancel = true;
        dialog.Content = new Border { Padding = new(22), Child = Stack(Field(label, box), Row(ok, cancel)) };
        dialog.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return dialog.ShowDialog() == true ? box.Text.Trim() : null;
    }
    internal static void Error(string message) => MessageBox.Show(message, "Clips Manager", MessageBoxButton.OK, MessageBoxImage.Warning);
}
