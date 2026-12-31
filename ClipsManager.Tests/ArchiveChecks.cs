using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using static VideoTrayApp.Fixture;

namespace VideoTrayApp;

internal static class ArchiveChecks
{
    internal static async Task Run(MainWindow host, string temp)
    {
        string Folder(string name) => Directory.CreateDirectory(Path.Combine(temp, name)).FullName;
        await InterruptedDiscovery(Folder("Discovery"));
        string source = Folder("Incoming"), destination = Folder("Archive");
        string original = Path.Combine(source, "sample.MP4"), copy = Path.Combine(destination, "2026-12", "sample.MP4");
        string renamed = Path.Combine(destination, "2026-12", "1.MP4");
        WriteMp4(original, new DateTime(2026, 12, 7), 5, 12);
        File.WriteAllText(Path.Combine(source, "ignored.mov"), "leave this file in place");

        host.Navigate("Archive");
        var page = (ArchiveView)host.PageHost.Content;
        await Wait(() => Visuals<TabControl>(page).Any());
        var tabs = Visuals<TabControl>(page).Single();
        var routes = Visuals<ComboBox>(page).Single(c => AutomationProperties.GetName(c) == "Archive route");
        var manager = host.Archives;
        var first = (ArchiveRoute)routes.SelectedItem;
        void Click(string text)
        {
            var button = Visuals<Button>(page).Single(b => b.Content as string == text);
            if (!button.IsEnabled || !button.IsVisible) throw new InvalidOperationException("Unavailable archive command " + text);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            page.UpdateLayout();
        }
        void Tab(string name)
        {
            tabs.SelectedItem = tabs.Items.OfType<TabItem>().Single(t => t.Header as string == name);
            page.UpdateLayout();
        }

        try
        {
            page.ApplyPreset(new ActionPreset
            {
                Action = PresetAction.Archive,
                ArchiveSources = [source, source],
                Destination = destination,
                ArchiveSpeed = ArchiveSpeed.Fast,
                ArchivePreserveOriginalName = true,
                UseWorkingFolder = false,
                ArchiveSettlingSeconds = 0
            });
            var mode = Visuals<ComboBox>(page).Single(c => AutomationProperties.GetName(c) == "Mode");
            Assert(!first.Worker.Running && mode.SelectedIndex == 0 && !File.Exists(copy),
                "An archive preset fills the setup without starting its route.");
            mode.SelectedIndex = 1;
            Click("Start");
            await Wait(() => first.Worker.Status.Copied == 1, "First archive did not copy the fixture.");
            Assert(File.ReadAllBytes(original).SequenceEqual(File.ReadAllBytes(copy))
                && first.Worker.Settings.Sources.Count == 1 && Directory.GetFiles(destination, "*", SearchOption.AllDirectories).Length == 1,
                "A watched archive deduplicates roots, verifies direct MP4s and preserves original names.");

            Click("Add route");
            var second = (ArchiveRoute)routes.SelectedItem;
            string other = Folder("Other source");
            WriteMp4(Path.Combine(other, "clip.mp4"), default, 3, 14);
            page.Apply(new ArchiveSettings
            {
                Sources = [other],
                Destination = Folder("Other archive"),
                WatchContinuously = true,
                Speed = ArchiveSpeed.Fast,
                SettlingSeconds = 0
            });
            Click("Start");
            await Wait(() => second.Worker.Status.Copied == 1, "Second archive did not copy the fixture.");
            Assert(first.Worker.Running && second.Worker.Running, "Two archive watches run at once.");

            // Hold the first destination and verify that an unrelated route continues to make progress.
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var holding = host.RunAsync("Archive scheduling test", destination, [], [destination], (_, token) =>
            {
                entered.Set();
                if (!release.Wait(TimeSpan.FromSeconds(20), token)) throw new TimeoutException("Archive test timed out.");
                return JobOutcome.Complete("Released destination.");
            });
            try
            {
                await Wait(() => entered.IsSet);
                WriteMp4(Path.Combine(other, "concurrent.mp4"), default, 9, 15);
                second.Worker.RequestReconciliation();
                await Wait(() => second.Worker.Status.Copied == 2, "Independent route did not copy during a foreground job.");
                Assert(first.Worker.Status.State == ArchiveRuntimeState.WaitingForForegroundWork && !holding.IsCompleted,
                    "Only the conflicting archive pauses while a foreground job holds its destination.");
            }
            finally { release.Set(); await holding; }

            routes.SelectedItem = first;
            Click("Pause");
            Assert(first.Worker.Status.Paused && !second.Worker.Status.Paused, "Pause only affects the selected route.");
            Click("Resume");
            await page.StopAsync();
            Assert(!first.Worker.Running && !first.Configuration.ResumeOnStartup && second.Worker.Running,
                "Stopping a route disables its automatic startup and leaves the other watch active.");

            Tab("Organize");
            await page.OrganizeAsync(numbering: true);
            page.UpdateLayout();
            var review = Visuals<DataGrid>(page).Single();
            Assert(review.Items.Count == 1 && review.Items[0] is ContextRow row && row.Path == copy && row.Proposed == renamed,
                "Numbering previews the original and destination paths.");
            await Confirm("Number archive clips by creation time", copy, renamed, accept: false);
            Assert(File.Exists(copy) && !File.Exists(renamed), "Cancelling the confirmation leaves the archive unchanged.");
            routes.SelectedItem = second;
            routes.SelectedItem = first;
            Tab("Organize");
            await Confirm("Number archive clips by creation time", copy, renamed, accept: true);
            Assert(File.Exists(renamed) && File.Exists(original) && !File.Exists(copy),
                "The preview survives switching routes and numbering changes only the archived copy.");

            string loose = Path.Combine(destination, "loose.mp4"), organized = Path.Combine(destination, "2026-11", "loose.mp4");
            WriteMp4(loose, new DateTime(2026, 11, 7), 7, 15);
            await page.OrganizeAsync();
            await Confirm("Organize archive by month", loose, organized, accept: true);
            Assert(File.Exists(organized) && !File.Exists(loose), "Loose files move to the reviewed recording month.");

            Tab("Catalog");
            await page.LoadCatalogAsync();
            var catalog = Visuals<DataGrid>(page).Single();
            Assert(catalog.Items.Count == 2, "The catalog tracks both moved and numbered files.");
            var month = Visuals<ComboBox>(page).Single(c => AutomationProperties.GetName(c) == "Catalog month");
            month.SelectedItem = "2026-12";
            catalog.SelectedIndex = 0;
            Assert(catalog.Items.Count == 1 && Visuals<TextBox>(page).Any(t => t.Text.Contains(original) && t.Text.Contains(renamed)),
                "Catalog month filtering preserves source provenance after renaming.");
        }
        finally
        {
            await manager.StopAllAsync(disableResume: true);
            host.ArchiveChanged();
            page.ReloadSelectedRoute();
        }

        async Task Confirm(string title, string before, string after, bool accept)
        {
            bool inspected = false;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            timer.Tick += (_, _) =>
            {
                var window = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.Title == title);
                if (window == null) return;
                inspected = Visuals<TextBox>(window).Any(t => t.Text.Contains(before) && t.Text.Contains(after));
                window.DialogResult = inspected && accept;
            };
            timer.Start();
            try { await page.ExecuteAsync(); }
            finally { timer.Stop(); }
            Assert(inspected, $"The {title} dialog lists exact paths before changes.");
        }
    }

    // Force a foreground read between advancing the source scan and checking
    // the second file's verification receipt. A run-once route has no watcher
    // to rediscover a file missed during this transition.
    private static async Task InterruptedDiscovery(string root)
    {
        string source = Directory.CreateDirectory(Path.Combine(root, "Source")).FullName;
        string target = Directory.CreateDirectory(Path.Combine(root, "Target")).FullName;
        WriteMp4(Path.Combine(source, "a.mp4"), default, 2, 18);
        WriteMp4(Path.Combine(source, "b.mp4"), default, 4, 19);
        using var coordinator = new OperationCoordinator();
        var clock = new InterruptClock();
        using var worker = new ArchiveWorker(coordinator, VideoFiles.CreateExtensions(), root, clock);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var read = new TaskCompletionSource<Task<IDisposable>>(TaskCreationOptions.RunContinuationsAsynchronously);
        clock.Checkpoint = () =>
        {
            if (worker.Pending.Count != 1 || read.Task.IsCompleted) return;
            read.SetResult(coordinator.AcquireAsync([target], [], stop.Token));
        };
        worker.Start(new ArchiveSettings
        {
            Sources = [source],
            Destination = target,
            IntervalSeconds = 0,
            SettlingSeconds = 0,
            MegabytesPerSecond = null
        });
        using (await read.Task.Unwrap().WaitAsync(stop.Token))
            Assert(worker.Running, "A foreground read interrupts discovery while the run-once route stays active.");
        await Wait(() => !worker.Running);
        Assert(worker.Status.Copied == 2 && Directory.GetFiles(target, "*.mp4", SearchOption.AllDirectories).Length == 2,
            "Resuming discovery verifies both files, including the one interrupted before its receipt check.");
    }

    private sealed class InterruptClock : IArchiveClock
    {
        public Action? Checkpoint { get; set; }
        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
        public void Delay(TimeSpan delay, CancellationToken ct)
        {
            if (delay == TimeSpan.FromMilliseconds(1)) Checkpoint?.Invoke();
            else new ArchiveClock().Delay(delay, ct);
        }
    }
}
