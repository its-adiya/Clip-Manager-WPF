using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using static VideoTrayApp.Fixture;

namespace VideoTrayApp;

internal static class TranscriptionChecks
{
    internal static async Task Run(MainWindow host, string temp)
    {
        string root = Directory.CreateDirectory(Path.Combine(temp, "VODs")).FullName;
        string nested = Directory.CreateDirectory(Path.Combine(root, "Subfolder")).FullName;
        string first = Path.Combine(root, "Voice.MP4"), second = Path.Combine(nested, "Another.mp4");
        string firstText = Path.ChangeExtension(first, ".transcript.txt");
        string secondText = Path.ChangeExtension(second, ".transcript.txt");
        string timedCopy = Path.ChangeExtension(second, ".transcript.timestamped.txt");
        const string timestamped = "[00:00:00.000 - 00:00:01.000] Already timestamped.";
        WriteMp4(first, default, 1, 81);
        WriteMp4(second, default, 2, 82);
        File.WriteAllText(firstText, timestamped);
        File.WriteAllText(secondText, "Preserve edits");
        File.WriteAllText(timedCopy, timestamped);
        void Click(string label)
        {
            host.PageHost.UpdateLayout();
            var button = Visuals<Button>(host.PageHost).Single(b => b.Content as string == label);
            if (!button.IsEnabled) throw new InvalidOperationException($"{label} is unexpectedly disabled.");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        TextBox Input(string label) => Visuals<TextBox>(host.PageHost).Single(b => AutomationProperties.GetName(b) == label);
        int Pending() => host.Jobs.Count(job => job.Record.Action == "Transcribe clips");

        host.Navigate("vod");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Input("VOD workspace folder").Text = root;
        Click("Transcribe VODs");
        Assert(host.PageHost.Content is not TranscriptionView && host.Preferences.VodWorkspaceFolder != root,
            "An incomplete workspace is rejected without replacing the saved VOD path.");
        var launcher = Directory.CreateDirectory(Path.Combine(root, "Clip Library"));
        // The launcher is checked for presence only. No test invokes external applications.
        File.WriteAllText(Path.Combine(launcher.FullName, "Open Clip Library.cmd"), "");
        Click("Transcribe VODs");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert(host.PageHost.Content is TranscriptionView && Input("Clip folder").Text == root
            && UiPreferences.Load(host.DataFolder, out _).VodWorkspaceFolder == root && Pending() == 0,
            "A valid VOD workspace opens folder mode without automatically starting a transcription.");

        var settings = Visuals<Expander>(host.PageHost).Single();
        settings.IsExpanded = true;
        host.PageHost.UpdateLayout();
        var padding = Input("Speech padding (ms)");
        padding.Text = "1400";
        Click("Save settings");
        Assert(TranscriptionSettings.Load(host.DataFolder).SpeechPaddingMs != 1400, "Invalid speech padding is rejected.");
        padding.Text = "425";
        Input("Repetition limit").Text = "8";
        Click("Save settings");
        Assert(TranscriptionSettings.Load(host.DataFolder) is { SpeechPaddingMs: 425, RepetitionLimit: 8 },
            "Recognition settings persist to the existing transcription configuration.");

        settings.IsExpanded = false;
        var recurse = Visuals<CheckBox>(host.PageHost).Single(c => c.Content as string == "Include subfolders");
        Assert(recurse.IsChecked == false, "VOD transcription excludes nested recordings by default.");
        recurse.IsChecked = true;
        Click("Transcribe");
        await Wait(() => Pending() == 0);
        host.PageHost.UpdateLayout();
        Assert(Input("Transcription results").Text.Contains("Existing: 2")
            && File.ReadAllText(secondText) == "Preserve edits" && File.ReadAllText(timedCopy) == timestamped,
            "Recursive transcription skips timed outputs and preserves hand-edited originals.");

        Visuals<RadioButton>(host.PageHost).Single(r => r.Content as string == "One clip").IsChecked = true;
        host.PageHost.UpdateLayout();
        var clip = Input("MP4 clip");
        using (host.TryAcquireRead([firstText]) ?? throw new InvalidOperationException("Failed to reserve the output."))
        {
            clip.Text = first;
            Click("Transcribe");
            clip.Text = second;
            Click("Queue transcription");
            Assert(Pending() == 2 && !settings.IsEnabled, "Two independent requests queue safely against the shared transcription log.");
        }
        await Wait(() => Pending() == 0);
        Assert(settings.IsEnabled && File.ReadAllText(firstText) == timestamped
            && Input("Transcription results").Text.Contains(second) && Input("Transcription results").Text.Contains("Existing: 1"),
            "Single-file jobs finish in order without changing existing output.");
        if (Environment.GetEnvironmentVariable("CLIPS_SPEECH_FIXTURE") is { Length: > 0 } fixture)
        {
            string models = Directory.CreateDirectory(Path.Combine(host.DataFolder, "models")).FullName;
            foreach (var name in new[] { "ggml-silero-v6.2.0.bin", "ggml-base.bin" })
                File.Copy(Path.Combine(MainWindow.DefaultDataFolder, "models", name), Path.Combine(models, name));
            clip.Text = Path.Combine(temp, "Speech.mp4");
            File.Copy(fixture, clip.Text);
            Click("Transcribe");
            await Wait(() => Pending() == 0);
            string output = Path.ChangeExtension(clip.Text, ".transcript.txt");
            if (!File.Exists(output)) throw new InvalidOperationException(Input("Transcription results").Text);
            var content = File.ReadAllText(output);
            Assert(content.Contains("00:00:") && content.Contains("library", StringComparison.OrdinalIgnoreCase),
                "Media Foundation and local Whisper recognize speech with MP4 timestamps.");
        }
    }
}

