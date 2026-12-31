using Forms = System.Windows.Forms;
using static VideoTrayApp.Ui;

namespace VideoTrayApp;

internal partial class MainWindow
{
    private MonthlyBatchSettings monthly = new();
    internal MonthlyBatchSettings Monthly => monthly;
    private DateTimeOffset nextMonthCheck, nextPrune;
    private Task automatic = Task.CompletedTask, pruning = Task.CompletedTask;
    private readonly TextBlock monthlyStatus = Text("", 13, "Muted"), rootDetails = Text("", 13, "Muted");
    private readonly TextBlock updateStatus = Text("Updates are checked only on request.", 14, "Muted");

    private void Tick()
    {
        if (stopping) return;
        ArchiveChanged();
        if (selected == "home") UpdateHome();
        if (selected == "activity") RefreshActivity();
        if (selected == "settings") rootDetails.Text = RootStats();
        if (updating) return;
        if (DateTimeOffset.Now >= nextPrune && pruning.IsCompleted)
        {
            nextPrune = DateTimeOffset.Now.AddHours(1);
            pruning = PruneAsync();
        }
        if (DateTimeOffset.Now >= nextMonthCheck && automatic.IsCompleted && monthly.Enabled)
        {
            nextMonthCheck = DateTimeOffset.Now.AddMinutes(1);
            if (monthly.DueMonth(DateOnly.FromDateTime(DateTime.Today)) is { } month)
            {
                if (Archives.Routes.Any(r => r.Worker.Running && ClipIdentifier.SamePath(r.Worker.Settings.Destination, monthly.ArchiveDirectory)
                    && !r.Worker.ReadyForMonthlyBatch))
                {
                    monthlyStatus.Text = $"Waiting for Archive to finish copying before preparing {month:MMMM yyyy}.";
                    nextMonthCheck = DateTimeOffset.Now.AddSeconds(3);
                }
                else automatic = MonthlyAsync(month);
            }
        }
    }

