using System.Globalization;
using System.Windows.Automation;
using System.Windows.Data;

namespace VideoTrayApp;

internal sealed class CompilationHistoryView : UserControl
{
    private readonly MainWindow host;
    private readonly CompilationHistory history;
    private readonly bool saving;
    private readonly TextBox source, name = Ui.Input("", 250);
    private readonly CheckBox recursive = Ui.Check("Include subfolders");
    private readonly TextBlock status = Ui.Text("", 13, "Muted");
    private readonly TextBlock historySummary = Ui.Text("", 13, "Muted");
    private readonly TextBlock savedTitle = Ui.Text("", 15, "Text", true);
    private readonly TextBlock resultSummary = Ui.Text("", 14, "Text", true);
    private readonly DataGrid records = Ui.Table();
    private readonly CompilationList list;
    private readonly TabControl tabs = new();
    private readonly TabItem detailsTab = new() { Header = "Saved clips", IsEnabled = false };
    private readonly PublishTime publish = new(), edit = new();
    private readonly Button move, recycle;
    private readonly FrameworkElement config;
    private FrameworkElement? recordActions;
    private CompilationRecencyResult? check;
    private bool busy, loading, reloadPending;
    private int selectedCount;
    private SnapshotRow? Current => records.SelectedItem as SnapshotRow;

    internal CompilationHistoryView(MainWindow host, bool saving)
    {
        this.host = host;
        this.saving = saving;
        history = host.CompilationHistory;
        source = Ui.Input(saving ? host.Compilations.Active?.Folder ?? host.WorkingFolder : host.WorkingFolder);
        var path = Ui.PathField(saving ? "Folder containing individual clips" : "Folder to check", source);
        move = Ui.Button("Move selected…", async () =>
        {
            if (Ui.BrowseFolder() is { } folder) await ActAsync(folder);
        });
        recycle = Ui.Button("Recycle selected…", async () => await ActAsync(null));
        recycle.SetResourceReference(ForegroundProperty, "Danger");
        status.Margin = new(0, 6, 0, 8);
        status.Visibility = Visibility.Collapsed;
        var run = Ui.Button(saving ? "Save compilation state" : "Check clips recency", async () => await RunAsync(), true);
        if (saving)
        {
            list = new(CompilationList.Mode.Saved);
            config = Ui.Card(Ui.Stack(path, Ui.Row(
                Ui.Field("Name (defaults to folder name)", name), publish.Fields),
                Ui.Row(run, recursive),
                Ui.Text("Saving records clip names and content hashes. Future publish dates reserve clips. Records expire 30 days after publication.", 13, "Muted")));
            tabs.Items.Add(new TabItem { Header = "Save a compilation", Content = Ui.Scroll(Ui.Stack(config)) });
            tabs.Items.Add(new TabItem { Header = "Saved compilations", Content = BuildRecords() });
            detailsTab.Content = CompilationLayout.Fit(Ui.Stack(savedTitle), list);
            tabs.Items.Add(detailsTab);
            tabs.SelectedIndex = 0;
            Content = Ui.Split(status, tabs);
            Loaded += async (_, _) => await ReloadHistoryAsync();
        }
        else
        {
            list = new(CompilationList.Mode.Recency, move, recycle);
            list.CheckChanged += count => { selectedCount = count; UpdateActions(); };
            config = Ui.Card(Ui.Stack(path, Ui.Row(run, recursive)));
            resultSummary.Margin = new(0, 0, 0, 6);
            Content = CompilationLayout.Fit(Ui.Stack(config, resultSummary, status), list);
            source.TextChanged += (_, _) => ResetCheck();
            recursive.Checked += (_, _) => ResetCheck();
            recursive.Unchecked += (_, _) => ResetCheck();
            ResetCheck();
        }
        UpdateActions();
    }

    internal void SetFolder(string folder)
    {
        if (busy)
        {
            host.Notify("A job in this tool is still running. Its folder has been kept.");
            return;
        }
        source.Text = folder;
        if (saving)
        {
            tabs.SelectedIndex = 0;
            SetStatus("");
        }
    }

