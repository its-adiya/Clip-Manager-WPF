using System.Diagnostics;
using System.Windows.Automation;
using static VideoTrayApp.Ui;

namespace VideoTrayApp;

internal partial class MainWindow
{
    private FrameworkElement TranscriptionPage() => new TranscriptionView(this);

    private FrameworkElement VodPage()
    {
        var folder = Input(string.IsNullOrWhiteSpace(Preferences.VodWorkspaceFolder)
            ? WorkingFolder : Preferences.VodWorkspaceFolder);
        var status = Text("", 13, "Muted");
        folder.TextChanged += (_, _) => status.Text = "";
        void Run(Action<string, string> action, string success)
        {
            try
            {
                string value = folder.Text.Trim().Trim('"');
                if (!Path.IsPathFullyQualified(value) || !Directory.Exists(value))
                    throw new DirectoryNotFoundException("Choose an available VOD workspace folder.");
                string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
                string launcher = Path.Combine(root, "Clip Library", "Open Clip Library.cmd");
                if (!File.Exists(launcher))
                    throw new FileNotFoundException(@"Choose a workspace containing Clip Library\Open Clip Library.cmd.");
                action(root, launcher);
                Preferences.VodWorkspaceFolder = root;
                RememberPath(root);
                SavePreferences();
                status.SetResourceReference(ForegroundProperty, "Good");
                status.Text = success;
            }
            catch (Exception error)
            {
                status.SetResourceReference(ForegroundProperty, "Danger");
                status.Text = error.Message;
            }
        }

        FrameworkElement Shortcut(string icon, string title, string description, string label, Action click, bool primary = false)
        {
            var row = new DockPanel();
            var glyph = Glyph(icon, 19);
            glyph.SetResourceReference(ForegroundProperty, "Accent");
            glyph.HorizontalAlignment = HorizontalAlignment.Center;
            var badge = new Border
            {
                Child = glyph,
                Width = 40,
                Height = 40,
                CornerRadius = new(10),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new(0, 0, 13, 0)
            };
            badge.SetResourceReference(BackgroundProperty, "Soft");
            var button = Button(label, click, primary);
            button.VerticalAlignment = VerticalAlignment.Center;
            button.Margin = new Thickness(16, 0, 0, 0);
            button.MinWidth = 184;
            DockPanel.SetDock(button, Dock.Right);
            row.Children.Add(button);
            row.Children.Add(badge);
            row.Children.Add(Stack(Text(title, 15, bold: true), Text(description, 13, "Muted")));
            return Card(row);
        }

        var source = Card(Stack(PathField("VOD workspace folder", folder),
            Text(@"Choose the folder containing your recordings and Clip Library\Open Clip Library.cmd.", 13, "Muted"), status));
        var transcribe = Shortcut("\uE720", "Timed transcripts", "Select this folder in Transcribe clips and review the settings.",
            "Transcribe VODs", () => Run((root, _) =>
            {
                Navigate("transcribe");
                ((TranscriptionView)GetPage("transcribe")).UseFolder(root);
            }, "Selected this workspace for transcription."), true);
        var library = Shortcut("\uE8B9", "Clip review", "Run the workspace’s Clip Library launcher to review clips and export for Premiere.",
            "Open Clip Library", () => Run((_, launcher) =>
                Process.Start(new ProcessStartInfo(launcher) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(launcher)! }),
                "Opened Clip Library."));
        var exports = Shortcut("\uE8B7", "Premiere exports", "Browse reports and exports in the Finished folder.",
            "Open Premiere exports", () => Run((root, _) =>
            {
                string finished = Path.Combine(root, "Finished");
                if (!Directory.Exists(finished)) throw new DirectoryNotFoundException("The Finished folder appears after the first VOD clip report.");
                Ui.Open(finished);
            }, "Opened Finished."));
        return Scroll(Stack(source, transcribe, library, exports));
    }
}

