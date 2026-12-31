using System.Globalization;

namespace VideoTrayApp;

internal sealed partial class SearchView : UserControl, IPresetView
{
    private readonly MainWindow host;
    private readonly PresetAction? action;
    private readonly FrameworkElement settings, results;
    private readonly TextBlock hint = Ui.Text("", 13, "Muted");
    private readonly TextBox folder = Ui.Input(), secondary = Ui.Input();
    private readonly CheckBox working = Ui.Check("Use working folder"), recursive = Ui.Check("Include subfolders", true);
    private readonly CheckBox dates = Ui.Check("Creation date"), duration = Ui.Check("Duration");
    private readonly CheckBox unknown = Ui.Check("Include missing dates");
    private readonly DatePicker from = new() { Width = 145, SelectedDate = DateTime.Today };
    private readonly DatePicker through = new() { Width = 145, SelectedDate = DateTime.Today };
    private readonly TextBox timecode = Ui.Input("00:30:00", 105);
    private readonly ComboBox mode = new()
    {
        Width = 215,
        ItemsSource = new[] { "Exact (nearest frame)",
        "Within 5 seconds", "Up to 5 seconds shorter", "Up to 5 seconds longer" },
        SelectedIndex = 0
    };
    private readonly ComboBox output = new() { Width = 185, ItemsSource = new[] { "All matching clips", "One random clip" }, SelectedIndex = 0 };
    private const string All = "All frame rates", Auto = "Automatic (clip FPS)";
    private readonly ComboBox clipRate = new() { Width = 168, IsEditable = true, Text = All };
    private readonly ComboBox timeRate = new() { Width = 192, IsEditable = true, Text = Auto };
    private readonly Button previousResults;
    private SearchScan? scan;
    private bool busy;
    private string lastDestination = "";
    private IdentifyBehavior identifyBehavior = IdentifyBehavior.Move;

    internal SearchView(MainWindow host, PresetAction? action)
    {
        this.host = host;
        this.action = action;
        folder.Text = host.WorkingFolder;
        another = Ui.Button("Pick another", () => Start(SearchAsync));
        toggle = Ui.Button(IsLookup ? "Toggle selection" : "Keep / recycle", ToggleRow);
        add = Ui.Button("Add to compilation", () => Start(AddAsync), true);
        move = Ui.Button("Move selected…", () =>
        {
            string? destination = Ui.BrowseFolder(lastDestination);
            if (destination != null) Start(() => PrepareAsync(destination));
        });
        recycle = Ui.Button(IsLookup ? "Recycle selected…" : "Review recycling…", () => Start(() => PrepareAsync(null)), !IsLookup);
        if (IsLookup) recycle.SetResourceReference(ForegroundProperty, "Danger");
        previousResults = Ui.Button("View results", () =>
        {
            if (scan != null && Request().Context == scan.Request.Context) Show(results!);
            else Message("The settings changed. Start a new search to review these files.");
        });
        previousResults.Visibility = Visibility.Collapsed;
        settings = BuildSettings();
        results = BuildResults();
        Show(settings);
        Loaded += (_, _) => { if (!busy && working.IsChecked == true) folder.Text = host.WorkingFolder; };
    }

    private FrameworkElement BuildSettings()
    {
        var inputs = Ui.Stack();
        if (action.HasValue) inputs.Children.Add(host.PresetBar(action.Value, Capture, ApplyPreset));
        var source = Ui.PathField(action == PresetAction.SeekDuplications ? "Folder A  ·  keep copies here" : "Search folder", folder);
        inputs.Children.Add(source);
        working.Checked += (_, _) => { source.IsEnabled = false; folder.Text = host.WorkingFolder; };
        working.Unchecked += (_, _) => source.IsEnabled = true;
        if (action == PresetAction.IdentifyClip) inputs.Children.Add(Ui.PathField("Reference MP4", secondary, true));
        if (action == PresetAction.SeekDuplications) inputs.Children.Add(Ui.PathField("Folder B  ·  review matching copies", secondary));
        var options = Ui.Row(working);
        if (action is null or PresetAction.SeekDuplications) options.Children.Add(recursive);
        inputs.Children.Add(options);
        var cards = Ui.Stack(Ui.Card(inputs));
        if (action == null) cards.Children.Add(BuildFilters());
        else
        {
            string help = action switch
            {
                PresetAction.IdentifyClip => "Search includes subfolders. Only exact copies appear. The reference and its hard links stay untouched.",
                PresetAction.SeekDuplications => "Only exact copies found in both folders appear. Copies in B are marked for recycling. Shared paths and hard links start as Keep.",
                _ => "Search includes subfolders. Each group keeps its first full path alphabetically. Use Compare folders to choose which copies to keep."
            };
            cards.Children.Add(Ui.Text(help + " You can review all paths before changing files.", 14, "Muted"));
        }
        void ResetRates(object? sender, RoutedEventArgs args) => SetRates([]);
        folder.TextChanged += ResetRates;
        recursive.Checked += ResetRates;
        recursive.Unchecked += ResetRates;
        string label = action switch
        {
            PresetAction.SeekDuplications => "Compare folders",
            PresetAction.RemoveDuplicates => "Find duplicates",
            PresetAction.IdentifyClip => "Find exact copies",
            _ => "Find clips"
        };
        var commands = Ui.Row(Ui.Button(label, () => Start(SearchAsync), true), previousResults);
        if (action == null) commands.Children.Add(output);
        var body = new DockPanel();
        var status = Ui.Scroll(hint);
        status.MaxHeight = 70;
        status.Margin = new Thickness(0, 8, 0, 8);
        var footer = Ui.Stack(status, commands);
        DockPanel.SetDock(footer, Dock.Bottom);
        body.Children.Add(footer);
        body.Children.Add(Ui.Scroll(cards));
        return body;
    }

