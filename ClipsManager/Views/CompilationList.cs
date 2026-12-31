using System.ComponentModel;
using System.Windows.Automation;
using System.Windows.Data;

namespace VideoTrayApp;

internal sealed class CompilationItem(string path, long size) : INotifyPropertyChanged
{
    public string Path { get; } = path;
    public string Name => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    public long Bytes { get; } = size;
    public string Size => Bytes >= 1_000_000_000 ? $"{Bytes / 1e9:N2} GB"
        : Bytes >= 1_000_000 ? $"{Bytes / 1e6:N1} MB" : $"{Bytes:N0} B";
    public TimeSpan? Runtime { get; init; }
    public string Duration => Runtime is { } time ? CompilationCatalog.FormatDuration(time) : "Unreadable";
    public string Usage { get; init; } = "";
    public string Compilation { get; init; } = "";
    public DateTime? Published { get; init; }
    public bool CanSelect { get; init; }
    public string Details { get; init; } = "";
    internal RenameFile? File { get; init; }

    private bool selected;
    public bool Selected
    {
        get => selected;
        set
        {
            if (!CanSelect || selected == value) return;
            selected = value;
            PropertyChanged?.Invoke(this, new(nameof(Selected)));
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

// Keep checkmarks on the items, independent of the cursor and the filtered table.
internal sealed class CompilationList : UserControl
{
    internal enum Mode { Watched, Contents, Saved, Recency }
    private readonly DataGrid table = Ui.Table();
    private readonly TextBox filter = Ui.Input("", 180);
    private readonly TextBlock count = Ui.Text("", 13, "Muted");
    private readonly TextBlock caption = Ui.Text("", 13, "Muted");
    private readonly CheckBox flagged = Ui.Check("Recent or scheduled only", true);
    private readonly bool selectable;
    private CompilationItem[] rows = [];
    private bool bulkSelecting;
    private int selectedCount;
    internal IEnumerable<CompilationItem> Selection => rows.Where(r => r.Selected);
    internal event Action<int>? CheckChanged;

    internal CompilationList(Mode mode, params UIElement[] actions)
    {
        selectable = mode is Mode.Watched or Mode.Recency;
        AutomationProperties.SetName(table, mode switch
        {
            Mode.Watched => "Watched source clips",
            Mode.Contents => "Compilation contents",
            Mode.Saved => "Saved clip list",
            _ => "Clip recency results"
        });
        AutomationProperties.SetName(filter, "Filter clips by filename, path, compilation or status");
        if (selectable) table.Columns.Add(new SelectionColumn());
        if (mode == Mode.Recency) table.Columns.Add(Ui.Column("Status", "Usage", 114));
        var name = Ui.Column("Clip", "Name");
        name.MinWidth = 145;
        table.Columns.Add(name);
        if (mode == Mode.Recency)
        {
            table.Columns.Add(Ui.Column("Last compilation", "Compilation", 162));
            var published = Ui.Column("Published", "Published", 146);
            published.Binding = new Binding("Published") { StringFormat = "yyyy-MM-dd HH:mm" };
            table.Columns.Add(published);
        }
        if (mode is Mode.Watched or Mode.Contents)
        {
            var duration = Ui.Column("Duration", "Duration", 138);
            duration.SortMemberPath = "Runtime";
            table.Columns.Add(duration);
        }
        var size = Ui.Column("Size", "Size", 99);
        size.SortMemberPath = "Bytes";
        table.Columns.Add(size);
        if (mode is Mode.Saved or Mode.Recency) table.Columns.Add(Ui.Column("Folder", "Folder", 230));

        foreach (var column in table.Columns)
            if (column.Width.IsAbsolute) column.MinWidth = column.Width.Value;
        var filters = Ui.Row(Ui.Text("Filter  ", 13, "Muted"), filter, count);
        count.Margin = new(12, 0, 8, 0);
        filter.Margin = new(0, 0, 0, 4);
        filter.TextChanged += (_, _) => RefreshFilter();
        if (mode == Mode.Recency)
        {
            filters.Children.Add(flagged);
            flagged.Checked += (_, _) => RefreshFilter();
            flagged.Unchecked += (_, _) => RefreshFilter();
        }

        var tools = Ui.Row();
        if (selectable)
        {
            tools.Children.Add(Ui.Button("Select all visible", () => SetSelection(true)));
            tools.Children.Add(Ui.Button("Clear selection", ClearSelection));
            table.PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Space || table.SelectedItem is not CompilationItem row) return;
                row.Selected = !row.Selected;
                e.Handled = true;
            };
        }
        foreach (var action in actions) tools.Children.Add(action);

        var fileTools = Ui.Row(Ui.Button("Open clip", () => WithClip(OpenClip)),
            Ui.Button("Open folder", () => WithClip(c => Ui.Open(c.Folder))),
            Ui.Button("Copy path", () => WithClip(c => Ui.Copy(c.Path))),
            Ui.Button("Details", () => WithClip(c =>
                MessageBox.Show(Window.GetWindow(this), $"{c.Path}\n\n{c.Bytes:N0} bytes\n{c.Details}",
                    "Clip details", MessageBoxButton.OK, MessageBoxImage.Information))));
        fileTools.Margin = new(0, 8, 0, 0);
        fileTools.IsEnabled = false;
        caption.TextTrimming = TextTrimming.CharacterEllipsis;
        caption.TextWrapping = TextWrapping.NoWrap;
        caption.Margin = new(0, 2, 0, 0);
        table.SelectionChanged += (_, _) =>
        {
            fileTools.IsEnabled = table.SelectedItem is CompilationItem;
            caption.Text = (table.SelectedItem as CompilationItem)?.Path ?? "";
            caption.ToolTip = caption.Text;
        };
        table.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject hit && ItemsControl.ContainerFromElement(table, hit) is DataGridRow
                && table.CurrentColumn is not SelectionColumn)
                WithClip(OpenClip);
        };

