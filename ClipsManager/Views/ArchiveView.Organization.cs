using System.Windows.Automation;

namespace VideoTrayApp;

internal sealed partial class ArchiveView
{
    private readonly StackPanel organization = new();
    private readonly TextBlock organizationRoot = Ui.Text("", 13, "Muted", true);
    private readonly TextBlock organizationStatus = Ui.Text("", 14);
    private readonly CheckBox recursive = Ui.Check("Include clips from other subfolders");
    private readonly ComboBox monthsToNumber = Choice("Months to number", 155);
    private readonly TextBox reviewFilter = Ui.Input("", 200);
    private readonly DataGrid review = Ui.Table();
    private readonly Dictionary<ArchiveRoute, Preview> previews = [];
    private sealed record Preview(ArchiveMonthPlan? Plan, bool Recursive, string Details);
    private Button confirm = null!;
    private FrameworkElement reviewPanel = null!;
    private ArchiveMonthPlan? selectedPlan;
    private ContextRow[] rows = [];

    private FrameworkElement BuildOrganization()
    {
        var organize = Ui.Button("Organize by month…", async () => await OrganizeAsync());
        var number = Ui.Button("Number by creation time…", async () => await OrganizeAsync(numbering: true));
        organizationRoot.Margin = new Thickness(0, 0, 0, 8);
        var intro = Ui.Card(Ui.Stack(organizationRoot, Ui.Row(organize, recursive),
            Ui.Text("Preview moving loose MP4s into month folders. Skip undated clips, Backup and existing month folders.", 13, "Muted"),
            Ui.Row(number),
            Ui.Text("Preview numbering each month from 1.mp4, earliest recording first. Use the creation time stored in each MP4.", 13, "Muted")));
        number.Margin = new Thickness(0, 12, 0, 4);
        organization.Children.Add(intro);
        organization.Children.Add(organizationStatus);
        organizationStatus.Margin = new Thickness(0, 0, 0, 10);
        AutomationProperties.SetName(review, "Reviewed archive paths");
        AutomationProperties.SetName(reviewFilter, "Filter reviewed paths");
        review.Columns.Add(Ui.Column("Month", "Group", 92));
        review.Columns.Add(Ui.Column("Action", "Action", 85));
        review.Columns.Add(Ui.Column("Original path", "Path"));
        review.Columns.Add(Ui.Column("New path", "Proposed"));
        review.Columns.Add(Ui.Column("Created locally", "Context", 170));
        review.Columns.Add(Ui.Column("Size", "Size", 100));
        review.Height = 248;
        confirm = Ui.Button("Review changes", async () => await ExecuteAsync(), true);
        var filterLabel = Ui.Text("Filter paths", 13, "Muted");
        filterLabel.Margin = new Thickness(0, 0, 9, 0);
        monthsToNumber.Margin = reviewFilter.Margin = new Thickness(0, 0, 10, 6);
        reviewPanel = Ui.Card(Ui.Stack(
            Ui.Row(monthsToNumber, filterLabel, reviewFilter, confirm, Ui.Button("Discard preview", ResetReview)),
            Ui.Text("The text filter only changes what's visible. All reviewed moves or renames are included.", 13, "Muted"),
            FilePanel(review, 90, row =>
            {
                var item = (ContextRow)row;
                return (item.Path, $"{item.Path}\n{item.Action}   ·   {item.Proposed}\n{item.Context}");
            })));
        organization.Children.Add(reviewPanel);
        reviewPanel.Visibility = Visibility.Collapsed;
        monthsToNumber.SelectionChanged += (_, _) => DisplayPlan();
        reviewFilter.TextChanged += (_, _) => FilterReview();
        recursive.Checked += (_, _) => ResetReview();
        recursive.Unchecked += (_, _) => ResetReview();
        return Ui.Scroll(organization);
    }

    private void ResetReview()
    {
        previews.Remove(route);
        RestoreReview();
    }

    private void RestoreReview()
    {
        selectedPlan = null;
        rows = [];
        review.ItemsSource = null;
        reviewFilter.Clear();
        monthsToNumber.Items.Clear();
        reviewPanel.Visibility = Visibility.Collapsed;
        organizationRoot.Text = Destination.Length == 0 ? "Choose an archive destination in Setup."
            : $"Archive destination   ·   {Destination}\nStop this route before organizing its existing files.";
        var preview = previews.GetValueOrDefault(route);
        organizationStatus.Text = preview?.Details ?? "";
        if (preview?.Plan is not { } plan) return;

        reviewPanel.Visibility = Visibility.Visible;
        monthsToNumber.Visibility = plan.Numbering ? Visibility.Visible : Visibility.Collapsed;
        monthsToNumber.Items.Add("All months");
        if (plan.Numbering)
            foreach (var monthName in plan.Moves.Select(m => m.Month).Distinct().OrderDescending(StringComparer.Ordinal))
                monthsToNumber.Items.Add(monthName);
        monthsToNumber.SelectedIndex = 0;
    }

