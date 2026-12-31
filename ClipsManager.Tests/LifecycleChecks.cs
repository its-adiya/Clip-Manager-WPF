using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using static VideoTrayApp.Fixture;

namespace VideoTrayApp;

internal static class LifecycleChecks
{
    internal static async Task Run(MainWindow host, string temp)
    {
        var clips = Directory.CreateDirectory(Path.Combine(temp, "Clips")).FullName;
        var output = Directory.CreateDirectory(Path.Combine(temp, "Output")).FullName;
        var date = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-1).AddDays(10);
        WriteMp4(Path.Combine(clips, "A.mp4"), date.ToUniversalTime(), 20, 3);
        WriteMp4(Path.Combine(clips, "B.mp4"), date.ToUniversalTime(), 30, 4);
        var monthly = host.Monthly;
        monthly.Enabled = true; monthly.ArchiveDirectory = clips; monthly.OutputDirectory = output;
        monthly.NotifyOnCompletion = false;
        var preset = new ActionPreset { Name = "Number my folder", Action = PresetAction.NameByTens, Target = clips, UseWorkingFolder = false };
        var store = new PresetStore { Presets = [preset], Defaults = { [preset.Action] = preset.Id } };
        var file = Path.Combine(host.DataFolder, "presets.json");
        store.Save(file);
        host.Preferences.Destination = "NameByTens";
        host.Start();
        await Wait(() => Visuals<TextBox>(host.PageHost).Any(t => t.Text == clips));
        Assert(File.Exists(Path.Combine(clips, "B.mp4")), "A default preset loads without changing clips.");
        await Wait(() => host.Jobs.Count == 0 && host.Monthly.NextMonth != null);
        var result = Directory.GetDirectories(output).Single();
        Assert(Directory.GetFiles(result, "*.mp4").Length == 2 && Directory.GetFiles(clips, "*.mp4").Length == 2,
            "The automatic monthly job publishes the previous month and keeps both sources.");
        Assert(MonthlyBatchSettings.Load(host.DataFolder).DueMonth(DateOnly.FromDateTime(DateTime.Today)) == null,
            "Monthly completion persists before the next scheduling tick.");
        host.Navigate("presets");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var presets = Visuals<DataGrid>(host.PageHost).Single();
        Assert(presets.Items.Count == 1 && presets.SelectedIndex == 0, "Preset manager loads the saved configuration.");
        void Click(string title) => Visuals<Button>(host.PageHost).Single(b => b.Content as string == title).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click("Always ask");
        Assert(PresetStore.Load(file).DefaultFor(preset.Action) == null, "Always ask removes the saved default.");
        Click("Set as default");
        Assert(PresetStore.Load(file).DefaultFor(preset.Action)?.Id == preset.Id, "Set as default persists the selected preset.");
        Click("Open in tool");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert(host.PageHost.Content is OrganizeView && host.Jobs.Count == 0, "Opening a saved preset doesn't start a job.");

        using var release = new ManualResetEventSlim();
        Task<JobOutcome> Start(string title, string[] read, string[] write) =>
            host.RunAsync(title, clips, read, write, (p, ct) =>
            {
                p.Report(1, 4, "Working");
                if (!release.Wait(12000, ct)) throw new TimeoutException();
                return JobOutcome.Complete("Finished");
            });
        var first = Start("First", [], [clips]);
        var waiting = Start("Waiting", [clips], []);
        var other = Start("Other", [output], []);
        try
        {
            host.Navigate("activity");
            await Wait(() => Visuals<Button>(host.PageHost).Count(b => b.Content as string == "Cancel") == 3);
            await Wait(() => Visuals<TextBlock>(host.PageHost).Any(t => t.Text.Contains("Waiting for access")));
            Assert(Visuals<ProgressBar>(host.PageHost).Count() == 3, "Activity provides individual progress and cancellation for running and queued jobs.");
            host.Close();
            await Wait(() => !host.IsVisible);
            Assert(host.Jobs.Count == 3, "Closing to the tray leaves active and queued jobs intact.");
            Assert(UiPreferences.Load(host.DataFolder, out _).Destination == "activity", "The current page survives a tray close.");
            host.Show();
            host.Jobs.Single(j => j.Record.Action == "Waiting").Cancel();
        }
        finally
        {
            release.Set();
            await Task.WhenAll(first, waiting, other);
        }
        Assert(waiting.Result.State == JobState.Cancelled && first.Result.State == JobState.Completed && other.Result.State == JobState.Completed,
            "Returning to the activity view allows independent cancellation.");
        var broken = Directory.CreateDirectory(Path.Combine(temp, "Broken")).FullName;
        var routes = Path.Combine(broken, "archive_routes.json");
        File.WriteAllText(routes, "{oops");
        using var coordinator = new OperationCoordinator();
        using var manager = new ArchiveManager(coordinator, VideoFiles.CreateExtensions(), broken);
        manager.Add();
        Assert(File.ReadAllText(Directory.GetFiles(broken, "archive_routes.json.corrupt-*.json").Single()) == "{oops",
            "An unreadable archive configuration is backed up before any later route saves.");
    }
}
