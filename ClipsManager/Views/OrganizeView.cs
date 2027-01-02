using static VideoTrayApp.Ui;

namespace VideoTrayApp;

internal sealed class OrganizeView : UserControl, IPresetView
{
    private readonly MainWindow host;
    private readonly PresetAction? mode;
    private readonly TextBox source = Input(), name = Input("", 200), start = Input("0", 100),
        pad = Input("0", 105), length = Input("12", 160), prefix = Input("", 180), minutes = Input("20", 130), filter = Input("", 210);
    private readonly CheckBox working = Check("Use working folder");
    private readonly ComboBox selection = new() { Width = 252, ItemsSource = new[] { "Numbered MP4s", "All MP4s in this folder", "Archive including subfolders" }, SelectedIndex = 0 };
    private readonly ComboBox month = new() { Width = 170 };
    private readonly TextBox year = Input("", 104);
    private readonly TextBox? monthlyOutput;
    private readonly TextBlock status = Text("", 14, "Muted"), summary = Text("", 13), detail = Text("", 13, "Muted");
    private readonly DataGrid grid = Table();
    private readonly FrameworkElement setup, preview;
    private readonly Button run;
    private bool busy;
    private IReadOnlyList<ContextRow> rows = [];
    private Func<IOperationProgress, CancellationToken, JobOutcome>? execute;
    private string[] paths = [];
    private string Title => mode.HasValue ? ActionPreset.Label(mode.Value) : "Best of the month";

