using System.Windows;
using System.Windows.Controls;
using static VideoTrayApp.Fixture;
using System.Windows.Threading;

namespace VideoTrayApp;

internal static class CompilationChecks
{
    internal static async Task Run(MainWindow host, string temp)
    {
        string Folder(string name) => Directory.CreateDirectory(Path.Combine(temp, name)).FullName;
        string collection = Folder("Compilation"), watched = Folder("Incoming clips"), isolation = Folder("Moved");
        string first = Path.Combine(watched, "A.mp4"), second = Path.Combine(watched, "B.MP4");
        WriteMp4(first, default, 3, 14);

        host.Navigate("compilation");
        var editor = (CompilationView)host.PageHost.Content;
        var session = host.Compilations.LockIn(collection);
        host.Compilations.WatchSource(session.Id, watched);
        await Wait(() => Visuals<TabControl>(editor).Any());
        Visuals<TabControl>(editor).Single().SelectedIndex = 1;
        await Wait(() => Visuals<DataGrid>(editor).Any(t => t.Items.Count == 1));
        var grid = Visuals<DataGrid>(editor).Single();
        ((CompilationItem)grid.Items[0]).Selected = true;
        WriteMp4(second, default, 7, 15);
        await Wait(() => grid.Items.Count == 2);
        Assert(((CompilationItem)grid.Items[0]).Selected, "An unchanged watched clip keeps its checkmark across refreshes.");
        var selected = Visuals<Button>(editor).Single(b => b.Content as string == "Add selected clips");
        Assert(selected.IsEnabled, "Adding a watched selection is available.");
        selected.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Wait(() => File.Exists(Path.Combine(collection, "0001.mp4")) && !((CompilationItem)grid.Items[0]).Selected);
        var other = host.Compilations.LockIn(Folder("Other"));
        host.Compilations.Select(session.Id);
        Task pending;
        using (var hold = host.TryAcquireRead([collection]))
        {
            pending = host.AddToCompilationAsync([second]);
            host.Compilations.Select(other.Id);
            Assert(hold != null && !pending.IsCompleted, "An add queues behind a read lease on its destination.");
        }
        await pending.WaitAsync(TimeSpan.FromSeconds(12));
        Assert(!Directory.EnumerateFiles(other.Folder).Any(), "Switching sessions cannot redirect a queued add.");
        host.Compilations.Select(session.Id);
        Assert(File.Exists(first) && File.Exists(second) && Directory.GetFiles(collection).Length == 2,
            "Compilation adds from watched clips and search preserve both sources.");
        await Wait(() => Visuals<TextBlock>(editor).Any(t => t.Text.Contains("00:00:10")));
        Assert(new CompilationSessions(host.DataFolder).Active?.SourceFolder == watched,
            "The selected session and watched source persist.");
        host.Compilations.Forget(other.Id);

        host.OpenCompilationHistory(true, collection);
        var save = (CompilationHistoryView)host.PageHost.Content;
        await Wait(() => Visuals<DatePicker>(save).Any());
        Visuals<DatePicker>(save).Single().SelectedDate = DateTime.Today.AddDays(5);
        await save.RunAsync();
        var saved = host.CompilationHistory.List(CancellationToken.None).Single(r => r.Folder == collection);
        Assert(saved.Clips.Count == 2 && saved.PublishTimeUtc.LocalDateTime.Date == DateTime.Today.AddDays(5),
            "Both clips are saved with the local publish date.");
        Visuals<TabControl>(save).Single().SelectedIndex = 1;
        await Wait(() => Visuals<DataGrid>(save).Any(t => t.IsEnabled && t.Items.Count > 0));
        Visuals<DatePicker>(save).Single().SelectedDate = DateTime.Today.AddDays(3);
        await save.ChangeDateAsync();
        Assert(host.CompilationHistory.List(CancellationToken.None).Single(r => r.Id == saved.Id)
            .PublishTimeUtc.LocalDateTime.Date == DateTime.Today.AddDays(3), "Changing a scheduled date updates history.");

        host.OpenCompilationHistory(false, watched);
        var recency = (CompilationHistoryView)host.PageHost.Content;
        await recency.RunAsync();
        await Wait(() => Visuals<DataGrid>(recency).Any(t => t.Items.Count == 2));
        var recent = Visuals<DataGrid>(recency).Single();
        var item = (CompilationItem)recent.Items[0];
        Assert(item.Usage == "Scheduled" && item.CanSelect, "Scheduled copies are recognized by content.");
        item.Selected = true;
        Visuals<TextBox>(Visuals<CompilationList>(recency).Single()).Single().Text = "B.MP4";
        Assert(recent.Items.Count == 1 && item.Selected, "Filtering preserves hidden recency selections.");

        await Review(false);
        Assert(File.Exists(first) && item.Selected, "Cancelling a recency move preserves files and checkmarks.");
        await Review(true);
        Assert(File.Exists(Path.Combine(isolation, "A.mp4")) && !File.Exists(first) && File.Exists(second)
            && host.CompilationHistory.List(CancellationToken.None).Any(r => r.Id == saved.Id),
            "Only the reviewed fixture moves. The saved publication survives.");

        async Task Review(bool accept)
        {
            bool inspected = false;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            timer.Tick += (_, _) =>
            {
                var review = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.Title == "Move recent clips");
                if (review == null) return;
                inspected = Visuals<TextBox>(review).Any(t => t.Text.Contains(first)
                    && t.Text.Contains(Path.Combine(isolation, "A.mp4")) && !t.Text.Contains(second));
                review.DialogResult = inspected && accept;
            };
            timer.Start();
            try { await recency.ActAsync(isolation); }
            finally { timer.Stop(); }
            Assert(inspected, "A move names the exact selected source and destination before execution.");
        }
    }
}
