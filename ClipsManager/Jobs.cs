using static VideoTrayApp.Ui;
using Forms = System.Windows.Forms;

namespace VideoTrayApp;

internal sealed class LiveJob(JobRecord record, string page) : IOperationProgress, IDisposable
{
    private readonly CancellationTokenSource source = new();
    private volatile ProgressSnapshot snapshot = new(0, 0, "Waiting for access to the selected paths…");
    internal JobRecord Record => record;
    internal string Page => page;
    internal TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public CancellationToken CancellationToken => source.Token;
    internal ProgressSnapshot Snapshot => snapshot;
    public void SetIndeterminate(string message) => Report(0, 0, message);
    public void Report(int current, int total, string message) => snapshot = new(current, total, message);
    internal void Cancel() => source.Cancel();
    public void Dispose() => source.Dispose();
}

internal partial class MainWindow
{
    private readonly List<LiveJob> jobs = [];
    internal IReadOnlyList<LiveJob> Jobs => jobs;
    private readonly object trackingGate = new();
    private int writers;
    private readonly Dictionary<Guid, JobRecord> archiveActivities = [];
    private string notice = "";
    private DateTimeOffset noticeUntil;
    private int changes;
    internal IDisposable? TryAcquireRead(string[] roots) => coordinator.TryRead(roots);
    internal void Notify(string message)
    {
        notice = message; noticeUntil = DateTimeOffset.Now.AddSeconds(7);
        UpdateStrip();
    }
    internal async Task<JobOutcome> RunAsync(string title, string context, string[] reads, string[] writes,
        Func<IOperationProgress, CancellationToken, JobOutcome> work, bool analyze = false)
    {
        Dispatcher.VerifyAccess();
        if (stopping || (updating && title != "Install update")) return new(JobState.Cancelled, "The app is preparing to close.");
        var record = new JobRecord(title, context, DateTimeOffset.Now, null, analyze ? JobState.Analyzing : JobState.Running, "Awaiting completion.");
        using var job = new LiveJob(record, selected);
        jobs.Add(job); history.Add(record); Persist(); noticeUntil = default; UpdateStrip();
        var token = job.CancellationToken;
        bool ran = false;
        JobOutcome result;
        try
        {
            using var lease = await coordinator.AcquireAsync(reads, writes, token);
            job.SetIndeterminate("Starting…");
            result = await Task.Run(() =>
            {
                if (writes.Length != 0)
                    lock (trackingGate) { if (writers == 0) tracker.Pause(); writers++; }
                try { token.ThrowIfCancellationRequested(); ran = true; return work(job, token); }
                finally
                {
                    if (writes.Length != 0)
                        lock (trackingGate) { if (--writers == 0) tracker.Resume(); }
                }
            }, token);
        }
        catch (OperationCanceledException e) { result = new(JobState.Cancelled, e.Message + "\nInspect results for any retained or restored work."); }
        catch (Exception e) { result = new(JobState.Failed, e.Message); }
        finally
        {
            jobs.Remove(job);
            job.Done.TrySetResult();
        }
        if (writes.Length > 0 && ran)
        {
            // Leave watches on unrelated drives alone.
            foreach (var route in Archives.Routes.Where(r => r.Worker.Running))
            {
                var settings = route.Worker.Settings;
                if (settings.Sources.Append(settings.Destination).Any(root => writes.Any(path =>
                    !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path)
                    && (ArchivePaths.Contains(root, path) || ArchivePaths.Contains(path, root)))))
                    route.Worker.RequestReconciliation();
            }
            if (selected == "home" && !stopping) _ = CountClipsAsync();
        }
        var completed = record with { Finished = DateTimeOffset.Now, State = result.State, Details = result.Details };
        if (history.Entries.Contains(record)) history.Replace(record, completed); else history.Add(completed);
        Persist();
        if (!stopping)
        {
            Notify($"{title}   ·   {StateLabel(result.State)}" + (result.State == JobState.Failed ? "   ·   " + result.Details : ""));
            if (!analyze && (Preferences.Notifications || (title.Contains("best of the month", StringComparison.OrdinalIgnoreCase) && monthly.NotifyOnCompletion)))
            {
                string detail = result.Details.Split('\n')[0];
                if (tray.Visible) tray.ShowBalloonTip(3000, title, detail.Length == 0 ? StateLabel(result.State) : detail[..Math.Min(detail.Length, 240)],
                    result.State == JobState.Failed ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
            }
        }
        return result;
    }

