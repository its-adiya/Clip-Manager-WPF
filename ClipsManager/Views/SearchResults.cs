using System.ComponentModel;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Data;

namespace VideoTrayApp;

// Keep row marks independent of the grid cursor, ordering and text filter.
internal sealed class SearchRow(string Path, long Bytes, DateTime Modified, PhysicalFileId Physical, string Description,
    string Duration, TimeSpan? Length, DatedClip? Dated = null, decimal? Fps = null, string Hash = "",
    int Group = 0, string Side = "", bool Locked = false, bool DefaultMark = false) : INotifyPropertyChanged
{
    public string Path { get; } = Path;
    public string Name => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path)!;
    public long Bytes { get; } = Bytes;
    public string Size => Ui.FormatSize(Bytes);
    public DateTime Modified { get; } = Modified;
    public string ModifiedText => Modified.ToLocalTime().ToString("g");
    public string Duration { get; } = Duration;
    public TimeSpan? Length { get; } = Length;
    internal DatedClip? Dated { get; } = Dated;
    public DateTimeOffset? Created => Dated?.Created;
    public string CreatedText => Created?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "Unknown";
    public decimal? Fps { get; } = Fps;
    public string FpsText => Fps?.ToString("0.###") ?? "Unknown";
    public int Group { get; } = Group;
    public string Side { get; } = Side;
    internal bool Locked { get; } = Locked;
    private string HashValue { get; } = Hash;
    private PhysicalFileId Identity { get; } = Physical;
    internal string Details => $"{Path}\n{Description}\n{Bytes:N0} bytes  ·  Modified {Modified:O}"
        + (Created.HasValue ? $"\nEmbedded creation time (UTC) {Created.Value.UtcDateTime:O}" : "")
        + (HashValue.Length > 0 ? $"\nSHA-256  {HashValue}" : "")
        + $"\nFile ID  {Identity.Volume:X}:{Identity.Index:X}  ·  {Identity.Links} link(s)";

    public bool Marked { get; private set; } = DefaultMark;
    public string Decision => Marked ? "Recycle" : Locked && Side.Length > 0 ? "Keep (link)" : "Keep";
    public event PropertyChangedEventHandler? PropertyChanged;
    internal void Mark(bool value)
    {
        if (Locked || value == Marked) return;
        Marked = value;
        PropertyChanged?.Invoke(this, new(nameof(Marked)));
        PropertyChanged?.Invoke(this, new(nameof(Decision)));
    }

    internal void Restore(SearchRow previous)
    {
        if (Identity == previous.Identity && HashValue == previous.HashValue && Side == previous.Side
            && Modified == previous.Modified && Bytes == previous.Bytes && Dated == previous.Dated)
            Mark(previous.Marked);
    }

    // A rename can finish between selecting a search result and obtaining the
    // compilation job's read lease. Check the original scan, not just the path.
    internal void VerifySource(CancellationToken token)
    {
        if (Dated == null)
        {
            new PlannedFile(Path, Bytes, Modified, Identity, HashValue).Verify(token);
            return;
        }
        var current = RenameFile.Read(Path, token);
        if (current.Length != Bytes || current.Physical != Identity || current.LastWrite != Modified
            || (Dated.Stamp != null ? current.Stamp != Dated.Stamp : ClipDateLookup.ReadCreationTime(Path, token) != Dated.Created))
            throw new IOException("A selected clip changed. Refresh your search before adding it to a compilation. " + Path);
    }
}

internal sealed partial class SearchView
{
    private readonly DataGrid table = Ui.Table();
    private readonly TextBox filter = Ui.Input("", 155);
    private readonly TextBlock counts = Ui.Text("", 13, "Muted");
    private readonly TextBlock resultStatus = Ui.Text("", 13);
    private readonly TextBox details = Ui.Input();
    private readonly Button add, move, recycle, another, toggle;
    private readonly DataGridTextColumn durationColumn = Ui.Column("Duration", nameof(SearchRow.Duration), 110);
    private readonly List<Button> rowActions = [];
    private int selectedCount;
    private string filterQuery = "";
    private bool IsLookup => action is null or PresetAction.IdentifyClip;
    private SearchRow? FocusedRow => table.SelectedItem as SearchRow;