    internal OrganizeView(MainWindow host, PresetAction? mode)
    {
        this.host = host; this.mode = mode;
        var fields = Stack();
        if (mode.HasValue) fields.Children.Add(host.PresetBar(mode.Value, Capture, ApplyPreset));
        var pick = PathField(mode == null ? "Archive or source folder" : "Source folder", source);
        fields.Children.Add(pick);
        source.Text = mode == null && host.Monthly.ArchiveDirectory.Length > 0 ? host.Monthly.ArchiveDirectory : host.WorkingFolder;
        if (mode != null) fields.Children.Add(working);
        working.Checked += (_, _) => { pick.IsEnabled = false; source.Text = host.WorkingFolder; };
        working.Unchecked += (_, _) => pick.IsEnabled = true;
        Loaded += (_, _) => { if (working.IsChecked == true && !busy && Content == setup) source.Text = host.WorkingFolder; };
        var options = Stack();
        switch (mode)
        {
            case null:
                monthlyOutput = Input(host.Monthly.OutputDirectory);
                fields.Children.Add(PathField("Output folder", monthlyOutput));
                var previous = DateTime.Today.AddMonths(-1);
                year.Text = previous.Year.ToString();
                for (var i = 1; i <= 12; i++) month.Items.Add(new DateTime(2000, i, 1).ToString("MMMM"));
                month.SelectedIndex = previous.Month - 1;
                options.Children.Add(Row(Field("Month", month), Field("Year", year)));
                options.Children.Add(Text("Subfolders are included. Clips without an embedded creation date are skipped. Copies are verified and numbered shortest first.", 13, "Muted"));
                break;
            case PresetAction.PrepareBatch:
                fields.Children.Add(Text(BatchDestinationResolver.FolderHelp, 13, "Muted"));
                options.Children.Add(Row(Field("Target minutes", minutes), Field("Include", selection), Field("New batch name (optional)", name)));
                options.Children.Add(Text("Moves clips without backups, recycles exact duplicates, and preserves starter filenames.", 13, "Muted"));
                break;
            case PresetAction.ShuffleBatches:
                options.Children.Add(Row(Field("Maximum minutes", minutes)));
                options.Children.Add(Text("Long clips get their own batch. Existing clips move out of month folders. Backup folders and links are skipped.", 13, "Muted")); break;
            case PresetAction.ShuffleRandom:
                options.Children.Add(Row(Field("Name length (4–64)", length))); break;
            default:
                options.Children.Add(Row(Field("Prefix", prefix), Field("Start at", start), Field("Digits (0–64)", pad)));
                var example = Text("", 13, "Muted");
                void Sample()
                {
                    example.Text = int.TryParse(start.Text, out int s) && s >= 0 && int.TryParse(pad.Text, out int n) && n is >= 0 and <= 64
                        ? "Example    " + string.Join("    ", Enumerable.Range(0, 3).Select(i => prefix.Text + ((long)s + i * 10).ToString("D" + n) + ".mp4"))
                        : "Enter a starting number and the minimum number of digits.";
                }
                foreach (var box in new[] { prefix, start, pad }) box.TextChanged += (_, _) => Sample();
                Sample(); options.Children.Add(example); break;
        }
        var tools = Row(Button("Analyze & preview", async () => await AnalyzeAsync(), true));
        if (mode == null) tools.Children.Add(Button("Automatic batches", () => host.SettingsTab(2)));
        status.Margin = new(0, 10, 0, 0);
        setup = Scroll(Stack(Card(fields), Card(options), tools, status));
        run = Button("Review & run…", async () => await ExecuteAsync(), true);
        grid.Columns.Add(Column("Action", "Action", 107));
        grid.Columns.Add(Column("Original path", "Path"));
        grid.Columns.Add(Column("Proposed path", "Proposed"));
        if (mode == null) grid.Columns.Add(Column("Recorded", "Created", 158));
        grid.Columns.Add(Column("Duration", "Duration", 94));
        grid.Columns.Add(Column("Size", "Size", 92));
        grid.SelectionChanged += (_, _) => detail.Text = grid.SelectedItem is ContextRow r ? $"{r.Group}  {r.Path}\n→ {r.Proposed}\n{r.Identity}" : "";
        filter.TextChanged += (_, _) => Filter();
        var commands = Row(run, Button("Edit settings", Back), Button("Refresh preview", async () => await AnalyzeAsync()),
            Text("Filter paths   ", 13, "Muted"), filter);
        summary.Margin = new(0, 0, 0, 12);
        var bottom = Stack(detail, Row(Button("Open clip", () => Inspect(Open)), Button("Show folder", () => Inspect(p => Open(Path.GetDirectoryName(p)!))), Button("Copy path", () => Inspect(Copy))));
        detail.Margin = new(0, 9, 0, 8); detail.MaxHeight = 72;
        var dock = new DockPanel(); DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(bottom); dock.Children.Add(grid);
        var header = Scroll(Stack(summary, commands)); header.MaxHeight = 190;
        preview = Split(header, dock);
        Content = setup;
    }
    private void Inspect(Action<string> action) { if (grid.SelectedItem is ContextRow row) action(row.Path); }
    private void Back() { execute = null; Content = setup; if (working.IsChecked == true) source.Text = host.WorkingFolder; }
    private void Filter() => grid.ItemsSource = rows.Where(r => (r.Path + "\n" + r.Proposed).Contains(filter.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
    private static int Number(TextBox box, string label) => int.TryParse(box.Text, out int n) ? n : throw new ArgumentException("Enter a whole number for " + label + ".");
    private ActionPreset Capture() => new()
    {
        Action = mode ?? PresetAction.PrepareBatch,
        UseWorkingFolder = working.IsChecked == true,
        Target = source.Text.Trim(),
        Destination = monthlyOutput?.Text.Trim() ?? "",
        BatchFolderName = name.Text.Trim(),
        Selection = (BatchSelection)selection.SelectedIndex,
        DurationMinutes = Number(minutes, "minutes"),
        Start = Number(start, "start"),
        Padding = Number(pad, "digits"),
        RandomLength = Number(length, "name length"),
        Prefix = prefix.Text
    };
    public void ApplyPreset(ActionPreset preset)
    {
        if (busy) { host.Notify("This tool is busy. Apply the preset after it finishes."); return; }
        Back();
        working.IsChecked = preset.UseWorkingFolder; source.Text = preset.ResolveTarget(host.WorkingFolder);
        minutes.Text = preset.DurationMinutes.ToString(); name.Text = preset.BatchFolderName;
        selection.SelectedIndex = (int)preset.Selection; prefix.Text = preset.Prefix;
        start.Text = preset.Start.ToString(); pad.Text = preset.Padding.ToString(); length.Text = preset.RandomLength.ToString();
        status.Text = mode == PresetAction.PrepareBatch && preset.Destination.Length > 0
            && !string.Equals(preset.Destination, source.Text, StringComparison.OrdinalIgnoreCase)
            ? $"Applied {preset.Name}. The old destination is ignored. Preview the batch inside the selected source folder."
            : $"Applied {preset.Name}. Analyze to preview the changes.";
    }
    private async Task AnalyzeAsync()
    {
        if (busy) return;
        try
        {
            Back();
            var draft = Capture();
            draft.ValidateForSave();
            DateOnly date = mode == null ? new(Number(year, "year"), month.SelectedIndex + 1, 1) : default;
            if (draft.Target.Length == 0) throw new ArgumentException("Choose a source folder before analyzing.");
            if (mode == null && draft.Destination.Length == 0) throw new ArgumentException("Choose an output folder before analyzing.");
            paths = mode == null ? [draft.Target, draft.Destination] : [draft.Target];
            busy = true; setup.IsEnabled = false; status.Text = "Analyzing clips… You can use other tools while this runs.";
            Review? plan = null;
            var result = await host.RunAsync(Title + " · Preview", string.Join("\n", paths), paths, [], (progress, ct) =>
            {
                plan = Analyze(draft, mode, date, progress, ct);
                return new(JobState.ReadyToReview, plan.Summary);
            }, true);
            status.Text = result.Details;
            if (plan == null || result.State != JobState.ReadyToReview) return;
            foreach (string path in paths) host.RememberPath(path);
            rows = plan.Rows; filter.Clear(); Filter(); grid.SelectedIndex = 0;
            summary.Text = plan.Summary;
            execute = plan.Execute; run.IsEnabled = rows.Count > 0;
            if (rows.Count == 0) summary.Text += "\nNo files to change.";
            Content = preview;
        }
        catch (Exception e) { status.Text = e.Message; }
        finally { busy = false; setup.IsEnabled = true; }
    }
    private async Task ExecuteAsync()
    {
        if (busy || execute == null) return;
        string details = summary.Text + "\n\nAll listed changes are included, even if hidden by the filter. Cancellation attempts recovery. Forced termination can leave pending files.\n\n"
            + string.Join("\n\n", rows.Select(r => $"{r.Action}   {r.Path}\n→ {r.Proposed}"));
        if (!Confirm(Title, details, $"Run {rows.Count:N0} changes")) return;
        var work = execute; busy = true; execute = null; preview.IsEnabled = false;
        summary.Text = "Waiting to run the reviewed changes…";
        try
        {
            var result = await host.RunAsync(Title, string.Join("\n", paths), mode == null ? [paths[0]] : [], mode == null ? [paths[1]] : paths, work);
            status.Text = result.State + "\n" + result.Details;
            Back();
        }
        finally { busy = false; preview.IsEnabled = true; }
    }
    private sealed record Review(IReadOnlyList<ContextRow> Rows, string Summary, Func<IOperationProgress, CancellationToken, JobOutcome> Execute);
    private static Review Analyze(ActionPreset draft, PresetAction? mode, DateOnly date, IOperationProgress progress, CancellationToken ct)
    {
        var extensions = VideoFiles.CreateExtensions();
        if (mode == null)
        {
            var plan = MonthlyBatchPreparer.Analyze(draft.Target, draft.Destination, date, progress, ct);
            return new(plan.ReviewRows(), plan.Summary, (p, t) => JobOutcome.Complete(plan.Execute(p, t).Summary));
        }
        draft.Validate(draft.Target);
        IReadOnlyList<ContextRow> rows;
        Func<IOperationProgress, CancellationToken, JobOutcome> nextExecution;
        string summary, recovery;
        switch (mode)
        {
            case PresetAction.ShuffleAndName:
            case PresetAction.NameByTens:
            case PresetAction.ShuffleRandom:
                var rename = RenamePlan.Analyze(draft.Target, mode.Value, draft.Start, draft.Padding, draft.Prefix, draft.RandomLength, extensions, progress, ct);
                rows = rename.Changes.Select(c => new ContextRow(c.File.Path, "", "Rename", c.File.Path,
                    c.Destination, Path.GetDirectoryName(c.File.Path)!, c.Duration is { } duration ? Duration(duration) : "", FormatSize(c.File.Length), Bytes: c.File.Length,
                    Modified: c.File.LastWrite, Identity: $"File identity: {c.File.Physical.Volume:X8}:{c.File.Physical.Index:X16}; reviewed size and timestamps")).ToArray();
                nextExecution = (p, token) => JobOutcome.Complete(rename.Execute(p, token));
                summary = rename.Changes.Count == 0 ? "No top-level MP4 files found. Nothing to rename." : $"{rename.Changes.Count} files reviewed. Run uses this exact mapping. "
                    + (mode == PresetAction.ShuffleAndName ? "Number shortest to longest; equal-duration clips retain their shuffled order."
                        : mode == PresetAction.NameByTens ? "Numbering follows natural filename order." : "Refresh generates a new mapping.");
                recovery = "Cancellation or failure attempts in-process rollback. Forced termination is outside this guarantee.";
                break;
            case PresetAction.ShuffleBatches:
                var shuffle = ClipBatchShuffler.Analyze(draft.Target, TimeSpan.FromMinutes(draft.DurationMinutes), extensions, progress, ct);
                rows = shuffle.Changes.Select(c => new ContextRow(c.Clip.Path, Path.GetFileName(Path.GetDirectoryName(c.Destination))!, "Move / rename", c.Clip.Path, c.Destination,
                    Path.GetRelativePath(draft.Target, Path.GetDirectoryName(c.Clip.Path)!), Duration(c.Clip.Duration), FormatSize(c.Clip.Length))).ToArray();
                nextExecution = (p, token) => JobOutcome.Complete(ClipBatchShuffler.Execute(shuffle, p, token));
                summary = $"{shuffle.Changes.Count} clips → {shuffle.BatchCount} batches. {shuffle.Changes.Count(c => c.Clip.Duration > shuffle.Limit)} over-limit clips get their own batch. No backups or recycling.";
                recovery = "Cancellation or failure restores moves and new batch folders where possible. Recovery failures retain affected files.";
                break;
            case PresetAction.PrepareBatch:
                var prepare = PrepareBatchPlan.Analyze(draft, draft.Target, extensions, progress, ct);
                var preparedPaths = prepare.SourceShuffle.ToDictionary(c => c.File.Path, c => c.Destination, StringComparer.OrdinalIgnoreCase);
                rows = prepare.SourceShuffle.Select(c => new ContextRow("before:" + c.File.Path, "1. Source shuffle", "Rename", c.File.Path,
                        c.Destination, Path.GetDirectoryName(c.File.Path)!, "", FormatSize(c.File.Length), Bytes: c.File.Length))
                    .Concat(prepare.Changes.Select(c => ChangeRow(c, "Move")))
                    .Concat(prepare.DuplicateGroups.SelectMany((g, i) => g.Duplicates.Select(path => new ContextRow(path, (i + 1).ToString(), "Recycle", path,
                        "Recycle; keeper: " + g.Keep, Path.GetDirectoryName(path)!, Duration(g.Identity.Duration), FormatSize(g.Identity.Size), Bytes: g.Identity.Size))))
                    .Concat(prepare.RemainingShuffle.Select(c => new ContextRow("after:" + c.File.Path, "3. Source reshuffle", "Rename", preparedPaths[c.File.Path],
                        c.Destination, Path.GetDirectoryName(c.File.Path)!, "", FormatSize(c.File.Length), Bytes: c.File.Length))).ToArray();
                nextExecution = (p, token) => JobOutcome.Complete(prepare.Execute(p, token));
                summary = $"Batch: {prepare.Batch.Path} ({(prepare.Batch.Create ? "create" : "existing starter folder")})\nStarters: {prepare.StarterCount}, {Duration(prepare.StarterDuration)}. Planned total: {Duration(prepare.TotalDuration)}.\nShuffle {prepare.SourceShuffle.Count} source clips before preparation and {prepare.RemainingShuffle.Count} remaining clips afterward.\nMove {prepare.Changes.Count}; recycle {prepare.DuplicateGroups.Sum(g => g.Duplicates.Count)}. Number incoming clips shortest to longest; preserve existing starter filenames. No backup copies will be created.";
                recovery = "Cancellation or failure attempts to restore both source shuffles, target numbering and recycled clips."
                    + " Blocked recovery retains recovery files.";
                break;

            default: throw new ArgumentOutOfRangeException(nameof(mode));
        }
        return new(rows, summary + "\n" + recovery, nextExecution);
    }
    private static ContextRow ChangeRow(PlannedChange change, string action) => new(change.File.Path, "", action, change.File.Path,
        change.Destination, Path.GetDirectoryName(change.File.Path)!,
        change.Duration is { } duration ? Duration(duration) : "", FormatSize(change.File.Length), Bytes: change.File.Length,
        Modified: change.File.LastWrite, Identity: "Reviewed SHA-256: " + change.File.Hash);
}