internal sealed class TranscriptionView : UserControl
{
    private readonly MainWindow host;
    private readonly RadioButton clipMode = new() { Content = "One clip", IsChecked = true, Margin = new(0, 3, 22, 14) };
    private readonly RadioButton folderMode = new() { Content = "Folder", Margin = new(0, 3, 0, 14) };
    private readonly CheckBox recursive = Check("Include subfolders");
    private readonly TextBox clip = Input(), folder = Input(), result = Input();
    private readonly FrameworkElement clipField, folderField;
    private readonly Button launch;
    private readonly HashSet<string> pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly TextBlock queue = Text("", 13, "Muted");
    private readonly TextBlock status = Text("", 14, bold: true);
    private readonly TextBlock settingsMessage = Text("", 13, "Muted");
    private readonly TextBox threads = Input("", 122), padding = Input("", 160), repeats = Input("", 156), prompt = Input();
    private readonly Expander settings;
    private readonly Border output;
    private readonly Button openFolder, openLog, openTranscript;
    private string resultFolder = "", transcript = "";
    private bool invalidSettings, dirty;
    private string SettingsPath => Path.Combine(host.DataFolder, "transcription_settings.json");
    private string LogPath => Path.Combine(host.DataFolder, "transcription.log");

    internal TranscriptionView(MainWindow host)
    {
        this.host = host;
        folder.Text = host.WorkingFolder;
        clipField = PathField("MP4 clip", clip, true);
        folderField = PathField("Clip folder", folder);
        launch = Button("Transcribe", async () =>
        {
            try { await SubmitAsync(); }
            catch (Exception ex) { queue.Text = ex.Message; queue.Visibility = Visibility.Visible; }
        }, true);
        queue.Margin = new(0, 8, 0, 0);
        var actions = Row(launch, Button("View activity", () => host.Navigate("activity")));
        actions.Margin = new(0, 15, 0, 0);
        var inputs = Card(Stack(Row(clipMode, folderMode), clipField, folderField, recursive,
            Text("Each MP4 gets a timestamped .transcript.txt file beside it. Existing timed transcripts are skipped. "
                + "Plain-text originals stay intact with a separate .transcript.timestamped.txt copy.", 13, "Muted"),
            actions, queue));
        var note = Text("Speech recognition runs on this PC. The first run with speech downloads about 149 MB of models. "
            + "Each recording stays in its detected language, with no profanity filter.", 13, "Muted");
        note.Margin = new(0, 0, 0, 12);
        settings = BuildSettings();
        result.IsReadOnly = true;
        result.TextWrapping = TextWrapping.Wrap;
        result.VerticalContentAlignment = VerticalAlignment.Top;
        result.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        result.Height = 148;
        result.Margin = new(0, 10, 0, 10);
        AutomationProperties.SetName(result, "Transcription results");
        openFolder = Button("Open folder", () => Ui.Open(resultFolder));
        openLog = Button("Open diagnostics", () => Ui.Open(LogPath));
        openTranscript = Button("Open transcript", () => Ui.Open(transcript));
        output = Card(Stack(status, result, Row(openTranscript, openFolder, openLog)));
        output.Visibility = Visibility.Collapsed;
        Content = Scroll(Stack(inputs, output, Card(Stack(note, settings))));
        clipMode.Checked += (_, _) => Refresh();
        folderMode.Checked += (_, _) => Refresh();
        clip.TextChanged += (_, _) => Refresh();
        folder.TextChanged += (_, _) => Refresh();
        Refresh();
    }

    internal void UseFolder(string path)
    {
        folder.Text = path;
        recursive.IsChecked = false;
        folderMode.IsChecked = true;
        ((ScrollViewer)Content).ScrollToHome();
    }

