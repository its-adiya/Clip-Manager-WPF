namespace VideoTrayApp;

internal sealed partial class SearchView
{
    internal async Task PrepareAsync(string? destination)
    {
        if (scan is not { Blocked: false } current) return;
        var paths = current.Rows.Where(r => r.Marked).Select(r => r.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (paths.Count == 0) return;
        string title = destination == null ? "Recycle clips" : "Move clips";
        string quantity = paths.Count == 1 ? "1 clip" : $"{paths.Count:N0} clips";
        string context = current.Request.Context + $"\nSelected: {quantity}"
            + (destination == null ? "\nWindows Recycle Bin" : "\nMove to: " + destination);
        string[] reads = destination == null ? current.Request.Inputs : [.. current.Request.Inputs, destination];
        SearchChange? change = null;
        Message("Checking the selection and preparing exact paths…");
        var prepared = await host.RunAsync(title + " · Review", context, reads, [], (progress, token) =>
        {
            change = current.Prepare(paths, destination, progress, token);
            return new(JobState.ReadyToReview, $"{quantity} ready to review.");
        }, true);
        if (prepared.State != JobState.ReadyToReview || change == null)
        {
            Message(prepared.Details);
            return;
        }
        var warning = host.Archives.Routes.Any(route => route.Worker.Running && paths.Any(path =>
            ArchivePaths.Contains(route.Worker.Settings.Destination, path)))
            ? "\nA watched archive may recopy these clips if the originals are still available." : "";
        string verb = destination == null ? "Recycle" : "Move";
        string effects = destination == null
            ? "Only the listed copies will go to the Windows Recycle Bin."
            : "Only the listed copies will move. Existing files will stay in place.";
        string summary = $"{quantity}, including selections hidden by filters  ·  {change.Changes.Sum(r => r.Bytes):N0} bytes\n"
            + effects + " " + change.Recovery + warning;
        var exact = Ui.Input(context + "\n\n" + string.Join("\n\n", change.Changes.Select(row =>
            $"{row.Action}  {row.Path}\n{(destination == null ? "" : "To  ")}{row.Proposed}")));
        exact.IsReadOnly = true;
        exact.TextWrapping = TextWrapping.Wrap;
        exact.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        exact.VerticalContentAlignment = VerticalAlignment.Top;
        exact.Margin = new Thickness(0, 14, 0, 14);
        System.Windows.Automation.AutomationProperties.SetName(exact, "Exact paths and actions");
        var cancel = Ui.Button("Cancel", () =>
        {
            Show(results);
            Message("Review cancelled. Your selection is unchanged.");
        });
        var run = Ui.Button($"{verb} {quantity}", () => Start(() =>
            ExecuteAsync(current, change, paths, title, context)), true);
        var actions = Ui.Row(cancel, run);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        var review = new DockPanel();
        DockPanel.SetDock(actions, Dock.Bottom);
        review.Children.Add(actions);
        review.Children.Add(Ui.Split(Ui.Stack(Ui.Text(destination == null ? "Review files to recycle" : "Review files to move", 19, bold: true),
            Ui.Text(summary)), exact));
        // A queued scan can finish while another tool is active. Keep the review
        // in this page so it never interrupts or captures input from that tool.
        Show(review);
    }

    private async Task ExecuteAsync(SearchScan current, SearchChange change, IReadOnlySet<string> paths,
        string title, string context)
    {
        if (scan != current) return;
        Show(results);
        Message("Applying reviewed changes…");
        var request = current.Request;
        string[] reads = current.Identify == null ? [] : [request.Second];
        string[] writes = current.Comparison != null ? [request.Folder, request.Second]
            : change.Destination is { } target ? [request.Folder, target] : [request.Folder];
        var outcome = await host.RunAsync(title, context, reads, writes, change.Execute);
        if (outcome.State == JobState.Completed && current.Comparison == null && current.Cleanup == null)
        {
            if (change.Destination != null)
            {
                lastDestination = change.Destination;
                host.RememberPath(lastDestination);
            }
            var remaining = current.Rows.Where(row => !paths.Contains(row.Path)).ToArray();
            var identified = current.Identify is { } match
                ? match with { Matches = match.Matches.Where(f => !paths.Contains(f.Path)).ToArray() } : null;
            scan = current with { Rows = remaining, Identify = identified };
            table.ItemsSource = remaining;
            FilterRows();
        }
        else
        {
            // Incomplete operations and consumed duplicate plans require fresh identities.
            ClearScan();
            Show(settings);
        }
        Message(outcome.Details);
    }
}