    private void Persist()
    {
        changes++;
        try { history.Save(DataFolder); } catch (Exception ex) { Warn("Activity could not be saved. " + ex.Message); }
    }
    private void ShowTracking(object sender, RoutedEventArgs e) => SettingsTab(1);
    private void ShowActivity(object sender, RoutedEventArgs e) => Navigate("activity");
    private void CancelOne(object sender, RoutedEventArgs e) { if (jobs.Count == 1) jobs[0].Cancel(); UpdateStrip(); }
    private static string StateLabel(JobState state) => state switch
    {
        JobState.CompletedWithIssues => "Needs attention",
        JobState.ReadyToReview => "Ready to review",
        _ => state.ToString()
    };
    private static string ProgressText(LiveJob job)
    {
        if (job.CancellationToken.IsCancellationRequested) return "Cancelling safely…";
        var p = job.Snapshot;
        return (p.Total > 0 ? $"{p.Current:N0} / {p.Total:N0}    " : "") + p.Message;
    }
    private void UpdateStrip()
    {
        var state = Archives.Status;
        var job = jobs.FirstOrDefault(j => j.Page == selected) ?? jobs.FirstOrDefault();
        JobButton.Content = jobs.Count == 0 ? "Activity  ·  Ctrl J" : $"View jobs  ({jobs.Count})";
        CancelCurrent.Visibility = jobs.Count == 1 ? Visibility.Visible : Visibility.Collapsed;
        LiveProgress.Visibility = job is null ? Visibility.Collapsed : Visibility.Visible;
        TrackingButton.Visibility = roots.Count > 0 && jobs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (TrackingButton.IsVisible)
        {
            var snapshot = tracker.Totals;
            var first = snapshot.GetValueOrDefault(roots[0]);
            string total = first?.Duration is { } value ? Duration(value) + (first.Complete ? "" : " partial") : first == null ? "Checking…" : "Unavailable";
            var folder = Path.GetFileName(roots[0]);
            if (folder.Length > 22) folder = folder[..21] + "…";
            TrackingButton.Content = folder + "   " + total + (roots.Count > 1 ? $"   +{roots.Count - 1}" : "");
            TrackingButton.ToolTip = RootStats();
        }
        var archive = state.Paused ? "Archive paused" : state.Running ? $"Archive active   ·   {state.Queued} pending" : "Archive idle";
        StatusLine.Text = DateTimeOffset.Now < noticeUntil ? notice.Replace('\n', ' ') :
            job != null ? $"{job.Record.Action}   ·   {ProgressText(job)}" :
            $"{archive}      /      {roots.Count} tracked folder{(roots.Count == 1 ? "" : "s")}";
        StatusLine.ToolTip = StatusLine.Text;
        if (job != null)
        {
            var p = job.Snapshot;
            LiveProgress.IsIndeterminate = p.Total <= 0;
            if (p.Total > 0) LiveProgress.Value = Math.Clamp(p.Current * 100d / p.Total, 0, 100);
        }
        else LiveProgress.IsIndeterminate = false;
        var icon = (TextBlock)((StackPanel)links["Archive"].Content).Children[0];
        if (state.Running && selected != "Archive" && !SystemParameters.HighContrast) icon.Foreground = Brushes.Aquamarine;
        else icon.ClearValue(TextBlock.ForegroundProperty);
        links["Archive"].ToolTip = $"{archive}   ·   {state.Copied} verified\n{state.Warning}";
    }