    private void DisplayPlan()
    {
        if (monthsToNumber.SelectedIndex < 0 || previews.GetValueOrDefault(route)?.Plan is not { } plan) return;
        var selected = monthsToNumber.SelectedIndex == 0 ? plan : plan.ForMonth((string)monthsToNumber.SelectedItem);
        selectedPlan = selected;
        rows = selected.Moves.Select(m => m.ReviewRow(selected.Numbering))
            .Concat(selected.Undated.Select(path => new ContextRow(path, "Unknown", "Skip", path, "Leave in place", "No MP4 creation date", "", "")))
            .Concat(selected.OutsideMonth.Select(path => new ContextRow(path, "", "Skip", path, "Leave in place", "Outside folder month", "", "")))
            .ToArray();
        int count = selected.RenameCount;
        confirm.IsEnabled = count != 0;
        confirm.Content = $"Review {count:N0} {(count == 1 ? "change" : "changes")}…";
        organizationStatus.Text = selected.Summary + ClipIdentifier.FormatErrors(selected.Errors.ToList());
        FilterReview();
    }

    private void FilterReview()
    {
        string term = reviewFilter.Text.Trim();
        review.ItemsSource = rows.Where(row => row.Path.Contains(term, StringComparison.OrdinalIgnoreCase)
            || row.Proposed.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    internal async Task OrganizeAsync(bool numbering = false)
    {
        var selected = route;
        if (Worker.Running || busy.Contains(selected)) return;
        bool include = recursive.IsChecked == true;
        string folder = Destination;
        string action = numbering ? "Number archive clips by creation time" : "Organize archive by month";
        try
        {
            if (!Path.IsPathFullyQualified(folder)) throw new ArgumentException("Choose an archive destination in Setup.");
            Manager.ValidateOrganization(selected, folder, SourcePaths());
            SaveIfEditable();
            ReloadRoutes();
            busy.Add(selected);
            ResetReview();
            organizationStatus.Text = "Preparing the preview. Follow progress or cancel in Activity.";
            RefreshStatus();
            ArchiveMonthPlan? plan = null;
            string data = host.DataFolder;
            var result = await host.RunAsync(action + " • Preview", folder, [folder], [], (progress, ct) =>
            {
                plan = numbering ? ArchiveMonthPlan.AnalyzeNumbering(folder, data, progress, ct)
                    : ArchiveMonthPlan.Analyze(folder, data, include, progress, ct);
                return new(plan.RenameCount > 0 ? JobState.ReadyToReview : plan.Errors.Count > 0 ? JobState.CompletedWithIssues : JobState.Completed,
                    plan.Summary + ClipIdentifier.FormatErrors(plan.Errors.ToList()));
            }, analyze: true);
            previews[selected] = new(result.State == JobState.ReadyToReview ? plan : null, include, result.Details);
            if (route == selected) RestoreReview();
        }
        catch (Exception ex) { Ui.Error(ex.Message); }
        finally { busy.Remove(selected); RefreshStatus(); }
    }

    internal async Task ExecuteAsync()
    {
        if (selectedPlan is not { RenameCount: > 0 } plan || Worker.Running || busy.Contains(route)) return;
        var selected = route;
        string action = plan.Numbering ? "Number archive clips by creation time" : "Organize archive by month";
        string verb = plan.Numbering ? "Rename" : "Move";
        string details = $"{plan.Root}\n{plan.Summary}\nAll changes below apply, including rows hidden by the filter. "
            + "Cancellation or failure will attempt to restore the original paths.\n\n"
            + string.Join("\n\n", plan.Moves.Where(move => !move.Unchanged).Select(move => $"{move.File.Path}\n→ {move.Target}"));
        if (!Ui.Confirm(action, details, $"{verb} {plan.RenameCount:N0} reviewed {(plan.RenameCount == 1 ? "clip" : "clips")}")) return;
        try
        {
            Manager.ValidateOrganization(selected, plan.Root, SourcePaths());
            busy.Add(selected);
            ResetReview();
            organizationStatus.Text = "Applying reviewed changes. Follow progress or cancel in Activity.";
            RefreshStatus();
            var result = await host.RunAsync(action, plan.Root, [], [plan.Root], (progress, ct) =>
                new(plan.Errors.Count > 0 ? JobState.CompletedWithIssues : JobState.Completed,
                    plan.Execute(progress, ct) + ClipIdentifier.FormatErrors(plan.Errors.ToList())));
            previews[selected] = new(null, false, result.Details);
            if (route == selected) { ClearCatalog(); RestoreReview(); }
        }
        catch (Exception ex) { Ui.Error(ex.Message); }
        finally { busy.Remove(selected); RefreshStatus(); }
    }
}