    private bool FolderMode => folderMode.IsChecked == true;
    private string Source => (FolderMode ? folder : clip).Text.Trim().Trim('"');
    private void Refresh()
    {
        folderField.Visibility = recursive.Visibility = FolderMode ? Visibility.Visible : Visibility.Collapsed;
        clipField.Visibility = FolderMode ? Visibility.Collapsed : Visibility.Visible;
        settings.IsEnabled = pending.Count == 0;
        string key = Source;
        if (pending.Count > 0 && Path.IsPathFullyQualified(key))
        {
            try { key = Path.TrimEndingDirectorySeparator(Path.GetFullPath(key)); }
            catch (Exception ex) when (ex is ArgumentException or IOException) { }
        }
        bool same = pending.Contains(key);
        launch.IsEnabled = !same && Source.Length > 0 && (FolderMode || VideoFiles.IsMp4(Source)) && !invalidSettings;
        launch.Content = same ? "Already queued" : pending.Count == 0 ? "Transcribe" : "Queue transcription";
        queue.Text = invalidSettings ? "Review recognition settings before transcribing."
            : pending.Count != 0 ? $"Transcriptions in progress or queued: {pending.Count}. Cancel individual jobs in Activity."
            : !FolderMode && Source.Length > 0 && !VideoFiles.IsMp4(Source) ? "Choose an MP4 clip." : "";
        queue.Visibility = queue.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task SubmitAsync()
    {
        string path = Source;
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("Choose a full path to an MP4 or folder.");
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        bool batch = FolderMode, includeNested = batch && recursive.IsChecked == true;
        if (!batch) VideoFiles.RequireMp4(path);
        if (dirty && !SaveSettings()) return;
        if (!pending.Add(path)) return;
        Refresh();
        try
        {
            string context = batch ? $"{path}\nInclude subfolders: {includeNested}" : path;
            // The latest-run log and model cache are shared. A second request queues
            // behind the first without preventing independent tools from running.
            string[] outputs = batch ? [path] : [Path.ChangeExtension(path, ".transcript.txt"),
                Path.ChangeExtension(path, ".transcript.timestamped.txt")];
            var outcome = await host.RunAsync("Transcribe clips", context, [path, SettingsPath],
                [.. outputs, LogPath, Path.Combine(host.DataFolder, "models")],
                (progress, token) => Transcription.RunAsync(path, batch, includeNested, host.DataFolder, progress, token)
                    .GetAwaiter().GetResult());
            resultFolder = batch ? path : Path.GetDirectoryName(path)!;
            if (outcome.State is JobState.Completed or JobState.CompletedWithIssues) host.RememberPath(resultFolder);
            transcript = batch ? "" : outputs.LastOrDefault(File.Exists) ?? "";
            status.Text = outcome.State switch
            {
                JobState.Completed => "Transcription complete",
                JobState.CompletedWithIssues => "Review transcription issues",
                JobState.Cancelled => "Cancelled. Finished transcripts were kept.",
                _ => "Transcription failed"
            };
            result.Text = path + "\n" + outcome.Details;
            result.ScrollToHome();
            output.Visibility = Visibility.Visible;
            openFolder.IsEnabled = Directory.Exists(resultFolder);
            openLog.IsEnabled = File.Exists(LogPath);
            openTranscript.Visibility = transcript.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { pending.Remove(path); Refresh(); }
    }

    private Expander BuildSettings()
    {
        var panel = new Expander { Header = "Recognition settings" };
        prompt.MaxLength = 256;
        var form = Stack(Row(Field($"CPU threads (1–{Environment.ProcessorCount})", threads),
                Field("Speech padding (ms)", padding), Field("Repetition limit", repeats)),
            Field("English vocabulary hints (optional, up to 256 characters)", prompt),
            Row(Button("Save settings", () => SaveSettings()), Button("Use defaults", () => Fill(new()))), settingsMessage);
        form.Margin = new(0, 13, 0, 0);
        panel.Content = form;
        try { Fill(TranscriptionSettings.Load(host.DataFolder)); }
        catch (Exception error)
        {
            invalidSettings = true;
            Fill(new());
            panel.IsExpanded = true;
            settingsMessage.Text = error.Message + " Saving will keep a backup of the original file.";
        }
        foreach (var field in new[] { threads, padding, repeats, prompt })
            field.TextChanged += (_, _) =>
            {
                dirty = true;
                settingsMessage.Text = invalidSettings ? "Save to back up the original file and use these settings."
                    : "Changes are saved when you start a transcription.";
            };
        return panel;
    }

    private void Fill(TranscriptionSettings value)
    {
        threads.Text = value.Threads.ToString();
        padding.Text = value.SpeechPaddingMs.ToString();
        repeats.Text = value.RepetitionLimit.ToString();
        prompt.Text = value.EmotePrompt;
    }

    private bool SaveSettings()
    {
        static int Parse(string input, string label, int min, int max)
        {
            if (int.TryParse(input, out int value) && value >= min && value <= max) return value;
            throw new ArgumentException($"{label} must be a whole number between {min} and {max}.");
        }
        try
        {
            var options = new TranscriptionSettings
            {
                Threads = Parse(threads.Text, "CPU threads", 1, Environment.ProcessorCount),
                SpeechPaddingMs = Parse(padding.Text, "Speech padding", 0, 1000),
                RepetitionLimit = Parse(repeats.Text, "Repetition limit", 3, 20),
                EmotePrompt = prompt.Text.Trim()
            };
            if (invalidSettings) LocalJson.Backup(SettingsPath);
            AtomicJson.Save(SettingsPath, options);
            invalidSettings = dirty = false;
            settingsMessage.Text = "Recognition settings saved.";
            Refresh();
            return true;
        }
        catch (Exception ex)
        {
            settingsMessage.Text = ex.Message;
            settings.IsExpanded = true;
            settings.BringIntoView();
            return false;
        }
    }
}