    private UIElement BuildRecords()
    {
        AutomationProperties.SetName(records, "Saved compilations");
        var title = Ui.Column("Compilation", "Name");
        title.MinWidth = 160;
        records.Columns.Add(title);
        records.Columns.Add(DateColumn("Published", "Published"));
        records.Columns.Add(Ui.Column("Clips", "Count", 68));
        records.Columns.Add(Ui.Column("Folder", "Folder", 240));
        records.Columns.Add(DateColumn("Saved", "Saved"));
        var editRow = Ui.Row(Ui.Button("View saved clips", ShowSelected, true),
            Ui.Button("Delete record…", async () => await DeleteAsync()),
            edit.Fields, Ui.Button("Change publish date", async () => await ChangeDateAsync()));
        recordActions = editRow;
        foreach (var button in editRow.Children.OfType<Button>())
        {
            button.VerticalAlignment = VerticalAlignment.Bottom;
            button.Margin = new(0, 0, 8, 12);
        }
        records.SelectionChanged += (_, _) =>
        {
            if (Current is { } row) edit.Set(row.Published);
            UpdateActions();
        };
        records.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject hit && ItemsControl.ContainerFromElement(records, hit) is DataGridRow)
                ShowSelected();
        };
        var summary = Ui.Row(Ui.Button("Refresh", async () => await ReloadHistoryAsync()), historySummary);
        return CompilationLayout.Fit(Ui.Stack(summary, recordActions), records, 210);
    }

    private static DataGridTextColumn DateColumn(string header, string path)
    {
        var column = Ui.Column(header, path, 150);
        column.Binding = new Binding(path) { StringFormat = "yyyy-MM-dd HH:mm" };
        return column;
    }

    private void UpdateActions()
    {
        config.IsEnabled = !busy;
        list.IsEnabled = !busy;
        move.IsEnabled = recycle.IsEnabled = !busy && check != null && selectedCount > 0;
        records.IsEnabled = !busy && !loading;
        if (recordActions != null) recordActions.IsEnabled = !busy && !loading && Current != null;
    }

    private void ResetCheck()
    {
        check = null;
        list.SetRows([]);
        resultSummary.Text = "Select matching clips for review before moving or recycling them.";
        SetStatus("");
    }

    internal async Task RunAsync()
    {
        if (busy) return;
        string folder = source.Text.Trim();
        string label = name.Text.Trim();
        bool nested = recursive.IsChecked == true;
        if (!Path.IsPathFullyQualified(folder)) { Ui.Error("Choose a folder or enter its full path."); return; }
        if (!saving) ResetCheck();
        try
        {
            busy = true;
            UpdateActions();
            var published = saving ? publish.ReadUtc() : default;
            if (saving && !ConfirmExpiry(published)) return;
            SetStatus(saving ? "Saving compilation…" : "Checking clips…");
            CompilationSnapshot? saved = null;
            CompilationRecencyResult? result = null;
            var outcome = await host.RunAsync(saving ? "Save compilation state" : "Check clips recency",
                $"{folder}\nInclude subfolders: {nested}\nHistory: {history.LogPath}",
                [folder], [history.LogPath], (progress, ct) =>
                {
                    if (saving)
                    {
                        saved = history.Save(folder, label, nested, progress, ct, publishedAtUtc: published);
                        return JobOutcome.Complete(saved.PublishTimeUtc < saved.SavedAtUtc.AddDays(-CompilationHistory.RecencyDays)
                            ? "The publish date is more than 30 days ago. This record expired immediately."
                            : $"Saved {saved.Name}   ·   {saved.Clips.Count:N0} clips   ·   {saved.Clips.Select(c => c.Hash).Distinct().Count():N0} unique   ·   Published {published.ToLocalTime():g}");
                    }
                    result = history.Check(folder, nested, progress, ct);
                    string details = $"{result.SavedCompilations:N0} saved compilations. " +
                        $"{result.RecentCount:N0} of {result.Clips.Count:N0} checked clips are recent or scheduled.";
                    return result.Errors.Count == 0 ? JobOutcome.Complete(details) :
                        new(JobState.CompletedWithIssues, $"Partial check. {result.Errors.Count:N0} read errors.\n{details}\n" + string.Join('\n', result.Errors.Take(12)));
                }, analyze: !saving);
            SetStatus(outcome.Details);
            if (outcome.State is not (JobState.Completed or JobState.CompletedWithIssues)) return;
            if (saved != null)
            {
                ShowClips(saved);
                await ReloadHistoryAsync();
            }
            if (result != null)
            {
                check = result;
                ShowRecency();
                if (result.Errors.Count == 0)
                    SetStatus(result.SavedCompilations == 0 ? "No publications saved yet. Save a compilation to start matching clips." : "");
            }
            host.RememberPath(folder);
        }
        catch (Exception ex) { SetStatus(ex.Message); }
        finally { busy = false; UpdateActions(); }
    }

    internal async Task ReloadHistoryAsync()
    {
        if (!saving) return;
        if (loading) { reloadPending = true; return; }
        loading = true;
        UpdateActions();
        try
        {
            do
            {
                reloadPending = false;
                Guid? selected = Current?.Snapshot.Id;
                var snapshots = await Task.Run(() => history.List(CancellationToken.None));
                var rows = snapshots.Select(s => new SnapshotRow(s)).ToArray();
                records.ItemsSource = rows;
                records.SelectedItem = rows.FirstOrDefault(r => r.Snapshot.Id == selected) ?? rows.FirstOrDefault();
                historySummary.Text = rows.Length == 0 ? "No saved compilations yet." :
                    $"{rows.Length:N0} saved {(rows.Length == 1 ? "compilation" : "compilations")}. Records expire 30 days after publication.";
            } while (reloadPending);
        }
        catch (Exception ex)
        {
            records.ItemsSource = null;
            historySummary.Text = "History unavailable.";
            SetStatus(ex.Message);
        }
        finally { loading = false; UpdateActions(); }
    }

    private void ShowSelected()
    {
        if (!busy && !loading && Current is { } row) ShowClips(row.Snapshot);
    }

    private void ShowClips(CompilationSnapshot record)
    {
        savedTitle.Text = $"{record.Name}   ·   Published {record.PublishTimeUtc.ToLocalTime():g}   ·   {record.Clips.Count:N0} clips";
        savedTitle.Margin = new(0, 4, 0, 10);
        list.SetRows(record.Clips.Select(c => new CompilationItem(Path.Combine(record.Folder, c.Name), c.Size)
        {
            Details = $"Saved {record.SavedAtUtc.ToLocalTime():g}\nSHA-256   {c.Hash}",
            Compilation = record.Name
        }).ToArray());
        detailsTab.IsEnabled = true;
        tabs.SelectedItem = detailsTab;
    }

    private static bool ConfirmExpiry(DateTimeOffset published) =>
        published >= DateTimeOffset.UtcNow.AddDays(-CompilationHistory.RecencyDays)
        || Ui.Confirm("This publication will expire immediately",
            $"The chosen date, {published.ToLocalTime():g}, is more than 30 days ago. This record will be removed from history. Clip files stay in place.", "Continue");

    internal async Task ChangeDateAsync()
    {
        if (busy || loading || Current is not { } row) return;
        try
        {
            var published = edit.ReadUtc();
            if (!ConfirmExpiry(published)) return;
            await ChangeAsync("Change compilation publish date", row.Snapshot,
                ct => history.ChangePublishedDate(row.Snapshot.Id, published, ct),
                published < DateTimeOffset.UtcNow.AddDays(-CompilationHistory.RecencyDays)
                    ? "The record expired and was removed." : $"Updated publish date to {published.ToLocalTime():g}.");
        }
        catch (Exception ex) { SetStatus(ex.Message); }
    }

    private async Task DeleteAsync()
    {
        if (busy || loading || Current is not { } row ||
            !Ui.Confirm("Delete compilation record?", $"Remove “{row.Name}” from {row.Published:g}?\n\n" +
                $"Its clips will no longer be reserved by this record. All files stay in place.\n\n{row.Folder}", "Delete record")) return;
        await ChangeAsync("Delete compilation record", row.Snapshot,
            ct => history.Delete(row.Snapshot.Id, ct), "Record deleted. All clip files are unchanged.");
    }

    private async Task ChangeAsync(string title, CompilationSnapshot record, Action<CancellationToken> action, string summary)
    {
        try
        {
            busy = true;
            UpdateActions();
            var outcome = await host.RunAsync(title, $"{record.Name}\n{record.Id}", [], [history.LogPath],
                (_, ct) => { action(ct); return JobOutcome.Complete(summary); });
            SetStatus(outcome.Details);
            if (outcome.State != JobState.Completed) return;
            tabs.SelectedIndex = 1;
            detailsTab.IsEnabled = false;
            list.SetRows([]);
            await ReloadHistoryAsync();
        }
        catch (Exception ex) { SetStatus(ex.Message); }
        finally { busy = false; UpdateActions(); }
    }

    private void ShowRecency()
    {
        if (check is not { } result) return;
        resultSummary.Text = $"Recent or scheduled   {result.RecentCount:N0} of {result.Clips.Count:N0}   ·   Saved publications   {result.SavedCompilations:N0}"
            + (result.Errors.Count > 0 ? $"   ·   Partial check, {result.Errors.Count:N0} read errors" : "");
        list.SetRows(result.Clips.Select(item =>
        {
            var file = item.Clip.File;
            return new CompilationItem(file.Path, file.Length)
            {
                CanSelect = item.RecentCompilations > 0,
                Usage = item.LastUse is not { } last ? "No saved use" :
                    last.PublishTimeUtc > result.CheckedAtUtc ? "Scheduled" : "Recent",
                Compilation = item.LastUse?.Name ?? "",
                Published = item.LastUse?.PublishTimeUtc.LocalDateTime,
                Details = $"SHA-256   {item.Clip.Hash}\nMatching records   {item.RecentCompilations:N0}"
                    + (item.LastUse is { } saved ? $"\n{saved.Name}   ·   {saved.PublishTimeUtc.ToLocalTime():g}\n{saved.Folder}" : "")
            };
        }).ToArray());
    }

    internal async Task ActAsync(string? destination)
    {
        if (busy || check is not { } result) return;
        var paths = list.Selection.Select(row => row.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (paths.Count == 0) return;
        try
        {
            busy = true;
            UpdateActions();
            bool delete = destination == null;
            string title = delete ? "Recycle recent clips" : "Move recent clips";
            string context = $"{paths.Count:N0} selected clips, including hidden selections.\n" +
                (delete ? "Send to Windows Recycle Bin." : $"Move to {destination}") +
                "\nSaved compilation history is retained. Cancellation or failure attempts to restore the original files.";
            if (host.Archives.Routes.Any(r => r.Worker.Running && paths.Any(p => ArchivePaths.Contains(r.Worker.Settings.Destination, p))))
                context += "\nA running archive may copy surviving watched originals here again.";
            string[] affected = destination == null ? [.. paths] : [.. paths, destination];
            ClipDateActionPlan? plan = null;
            var review = await host.RunAsync(title + " · Prepare review", context, affected, [history.LogPath], (progress, ct) =>
            {
                plan = CompilationRecencyActions.Prepare(history, result, paths, destination, progress, ct);
                return new(JobState.ReadyToReview, $"{plan.Changes.Count:N0} clips ready for review.");
            }, analyze: true);
            if (review.State != JobState.ReadyToReview || plan == null) { SetStatus(review.Details); return; }
            string exact = string.Join("\n\n", plan.Changes.Select(c =>
                $"{c.File.Path}\n→ {(delete ? "Windows Recycle Bin" : c.Destination)}   ·   {c.File.Length:N0} bytes"));
            if (!Ui.Confirm(title, $"{context}\n\n{exact}", $"{(delete ? "Recycle" : "Move")} {paths.Count:N0} clips"))
            {
                SetStatus("No changes made. Selection retained.");
                return;
            }
            var outcome = await host.RunAsync(title, context + "\n\n" + exact, [], [.. affected, history.LogPath], (progress, ct) =>
            {
                // A different job might have deleted or expired a record during review.
                var retained = history.List(ct).SelectMany(s => s.Clips).Select(c => c.Hash).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (plan.Changes.Any(c => !retained.Contains(c.File.Hash)))
                    throw new IOException("Compilation history changed. Check clips recency again before acting.");
                return JobOutcome.Complete(plan.Execute(progress, ct));
            });
            if (outcome.State == JobState.Completed)
            {
                check = result with { Clips = result.Clips.Where(c => !paths.Contains(c.Clip.File.Path)).ToArray() };
                ShowRecency();
                if (destination != null) host.RememberPath(destination);
            }
            else ResetCheck();
            SetStatus(outcome.Details);
        }
        catch (Exception ex) { SetStatus(ex.Message); }
        finally { busy = false; UpdateActions(); }
    }

    private void SetStatus(string details)
    {
        status.Visibility = string.IsNullOrWhiteSpace(details) ? Visibility.Collapsed : Visibility.Visible;
        status.Text = details.Split('\n')[0];
        status.ToolTip = details;
    }

    private sealed record SnapshotRow(CompilationSnapshot Snapshot)
    {
        public string Name => Snapshot.Name;
        public string Folder => Snapshot.Folder;
        public int Count => Snapshot.Clips.Count;
        public DateTime Published => Snapshot.PublishTimeUtc.LocalDateTime;
        public DateTime Saved => Snapshot.SavedAtUtc.LocalDateTime;
    }

    private sealed class PublishTime
    {
        private readonly DatePicker day = new() { Width = 150 };
        private readonly TextBox time = Ui.Input("", 82);
        internal FrameworkElement Fields { get; }

        internal PublishTime()
        {
            Set(DateTime.Now);
            Fields = Ui.Row(Ui.Field("Publish date (local)", day), Ui.Field("HH:mm", time));
        }

        internal void Set(DateTime value)
        {
            day.SelectedDate = value.Date;
            time.Text = value.ToString("HH:mm", CultureInfo.InvariantCulture);
        }

        internal DateTimeOffset ReadUtc()
        {
            if (day.SelectedDate is not { } date || !TimeOnly.TryParseExact(time.Text.Trim(), ["H:mm", "HH:mm"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var clock))
                throw new ArgumentException("Choose a publish date and a 24-hour local time, such as 17:30.");
            var local = DateTime.SpecifyKind(date.Date + clock.ToTimeSpan(), DateTimeKind.Unspecified);
            if (TimeZoneInfo.Local.IsInvalidTime(local))
                throw new ArgumentException("This time is skipped by daylight saving. Choose another local time.");
            return new DateTimeOffset(local).ToUniversalTime();
        }
    }
}
