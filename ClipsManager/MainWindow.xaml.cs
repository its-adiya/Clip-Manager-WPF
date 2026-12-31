using System.Windows.Threading;
using static VideoTrayApp.Ui;
using Forms = System.Windows.Forms;

namespace VideoTrayApp;

internal partial class MainWindow : Window
{
    internal static readonly string DefaultDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClipsManager");
    internal string DataFolder { get; }
    internal UiPreferences Preferences { get; }
    internal string WorkingFolder { get; private set; } = "";
    internal ArchiveManager Archives { get; }
    internal CompilationSessions Compilations { get; }
    internal CompilationHistory CompilationHistory { get; }
    private readonly FolderDurationTracker tracker = new(VideoFiles.CreateExtensions());
    private readonly OperationCoordinator coordinator = new();
    private readonly ActivityHistory history;
    private readonly CancellationTokenSource lifetime = new();
    private readonly DispatcherTimer pulse = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly Dictionary<string, FrameworkElement> pages = [];
    private readonly Dictionary<string, Button> links = [];
    private List<string> roots = [];
    private string selected = "home", warning = "";
    private bool stopping, updating;
    private Task tracking = Task.CompletedTask;
    private readonly Forms.NotifyIcon tray = new();

    internal MainWindow(string? dataFolder = null)
    {
        DataFolder = dataFolder ?? DefaultDataFolder;
        Preferences = UiPreferences.Load(DataFolder, out warning);
        App.Theme(Preferences.Theme);
        InitializeComponent();
        Title = "Clips Manager  " + AppUpdater.CurrentVersion.ToString(3);
        Compilations = new(DataFolder);
        CompilationHistory = new(DataFolder);
        Archives = new(coordinator, VideoFiles.CreateExtensions(), DataFolder);
        history = new(DataFolder);
        Warn(Compilations.Warning); Warn(Archives.LoadWarning); Warn(history.Warning);
        try
        {
            roots = WatchFolderSettings.Load(DataFolder, dataFolder == null
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VideoTrayApp") : DataFolder);
            string path = Path.Combine(DataFolder, "working_folder.txt");
            WorkingFolder = File.Exists(path) ? File.ReadAllText(path).Trim() : roots.FirstOrDefault() ?? "";
            if (WorkingFolder.Length > 0 && !Path.IsPathFullyQualified(WorkingFolder))
            {
                WorkingFolder = ""; Warn("The saved working folder is invalid. Choose a new folder.");
            }
        }
        catch (Exception ex) { Warn(ex.Message); }
        try
        {
            monthly = MonthlyBatchSettings.Load(DataFolder);
            if (monthly.Enabled) monthly.Validate(false);
        }
        catch (Exception ex) { monthly = new(); Warn(ex.Message); }
        var area = SystemParameters.WorkArea;
        Width = Math.Min(area.Width, Width); Height = Math.Min(area.Height, Height);
        if (Preferences.Bounds.Width > 0)
        {
            var saved = Preferences.Bounds;
            Width = Math.Min(area.Width, Math.Max(saved.Width, MinWidth));
            Height = Math.Min(area.Height, Math.Max(saved.Height, MinHeight));
            if (saved.X < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100
                && saved.X + Width > SystemParameters.VirtualScreenLeft + 100 && saved.Y >= SystemParameters.VirtualScreenTop
                && saved.Y < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 80)
            { WindowStartupLocation = WindowStartupLocation.Manual; Left = saved.X; Top = saved.Y; }
        }
        if (Preferences.Maximized) WindowState = WindowState.Maximized;
        BuildNavigation();
        UpdateStrip();
        SizeChanged += (_, _) => RailWidth.Width = new(ActualWidth < 1060 ? 211 : 226);
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.K) { e.Handled = true; FindTool(this, e); }
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.J) { e.Handled = true; Navigate("activity"); }
        };
        Closing += (_, e) =>
        {
            e.Cancel = true;
            if (stopping) return;
            if (Preferences.CloseToTray) { SavePreferences(); Hide(); }
            else _ = ExitAsync();
        };
        pulse.Tick += (_, _) => Tick();
    }

    internal void Start()
    {
        SetupTray();
        tracking = Task.Run(() => tracker.SetFolders(roots));
        Warn(Archives.ResumeSaved());
        Navigate(Preferences.Destination);
        pulse.Start(); Tick();
        if (!Preferences.LaunchIntoTray || !Preferences.SetupDismissed) Show();
    }
    private void Warn(string message) { if (!string.IsNullOrWhiteSpace(message)) warning = (warning + "\n" + message).Trim(); }
    internal void Restore()
    {
        if (stopping) return;
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    internal record Tool(string Key, string Title, string Icon, string Group, string Help);
    internal static readonly Tool[] Tools =
    [
        new("home","Workspace","\uE80F","","Your working folder, shortcuts and recent activity."),
        new("Archive","Archive","\uE7B8","","Copy and verify clips by month. Manage independent routes and browse your catalog."),
        new("seek","Seek clips","\uE721","FIND & CLEAN","Search MP4s by date, frame rate or duration. Choose a random match or review them all."),
        new("IdentifyClip","Identify clip","\uE773","FIND & CLEAN","Locate byte-identical matches for a reference clip, including subfolders."),
        new("SeekDuplications","Compare folders","\uE8B7","FIND & CLEAN","Seek duplications across two folders and decide which copies to keep."),
        new("RemoveDuplicates","Remove duplicates","\uE74D","FIND & CLEAN","Keep the first path alphabetically in each exact match group. Review before recycling."),
        new("PrepareBatch","Prepare batch","\uE8A9","ORGANIZE","Move a duration-based selection to a batch, shuffle the source and number incoming clips."),
        new("ShuffleBatches","Shuffle batches","\uE8B1","ORGANIZE","Mix clips across folders into duration-limited batches, including clips in month folders."),
        new("monthly","Best of the month","\uE787","ORGANIZE","Copy unique clips recorded in a completed month. Embedded dates determine eligibility."),
        new("ShuffleAndName","Shuffle & name","\uE8AC","ORGANIZE","Number from shortest to longest in steps of ten. Ties are shuffled."),
        new("NameByTens","Name by 10s","\uE8FD","ORGANIZE","Number clips in steps of ten with optional padding and a prefix."),
        new("ShuffleRandom","Random names","\uE8B1","ORGANIZE","Preview a fixed set of random names. Original MP4 extensions are preserved."),
        new("compilation","Compilation","\uE8B2","PRODUCTION","Build a compilation from watched clips, search results or files on your computer."),
        new("history","Saved compilations","\uE74E","PRODUCTION","Save a compilation state and manage its publication date and clips."),
        new("recency","Check recency","\uE81C","PRODUCTION","Match clips against the last 30 days of published compilations and upcoming releases."),
        new("transcribe","Transcribe clips","\uE720","PRODUCTION","Create timestamped transcripts beside your MP4s with local speech recognition."),
        new("vod","VOD workspace","\uE714","PRODUCTION","Transcribe recordings, open Clip Library and access Premiere exports."),
        new("activity","Activity","\uE9D9","MANAGE","Monitor jobs, cancel individual actions and inspect results or recovery details."),
        new("presets","Presets","\uE8BC","MANAGE","Save repeatable configurations and choose which settings each tool opens with."),
        new("settings","Settings","\uE713","MANAGE","Manage preferences, duration tracking, monthly automation and updates.")
    ];

    private void BuildNavigation()
    {
        string group = "";
        foreach (var tool in Tools)
        {
            var panel = tool.Group == "MANAGE" ? Utility : Navigation;
            if (tool.Group != group)
            {
                group = tool.Group;
                if (panel == Navigation)
                {
                    var caption = Text(group, 11, "RailMuted", true);
                    caption.Margin = new(12, 12, 0, 5); panel.Children.Add(caption);
                }
                else panel.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(42, 255, 255, 255)), Margin = new(8, 0, 8, 7) });
            }
            var button = Button(tool.Title, () => Navigate(tool.Key));
            var icon = Glyph(tool.Icon, 16);
            icon.Width = 27;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(icon); row.Children.Add(new TextBlock { Text = tool.Title, VerticalAlignment = VerticalAlignment.Center });
            button.Content = row; button.ToolTip = tool.Help;
            button.Margin = new(0, 0, 0, 1); button.Padding = new(11, 4, 0, 4); button.MinHeight = 30;
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.FontWeight = FontWeights.Normal; button.FontSize = 13.5;
            button.BorderBrush = Brushes.Transparent;
            System.Windows.Automation.AutomationProperties.SetName(button, tool.Title);
            panel.Children.Add(button); links[tool.Key] = button;
        }
    }
    private static TextBlock Glyph(string icon, double size = 16) => new()
    { Text = icon, VerticalAlignment = VerticalAlignment.Center, FontSize = size, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets") };

    internal void Navigate(string key)
    {
        if (stopping) return;
        var tool = Tools.FirstOrDefault(t => t.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) ?? Tools[0];
        selected = tool.Key;
        Heading.Text = tool.Title; Subtitle.Text = tool.Help;
        foreach (var (id, button) in links)
        {
            if (selected == id) button.SetResourceReference(BackgroundProperty, "Solid");
            else button.Background = Brushes.Transparent;
            button.SetResourceReference(ForegroundProperty, selected == id ? "OnSolid" : "RailText");
            button.FontWeight = selected == id ? FontWeights.SemiBold : FontWeights.Normal;
        }
        links[selected].BringIntoView();
        PageHost.Content = GetPage(selected);
        if (selected == "home") { UpdateHome(true); _ = CountClipsAsync(); }
        if (selected == "activity") RefreshActivity(true);
        UpdateStrip();
    }

    private FrameworkElement GetPage(string key)
    {
        if (pages.TryGetValue(key, out var page)) return page;
        return pages[key] = key switch
        {
            "Archive" => new ArchiveView(this),
            "compilation" => new CompilationView(this),
            "history" or "recency" => new CompilationHistoryView(this, key == "history"),
            "seek" => new SearchView(this, null),
            "IdentifyClip" or "SeekDuplications" or "RemoveDuplicates" => new SearchView(this, Enum.Parse<PresetAction>(key)),
            "transcribe" => TranscriptionPage(),
            "vod" => VodPage(),
            "settings" => SettingsPage(),
            "presets" => PresetPage(),
            "activity" => ActivityPage(),
            "home" => HomePage(),
            "monthly" => new OrganizeView(this, null),
            _ => new OrganizeView(this, Enum.Parse<PresetAction>(key))
        };
    }

    internal Task AddToCompilationAsync(string[] paths, Action<CancellationToken>? verify = null) => ((CompilationView)GetPage("compilation")).AddAsync(paths, verify);
    internal void OpenCompilationHistory(bool saving, string folder)
    {
        Navigate(saving ? "history" : "recency");
        ((CompilationHistoryView)PageHost.Content).SetFolder(folder);
    }
    private void FindTool(object sender, RoutedEventArgs e)
    {
        var dialog = Dialog("Find a tool", 575, 490);
        var query = Input(); query.Margin = new(0, 0, 0, 12);
        var list = new ListBox { DisplayMemberPath = "Title", FontSize = 16, Padding = new(8) };
        void Filter()
        {
            list.ItemsSource = Tools.Where(t => (t.Title + " " + t.Help + " " + t.Key).Contains(query.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
            list.SelectedIndex = 0;
        }
        void OpenTool() { if (list.SelectedItem is Tool target) { dialog.Close(); Navigate(target.Key); } }
        query.TextChanged += (_, _) => Filter(); Filter();
        dialog.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter) { args.Handled = true; OpenTool(); }
            else if (args.Key == Key.Escape) dialog.Close();
            else if (args.Key is Key.Down or Key.Up && list.Items.Count > 0)
            {
                args.Handled = true;
                list.SelectedIndex = Math.Clamp(list.SelectedIndex + (args.Key == Key.Up ? -1 : 1), 0, list.Items.Count - 1);
                list.ScrollIntoView(list.SelectedItem);
            }
        };
        list.MouseDoubleClick += (_, _) => OpenTool();
        dialog.Content = new Border { Padding = new(20), Child = Split(Field("Search tools and actions", query), list) };
        dialog.Loaded += (_, _) => query.Focus();
        dialog.ShowDialog();
    }

    internal void RememberPath(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return;
        Preferences.RecentPaths.RemoveAll(p => p.Equals(folder, StringComparison.OrdinalIgnoreCase));
        Preferences.RecentPaths.Insert(0, folder);
        Preferences.RecentPaths = Preferences.RecentPaths.Take(12).ToList();
    }
    internal void SavePreferences()
    {
        try
        {
            var bounds = RestoreBounds;
            if (!bounds.IsEmpty && double.IsFinite(bounds.X) && bounds.Width > 0)
                Preferences.Bounds = new((int)bounds.X, (int)bounds.Y, (int)bounds.Width, (int)bounds.Height);
            Preferences.Maximized = WindowState == WindowState.Maximized; Preferences.Destination = selected;
            Preferences.Save(DataFolder);
        }
        catch (Exception ex) { Notify(ex.Message); }
    }
}





