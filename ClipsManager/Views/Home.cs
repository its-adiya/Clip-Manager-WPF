using static VideoTrayApp.Ui;
using System.Windows.Controls.Primitives;
using System.Windows.Shapes;

namespace VideoTrayApp;

internal partial class MainWindow
{
    private readonly TextBlock folderLabel = Text("", 20, "Text", true);
    private readonly TextBlock folderStats = Text("", 13, "Muted");
    private readonly TextBlock folderLocation = Text("", 13, "Muted");
    private readonly TextBlock alert = Text("", 13, "Danger");
    private readonly StackPanel recentPanel = Stack(), watchPanel = Stack();
    private readonly TextBlock routeLine = Text("", 14, "Text", true), routeCounter = Text("", 13, "Muted");
    private int homeRevision = -1;
    private string? lastRoots;
    private Button choose = null!, reveal = null!;
    private FrameworkElement HomePage()
    {
        alert.Margin = new(0, 0, 0, 12);
        choose = Button("Choose folder", ChooseFolder, true);
        reveal = Button("Open in Explorer", () => Open(WorkingFolder));
        var actions = Row(choose, reveal, Button("Duration tracking", () => SettingsTab(1)));
        actions.Margin = new(0, 17, 0, 0);
        var kicker = Text("WORKING FOLDER", 11.5, "Accent", true); kicker.Margin = new(0, 0, 0, 7);
        folderLocation.Margin = new(0, 3, 0, 0);
        folderLocation.TextTrimming = TextTrimming.CharacterEllipsis; folderLocation.TextWrapping = TextWrapping.NoWrap;
        folderStats.Margin = new(0, 4, 0, 0);
        var hero = new Grid();
        hero.Children.Add(FilmArt());
        var intro = Stack(kicker, folderLabel, folderLocation, folderStats, actions);
        intro.Margin = new(0, 0, 202, 0);
        hero.Children.Add(intro);
        hero.SizeChanged += (_, _) =>
        {
            hero.Children[0].Visibility = hero.ActualWidth < 675 ? Visibility.Collapsed : Visibility.Visible;
            intro.Margin = new(0, 0, hero.ActualWidth < 675 ? 0 : 202, 0);
        };
        var card = Card(hero); card.Padding = new(23, 19, 20, 16);
        var shortcuts = new UniformGrid { Columns = 3, Margin = new(-5, 0, -5, 9) };
        void Shortcut(string key, string title, string sub, string color, string tint)
        {
            var tool = Tools.Single(t => t.Key == key);
            var button = Button(title, () => Navigate(key));
            var icon = Glyph(tool.Icon, 19); icon.SetResourceReference(ForegroundProperty, color);
            var badge = new Border { Width = 37, Height = 37, CornerRadius = new(10), Child = icon, HorizontalAlignment = HorizontalAlignment.Left };
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            badge.SetResourceReference(BackgroundProperty, tint);
            var arrow = Glyph("\uE76C", 12); arrow.SetResourceReference(ForegroundProperty, "Muted"); arrow.HorizontalAlignment = HorizontalAlignment.Right;
            var icons = new Grid(); icons.Children.Add(badge); icons.Children.Add(arrow);
            var label = Text(title, 15, bold: true); label.Margin = new(0, 10, 0, 3);
            var hint = Text(sub, 13, "Muted"); hint.FontWeight = FontWeights.Normal;
            button.Content = Stack(icons, label, hint);
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch; button.VerticalContentAlignment = VerticalAlignment.Top;
            button.Padding = new(17, 15, 15, 16); button.Margin = new(5, 0, 5, 5);
            shortcuts.Children.Add(button);
        }
        Shortcut("seek", "Find clips", "Search by date, length or FPS", "Accent", "Soft");
        Shortcut("PrepareBatch", "Prepare a batch", "Build a set to a target length", "Good", "GreenSoft");
        Shortcut("compilation", "Create a compilation", "Collect clips in a session", "Amber", "AmberSoft");
        var quick = Text("Quick actions", 17, bold: true); quick.Margin = new(0, 5, 0, 12);
        var details = new Grid();
        details.ColumnDefinitions.Add(new ColumnDefinition { Width = new(1.45, GridUnitType.Star) });
        details.ColumnDefinitions.Add(new ColumnDefinition());
        var activity = Card(Stack(HomeHeading("Recent activity", "View all", "activity"), recentPanel));
        activity.Margin = new(0, 0, 12, 12);
        routeLine.Margin = new(0, 7, 0, 4);
        var status = Card(Stack(HomeHeading("Archive", "Manage", "Archive"), routeLine, routeCounter, watchPanel));
        Grid.SetColumn(status, 1);
        details.Children.Add(activity); details.Children.Add(status);
        return Scroll(Stack(alert, card, quick, shortcuts, details));
    }

