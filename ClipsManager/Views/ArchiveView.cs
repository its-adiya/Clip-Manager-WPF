using System.Windows.Automation;
using System.Windows.Threading;

namespace VideoTrayApp;

internal sealed partial class ArchiveView : UserControl, IPresetView
{
    private readonly MainWindow host;
    private ArchiveManager Manager => host.Archives;
    private ArchiveRoute route;
    private ArchiveWorker Worker => route.Worker;
    private readonly HashSet<ArchiveRoute> busy = [];
    private readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromMilliseconds(750) };

    private readonly ComboBox routes = Choice("Archive route", 215);
    private readonly TextBlock summary = Ui.Text("", 14, "Text", true);
    private readonly TextBlock warning = Ui.Text("", 13, "Danger");
    private readonly TabControl tabs = new();
    private readonly Button start, pause, resume, stop, retry, remove;
    private readonly FrameworkElement configuration;
    private readonly TextBox routeName = Ui.Input("", 230);
    private readonly ArchiveSourcePicker sources = new();
    private readonly CheckBox useWorking = Ui.Check("Include the working folder");
    private readonly TextBox destination = Ui.Input();
    private readonly CheckBox preserve = Ui.Check("Preserve original filename");
    private readonly TextBlock capacity = Ui.Text("", 13, "Muted");
    private readonly ComboBox mode = Choice("Archive run mode", 230, "Run once", "Watch continuously", "Recheck all content once");
    private readonly ComboBox speed = Choice("Archive speed", 110, "Fast", "Slow");
    private readonly TextBlock modeHint = Ui.Text("", 13, "Muted");
    private readonly TextBox interval = Ui.Input("", 95), settling = Ui.Input("", 95), bandwidth = Ui.Input("", 95);
    private readonly CheckBox limit = Ui.Check("Limit total I/O");
    private int reconcileSeconds;
    private bool switching;

    internal ArchiveView(MainWindow host)
    {
        this.host = host;
        route = Manager.Routes[0];
        start = Ui.Button("Start", Start, true);
        pause = Ui.Button("Pause", () => { Worker.Pause(); RefreshStatus(); });
        resume = Ui.Button("Resume", () => { Worker.Resume(); RefreshStatus(); }, true);
        stop = Ui.Button("Stop", async () => await StopAsync());
        retry = Ui.Button("Retry scan", () => { Worker.RequestReconciliation(); host.Notify("Archive scan requested."); });
        remove = Ui.Button("Remove route", Remove);
        stop.ToolTip = "Stop this route and turn off automatic startup. Verified copies stay in place.";
        routes.Margin = new Thickness(0, 0, 12, 4);
        routes.SelectionChanged += (_, _) => Switch();
        var commands = Ui.Row(routes, Ui.Button("Add route", Add), start, pause, resume, stop, retry);
        summary.Margin = new Thickness(0, 4, 0, 0);

        configuration = BuildSetup();
        AddTab("Setup", Ui.Scroll(configuration));
        AddTab("Monitor", BuildMonitor());
        AddTab("Catalog", BuildCatalog());
        AddTab("Organize", BuildOrganization());
        tabs.SelectionChanged += (_, e) => { if (e.Source == tabs) RefreshStatus(); };
        var alerts = Ui.Scroll(warning);
        alerts.MaxHeight = 62;
        Content = Ui.Split(Ui.Card(Ui.Stack(commands, summary, alerts)), tabs);
        ReloadRoutes();
        ReloadSelectedRoute();
        tabs.SelectedIndex = Worker.Running ? 1 : 0;

        refresh.Tick += (_, _) => RefreshStatus();
        Loaded += (_, _) => { RefreshStatus(); refresh.Start(); };
        Unloaded += (_, _) => refresh.Stop();
    }

    private void AddTab(string title, FrameworkElement content)
    {
        content.Margin = new Thickness(0, 10, 0, 0);
        tabs.Items.Add(new TabItem { Header = title, Content = content });
    }

    private static ComboBox Choice(string name, double width, params string[] choices)
    {
        var box = new ComboBox { Width = width };
        AutomationProperties.SetName(box, name);
        foreach (var option in choices) box.Items.Add(option);
        if (choices.Length > 0) box.SelectedIndex = 0;
        return box;
    }

    private FrameworkElement BuildSetup()
    {
        AutomationProperties.SetName(routeName, "Archive route name");
        var presets = host.PresetBar(PresetAction.Archive, CapturePreset, ApplyPreset,
            applyDefault: !Worker.Running && Manager.Routes.Count == 1);
        var save = Ui.Button("Save route", SaveRoute);
        var routeActions = Ui.Row(save, remove);
        routeActions.Margin = new Thickness(0, 22, 0, 0);
        var folders = Ui.Card(Ui.Stack(
            Ui.Row(Ui.Field("Route name", routeName), Ui.Field("Mode", mode), Ui.Field("Speed", speed), routeActions),
            modeHint,
            Ui.Field("Source folders   ·   MP4s directly inside each folder", sources),
            useWorking,
            Ui.PathField("Archive destination", destination),
            Ui.Row(preserve, Ui.Button("Check free space", async () => await CheckCapacityAsync()), capacity),
            Ui.Text(ArchivePaths.MonthHelp, 13, "Muted")));
        capacity.Margin = new Thickness(0, 6, 0, 0);
        var advanced = Ui.Row(
            Ui.Field("Interval (seconds)", interval),
            Ui.Field("Settle (seconds)", settling),
            Ui.Field("Slow mode", limit),
            Ui.Field("Limit (MB/s)", bandwidth));
        modeHint.Margin = new Thickness(0, 0, 0, 10);
        var schedule = Ui.Card(Ui.Stack(
            advanced,
            Ui.Text("Slow spaces out clip starts and can cap reads, writes and verification together. Both speeds wait for files to settle.", 13, "Muted")));
        destination.TextChanged += (_, _) =>
        {
            capacity.Text = "";
            ClearCatalog();
            ResetReview();
        };
        sources.PathsChanged += ResetReview;
        useWorking.Checked += (_, _) => ResetReview();
        useWorking.Unchecked += (_, _) => ResetReview();
        mode.SelectionChanged += (_, _) => UpdateSchedule();
        speed.SelectionChanged += (_, _) => UpdateSchedule();
        limit.Checked += (_, _) => UpdateSchedule();
        limit.Unchecked += (_, _) => UpdateSchedule();
        return Ui.Stack(presets, folders, schedule);
    }

    private void UpdateSchedule()
    {
        modeHint.Text = mode.SelectedIndex switch
        {
            1 => "Start keeps this route watching for new clips and resumes it on launch. Stop turns off automatic startup.",
            2 => "Read every source and archive clip to check integrity, even if previously verified.",
            _ => "Copy and verify new clips once. Skip unchanged clips after checking file metadata."
        };
        interval.IsEnabled = limit.IsEnabled = speed.SelectedIndex == 1;
        bandwidth.IsEnabled = limit.IsEnabled && limit.IsChecked == true;
    }

    private void ReloadRoutes()
    {
        switching = true;
        try
        {
            routes.ItemsSource = Manager.Routes.ToArray();
            routes.SelectedItem = route;
        }
        finally { switching = false; }
    }

    private void Switch()
    {
        if (switching || routes.SelectedItem is not ArchiveRoute next || next == route) return;
        try
        {
            if (SaveForSwitch()) SelectRoute(next);
            else ReloadRoutes();
        }
        catch (Exception ex)
        {
            ReloadRoutes();
            Ui.Error(ex.Message);
        }
    }

    private void SelectRoute(ArchiveRoute next)
    {
        route = next;
        ReloadRoutes();
        ReloadSelectedRoute();
        tabs.SelectedIndex = busy.Contains(route) ? 3 : Worker.Running ? 1 : 0;
    }

    internal void ReloadSelectedRoute()
    {
        // Rehydrating form fields triggers the same invalidation as user edits.
        // Keep this route's completed preview across route switches.
        var saved = previews.GetValueOrDefault(route);
        routeName.Text = route.Configuration.Name;
        Apply(Worker.Running ? Worker.Settings : route.Configuration.Settings);
        if (saved is not null && !Worker.Running)
        {
            recursive.IsChecked = saved.Recursive;
            previews[route] = saved;
            RestoreReview();
        }
        ClearCatalog();
        RefreshStatus();
    }

    private void Add()
    {
        if (!SaveForSwitch()) return;
        SelectRoute(Manager.Add());
        routeName.Focus();
        routeName.SelectAll();
    }

    private bool SaveForSwitch()
    {
        try { SaveIfEditable(); return true; }
        catch (Exception ex)
        {
            return Ui.Confirm("Discard unsaved route edits?", $"Could not save “{route}”. {ex.Message}\n\nDiscard these edits and switch routes? Cancel to keep editing.", "Discard edits");
        }
    }

    private void Remove()
    {
        if (!Ui.Confirm("Remove archive route?", $"Remove “{route}” from Clips Manager? All archived files and the catalog will stay in place.", "Remove route")) return;
        Manager.Remove(route);
        previews.Remove(route);
        SelectRoute(Manager.Routes[0]);
    }

    private void SaveIfEditable()
    {
        if (!Worker.Running && !busy.Contains(route))
            Manager.Save(route, ReadSettings(), routeName.Text);
    }

    private void SaveRoute()
    {
        SaveIfEditable();
        ReloadRoutes();
        host.Notify("Route saved. Choose Start when you're ready to copy clips.");
    }

    private List<string> SourcePaths()
    {
        var paths = sources.Paths;
        if (useWorking.IsChecked == true)
        {
            if (string.IsNullOrWhiteSpace(host.WorkingFolder))
                throw new InvalidOperationException("Choose a working folder first, or clear Include the working folder.");
            paths.Insert(0, host.WorkingFolder);
        }
        return paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private string Destination => destination.Text.Trim().Trim('"');

    private ArchiveSettings ReadSettings()
    {
        static int Number(TextBox input, string label, int minimum, int maximum)
        {
            if (!int.TryParse(input.Text, out int value) || value < minimum || value > maximum)
                throw new ArgumentException($"{label} must be a whole number from {minimum:N0} to {maximum:N0}.");
            return value;
        }

        var paths = SourcePaths();
        foreach (string path in paths.Append(Destination))
            if (path.Length > 0 && !Path.IsPathFullyQualified(path))
                throw new ArgumentException("Choose a full folder path for " + path);
        return new ArchiveSettings
        {
            Sources = paths,
            Destination = Destination,
            WatchContinuously = mode.SelectedIndex == 1,
            VerifyExistingContent = mode.SelectedIndex == 2,
            Speed = speed.SelectedIndex == 0 ? ArchiveSpeed.Fast : ArchiveSpeed.Slow,
            PreserveOriginalName = preserve.IsChecked == true,
            IntervalSeconds = Number(interval, "Interval", 0, 86400),
            SettlingSeconds = Number(settling, "Settling time", 0, 3600),
            MegabytesPerSecond = limit.IsChecked == true ? Number(bandwidth, "I/O limit", 1, 10000) : null,
            ReconcileSeconds = reconcileSeconds
        };
    }

    internal void Apply(ArchiveSettings settings)
    {
        ResetReview();
        recursive.IsChecked = useWorking.IsChecked = false;
        sources.Paths = settings.Sources;
        destination.Text = settings.Destination;
        preserve.IsChecked = settings.PreserveOriginalName;
        mode.SelectedIndex = settings.WatchContinuously ? 1 : settings.VerifyExistingContent ? 2 : 0;
        speed.SelectedIndex = settings.Speed == ArchiveSpeed.Fast ? 0 : 1;
        interval.Text = settings.IntervalSeconds.ToString();
        settling.Text = settings.SettlingSeconds.ToString();
        limit.IsChecked = settings.MegabytesPerSecond.HasValue;
        bandwidth.Text = (settings.MegabytesPerSecond ?? 20).ToString();
        reconcileSeconds = settings.ReconcileSeconds;
        UpdateSchedule();
    }

    private ActionPreset CapturePreset()
    {
        var settings = ReadSettings();
        return new ActionPreset
        {
            Action = PresetAction.Archive,
            UseWorkingFolder = useWorking.IsChecked == true,
            ArchiveSources = sources.Paths,
            Destination = settings.Destination,
            ArchiveSpeed = settings.Speed,
            ArchivePreserveOriginalName = settings.PreserveOriginalName,
            ArchiveIntervalSeconds = settings.IntervalSeconds,
            ArchiveSettlingSeconds = settings.SettlingSeconds,
            ArchiveMegabytesPerSecond = settings.MegabytesPerSecond
        };
    }

    public void ApplyPreset(ActionPreset preset)
    {
        if (Worker.Running || busy.Contains(route))
        {
            host.Notify("Stop this route and finish organizing it before applying a preset.");
            return;
        }
        var settings = preset.ArchiveConfiguration(host.WorkingFolder);
        if (preset.UseWorkingFolder) settings.Sources = preset.ArchiveSources;
        Apply(settings);
        useWorking.IsChecked = preset.UseWorkingFolder;
        tabs.SelectedIndex = 0;
        host.Notify("Preset applied. Review the folders and choose Start to run once.");
    }

    private void Start()
    {
        Manager.Start(route, ReadSettings(), routeName.Text);
        host.ArchiveChanged(route);
        ResetReview();
        ClearCatalog();
        ReloadRoutes();
        tabs.SelectedIndex = 1;
        RefreshStatus();
    }

    internal async Task StopAsync()
    {
        var selected = route;
        if (!busy.Add(selected)) return;
        try
        {
            RefreshStatus();
            await Manager.StopAsync(selected, disableResume: true);
            if (selected == route) ReloadSelectedRoute();
            host.ArchiveChanged();
        }
        catch (Exception ex) { Ui.Error("Could not stop the archive route. " + ex.Message); }
        finally { busy.Remove(selected); RefreshStatus(); }
    }

    private async Task CheckCapacityAsync()
    {
        string path = Destination;
        if (!Path.IsPathFullyQualified(path)) { capacity.Text = "Choose a destination first."; return; }
        capacity.Text = "Checking…";
        try
        {
            string result = await Task.Run(() =>
            {
                if (!Directory.Exists(path)) return "Destination unavailable. Reconnect the drive to check again.";
                var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!);
                return $"{Ui.FormatSize(drive.AvailableFreeSpace)} free   ·   Checked {DateTime.Now:t}";
            });
            if (path == Destination) capacity.Text = result;
        }
        catch (Exception ex) { if (path == Destination) capacity.Text = "Capacity unknown. " + ex.Message; }
    }
}