    private Border BuildFilters()
    {
        var dateFields = Ui.Row(Ui.Field("From", from), Ui.Field("Through", through), unknown);
        var durationFields = Ui.Row(Ui.Field("MM:SS:FF", timecode), Ui.Field("Match", mode), Ui.Field("Timecode FPS", timeRate));
        dateFields.IsEnabled = durationFields.IsEnabled = false;
        dates.Checked += (_, _) => dateFields.IsEnabled = true;
        dates.Unchecked += (_, _) => dateFields.IsEnabled = false;
        duration.Checked += (_, _) => durationFields.IsEnabled = true;
        duration.Unchecked += (_, _) => durationFields.IsEnabled = false;
        var detect = Ui.Button("Detect frame rates", () => Start(DetectAsync));
        detect.VerticalAlignment = VerticalAlignment.Bottom;
        detect.Margin = new Thickness(0, 0, 12, 10);
        var fps = Ui.Row(Ui.Field("Clip FPS", clipRate), detect);
        clipRate.ToolTip = "Pick a detected rate or type an average FPS such as 59.94.";
        timeRate.ToolTip = "Automatic uses each clip's FPS. Unknown FPS works with whole seconds only. Enter a custom rate to override.";
        timecode.ToolTip = "Minutes, seconds and frames";
        System.Windows.Automation.AutomationProperties.SetName(output, "Results to show");
        SetRates([]);
        return Ui.Card(Ui.Stack(Ui.Text("Filters", 16, bold: true),
            Ui.Text("Both dates are inclusive and use the embedded MP4 time in your local time zone.", 13, "Muted"),
            dates, dateFields, duration, durationFields, fps));
    }

    private ActionPreset Capture() => new()
    {
        Action = action!.Value,
        UseWorkingFolder = working.IsChecked == true,
        Target = folder.Text.Trim(),
        ReferenceClip = action == PresetAction.IdentifyClip ? secondary.Text.Trim() : "",
        Destination = lastDestination,
        IdentifyBehavior = identifyBehavior,
        DirectoryB = action == PresetAction.SeekDuplications ? secondary.Text.Trim() : "",
        IncludeSubfolders = recursive.IsChecked == true
    };

    public void ApplyPreset(ActionPreset preset)
    {
        if (busy) { host.Notify("Wait for the current search to finish before applying a preset."); return; }
        if (preset.Action != action) return;
        working.IsChecked = preset.UseWorkingFolder;
        folder.Text = preset.ResolveTarget(host.WorkingFolder);
        secondary.Text = action == PresetAction.IdentifyClip ? preset.ReferenceClip : preset.DirectoryB;
        recursive.IsChecked = action != PresetAction.SeekDuplications || preset.IncludeSubfolders;
        identifyBehavior = preset.IdentifyBehavior;
        lastDestination = preset.Destination;
        ClearScan();
        hint.Text = $"Applied “{preset.Name}”. Review the folders before searching.";
        Show(settings);
    }

    private void Show(FrameworkElement page) => Content = page;

    private async void Start(Func<Task> job)
    {
        if (busy) return;
        busy = true;
        IsEnabled = false;
        try { await job(); }
        catch (Exception ex) { Message(ex.Message); }
        finally { busy = false; IsEnabled = true; }
    }

    private void Message(string message)
    {
        if (Content == settings) hint.Text = message;
        else resultStatus.Text = message;
    }

    private void SetRates(IReadOnlyList<decimal> rates)
    {
        static string Format(decimal value) => value.ToString("0.###", CultureInfo.InvariantCulture);
        string selectedClip = clipRate.Text, selectedTime = timeRate.Text;
        clipRate.ItemsSource = rates.Select(Format).Prepend(All).ToArray();
        timeRate.ItemsSource = rates.Concat([23.976m, 24m, 25m, 29.97m, 30m, 50m, 59.94m, 60m, 120m])
            .Distinct().Order().Select(Format).Prepend(Auto).ToArray();
        clipRate.Text = selectedClip;
        timeRate.Text = selectedTime;
    }

