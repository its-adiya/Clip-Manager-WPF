using System.Windows.Automation;

namespace VideoTrayApp;

internal sealed partial class ArchiveView
{
    private readonly TextBlock progress = Ui.Text("", 14, "Text", true);
    private readonly ProgressBar percent = new() { Height = 5, Margin = new Thickness(0, 8, 0, 6) };
    private readonly TextBlock stats = Ui.Text("", 13, "Muted");
    private readonly TextBlock routeSummary = Ui.Text("", 13, "Muted");
    private readonly DataGrid pending = Ui.Table();
    private readonly TextBox pendingFilter = Ui.Input("", 245);
    private readonly TextBox log = Details("Archive log, latest 200 events", 180);
    private IReadOnlyList<ArchivePending> pendingSnapshot = [];

    private FrameworkElement BuildMonitor()
    {
        AutomationProperties.SetName(percent, "Current clip progress");
        AutomationProperties.SetName(pending, "Pending clips");
        AutomationProperties.SetName(pendingFilter, "Filter pending clips");
        pending.Columns.Add(Ui.Column("Pending clip", "Path"));
        pending.Columns.Add(Ui.Column("Attempts", "Attempts", 92));
        pending.Columns.Add(Ui.Column("Next check", "Next", 152));
        pending.Columns.Add(Ui.Column("Reason", "Reason"));
        pending.Height = 185;
        pendingFilter.TextChanged += (_, _) => ShowPending();
        var filter = Ui.Text("Filter pending", 13, "Muted", true);
        filter.Margin = new Thickness(0, 0, 10, 0);
        var tools = Ui.Row(filter, pendingFilter);
        tools.Margin = new Thickness(0, 0, 0, 10);
        return Ui.Scroll(Ui.Stack(
            Ui.Card(Ui.Stack(progress, percent, stats)),
            Ui.Card(Ui.Stack(tools, FilePanel(pending, 68, row =>
            {
                var item = (PendingClip)row;
                return (item.Path, $"{item.Path}\n{item.Reason}   ·   Check after {item.Next}");
            }))),
            Ui.Card(Ui.Field("All routes", routeSummary)),
            Ui.Card(Ui.Field("Latest events   ·   UTC   ·   200 most recent", log))));
    }

    private sealed record PendingClip(string Path, int Attempts, string Next, string Reason);

    private void ShowPending()
    {
        string? previous = (pending.SelectedItem as PendingClip)?.Path;
        string term = pendingFilter.Text.Trim();
        var rows = pendingSnapshot.Where(p => p.Path.Contains(term, StringComparison.OrdinalIgnoreCase)
                || p.Reason.Contains(term, StringComparison.OrdinalIgnoreCase))
            .Select(p => new PendingClip(p.Path, p.Attempts, p.NextAttempt.ToLocalTime().ToString("g"), p.Reason)).ToArray();
        pending.ItemsSource = rows;
        pending.SelectedItem = rows.FirstOrDefault(p => p.Path == previous);
    }

    private static string State(ArchiveStatus value) => value.State switch
    {
        ArchiveRuntimeState.WaitingForStableFile => "Settling files",
        ArchiveRuntimeState.WaitingForForegroundWork => "Waiting for other work",
        _ => value.State.ToString()
    };

    internal void RefreshStatus()
    {
        var value = Worker.Status;
        bool locked = busy.Contains(route);
        start.Visibility = value.Running ? Visibility.Collapsed : Visibility.Visible;
        stop.Visibility = retry.Visibility = value.Running ? Visibility.Visible : Visibility.Collapsed;
        pause.Visibility = value.Running && !value.Paused ? Visibility.Visible : Visibility.Collapsed;
        resume.Visibility = value.Running && value.Paused ? Visibility.Visible : Visibility.Collapsed;
        configuration.IsEnabled = start.IsEnabled = organization.IsEnabled = !value.Running && !locked;
        resume.IsEnabled = pause.IsEnabled = retry.IsEnabled = stop.IsEnabled = !locked;
        remove.IsEnabled = Manager.Routes.Count > 1;
        summary.Text = $"{(locked ? value.Running ? "Stopping…" : "Working…" : State(value))}   ·   "
            + $"{value.Queued:N0} pending   ·   {value.Copied:N0} copied and verified   ·   {value.Failed:N0} failed or retrying";
        warning.Text = string.Join("\n", new[] { Manager.LoadWarning, value.Warning,
            value.UnavailableRoots.Length == 0 ? "" : "Reconnect unavailable folders to retry. " + string.Join(", ", value.UnavailableRoots) }
            .Where(s => s.Length != 0).Distinct());
        warning.Visibility = warning.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        if (tabs.SelectedIndex != 1) return;
        progress.Text = value.Current.Length > 0 ? value.Current : value.Running ? State(value) : "No copy in progress";
        percent.Value = Math.Clamp(value.Percent, 0, 100);
        stats.Text = $"{value.AlreadyArchived:N0} already archived and rechecked   ·   {value.Unchanged:N0} unchanged on last scan\n"
            + $"Last successful verification   {value.LastSuccess?.ToLocalTime().ToString("g") ?? "None"}";
        routeSummary.Text = string.Join("\n", Manager.Routes.Select(r =>
        {
            var s = r.Worker.Status;
            return $"{r}   ·   {State(s)}   ·   {s.Queued:N0} pending   ·   {s.Copied:N0} copied   ·   {r.Configuration.Settings.Destination}";
        }));
        string nextLog = string.Join(Environment.NewLine, value.Log.Reverse());
        if (log.Text != nextLog) log.Text = nextLog;
        var next = Worker.Pending;
        if (next.SequenceEqual(pendingSnapshot)) return;
        pendingSnapshot = next;
        ShowPending();
    }

    private static TextBox Details(string label, double height)
    {
        var box = Ui.Input();
        AutomationProperties.SetName(box, label);
        box.IsReadOnly = true;
        box.TextWrapping = TextWrapping.Wrap;
        box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        box.VerticalContentAlignment = VerticalAlignment.Top;
        box.Height = height;
        return box;
    }

    private static FrameworkElement FilePanel(DataGrid table, double height, Func<object, (string Path, string Details)> describe)
    {
        var details = Details("Selected clip details", height);
        details.Text = "Select a clip to see its full path and details.";
        string path = "";
        var actions = Ui.Row(Ui.Button("Open clip", () =>
        {
            VideoFiles.RequireMp4(path);
            Ui.Open(path);
        }), Ui.Button("Open folder", () => Ui.Open(Path.GetDirectoryName(path)!)), Ui.Button("Copy path", () => Ui.Copy(path)));
        actions.Margin = new Thickness(0, 8, 0, 4);
        actions.IsEnabled = false;
        table.SelectionChanged += (_, _) =>
        {
            actions.IsEnabled = table.SelectedItem != null;
            (path, details.Text) = table.SelectedItem == null ? ("", "Select a clip to see its full path and details.") : describe(table.SelectedItem);
        };
        return Ui.Stack(table, actions, details);
    }
}
