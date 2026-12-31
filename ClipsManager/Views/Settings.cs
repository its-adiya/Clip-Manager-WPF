using Microsoft.Win32;
using System.Diagnostics;
using static VideoTrayApp.Ui;

namespace VideoTrayApp;

internal partial class MainWindow
{
    private readonly TabControl settingsTabs = new();
    internal void SettingsTab(int index) { Navigate("settings"); settingsTabs.SelectedIndex = index; }
    private FrameworkElement SettingsPage()
    {
        void Tab(string title, UIElement content) => settingsTabs.Items.Add(new TabItem { Header = title, Content = Scroll(content) });
        CheckBox Preference(string title, bool current, Action<bool> set)
        {
            var box = Check(title, current);
            box.Click += (_, _) => { set(box.IsChecked == true); Preferences.SetupDismissed = true; SavePreferences(); };
            return box;
        }
        var theme = new ComboBox { ItemsSource = new[] { "System", "Light", "Dark" }, SelectedIndex = (int)Preferences.Theme, Width = 176, HorizontalAlignment = HorizontalAlignment.Left };
        theme.SelectionChanged += (_, _) => { Preferences.Theme = (AppTheme)theme.SelectedIndex; App.Theme(Preferences.Theme); SavePreferences(); };
        const string runKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        var startup = Check("Start Clips Manager with Windows");
        var startupInfo = Text("", 13, "Muted");
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(runKey);
            string? current = (key?.GetValue("ClipsManager") ?? key?.GetValue("VideoTrayApp")) as string;
            startup.IsChecked = current?.Trim('"').Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase) == true;
            if (current != null && startup.IsChecked == false)
                startupInfo.Text = "A different copy is registered at startup. Enabling startup here will switch to this copy.";
        }
        catch (Exception e) { startup.IsEnabled = false; startupInfo.Text = e.Message; }
        startup.Click += (_, _) =>
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(runKey, true);
                if (startup.IsChecked == true) key.SetValue("ClipsManager", "\"" + Environment.ProcessPath + "\"");
                else key.DeleteValue("ClipsManager", false);
                key.DeleteValue("VideoTrayApp", false);
                startupInfo.Text = "";
            }
            catch (Exception e) { startup.IsChecked = startup.IsChecked != true; startupInfo.Text = e.Message; }
        };
        Tab("General", Stack(
            Card(Stack(Field("Appearance", theme), Text("Windows high contrast takes priority over the app theme.", 13, "Muted"))),
            Card(Stack(Text("Startup & system tray", 16, bold: true), startup, startupInfo,
                Preference("Launch into the tray", Preferences.LaunchIntoTray, v => Preferences.LaunchIntoTray = v),
                Preference("Close the window to the tray", Preferences.CloseToTray, v => Preferences.CloseToTray = v),
                Text("Use Exit in the tray to cancel jobs safely and stop all archive routes.", 13, "Muted"))),
            Card(Stack(Text("Notifications", 16, bold: true),
                Preference("Notify me when an operation finishes", Preferences.Notifications, v => Preferences.Notifications = v),
                Preference("Notify me when watched archiving starts", Preferences.ArchiveStartNotifications, v => Preferences.ArchiveStartNotifications = v))),
            Row(Button("Manage presets", () => Navigate("presets")), Button("Open working folder settings", () => Navigate("home")))));
        var folders = new ArchiveSourcePicker { Paths = roots };
        var trackingButtons = Row();
        async Task SetTracking(bool save)
        {
            trackingButtons.IsEnabled = false;
            try
            {
                if (save)
                {
                    if (folders.Paths.Any(p => !Path.IsPathFullyQualified(p))) throw new ArgumentException("Choose a full path for every tracking folder.");
                    var next = WatchFolderSettings.Normalize(folders.Paths);
                    WatchFolderSettings.Save(DataFolder, next); roots = next; folders.Paths = next;
                }
                var snapshot = roots;
                await tracking;
                tracking = Task.Run(() => tracker.SetFolders(snapshot));
                await tracking;
                Notify(save ? "Tracking folders saved." : "Checking tracked folders…");
            }
            catch (Exception ex) { Error(ex.Message); }
            finally { trackingButtons.IsEnabled = true; }
        }
        trackingButtons.Children.Add(Button("Save tracking roots", async () => await SetTracking(true), true));
        trackingButtons.Children.Add(Button("Refresh", async () => await SetTracking(false)));
        Tab("Duration tracking", Stack(Card(Stack(Field("Folders to track", folders), trackingButtons,
            Text("Each folder and its immediate subfolders get a total-duration marker such as 90M30S.txt. Remove all paths and save to stop tracking.", 13, "Muted"))),
            Card(Stack(Text("Playback totals", 16, bold: true), rootDetails))));
        var auto = Check("Prepare each completed month automatically", monthly.Enabled);
        var notify = Check("Notify me with the clip count and playback duration", monthly.NotifyOnCompletion);
        var source = Input(monthly.ArchiveDirectory); var output = Input(monthly.OutputDirectory);
        monthlyStatus.Text = monthly.Enabled ? $"Next month to prepare   {monthly.NextMonth:MMMM yyyy}" : "Automatic preparation is off.";
        var saveMonthly = Button("Save monthly settings", () =>
        {
            if (!automatic.IsCompleted) throw new InvalidOperationException("Wait for the monthly job to finish before changing its settings.");
            var next = new MonthlyBatchSettings { Enabled = auto.IsChecked == true, NotifyOnCompletion = notify.IsChecked == true, ArchiveDirectory = source.Text.Trim(), OutputDirectory = output.Text.Trim() };
            if (next.Enabled || next.ArchiveDirectory.Length > 0 && next.OutputDirectory.Length > 0) next.Validate(false);
            if (string.Equals(next.ArchiveDirectory, monthly.ArchiveDirectory, StringComparison.OrdinalIgnoreCase) && string.Equals(next.OutputDirectory, monthly.OutputDirectory, StringComparison.OrdinalIgnoreCase))
                next.NextMonth = monthly.NextMonth;
            if (next.Enabled) next.NextMonth ??= MonthlyBatchSettings.MonthStart(DateOnly.FromDateTime(DateTime.Today)).AddMonths(-1);
            next.Save(DataFolder); monthly = next; nextMonthCheck = default;
            monthlyStatus.Text = monthly.Enabled ? $"Next month to prepare   {monthly.NextMonth:MMMM yyyy}" : "Automatic preparation is off.";
            RememberPath(next.ArchiveDirectory); RememberPath(next.OutputDirectory); Notify("Monthly settings saved.");
        }, true);
        Tab("Best of the month", Card(Stack(auto, notify, PathField("Archive directory", source), PathField("Output directory", output),
            Text("Starts with the previous month and catches up while the app is running. Uses embedded MP4 dates. Months with no dated clips are recorded as checked.", 13, "Muted"),
            Row(saveMonthly, Button("Prepare manually", () => Navigate("monthly"))), monthlyStatus)));
        install = Button("Download and install…", async () => await InstallAsync()); install.IsEnabled = false;
        Tab("Updates", Card(Stack(Text($"Clips Manager  {AppUpdater.CurrentVersion.ToString(3)}", 18, bold: true),
            Row(Button("Check for updates", async () => await CheckUpdatesAsync(), true), install,
                Button("View GitHub releases", () => Process.Start(new ProcessStartInfo(AppUpdater.ReleasesUrl) { UseShellExecute = true }))),
            updateStatus)));
        Tab("About", Card(Stack(Text($"Clips Manager  {AppUpdater.CurrentVersion.ToString(3)}", 20, bold: true), Text("Windows x64   /   .NET 10   /   WPF", 14, "Muted"),
            Text(DataFolder), Row(Button("Open data and logs", () => { Directory.CreateDirectory(DataFolder); Open(DataFolder); }),
            Button("Open archive", () => Navigate("Archive"))))));
        return settingsTabs;
    }
    private UpdateCheckResult? available;
    private Button? install;
    private bool checking;
    private async Task CheckUpdatesAsync()
    {
        if (checking || updating || stopping) return;
        checking = true; updateStatus.Text = "Checking for updates…";
        if (install != null) install.IsEnabled = false;
        try
        {
            available = await AppUpdater.CheckForUpdateAsync(lifetime.Token);
            updateStatus.Text = available.UpdateAvailable ? $"Version {available.LatestVersion?.ToString(3)} is available." : "You're up to date.";
            if (install != null) install.IsEnabled = available.UpdateAvailable;
        }
        catch (Exception e) { updateStatus.Text = e.Message; }
        finally { checking = false; }
    }
    private async Task InstallAsync()
    {
        if (stopping || updating || available is not { UpdateAvailable: true } update) return;
        if (jobs.Count > 0) { updateStatus.Text = "Finish or cancel active jobs before installing an update."; return; }
        if (!Confirm("Install update", $"Download version {update.LatestVersion?.ToString(3)}, stop archive routes and restart Clips Manager?", "Install and restart")) return;
        if (jobs.Count > 0) { updateStatus.Text = "A job started during review. Try again when it finishes."; return; }
        updating = true;
        var result = await RunAsync("Install update", Environment.ProcessPath!, [], [], (progress, ct) =>
        {
            string download = AppUpdater.DownloadUpdateAsync(update.DownloadUrl!, update.LatestVersion!, (bytes, total) =>
            {
                if (total is > 0) progress.Report((int)(bytes * 100 / total.Value), 100, "Downloading…");
                else progress.SetIndeterminate($"Downloading   {bytes / 1_000_000d:0.0} MB");
            }, ct).GetAwaiter().GetResult();
            progress.SetIndeterminate("Stopping archive routes…");
            Dispatcher.InvokeAsync(async () =>
            {
                GetPage("Archive").IsEnabled = false;
                await Archives.StopAllAsync();
            }).Task.Unwrap().GetAwaiter().GetResult();
            ct.ThrowIfCancellationRequested();
            AppUpdater.ApplyUpdate(download, DataFolder);
            return JobOutcome.Complete("Restarting to update.");
        });
        if (stopping) return;
        if (result.State == JobState.Completed) await ExitAsync();
        else
        {
            updating = false; updateStatus.Text = result.Details;
            if (pages.TryGetValue("Archive", out var page)) page.IsEnabled = true;
            Warn(Archives.ResumeSaved());
        }
    }
}