    private async Task PruneAsync()
    {
        try
        {
            var count = await Task.Run(() => CompilationHistory.Cleanup(lifetime.Token));
            if (!stopping && count > 0 && selected == "history" && PageHost.Content is CompilationHistoryView view)
                await view.ReloadHistoryAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Warn(ex.Message); }
    }
    private async Task MonthlyAsync(DateOnly month)
    {
        monthlyStatus.Text = $"Preparing {month:MMMM yyyy}…";
        var next = new MonthlyBatchSettings
        {
            Enabled = true,
            NextMonth = month.AddMonths(1),
            ArchiveDirectory = monthly.ArchiveDirectory,
            OutputDirectory = monthly.OutputDirectory,
            NotifyOnCompletion = monthly.NotifyOnCompletion
        };
        var result = await RunAsync("Automatic best of the month", $"{month:MMMM yyyy}\n{next.ArchiveDirectory}\n→ {next.OutputDirectory}",
            [next.ArchiveDirectory], [next.OutputDirectory], (progress, ct) =>
            {
                var batch = MonthlyBatchPreparer.PrepareAutomatic(next, month, progress, ct);
                next.Save(DataFolder);
                return JobOutcome.Complete(batch.Summary);
            });
        monthlyStatus.Text = result.Details;
        if (result.State == JobState.Completed) { monthly = next; nextMonthCheck = DateTimeOffset.Now.AddSeconds(1); }
        else nextMonthCheck = DateTimeOffset.Now.AddHours(1);
    }
    private void SetupTray()
    {
        tray.Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? System.Drawing.SystemIcons.Application;
        tray.Text = $"Clips Manager {AppUpdater.CurrentVersion.ToString(3)}";
        tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) Restore(); };
        var menu = new Forms.ContextMenuStrip();
        void Add(string title, Action action) => menu.Items.Add(title, null, (_, _) =>
        {
            if (stopping) return;
            try { action(); } catch (Exception ex) { Error(ex.Message); }
        });
        void Go(string key) { Restore(); Navigate(key); }
        Add("Open Clips Manager", Restore);
        Add("Jobs and activity", () => Go("activity"));
        Add("Archive status", () => Go("Archive"));
        Add("Pause all archives", Archives.Pause);
        Add("Resume all archives", Archives.Resume);
        Add("Stop all archives", async () =>
        {
            try
            {
                await Archives.StopAllAsync(disableResume: true);
                (pages.GetValueOrDefault("Archive") as ArchiveView)?.ReloadSelectedRoute();
                ArchiveChanged();
            }
            catch (Exception e) { Error(e.Message); }
        });
        menu.Items.Add(new Forms.ToolStripSeparator());
        foreach (var tool in Tools.Where(t => t.Group != "" && t.Group != "MANAGE"))
            Add(tool.Title.Replace("&", "&&"), () => Go(tool.Key));
        menu.Items.Add(new Forms.ToolStripSeparator());
        Add("Manage presets", () => Go("presets"));
        Add("Duration tracking", () => { Restore(); SettingsTab(1); });
        Add("Settings", () => Go("settings"));
        Add("Check for updates", () => { Restore(); SettingsTab(3); _ = CheckUpdatesAsync(); });
        Add("Exit", () => _ = ExitAsync());
        menu.Opening += (_, _) =>
        {
            menu.Items[3].Enabled = Archives.Running && !Archives.Status.Paused;
            menu.Items[4].Enabled = Archives.Routes.Any(r => r.Worker.Running && r.Worker.Status.Paused);
            menu.Items[5].Enabled = Archives.Running;
        };
        tray.ContextMenuStrip = menu;
        tray.Visible = true;
        Archives.ArchivingStarted += OnArchiving;
        var log = Path.Combine(DataFolder, "update_error.log");
        try
        {
            if (!File.Exists(log)) return;
            var msg = File.ReadAllText(log);
            msg = msg[..Math.Min(msg.Length, 64000)];
            Warn("An earlier update needs attention. Open Activity for recovery details.");
            updateStatus.Text = msg;
            if (!history.Entries.Any(r => r.Action == "Update recovery" && r.Details == msg))
            {
                history.Add(new("Update recovery", log, DateTimeOffset.Now, DateTimeOffset.Now, JobState.Failed, msg)); Persist();
            }
        }
        catch (Exception ex) { Warn(ex.Message); }
    }
    private void OnArchiving(ArchiveRoute route) => Dispatcher.InvokeAsync(() =>
    {
        if (!stopping && Preferences.ArchiveStartNotifications)
            tray.ShowBalloonTip(3000, "Archiving started", $"{route} is copying from watched folders.", Forms.ToolTipIcon.Info);
    });
    internal async Task DrainAsync()
    {
        stopping = true;
        pulse.Stop(); lifetime.Cancel();
        Heading.Text = "Stopping safely…"; PageHost.IsEnabled = false;
        var work = jobs.Select(job => job.Done.Task).Append(automatic).Append(pruning).Append(tracking).ToList();
        foreach (var job in jobs.ToArray()) job.Cancel();
        work.Add(Archives.StopAllAsync());
        try { await Task.WhenAll(work); }
        catch (Exception e) { Warn(e.Message); }
        ArchiveChanged();
        await Task.Run(tracker.Dispose);
        Archives.ArchivingStarted -= OnArchiving;
        if (!Archives.Running) Archives.Dispose();
        coordinator.Dispose();
        tray.Visible = false; tray.ContextMenuStrip?.Dispose(); tray.Dispose();
        lifetime.Dispose();
    }
    // Keep processing UI continuations during a bounded Windows sign-out drain.
    // Windows remains free to finish logoff if a slow drive takes too long.
    internal void EndSession()
    {
        if (stopping) return;
        SavePreferences();
        var frame = new System.Windows.Threading.DispatcherFrame();
        _ = Task.WhenAny(DrainAsync(), Task.Delay(TimeSpan.FromSeconds(3)))
            .ContinueWith(_ => frame.Continue = false, TaskScheduler.FromCurrentSynchronizationContext());
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }
    internal async Task ExitAsync()
    {
        if (stopping) return;
        SavePreferences();
        await DrainAsync();
        Application.Current.Shutdown();
    }
}

