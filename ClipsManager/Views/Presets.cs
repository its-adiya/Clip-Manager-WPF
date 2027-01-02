using static VideoTrayApp.Ui;

namespace VideoTrayApp;

internal partial class MainWindow
{
    private string PresetFile => Path.Combine(DataFolder, "presets.json");
    private readonly HashSet<PresetAction> skipDefault = [];
    private PresetStore LoadPresets() => PresetStore.Load(PresetFile);
    internal FrameworkElement PresetBar(PresetAction action, Func<ActionPreset> capture, Action<ActionPreset> apply, bool applyDefault = true)
    {
        var menu = new ContextMenu();
        var chooser = Button("Apply preset  ⌄", () => menu.IsOpen = true);
        var bar = Row(chooser, Button("Save preset", () => EditPreset(capture())), Button("Manage presets", () => Navigate("presets")));
        bar.Margin = new(0, 0, 0, 9);
        menu.PlacementTarget = chooser;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        bar.ContextMenu = menu;
        menu.Opened += (_, _) =>
        {
            menu.Items.Clear();
            try
            {
                var store = LoadPresets();
                foreach (var item in store.Presets.Where(p => p.Action == action))
                {
                    var option = new MenuItem { Header = item.Name.Replace("_", "__") + (store.DefaultFor(action)?.Id == item.Id ? "   ·   Default" : "") };
                    option.Click += (_, _) => apply(item.Clone()); menu.Items.Add(option);
                }
                if (!menu.HasItems) menu.Items.Add(new MenuItem { Header = "No presets saved for this tool", IsEnabled = false });
            }
            catch (Exception ex) { menu.Items.Add(new MenuItem { Header = ex.Message, IsEnabled = false }); }
        };
        bool first = true;
        bar.Loaded += (_, _) =>
        {
            if (!first) return;
            first = false;
            if (pages.GetValueOrDefault(action.ToString()) is UserControl page) page.ContextMenu = menu;
            if (skipDefault.Remove(action) || !applyDefault) return;
            try { if (LoadPresets().DefaultFor(action) is { } preset) apply(preset.Clone()); }
            catch (Exception ex) { Notify(ex.Message); }
        };
        return bar;
    }

