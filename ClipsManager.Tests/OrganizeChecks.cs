using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using static VideoTrayApp.Fixture;

namespace VideoTrayApp;

internal static class OrganizeChecks
{
    internal static async Task Run(MainWindow host, string temp)
    {
        string Folder(params string[] parts) => Directory.CreateDirectory(Path.Combine([temp, .. parts])).FullName;
        var recorded = new DateTime(2023, 8, 14, 12, 0, 0, DateTimeKind.Utc);
        string Clip(string folder, string name, int seconds, byte id)
        {
            string path = Path.Combine(folder, name);
            WriteMp4(path, recorded, seconds, id);
            return path;
        }
        void Open(PresetAction action, string folder, string destination = "")
        {
            host.Navigate(action.ToString());
            host.UpdateLayout();
            ((OrganizeView)host.PageHost.Content).ApplyPreset(new()
            {
                Action = action,
                Target = folder,
                Destination = destination,
                UseWorkingFolder = false,
                Start = 7,
                Padding = 4,
                Prefix = "take-",
                DurationMinutes = 1,
                RandomLength = 8
            });
            host.UpdateLayout();
        }

        foreach (var action in new[] { PresetAction.NameByTens, PresetAction.ShuffleAndName, PresetAction.ShuffleRandom })
        {
            string folder = Folder(action.ToString());
            string first = Clip(folder, "part2.mp4", 17, 25), second = Clip(folder, "part10.MP4", 3, 26);
            string nested = Clip(Folder(action.ToString(), "nested"), "untouched.mp4", 9, 27);
            string sidecar = Path.Combine(folder, "part2.txt");
            File.WriteAllText(sidecar, "notes");

            Open(action, folder);
            var rows = await Preview();
            Assert(rows.Length == 2 && rows.All(row => File.Exists(row.Path) && !File.Exists(row.Proposed)),
                $"{action} previews only direct MP4s and leaves their files in place.");
            if (action == PresetAction.ShuffleRandom)
                Assert(rows.All(r => Path.GetFileNameWithoutExtension(r.Proposed).Length == 8),
                    "Random naming respects the preset length.");
            else
            {
                bool natural = action == PresetAction.NameByTens;
                Assert(rows[0].Path == (natural ? first : second)
                    && Path.GetFileName(rows[0].Proposed) == (natural ? "take-0007.mp4" : "take-0007.MP4")
                    && Path.GetFileName(rows[1].Proposed) == (natural ? "take-0017.MP4" : "take-0017.mp4"),
                    $"{action} uses the correct order, prefix, step, padding and extension case.");
            }
            string title = ActionPreset.Label(action);
            if (action == PresetAction.NameByTens)
            {
                Visuals<TextBox>(Page()).Single().Text = "part2";
                Assert(Visuals<DataGrid>(Page()).Single().Items.Count == 1, "The preview filter hides one rename.");
                await Review(title, rows, false);
                Assert(File.Exists(first) && File.Exists(second) && rows.All(r => !File.Exists(r.Proposed)),
                    "Cancelling the rename dialog leaves all files and the frozen preview intact.");
            }
            var bytes = rows.ToDictionary(r => r.Proposed, r => File.ReadAllBytes(r.Path));
            await Review(title, rows, true);
            Assert(bytes.All(pair => File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value)) &&
                File.Exists(nested) && File.ReadAllText(sidecar) == "notes" && Directory.GetFiles(folder).Length == 3,
                $"{action} executes the exact reviewed mapping, preserving other files.");
        }

        string batchSource = Folder("Batch source"), oldParent = Folder("Previous project");
        string oldStarter = Folder("Previous project", "c_99");
        string starter = Folder("Batch source", "c_10");
        Folder("Batch source", "c_2");
        string reserved = Clip(starter, "1.mp4", 4, 31), ignored = Clip(batchSource, "ignore.mp4", 3, 32);
        string longer = Clip(batchSource, "20.mp4", 17, 33), shorter = Clip(batchSource, "10.MP4", 5, 34);
        byte[] shortBytes = File.ReadAllBytes(shorter), longBytes = File.ReadAllBytes(longer), starterBytes = File.ReadAllBytes(reserved);
        Open(PresetAction.PrepareBatch, batchSource, oldParent);
        Assert(Visuals<Button>(Page()).Count(b => b.Content as string == "Browse…") == 1
            && Field<TextBox>("Source folder").Text == batchSource, "Prepare batch has one folder picker.");
        var batch = await Preview();
        Assert(batch.Count(r => r.Action == "Move") == 2 && batch.Count(r => r.Action == "Rename") == 2
            && batch.Where(r => r.Action == "Move").All(r => Path.GetDirectoryName(r.Proposed) == starter)
            && File.Exists(shorter) && File.Exists(longer), "Prepare batch ignores a preset's old destination in the preview.");
        await Review(ActionPreset.Label(PresetAction.PrepareBatch), batch, true);
        Assert(File.ReadAllBytes(Path.Combine(starter, "2.MP4")).SequenceEqual(shortBytes)
            && File.ReadAllBytes(Path.Combine(starter, "3.mp4")).SequenceEqual(longBytes)
            && File.ReadAllBytes(reserved).SequenceEqual(starterBytes)
            && Directory.GetFiles(batchSource).Single() == ignored && !Directory.Exists(Path.Combine(batchSource, "Backup"))
            && !Directory.EnumerateFileSystemEntries(oldStarter).Any(),
            "Prepare batch uses the highest c_ folder, preserves starters and numbers incoming clips shortest first.");