    private UIElement FilmArt()
    {
        var canvas = new Canvas { Width = 185, Height = 139, HorizontalAlignment = HorizontalAlignment.Right, IsHitTestVisible = false };
        void Frame(double x, double y, double angle, Color start, Color end, bool play = false)
        {
            var grid = new Grid();
            if (play)
            {
                var line = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M 0,6 L 43,6 M 49,6 L 61,6 M 67,6 L 93,6"),
                    Stroke = Brushes.White,
                    StrokeThickness = 2.4,
                    Opacity = .55,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new(10, 0, 10, 9)
                };
                grid.Children.Add(line);
                grid.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M 0,0 L 24,14 0,28 Z"), Fill = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new(5, 0, 0, 6) });
            }
            var rect = new Border
            {
                Background = new LinearGradientBrush(start, end, 48),
                Width = 118,
                Height = 81,
                CornerRadius = new(13),
                Child = grid,
                RenderTransformOrigin = new(0.5, 0.5),
                RenderTransform = new RotateTransform(angle),
                BorderThickness = new(1.6),
                BorderBrush = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255))
            };
            Canvas.SetLeft(rect, x); Canvas.SetTop(rect, y); canvas.Children.Add(rect);
        }
        Frame(14, 24, -18, Color.FromRgb(193, 181, 255), Color.FromRgb(151, 131, 246));
        Frame(33, 23, -4, Color.FromRgb(156, 136, 255), Color.FromRgb(101, 78, 216));
        Frame(46, 41, 10, Color.FromRgb(132, 103, 255), Color.FromRgb(73, 51, 190), true);
        return canvas;
    }
    private DockPanel HomeHeading(string text, string action, string key)
    {
        var dock = new DockPanel { Margin = new(0, 0, 0, 7) };
        var link = Button(action, () => Navigate(key)); link.MinHeight = 27; link.Margin = new(); link.Padding = new(6, 3, 6, 3);
        link.BorderThickness = new(0); link.SetResourceReference(ForegroundProperty, "Accent");
        DockPanel.SetDock(link, Dock.Right); dock.Children.Add(link); dock.Children.Add(Text(text, 16, bold: true));
        return dock;
    }
    private void UpdateHome(bool force = false)
    {
        alert.Text = warning;
        alert.Visibility = warning.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        bool empty = WorkingFolder.Length == 0;
        folderLabel.Text = empty ? "Choose a folder to get started" : System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(WorkingFolder));
        if (folderLabel.Text.Length == 0) folderLabel.Text = WorkingFolder;
        folderLocation.Text = empty ? "Set a default for organizing MP4s. You can change it in any tool." : WorkingFolder;
        folderLocation.ToolTip = folderLocation.Text;
        choose.Content = empty ? "Choose folder" : "Change folder";
        reveal.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        folderStats.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        var status = Archives.Status;
        int running = Archives.Routes.Count(r => r.Worker.Running);
        routeLine.Text = status.Paused ? "Paused" : running == 0 ? "No active routes" : $"{running} active   ·   {status.Queued} pending";
        routeCounter.Text = status.Warning.Length > 0 ? status.Warning : $"{status.Copied} verified   ·   {status.Failed} failed\nLast copy   {status.LastSuccess?.ToLocalTime().ToString("g") ?? "—"}";
        string totals = RootStats();
        if (lastRoots != totals || force)
        {
            lastRoots = totals; watchPanel.Children.Clear();
            var title = Text("Duration tracking", 14, bold: true); title.Margin = new(0, 18, 0, 5); watchPanel.Children.Add(title);
            if (roots.Count == 0) watchPanel.Children.Add(Text("Add folders to see playback totals.", 13, "Muted"));
            else watchPanel.Children.Add(Text(totals, 13, "Muted"));
        }
        if (homeRevision == changes && !force) return;
        recentPanel.Children.Clear(); homeRevision = changes;
        var recent = history.Entries.Reverse().Take(4).ToArray();
        if (recent.Length == 0)
        {
            var icon = Glyph("\uE9D9", 26); icon.SetResourceReference(ForegroundProperty, "Muted"); icon.Margin = new(0, 16, 0, 10);
            recentPanel.Children.Add(Stack(icon, Text("No activity yet", 15, bold: true), Text("Previews, jobs and recovery details will appear here.", 13, "Muted")));
        }
        foreach (var record in recent)
        {
            var dock = new DockPanel { Margin = new(0, 6, 0, 7) };
            var state = Text(StateLabel(record.State), 12, record.State switch { JobState.Completed => "Good", JobState.Failed => "Danger", _ => "Accent" }, true);
            state.Margin = new(9, 0, 0, 0);
            DockPanel.SetDock(state, Dock.Right); dock.Children.Add(state);
            dock.Children.Add(Stack(Text(record.Action, 14, bold: true), Text(record.Started.ToLocalTime().ToString("g"), 12, "Muted")));
            recentPanel.Children.Add(dock);
        }
    }

    private void ChooseFolder()
    {
        if (BrowseFolder(WorkingFolder) is not string folder) return;
        ActionPreset.ValidateFolder(folder);
        Directory.CreateDirectory(DataFolder);
        File.WriteAllText(System.IO.Path.Combine(DataFolder, "working_folder.txt"), folder);
        WorkingFolder = folder; RememberPath(folder); Preferences.SetupDismissed = true; SavePreferences();
        UpdateHome(true); _ = CountClipsAsync();
    }
    private async Task CountClipsAsync()
    {
        var path = WorkingFolder;
        if (path.Length == 0) return;
        folderStats.Text = "Counting MP4s…";
        try
        {
            var count = await Task.Run(() => Directory.EnumerateFiles(path).Count(p => VideoFiles.IsMp4(p) && (File.GetAttributes(p) & FileAttributes.ReparsePoint) == 0));
            if (WorkingFolder == path) folderStats.Text = $"{count:N0} MP4 clips directly in this folder";
        }
        catch (Exception ex) { if (WorkingFolder == path) folderStats.Text = "Folder unavailable. " + ex.Message; }
    }
    private string RootStats()
    {
        var snapshot = tracker.Totals;
        return string.Join("\n", roots.Select(path => path + "   ·   " + (snapshot.TryGetValue(path, out var item)
            ? item.Duration.HasValue ? Duration(item.Duration.Value) + (item.Complete ? "" : " (partial)") : "Unavailable" : "Checking…")));
    }
}