        var bottom = Ui.Stack(fileTools, caption);
        var body = new DockPanel();
        DockPanel.SetDock(bottom, Dock.Bottom);
        body.Children.Add(bottom);
        body.Children.Add(table);
        table.MinHeight = 148;
        Content = Ui.Split(Ui.Stack(filters, tools), body);
    }

    internal void SetRows(CompilationItem[] items, bool keepChecks = false)
    {
        var current = (table.SelectedItem as CompilationItem)?.Path;
        var checkedFiles = keepChecks ? Selection.Select(c => c.File).OfType<RenameFile>().ToHashSet() : [];
        foreach (var row in rows) row.PropertyChanged -= Changed;
        rows = items;
        foreach (var row in rows)
        {
            if (row.File != null && checkedFiles.Contains(row.File)) row.Selected = true;
            row.PropertyChanged += Changed;
        }
        if (!keepChecks) filter.Clear();
        table.ItemsSource = rows;
        RefreshFilter();
        table.SelectedItem = table.Items.Cast<CompilationItem>().FirstOrDefault(c => c.Path == current);
        if (table.SelectedItem is null && table.Items.Count != 0) table.SelectedIndex = 0;
    }

    internal void ClearSelection() => SetSelection(false);

    private void SetSelection(bool visible)
    {
        bulkSelecting = true;
        try
        {
            var targets = visible ? table.Items.Cast<CompilationItem>() : rows;
            foreach (var row in targets) row.Selected = visible;
        }
        finally
        {
            bulkSelecting = false;
            UpdateCount(Selection.Count());
        }
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (!bulkSelecting && sender is CompilationItem item) UpdateCount(selectedCount + (item.Selected ? 1 : -1));
    }

    private void RefreshFilter()
    {
        string query = filter.Text.Trim();
        bool matchesOnly = flagged.Parent != null && flagged.IsChecked == true;
        table.Items.Filter = o => o is CompilationItem item && (!matchesOnly || item.CanSelect)
            && (query.Length == 0 || item.Path.Contains(query, StringComparison.OrdinalIgnoreCase)
                || item.Usage.Contains(query, StringComparison.OrdinalIgnoreCase)
                || item.Compilation.Contains(query, StringComparison.OrdinalIgnoreCase));
        UpdateCount(Selection.Count());
    }

    private void UpdateCount(int selected)
    {
        selectedCount = selected;
        count.Text = $"{table.Items.Count:N0} of {rows.Length:N0}" + (selectable ? $"   ·   {selected:N0} selected" : "");
        CheckChanged?.Invoke(selectedCount);
    }

    private void WithClip(Action<CompilationItem> action)
    {
        if (table.SelectedItem is CompilationItem row) action(row);
    }

    private static void OpenClip(CompilationItem clip)
    {
        try
        {
            VideoFiles.RequireMp4(clip.Path);
            if (!File.Exists(clip.Path)) throw new IOException("This clip is no longer at its recorded path.");
            Ui.Open(clip.Path);
        }
        catch (Exception ex) { Ui.Error(ex.Message); }
    }

    private sealed class SelectionColumn : DataGridColumn
    {
        internal SelectionColumn()
        {
            Header = "Select";
            Width = 68;
            CanUserSort = false;
        }

        protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
        {
            var box = new CheckBox { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            box.SetBinding(CheckBox.IsCheckedProperty, new Binding("Selected") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
            box.SetBinding(IsEnabledProperty, "CanSelect");
            box.SetBinding(AutomationProperties.NameProperty, new Binding("Name") { StringFormat = "Select {0}" });
            return box;
        }

        protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem) => GenerateElement(cell, dataItem);
    }
}

internal static class CompilationLayout
{
    // Restrict the grid's viewport even inside a vertically scrolling narrow workspace.
    internal static ScrollViewer Fit(FrameworkElement header, FrameworkElement contents, double minHeight = 358)
    {
        var page = Ui.Scroll(Ui.Stack(header, contents));
        void Resize() => contents.Height = Math.Max(minHeight, Math.Floor(page.ViewportHeight - header.ActualHeight - 2));
        page.SizeChanged += (_, _) => Resize();
        page.ScrollChanged += (_, e) => { if (ReferenceEquals(e.OriginalSource, page) && e.ViewportHeightChange != 0) Resize(); };
        header.SizeChanged += (_, _) => Resize();
        page.Loaded += (_, _) => Resize();
        return page;
    }
}
