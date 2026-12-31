using Microsoft.Win32;

namespace VideoTrayApp;

public partial class App : Application
{
    private Mutex? mutex;
    private EventWaitHandle? activation;
    private RegisteredWaitHandle? listener;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var profile = Environment.GetEnvironmentVariable("CLIPSMANAGER_DATA_FOLDER");
        try
        {
            // Keep the legacy and WPF apps mutually exclusive on the default data store.
            // An isolated test/portable profile gets its own activation event.
            var suffix = "";
            if (string.IsNullOrWhiteSpace(profile)) profile = null;
            else
            {
                if (!Path.IsPathFullyQualified(profile))
                    throw new ArgumentException("CLIPSMANAGER_DATA_FOLDER must be an absolute path.");
                profile = OperationCoordinator.NormalizePath(profile);
                if (ClipIdentifier.SamePath(profile, VideoTrayApp.MainWindow.DefaultDataFolder)) profile = null;
                else
                {
                    var bytes = System.Text.Encoding.UTF8.GetBytes(profile.ToUpperInvariant());
                    suffix = "_" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
                }
            }
            mutex = new Mutex(true, "ClipsManager_SingleInstance" + suffix, out bool first);
            activation = new EventWaitHandle(false, EventResetMode.AutoReset, "ClipsManager_Activate" + suffix);
            if (!first) { activation.Set(); Shutdown(); return; }
            var shell = new MainWindow(profile);
            MainWindow = shell;
            listener = ThreadPool.RegisterWaitForSingleObject(activation, (_, _) => Dispatcher.InvokeAsync(shell.Restore), null, Timeout.Infinite, false);
            SystemEvents.UserPreferenceChanged += RefreshTheme;
            SessionEnding += (_, _) => shell.EndSession();
            shell.Start();
        }
        catch (Exception ex)
        {
            var logs = profile != null && Path.IsPathFullyQualified(profile) ? profile : VideoTrayApp.MainWindow.DefaultDataFolder;
            try { Directory.CreateDirectory(logs); File.AppendAllText(Path.Combine(logs, "error.log"), $"{DateTime.Now:g} {ex}\n"); } catch { }
            Ui.Error("Clips Manager could not start.\n" + ex.Message);
            Shutdown(1);
        }
    }

    private void RefreshTheme(object sender, UserPreferenceChangedEventArgs e) =>
        Dispatcher.InvokeAsync(() => { if (MainWindow is MainWindow shell) Theme(shell.Preferences.Theme); });

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= RefreshTheme;
        listener?.Unregister(null); activation?.Dispose(); mutex?.Dispose();
        base.OnExit(e);
    }

    internal static void Theme(AppTheme theme)
    {
        bool dark = theme == AppTheme.Dark;
        if (theme == AppTheme.System)
            try { dark = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0; }
            catch { dark = false; }
        void Set(string key, string light, string night, Brush contrast)
        {
            var value = SystemParameters.HighContrast ? contrast : new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? night : light));
            value.Freeze();
            Current.Resources[key] = value;
        }
        Set("Canvas", "#F5F6FA", "#11131C", SystemColors.WindowBrush);
        Set("Surface", "#FFFFFF", "#1C1F2B", SystemColors.WindowBrush);
        Set("Text", "#1B1D32", "#F4F4FC", SystemColors.WindowTextBrush);
        Set("Muted", "#62697F", "#B0B5C9", SystemColors.WindowTextBrush);
        Set("Line", "#DFE2EC", "#363A4B", SystemColors.WindowTextBrush);
        Set("Accent", "#5944CC", "#B4A5FF", SystemColors.HotTrackBrush);
        Set("Soft", "#EEEAFE", "#343053", SystemColors.WindowBrush);
        Set("Solid", "#654BE1", "#684FDB", SystemColors.HighlightBrush);
        Set("OnSolid", "#FFFFFF", "#FFFFFF", SystemColors.HighlightTextBrush);
        Set("Danger", "#B43244", "#FF949E", SystemColors.WindowTextBrush);
        Set("Rail", "#191B30", "#191B2A", SystemColors.WindowBrush);
        Set("RailText", "#CED1E5", "#CED1E5", SystemColors.WindowTextBrush);
        Set("RailMuted", "#999FBE", "#999FBE", SystemColors.WindowTextBrush);
        Set("RailTitle", "#FFFFFF", "#FFFFFF", SystemColors.WindowTextBrush);
        Set("Good", "#08795E", "#62D5B3", SystemColors.WindowTextBrush);
        Set("GreenSoft", "#DEF6EF", "#173C39", SystemColors.WindowBrush);
        Set("Amber", "#A55E10", "#FFBF70", SystemColors.WindowTextBrush);
        Set("AmberSoft", "#FFF1D9", "#422F22", SystemColors.WindowBrush);
    }
}