    private FrameworkElement BuildResults()
    {
        ConfigureGrid();
        filter.Margin = new Thickness(0, 0, 8, 4);
        filter.ToolTip = "Filter by filename, path, side or group number";
        AutomationProperties.SetName(filter, "Filter results");
        filter.TextChanged += (_, _) => FilterRows();
        resultStatus.Margin = new Thickness(0, 0, 0, 6);
        counts.Margin = new Thickness(0, 2, 0, 7);
        var back = Ui.Button("Edit search", () => Show(settings));
        var refresh = Ui.Button("Refresh", () => Start(SearchAsync));
        var tools = Ui.Row(back, refresh, another, Ui.Text("Filter  ", 13, "Muted"), filter);
        if (IsLookup)
        {
            tools.Children.Add(Ui.Button("Select visible", () => MarkRows(true)));
            tools.Children.Add(Ui.Button("Clear all", () => MarkRows(false)));
        }
        else if (action == PresetAction.SeekDuplications)
            tools.Children.Add(Ui.Button("Keep all", () => MarkRows(false)));

        var statusBox = Ui.Scroll(resultStatus);
        statusBox.MaxHeight = 65;
        var top = Ui.Stack(statusBox, tools, counts);
        details.IsReadOnly = true;
        details.TextWrapping = TextWrapping.Wrap;
        details.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        details.Height = 82;
        AutomationProperties.SetName(details, "Selected clip details");
        var inspect = new Expander { Header = "Clip details", Content = details, Margin = new Thickness(0, 5, 10, 6) };
        var commands = Ui.Row(RowButton("Open clip", Ui.Open), RowButton("Open folder", p => Ui.Open(Path.GetDirectoryName(p)!)),
            RowButton("Copy path", Ui.Copy));
        if (action != PresetAction.RemoveDuplicates) commands.Children.Add(toggle);
        var edits = IsLookup ? Ui.Row(add, move, recycle) : Ui.Row(recycle);
        var bottom = Ui.Stack(inspect, commands, edits);
        var panel = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        panel.Children.Add(top);
        panel.Children.Add(bottom);
        panel.Children.Add(table);
        return panel;
    }

    private Button RowButton(string label, Action<string> click)
    {
        var button = Ui.Button(label, () => { if (FocusedRow != null) click(FocusedRow.Path); });
        rowActions.Add(button);
        return button;
    }