    private sealed record PresetItem(ActionPreset Value, bool Default)
    {
        public string Name => Value.Name;
        public string Tool => ActionPreset.Label(Value.Action);
        public string Use => Default ? "Default" : "";
    }
    private Action? reloadPresets;
    private FrameworkElement PresetPage()
    {
        var table = Table();
        table.Columns.Add(Column("Preset", "Name")); table.Columns.Add(Column("Action", "Tool", 205)); table.Columns.Add(Column("Use", "Use", 100));
        var summary = Input();
        summary.IsReadOnly = true; summary.TextWrapping = TextWrapping.Wrap; summary.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        summary.Height = 130; summary.VerticalContentAlignment = VerticalAlignment.Top; summary.Margin = new(0, 10, 0, 0);
        var types = Enum.GetValues<PresetAction>();
        var action = new ComboBox { ItemsSource = types.Select(ActionPreset.Label), SelectedIndex = 0, Width = 189, Margin = new(0, 0, 8, 4) };
        ActionPreset Selected() => (table.SelectedItem as PresetItem)?.Value ?? throw new InvalidOperationException("Select a saved preset first.");
        reloadPresets = () =>
        {
            try
            {
                var store = LoadPresets();
                string? id = (table.SelectedItem as PresetItem)?.Value.Id;
                var items = store.Presets.Select(p => new PresetItem(p, store.DefaultFor(p.Action)?.Id == p.Id)).ToArray();
                table.ItemsSource = items; table.SelectedItem = items.FirstOrDefault(p => p.Value.Id == id) ?? items.FirstOrDefault();
                if (items.Length == 0) summary.Text = "Choose a tool above to add your first preset. You can also save the current setup from any supported tool.";
            }
            catch (Exception ex) { table.ItemsSource = null; summary.Text = ex.Message; }
        };
        void Change(Action<PresetStore, ActionPreset> change)
        {
            var id = Selected().Id; var store = LoadPresets();
            var preset = store.Presets.First(p => p.Id == id);
            change(store, preset); store.Save(PresetFile); reloadPresets();
        }
        table.SelectionChanged += (_, _) => { if (table.SelectedItem is PresetItem p) summary.Text = p.Value.Summary(WorkingFolder); };
        var tools = Stack(Row(action, Button("Add preset", () => EditPreset(new() { Action = types[action.SelectedIndex], UseWorkingFolder = WorkingFolder.Length > 0, Target = WorkingFolder }), true),
            Button("Add random 30m archives", () => EditPreset(new() { Name = "Random 30m archives", Action = PresetAction.PrepareBatch, DurationMinutes = 30, Selection = BatchSelection.Archives, UseWorkingFolder = false }))),
            Row(Button("Open in tool", () =>
            {
                var preset = Selected(); string key = preset.Action.ToString();
                if (!pages.ContainsKey(key)) skipDefault.Add(preset.Action);
                Navigate(key);
                ((IPresetView)PageHost.Content).ApplyPreset(preset.Clone());
            }), Button("Edit", () => EditPreset(Selected().Clone())), Button("Duplicate", () =>
            {
                var copy = Selected().Clone(); copy.Id = Guid.NewGuid().ToString("N"); copy.Name += " copy"; EditPreset(copy);
            }), Button("Rename", () => Change((_, p) =>
            {
                if (Prompt("Rename preset", "Name", p.Name) is { Length: > 0 } name) p.Name = name;
            })), Button("Set as default", () => Change((s, p) => s.Defaults[p.Action] = p.Id)),
            Button("Always ask", () => Change((s, p) => s.Defaults.Remove(p.Action))),
            Button("Delete…", () => Change((s, p) =>
            {
                if (!Confirm("Delete preset", $"Remove “{p.Name}” from saved presets? Your clips stay in place.", "Delete preset")) return;
                if (s.DefaultFor(p.Action)?.Id == p.Id) s.Defaults.Remove(p.Action);
                s.Presets.Remove(p);
            }))));
        var data = new DockPanel(); DockPanel.SetDock(summary, Dock.Bottom); data.Children.Add(summary); data.Children.Add(table);
        tools.Margin = new(0, 0, 0, 9);
        var page = Split(tools, data);
        page.Loaded += (_, _) => reloadPresets();
        return page;
    }

