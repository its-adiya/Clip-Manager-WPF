using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using static VideoTrayApp.Fixture;

namespace VideoTrayApp;

internal sealed class TestApp(string[] args) : App
{
    [STAThread]
    public static int Main(string[] args)
    {
        var app = new TestApp(args);
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Resources = new ResourceDictionary { Source = new Uri("/ClipsManager;component/Theme.xaml", UriKind.Relative) };
        return app.Run();
    }
    protected override async void OnStartup(StartupEventArgs e)
    {
        int result = 0;
        var dir = Directory.CreateTempSubdirectory("ClipsManager-WPF-");
        try
        {
            var suites = new Dictionary<string, Func<MainWindow, string, Task>>(StringComparer.OrdinalIgnoreCase)
            {
                ["shell"] = Shell,
                ["lifecycle"] = LifecycleChecks.Run,
                ["concurrency"] = ConcurrencyChecks.Run,
                ["organize"] = OrganizeChecks.Run,
                ["search"] = SearchChecks.Run,
                ["compilation"] = CompilationChecks.Run,
                ["archive"] = ArchiveChecks.Run,
                ["transcription"] = TranscriptionChecks.Run
            };
            foreach (var name in args.Length == 0 ? suites.Keys.ToArray() : args)
            {
                Console.WriteLine($"Running {name}…");
                var folder = dir.CreateSubdirectory(name);
                var host = new MainWindow(folder.CreateSubdirectory("Profile").FullName)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -24000,
                    Top = -24000,
                    Width = 1280,
                    Height = 860,
                    ShowInTaskbar = false,
                    ShowActivated = false
                };
                MainWindow = host;
                host.Show();
                try
                {
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    await suites[name](host, folder.FullName);
                }
                finally
                {
                    host.Hide();
                    await host.DrainAsync();
                }
            }
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); result = 1; }
        finally
        {
            try { dir.Delete(true); } catch (IOException ex) { Console.WriteLine(ex.Message); }
            Shutdown(result);
        }
    }

    private static async Task Shell(MainWindow host, string temp)
    {
        var version = typeof(AppUpdater).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        Assert(AppUpdater.CurrentVersion.ToString(3) == version.Split('+', '-')[0], "Updater version matches the app release version.");
        Assert(AppUpdater.ReleasesUrl == "https://github.com/its-adiya/Clip-Manager-WPF/releases", "Updates use the WPF release repository.");
        var images = Environment.GetEnvironmentVariable("CLIPS_TEST_SCREENSHOTS");
        foreach (var theme in new[] { AppTheme.Light, AppTheme.Dark })
        {
            Theme(theme);
            host.Width = theme == AppTheme.Light ? 1280 : 980; host.Height = theme == AppTheme.Light ? 860 : 680;
            foreach (var tool in VideoTrayApp.MainWindow.Tools)
            {
                host.Navigate(tool.Key);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                host.UpdateLayout();
                Assert(host.Heading.Text == tool.Title && host.PageHost.Content is FrameworkElement { ActualWidth: > 0, ActualHeight: > 0 },
                    $"{theme} layout opens {tool.Title}.");
                if (string.IsNullOrEmpty(images)) continue;
                Directory.CreateDirectory(images);
                var root = (FrameworkElement)host.Content;
                var bitmap = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(root);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var output = File.Create(Path.Combine(images, $"{tool.Key}-{theme}.png"));
                encoder.Save(output);
            }
        }
        var preset = new ActionPreset { Name = "Default", Action = PresetAction.NameByTens, Target = temp, UseWorkingFolder = false };
        var store = new PresetStore { Presets = [preset], Defaults = { [preset.Action] = preset.Id } };
        var path = Path.Combine(host.DataFolder, "presets.json");
        store.Save(path);
        Assert(PresetStore.Load(path).DefaultFor(preset.Action)?.Target == temp, "Default preset round-trips.");
        var folder = Directory.CreateDirectory(Path.Combine(temp, "Tracking")).FullName;
        WriteMp4(Path.Combine(folder, "test.mp4"), default, 65, 1);
        using var tracker = new FolderDurationTracker(VideoFiles.CreateExtensions());
        tracker.SetFolders([folder]);
        await Wait(() => File.Exists(Path.Combine(folder, "1M5S.txt")));
        Assert(tracker.Totals[folder].Duration?.TotalSeconds == 65, "Tracking restores the playback marker.");
        var interrupted = new ActivityHistory(host.DataFolder);
        interrupted.Add(new JobRecord("Interrupted", "test", DateTimeOffset.Now, null, JobState.Running, ""));
        interrupted.Save(host.DataFolder);
        Assert(new ActivityHistory(host.DataFolder).Entries.Last().State == JobState.Interrupted, "Unfinished history is identified after restart.");
    }
}