    private readonly StackPanel ongoing = new();
    private readonly DataGrid entries = Table();
    private readonly ComboBox stateFilter = new() { Width = 170 };
    private readonly TextBox info = Input();
    private readonly TextBox filter = Input("", 230);
    private readonly Dictionary<LiveJob, (TextBlock Status, ProgressBar Bar)> monitors = [];
    private int rendered = -1;
    private sealed record ActivityItem(JobRecord Record)
    {
        public string Action => Record.Action;
        public string When => Record.Started.ToLocalTime().ToString("g");
        public string State => StateLabel(Record.State);
        public string Elapsed => Record.Finished is { } end ? Duration(end - Record.Started) : "—";
    }
    private FrameworkElement ActivityPage()
    {
        entries.Columns.Add(Column("Started", "When", 154)); entries.Columns.Add(Column("Action", "Action"));
        entries.Columns.Add(Column("Status", "State", 155)); entries.Columns.Add(Column("Elapsed", "Elapsed", 96));
        entries.SelectionChanged += (_, _) =>
        {
            info.Text = entries.SelectedItem is ActivityItem item ? $"{item.Action}   ·   {item.State}\n{item.Record.Context}\n\n{item.Record.Details}" : "";
            info.ScrollToHome();
        };
        stateFilter.Items.Add("All outcomes");
        foreach (var state in Enum.GetValues<JobState>().Where(s => s != JobState.Editing)) stateFilter.Items.Add(StateLabel(state));
        stateFilter.SelectedIndex = 0;
        stateFilter.SelectionChanged += (_, _) => RefreshActivity(true);
        filter.TextChanged += (_, _) => RefreshActivity(true);
        info.IsReadOnly = true; info.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; info.VerticalContentAlignment = VerticalAlignment.Top;
        info.TextWrapping = TextWrapping.Wrap; info.Margin = new(0, 10, 0, 0); info.Padding = new(12);
        var data = new Grid();
        data.RowDefinitions.Add(new RowDefinition { Height = new(1.5, GridUnitType.Star) }); data.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(info, 1); data.Children.Add(entries); data.Children.Add(info);
        var live = Scroll(ongoing); live.MaxHeight = 214;
        var copy = Button("Copy details", () => Copy(info.Text)); copy.Margin = new(0, 22, 0, 0);
        return Split(Stack(live, Row(Field("Filter activity", filter), Field("Status", stateFilter), copy)), data);
    }
    private void RefreshActivity(bool force = false)
    {
        if (rendered != changes || force)
        {
            rendered = changes;
            var prior = (entries.SelectedItem as ActivityItem)?.Record;
            var items = history.Entries.Reverse().Select(r => new ActivityItem(r))
                .Where(i => (stateFilter.SelectedIndex <= 0 || i.State == stateFilter.SelectedItem?.ToString())
                    && (i.Action + " " + i.Record.Context + " " + i.Record.Details).Contains(filter.Text, StringComparison.OrdinalIgnoreCase)).ToArray();
            entries.ItemsSource = items;
            entries.SelectedItem = items.FirstOrDefault(i => prior != null && i.Record.Started == prior.Started && i.Action == prior.Action) ?? items.FirstOrDefault();
            ongoing.Children.Clear(); monitors.Clear();
            foreach (var job in jobs)
            {
                var label = Text("", 13, "Muted"); label.TextWrapping = TextWrapping.NoWrap; label.TextTrimming = TextTrimming.CharacterEllipsis;
                var bar = new ProgressBar { Height = 4, Margin = new(0, 6, 0, 0) }; bar.SetResourceReference(ForegroundProperty, "Solid");
                var dock = new DockPanel();
                var buttons = Row(Button("Open", () => Navigate(job.Page)), Button("Cancel", job.Cancel));
                DockPanel.SetDock(buttons, Dock.Right); dock.Children.Add(buttons); dock.Children.Add(Stack(Text(job.Record.Action, 14, bold: true), label));
                var card = Card(Stack(dock, bar)); card.Padding = new(14, 10, 14, 10); ongoing.Children.Add(card);
                monitors.Add(job, (label, bar));
            }
        }
        foreach (var (job, ui) in monitors)
        {
            var p = job.Snapshot;
            ui.Status.Text = $"{Duration(DateTimeOffset.Now - job.Record.Started)}   ·   {ProgressText(job)}";
            ui.Status.ToolTip = job.Record.Context;
            ui.Bar.IsIndeterminate = p.Total <= 0;
            if (p.Total > 0) ui.Bar.Value = Math.Clamp(p.Current * 100d / p.Total, 0, 100);
        }
    }
    internal void ArchiveChanged(ArchiveRoute? started = null)
    {
        foreach (var route in Archives.Routes)
        {
            var worker = route.Worker;
            var status = worker.Status;
            var id = route.Configuration.Id;
            if ((status.Running || route == started) && !archiveActivities.ContainsKey(id))
            {
                var settings = worker.Settings;
                var record = new JobRecord($"Archive · {route}", string.Join("\n", settings.Sources) + "\n→ " + settings.Destination,
                    DateTimeOffset.Now, null, JobState.Running, "Open Archive for progress and pending clips.");
                archiveActivities[id] = record;
                history.Add(record); Persist();
            }
            if (!status.Running && archiveActivities.Remove(id, out var original))
            {
                var outcome = original with
                {
                    Finished = DateTimeOffset.Now,
                    State = status.Failed > 0 || status.Warning.Length > 0
                    ? JobState.CompletedWithIssues : worker.CancellationToken.IsCancellationRequested ? JobState.Cancelled : JobState.Completed,
                    Details = $"Verified {status.Copied} copies. Already archived {status.AlreadyArchived}. Unchanged {status.Unchanged}. Failed {status.Failed}. Pending {status.Queued}.\n{status.Warning}\nCompleted copies retained. See archive_log_{id:N}.json."
                };
                if (history.Entries.Contains(original)) history.Replace(original, outcome); else history.Add(outcome);
                Persist();
            }
        }
        UpdateStrip();
    }
}



