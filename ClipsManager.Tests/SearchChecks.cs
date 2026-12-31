using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using static VideoTrayApp.Fixture;

namespace VideoTrayApp;

internal static class SearchChecks
{
    internal static async Task Run(MainWindow host, string temp)
    {
        string Folder(string name) => Directory.CreateDirectory(Path.Combine(temp, name)).FullName;
        string a = Folder("Search A"), b = Folder("Search B"), output = Folder("Search output");
        string nested = Folder(Path.Combine("Search A", "nested"));
        string original = Path.Combine(a, "reference.mp4"), copy = Path.Combine(nested, "match.MP4");
        string duplicate = Path.Combine(b, "copy in b.mp4"), different = Path.Combine(a, "different.mp4");
        var date = new DateTime(2025, 10, 25, 10, 0, 0, DateTimeKind.Utc);
        WriteMp4(original, date, 3, 15);
        File.Copy(original, copy);
        File.Copy(original, duplicate);
        File.Copy(original, Path.Combine(a, "ignored.mov"));
        WriteMp4(different, default, 7, 16);

        async Task<SearchView> Open(PresetAction? action)
        {
            host.Navigate(action?.ToString() ?? "seek");
            var page = (SearchView)host.PageHost.Content;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (action != null) page.ApplyPreset(new ActionPreset
            {
                Action = action.Value,
                UseWorkingFolder = false,
                Target = a,
                DirectoryB = b,
                ReferenceClip = original
            });
            page.UpdateLayout();
            return page;
        }
        static T Named<T>(SearchView page, string label) where T : UIElement =>
            Visuals<T>(page).Single(t => AutomationProperties.GetName(t) == label);
        static DataGrid Results(SearchView page) => Visuals<DataGrid>(page).Single();
        static async Task Click(SearchView page, string label)
        {
            page.UpdateLayout();
            var button = Visuals<Button>(page).Single(b => b.Content as string == label);
            if (!button.IsEnabled) throw new InvalidOperationException($"Expected an enabled {label} button.");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(() => page.IsEnabled, $"{label} did not finish.");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            page.UpdateLayout();
        }

        var seek = await Open(null);
        Named<TextBox>(seek, "Search folder").Text = a;
        await Click(seek, "Detect frame rates");
        await Click(seek, "Find clips");
        Assert(Results(seek).Items.Count == 3, "An unrestricted search includes nested MP4s and excludes other formats.");
        await Click(seek, "Select visible");
        Named<TextBox>(seek, "Filter results").Text = "match.MP4";
        Assert(Results(seek).Items.Count == 1, "Filtering limits visible results.");
        await Click(seek, "Recycle selected…");
        string review = Named<TextBox>(seek, "Exact paths and actions").Text;
        Assert(review.Contains(original) && review.Contains(copy) && review.Contains(different),
            "A recycle review includes selected items hidden by the filter.");
        await Click(seek, "Cancel");
        Assert(File.Exists(original) && File.Exists(copy) && File.Exists(different), "Cancelling review leaves clips untouched.");
        await Click(seek, "Edit search");
        foreach (var check in Visuals<CheckBox>(seek).Where(c => c.Content is "Creation date" or "Duration"))
            check.IsChecked = true;
        foreach (var picker in Visuals<DatePicker>(seek)) picker.SelectedDate = date.ToLocalTime().Date;
        Named<TextBox>(seek, "MM:SS:FF").Text = "00:03:00";
        Named<ComboBox>(seek, "Results to show").SelectedIndex = 1;
        await Click(seek, "Find clips");
        var first = Results(seek).Items.Cast<SearchRow>().Single().Path;
        await Click(seek, "Pick another");
        var next = Results(seek).Items.Cast<SearchRow>().Single().Path;
        Assert(first != next && first != different && next != different,
            "An automatic whole-second date and duration search cycles random matches without repeats.");

        string compilation = Folder("Search compilation");
        host.Compilations.LockIn(compilation);
        string saved = next + ".staged";
        Task queued;
        using (host.TryAcquireRead([compilation]) ?? throw new InvalidOperationException("Could not reserve the compilation."))
        {
            queued = Click(seek, "Add clip to compilation");
            Assert(host.Jobs.Any(job => job.Record.Action == "Add to compilation"), "The search add waits for its destination.");
            File.Move(next, saved);
            File.Copy(different, next);
        }
        await queued;
        Assert(!Directory.EnumerateFileSystemEntries(compilation).Any(),
            "A reused filename cannot substitute a different clip while a compilation add is queued.");
        File.Move(saved, next, overwrite: true);
        await Click(seek, "Refresh");
        await Click(seek, "Add clip to compilation");
        Assert(File.ReadAllBytes(Directory.GetFiles(compilation).Single()).SequenceEqual(File.ReadAllBytes(original)),
            "A refreshed search result adds the intended clip.");

        var compare = await Open(PresetAction.SeekDuplications);
        await Click(compare, "Compare folders");
        var group = Results(compare).Items.Cast<SearchRow>().ToArray();
        Assert(group.Length == 3 && group.Single(x => x.Marked).Path == duplicate,
            "Only independent folder B copies default to recycling.");
        Results(compare).SelectedItem = group.Single(x => x.Marked);
        await Click(compare, "Keep / recycle");
        await Click(compare, "Refresh");
        Assert(Results(compare).Items.Cast<SearchRow>().All(x => !x.Marked),
            "Re-scanning an unchanged pair of folders preserves Keep choices.");

        var cleanup = await Open(PresetAction.RemoveDuplicates);
        await Click(cleanup, "Find duplicates");
        var duplicates = Results(cleanup).Items.Cast<SearchRow>().ToArray();
        string keeper = duplicates.Single(x => !x.Marked).Path;
        Assert(duplicates.Length == 2 && keeper == duplicates.Select(x => x.Path).Order(StringComparer.OrdinalIgnoreCase).First(),
            "Single-folder cleanup keeps the first full path alphabetically.");
        await Click(cleanup, "Review recycling…");
        Assert(Named<TextBox>(cleanup, "Exact paths and actions").Text.Contains("Keep: " + keeper),
            "Duplicate confirmation identifies the keeper.");
        await Click(cleanup, "Cancel");

        var identify = await Open(PresetAction.IdentifyClip);
        await Click(identify, "Find exact copies");
        Assert(Results(identify).Items.Cast<SearchRow>().Single().Path == copy, "Identify excludes the reference.");
        await Click(identify, "Select visible");
        string taken = Path.Combine(output, "match.MP4"), moved = Path.Combine(output, "match__1.MP4");
        File.Copy(different, taken);
        await identify.PrepareAsync(output);
        identify.UpdateLayout();
        Assert(Named<TextBox>(identify, "Exact paths and actions").Text.Contains(moved) && File.Exists(copy),
            "A move review freezes an unoccupied path before changing files.");
        await Click(identify, "Move 1 clip");
        Assert(!File.Exists(copy) && File.ReadAllBytes(original).SequenceEqual(File.ReadAllBytes(moved))
            && File.ReadAllBytes(different).SequenceEqual(File.ReadAllBytes(taken)) && Results(identify).Items.Count == 0,
            "Confirmed moves preserve the reference, existing destination files and all unselected clips.");
    }
}