    private void EditPreset(ActionPreset p)
    {
        var dialog = Dialog(ActionPreset.Label(p.Action) + "   /   Preset", 680, 625);
        var name = Input(p.Name); var working = Check("Use working folder", p.UseWorkingFolder); var target = Input(p.Target);
        var fields = Stack(Field("Preset name", name), working);
        var reads = new List<Action>();
        void Add(UIElement item, Action read) { fields.Children.Add(item); reads.Add(read); }
        void Folder(string title, string value, Action<string> set, bool file = false)
        {
            var box = Input(value); Add(PathField(title, box, file), () => set(box.Text.Trim()));
        }
        void Integer(string title, int value, Action<int> set)
        {
            var box = Input(value.ToString(), 170); box.HorizontalAlignment = HorizontalAlignment.Left;
            Add(Field(title, box), () => set(int.TryParse(box.Text, out int n) ? n : throw new ArgumentException("Enter a whole number for " + title + ".")));
        }
        if (p.Action != PresetAction.Archive)
        {
            var pick = PathField("Fixed source folder", target);
            pick.IsEnabled = !p.UseWorkingFolder;
            working.Click += (_, _) => pick.IsEnabled = working.IsChecked != true;
            Add(pick, () => p.Target = target.Text.Trim());
        }
        switch (p.Action)
        {
            case PresetAction.Archive:
                var roots = new ArchiveSourcePicker { Paths = p.ArchiveSources.Count == 0 && !p.UseWorkingFolder && p.Target.Length > 0 ? [p.Target] : p.ArchiveSources };
                Add(Field("Source folders", roots), () => { p.ArchiveSources = roots.Paths; p.Target = ""; });
                Folder("Destination", p.Destination, v => p.Destination = v);
                var preserve = Check("Preserve original filenames", p.ArchivePreserveOriginalName);
                Add(preserve, () => p.ArchivePreserveOriginalName = preserve.IsChecked == true);
                var slow = Check("Slow mode", p.ArchiveSpeed == ArchiveSpeed.Slow);
                Add(slow, () => p.ArchiveSpeed = slow.IsChecked == true ? ArchiveSpeed.Slow : ArchiveSpeed.Fast);
                Integer("Minimum interval (seconds)", p.ArchiveIntervalSeconds, v => p.ArchiveIntervalSeconds = v);
                Integer("I/O limit in MB/s (0 for unlimited)", p.ArchiveMegabytesPerSecond ?? 0, v => p.ArchiveMegabytesPerSecond = v == 0 ? null : v);
                Integer("Settling time (seconds)", p.ArchiveSettlingSeconds, v => p.ArchiveSettlingSeconds = v);
                break;
            case PresetAction.PrepareBatch:
                p.Destination = "";
                fields.Children.Add(Text(BatchDestinationResolver.FolderHelp, 13, "Muted"));
                var batch = Input(p.BatchFolderName);
                Add(Field("New folder name (optional)", batch), () => p.BatchFolderName = batch.Text.Trim());
                var choices = new ComboBox { ItemsSource = new[] { "Numbered MP4s", "All MP4s in folder", "Archives including subfolders" }, SelectedIndex = (int)p.Selection };
                Add(Field("Include", choices), () => p.Selection = (BatchSelection)choices.SelectedIndex);
                goto case PresetAction.ShuffleBatches;
            case PresetAction.ShuffleBatches: Integer("Minutes", p.DurationMinutes, v => p.DurationMinutes = v); break;
            case PresetAction.NameByTens:
            case PresetAction.ShuffleAndName:
                var prefix = Input(p.Prefix); Add(Field("Prefix", prefix), () => p.Prefix = prefix.Text);
                Integer("Start at", p.Start, v => p.Start = v); Integer("Digits (0–64)", p.Padding, v => p.Padding = v); break;
            case PresetAction.ShuffleRandom: Integer("Name length (4–64)", p.RandomLength, v => p.RandomLength = v); break;
            case PresetAction.IdentifyClip:
                Folder("Reference MP4", p.ReferenceClip, v => p.ReferenceClip = v, true);
                Folder("Move destination (optional)", p.Destination, v => p.Destination = v);
                break;
            case PresetAction.SeekDuplications:
                Folder("Folder B", p.DirectoryB, v => p.DirectoryB = v);
                var sub = Check("Include subfolders", p.IncludeSubfolders); Add(sub, () => p.IncludeSubfolders = sub.IsChecked == true);
                break;
        }
        var error = Text("", 13, "Danger");
        var save = Button("Save preset", () =>
        {
            try
            {
                p.Name = name.Text.Trim(); p.UseWorkingFolder = working.IsChecked == true;
                foreach (var read in reads) read();
                p.ValidateForSave();
                var store = LoadPresets();
                int index = store.Presets.FindIndex(item => item.Id == p.Id);
                if (index < 0) store.Presets.Add(p); else store.Presets[index] = p;
                store.Save(PresetFile); dialog.DialogResult = true;
            }
            catch (Exception ex) { error.Text = ex.Message; }
        }, true);
        var cancel = Button("Cancel", () => dialog.DialogResult = false); cancel.IsCancel = true;
        var dock = new DockPanel { Margin = new(22) };
        var footer = Stack(error, Row(save, cancel)); footer.Margin = new(0, 12, 0, 0);
        DockPanel.SetDock(footer, Dock.Bottom); dock.Children.Add(footer); dock.Children.Add(Scroll(fields)); dialog.Content = dock;
        if (dialog.ShowDialog() == true) { reloadPresets?.Invoke(); Notify("Saved preset   ·   " + p.Name); }
    }
}