    private static decimal? ReadRate(string text, string fallback)
    {
        text = text.Trim();
        if (string.Equals(text, fallback, StringComparison.OrdinalIgnoreCase)) return null;
        if (decimal.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var rate)
            && rate is >= 0.001m and <= 1000m) return rate;
        throw new ArgumentException($"Choose {fallback} or enter an FPS value from 0.001 to 1000.");
    }

    private static string FullPath(string text, string label)
    {
        var path = text.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException($"Choose a full path for {label}.");
        return Path.GetFullPath(path);
    }

    private string Source() => FullPath(working.IsChecked == true ? host.WorkingFolder : folder.Text, "the search folder");

    private async Task DetectAsync()
    {
        string path = Source();
        bool recurse = recursive.IsChecked == true;
        FrameRateDiscovery? rates = null;
        Message("Reading MP4 frame rates…");
        var result = await host.RunAsync("Detect frame rates", path, [path], [], (progress, ct) =>
        {
            rates = Mp4FrameRate.Discover(path, recurse, progress, ct);
            return new(rates.Errors.Count == 0 ? JobState.Completed : JobState.CompletedWithIssues,
                $"{rates.Rates.Count:N0} rates in {rates.Scanned:N0} clips  ·  {rates.Unknown:N0} unknown  ·  {rates.Errors.Count:N0} errors"
                + "\n" + string.Join(", ", rates.Rates) + "\n" + string.Join("\n", rates.Errors.Take(10)));
        }, true);
        if (rates != null) SetRates(rates.Rates);
        Message(result.Details.Trim());
    }

    private SearchRequest Request()
    {
        string path = Source(), second = "";
        bool recurse = recursive.IsChecked == true;
        var context = $"{path}\nInclude subfolders: {recurse}";
        ClipSeekOptions? filters = null;
        if (action == PresetAction.SeekDuplications)
        {
            second = FullPath(secondary.Text, "folder B");
            context = $"Folder A: {context}\nFolder B: {second}";
        }
        else if (action == PresetAction.IdentifyClip)
        {
            second = FullPath(secondary.Text, "the reference MP4");
            VideoFiles.RequireMp4(second);
            context += "\nReference: " + second;
        }
        else if (action == null)
        {
            DurationQuery? query = null;
            if (duration.IsChecked == true)
            {
                var match = (DurationMatchMode)mode.SelectedIndex;
                query = ReadRate(timeRate.Text, Auto) is { } fps
                    ? DurationQuery.Parse(timecode.Text, fps, match) : DurationQuery.ParseAutomatic(timecode.Text, match);
                context += $"\nDuration: {timecode.Text}  ·  {mode.Text}  ·  {timeRate.Text}";
            }
            bool useDates = dates.IsChecked == true;
            if (useDates && (from.SelectedDate == null || through.SelectedDate == null))
                throw new ArgumentException("Choose both dates or disable the creation date filter.");
            filters = new(useDates ? DateOnly.FromDateTime(from.SelectedDate!.Value) : null,
                useDates ? DateOnly.FromDateTime(through.SelectedDate!.Value) : null,
                query, useDates && unknown.IsChecked == true, output.SelectedIndex == 1, ReadRate(clipRate.Text, All));
            filters.Validate();
            if (useDates) context += $"\nCreated locally {filters.From:yyyy-MM-dd} through {filters.Through:yyyy-MM-dd}  ·  Include missing dates: {filters.IncludeUnknownDates}";
            context += $"\nFPS: {clipRate.Text}  ·  {output.Text}";
        }
        return new(action, path, second, recurse, filters, context, null);
    }

    private void ClearScan()
    {
        scan = null;
        table.ItemsSource = null;
        previousResults.Visibility = Visibility.Collapsed;
    }

    private async Task SearchAsync()
    {
        var request = Content == results && scan != null ? scan.Request : Request();
        bool refreshing = scan?.Request.Context == request.Context;
        if (request.Filters?.OneRandom == true && refreshing)
            request = request with { Previous = scan?.Rows.FirstOrDefault()?.Path };
        Message("Scanning MP4 files… You can work in another tool while this runs.");
        SearchScan? next = null;
        var result = await host.RunAsync(request.Title, request.Context, request.Inputs, [], (progress, ct) =>
        {
            next = request.Run(progress, ct);
            return next.Outcome;
        }, true);
        if (next == null || result.State is JobState.Failed or JobState.Cancelled)
        {
            ClearScan();
            Show(settings);
            Message(result.Details);
            return;
        }
        if (refreshing && scan != null)
        {
            var prior = scan.Rows.ToDictionary(r => r.Path, StringComparer.OrdinalIgnoreCase);
            foreach (var row in next.Rows)
                if (prior.TryGetValue(row.Path, out var old)) row.Restore(old);
        }
        if (!refreshing || request.Filters?.OneRandom == true) filter.Clear();
        scan = next;
        host.RememberPath(request.Folder);
        if (request.Action == PresetAction.SeekDuplications) host.RememberPath(request.Second);
        if (next.Rates != null) SetRates(next.Rates);
        durationColumn.Visibility = request.Filters is { Duration: null } ? Visibility.Collapsed : Visibility.Visible;
        table.ItemsSource = next.Rows;
        FilterRows();
        previousResults.Visibility = Visibility.Visible;
        hint.Text = "Start a new search to apply edits.";
        resultStatus.Text = result.Details;
        Show(results);
    }
}