        string nextSource = Folder("Next project");
        string nextClip = Clip(Folder("Next project", "2023-08"), "take.mp4", 6, 41);
        string protectedClip = Clip(Folder("Next project", "Backup"), "keep.mp4", 7, 42);
        Field<TextBox>("Source folder").Text = nextSource + Path.DirectorySeparatorChar;
        Field<ComboBox>("Include").SelectedIndex = (int)BatchSelection.Archives;
        var nextBatch = await Preview();
        string incoming = Path.Combine(nextSource, "batch_1", "1.mp4");
        Assert(nextBatch.Single(r => r.Action == "Move").Proposed == incoming
            && nextBatch.All(r => r.Path == nextClip) && !Directory.Exists(Path.GetDirectoryName(incoming)),
            "Changing only the source selects a new local batch and leaves Backup out of the recursive preview.");
        await Review(ActionPreset.Label(PresetAction.PrepareBatch), nextBatch, true);
        Assert(File.Exists(incoming) && !File.Exists(nextClip) && File.Exists(protectedClip) && Directory.GetFiles(starter).Length == 3,
            "Preparing another folder leaves the first batch untouched.");

        var workingPreset = new ActionPreset
        {
            Action = PresetAction.PrepareBatch, UseWorkingFolder = true, Target = oldParent,
            Destination = Path.Combine(oldParent, "offline"), BatchFolderName = "Highlights"
        };
        workingPreset.Validate(nextSource);
        var localBatch = BatchDestinationResolver.Resolve(workingPreset.ResolveTarget(nextSource), workingPreset.BatchFolderName);
        Assert(localBatch.Create && localBatch.Path == Path.Combine(nextSource, "Highlights")
            && !workingPreset.Summary(nextSource).Contains(oldParent),
            "A working-folder preset uses its custom batch name locally even when its former destination is offline.");
        bool rejected = false;
        try { new BatchDestination(oldStarter, false).Validate(nextSource); }
        catch (IOException) { rejected = true; }
        Assert(rejected, "Batch validation rejects a starter in another project.");

        string shuffle = Folder("Mix"), backup = Clip(Folder("Mix", "Backup"), "safe.mp4", 9, 35);
        Clip(Folder("Mix", "2023-08"), "oversize.mp4", 65, 36);
        Clip(shuffle, "loose.mp4", 30, 37);
        Open(PresetAction.ShuffleBatches, shuffle);
        var mix = await Preview();
        Assert(mix.Length == 2 && mix.Select(r => Path.GetDirectoryName(r.Proposed)).Distinct().Count() == 2,
            "Shuffle batches separates oversized clips and excludes Backup.");
        await Review(ActionPreset.Label(PresetAction.ShuffleBatches), mix, true);
        Assert(mix.All(row => File.Exists(row.Proposed) && !File.Exists(row.Path)) && File.Exists(backup),
            "Shuffle batches moves both clips to the reviewed batch folders.");

        string archive = Folder("Monthly"), output = Folder("Monthly output");
        string dated = Clip(archive, "dated.mp4", 21, 38);
        File.Copy(dated, Path.Combine(archive, "same.mp4"));
        Clip(Folder("Monthly", "more"), "short.mp4", 5, 39);
        WriteMp4(Path.Combine(archive, "unknown.mp4"), default, 7, 40);
        host.Navigate("monthly");
        host.UpdateLayout();
        T Field<T>(string label) where T : FrameworkElement =>
            Visuals<T>(Page()).Single(control => AutomationProperties.GetName(control) == label);
        Field<TextBox>("Archive or source folder").Text = archive;
        Field<TextBox>("Output folder").Text = output;
        Field<TextBox>("Year").Text = "2023";
        Field<ComboBox>("Month").SelectedIndex = 7;
        var month = await Preview();
        Assert(month.Length == 2 && month[0].Duration == "00:00:05" && month.All(row => row.Action == "Copy"),
            "Best of the month excludes duplicate and undated clips, including nested sources.");
        await Review("Best of the month", month, true);
        Assert(month.All(row => File.ReadAllBytes(row.Path).SequenceEqual(File.ReadAllBytes(row.Proposed)))
            && File.Exists(Path.Combine(output, "best_of_2023-08", MonthlyBatchPreparer.ManifestName)),
            "Monthly publication preserves source files and verifies both copies.");

        OrganizeView Page() => (OrganizeView)host.PageHost.Content;
        void Click(string name)
        {
            var button = Visuals<Button>(Page()).Single(b => b.Content as string == name);
            if (!button.IsEnabled) throw new InvalidOperationException("Disabled command " + name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        async Task<ContextRow[]> Preview()
        {
            Click("Analyze & preview");
            await Wait(() => Visuals<DataGrid>(Page()).Any(), "The organization preview did not appear.");
            return Visuals<DataGrid>(Page()).Single().Items.Cast<ContextRow>().ToArray();
        }
        async Task Review(string title, ContextRow[] expected, bool accept)
        {
            bool inspected = false;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            timer.Tick += (_, _) =>
            {
                var dialog = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.Title == title);
                if (dialog == null) return;
                inspected = Visuals<TextBox>(dialog).Any(box => expected.All(r => box.Text.Contains(r.Path) && box.Text.Contains(r.Proposed)));
                dialog.DialogResult = inspected && accept;
            };
            timer.Start();
            try { Click("Review & run…"); }
            finally { timer.Stop(); }
            Assert(inspected, $"{title} confirms every path, including hidden rows.");
            if (accept) await Wait(() => Visuals<Button>(Page()).Any(b => b.Content as string == "Analyze & preview"));
        }
    }
}