    private void ConfigureGrid()
    {
        AutomationProperties.SetName(table, "Clip results");
        if (IsLookup)
            table.Columns.Add(new DataGridCheckBoxColumn
            {
                Header = "Select",
                Width = 72,
                Binding = new Binding(nameof(SearchRow.Marked)) { Mode = BindingMode.OneWay },
                SortMemberPath = nameof(SearchRow.Marked)
            });
        else
        {
            var actionColumn = Ui.Column("Action", nameof(SearchRow.Decision), 102);
            var label = new Style(typeof(TextBlock));
            label.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
            label.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("Good")));
            var marked = new DataTrigger { Binding = new Binding(nameof(SearchRow.Marked)), Value = true };
            marked.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("Danger")));
            label.Triggers.Add(marked);
            if (action == PresetAction.SeekDuplications) label.Setters.Add(new Setter(CursorProperty, Cursors.Hand));
            actionColumn.ElementStyle = label;
            table.Columns.Add(actionColumn);
        }
        if (!IsLookup) table.Columns.Add(Ui.Column("Group", nameof(SearchRow.Group), 75));
        if (action == PresetAction.SeekDuplications) table.Columns.Add(Ui.Column("Side", nameof(SearchRow.Side), 82));
        var name = Ui.Column("Filename", nameof(SearchRow.Name));
        var pathText = new Style(typeof(TextBlock));
        pathText.Setters.Add(new Setter(ToolTipProperty, new Binding(nameof(SearchRow.Path))));
        pathText.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        name.ElementStyle = pathText;
        name.MinWidth = 155;
        table.Columns.Add(name);
        if (action == null)
        {
            AddSorted("Created (local)", nameof(SearchRow.CreatedText), nameof(SearchRow.Created), 165);
            AddSorted("FPS", nameof(SearchRow.FpsText), nameof(SearchRow.Fps), 85);
        }
        durationColumn.SortMemberPath = nameof(SearchRow.Length);
        table.Columns.Add(durationColumn);
        AddSorted("Size", nameof(SearchRow.Size), nameof(SearchRow.Bytes), 100);
        var folderColumn = Ui.Column("Folder", nameof(SearchRow.Folder));
        folderColumn.ElementStyle = pathText;
        folderColumn.MinWidth = 125;
        table.Columns.Add(folderColumn);
        if (action != null) AddSorted("Modified", nameof(SearchRow.ModifiedText), nameof(SearchRow.Modified), 150);
        void AddSorted(string title, string field, string sort, int width)
        {
            var column = Ui.Column(title, field, width);
            column.SortMemberPath = sort;
            table.Columns.Add(column);
        }
        string key = $"Search.{action?.ToString() ?? "Seek"}";
        if (host.Preferences.TableWidths.TryGetValue(key, out var widths) && widths?.Length == table.Columns.Count)
            for (int i = 0; i < widths.Length; i++)
                if (widths[i] > 0) table.Columns[i].Width = Math.Clamp(widths[i], 50, 1200);
        table.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) =>
        {
            host.Preferences.TableWidths[key] = table.Columns.Select(c => c.Width.IsStar ? 0 : (int)c.ActualWidth).ToArray();
            host.SavePreferences();
        }), true);
        table.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Space || e.IsRepeat || FocusedRow == null) return;
            ToggleRow();
            e.Handled = true;
        };
        table.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount != 1) return;
            for (var node = e.OriginalSource as Visual; node != null && node != table; node = VisualTreeHelper.GetParent(node) as Visual)
            {
                if (node is not DataGridCell cell || cell.Column != table.Columns[0] || cell.DataContext is not SearchRow row) continue;
                table.SelectedItem = row;
                ToggleRow();
                break;
            }
        };
        table.SelectionChanged += (_, _) => UpdateFocus();
    }

    private void ToggleRow()
    {
        if (FocusedRow is not { } row || row.Locked || busy) return;
        row.Mark(!row.Marked);
        UpdateSelection();
    }

    private void MarkRows(bool visible)
    {
        if (scan == null || busy) return;
        foreach (var row in scan.Rows)
            if (!visible || MatchesFilter(row)) row.Mark(visible);
        UpdateSelection();
    }

    private bool MatchesFilter(SearchRow row) => row.Path.Contains(filterQuery, StringComparison.OrdinalIgnoreCase)
        || row.Side.Equals(filterQuery, StringComparison.OrdinalIgnoreCase)
        || row.Group != 0 && row.Group.ToString() == filterQuery;

    private void FilterRows()
    {
        filterQuery = filter.Text.Trim();
        table.Items.Filter = value => value is SearchRow row && MatchesFilter(row);
        if (table.SelectedItem == null && table.Items.Count > 0) table.SelectedIndex = 0;
        UpdateSelection();
    }

    private void UpdateFocus()
    {
        details.Text = FocusedRow?.Details ?? "Choose a row to inspect a clip.";
        foreach (var button in rowActions) button.IsEnabled = FocusedRow != null;
        toggle.IsEnabled = FocusedRow is { Locked: false };
        add.IsEnabled = selectedCount > 0 || FocusedRow != null;
    }

    private void UpdateSelection()
    {
        if (scan == null) return;
        var chosen = scan.Rows.Where(r => r.Marked).ToArray();
        selectedCount = chosen.Length;
        UpdateFocus();
        int hidden = chosen.Count(row => !MatchesFilter(row));
        string marked = IsLookup ? "selected" : "to recycle";
        counts.Text = $"{table.Items.Count:N0} of {scan.Rows.Count:N0} visible   ·   {chosen.Length:N0} {marked}"
            + (hidden > 0 ? $" ({hidden:N0} hidden)" : "")
            + (chosen.Length > 0 ? $"   ·   {Ui.FormatSize(chosen.Sum(r => r.Bytes))}" : "");
        move.IsEnabled = recycle.IsEnabled = chosen.Length > 0 && !scan.Blocked;
        add.Content = chosen.Length > 0 ? $"Add {chosen.Length:N0} to compilation" : "Add clip to compilation";
        another.Visibility = scan.Request.Filters?.OneRandom == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task AddAsync()
    {
        if (scan == null) return;
        var selected = scan.Rows.Where(r => r.Marked).ToArray();
        if (selected.Length == 0 && FocusedRow != null) selected = [FocusedRow];
        if (selected.Length == 0) return;
        await host.AddToCompilationAsync(selected.Select(r => r.Path).ToArray(), token =>
        {
            foreach (var row in selected) row.VerifySource(token);
        });
    }
}
