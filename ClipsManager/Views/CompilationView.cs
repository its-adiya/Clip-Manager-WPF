using Microsoft.Win32;
using System.Windows.Automation;

namespace VideoTrayApp;

internal sealed class CompilationView : UserControl
{
    private readonly MainWindow host;
    private readonly CompilationSessions store;
    private readonly ComboBox picker = new() { MinWidth = 210, MaxWidth = 265, Margin = new(0, 0, 10, 4) };
    private readonly TextBox destination = Ui.Input(), source = Ui.Input();
    private readonly TextBlock duration = Ui.Text("", 16, "Accent", true);
    private readonly TextBlock folder = Ui.Text("", 13, "Muted");
    private readonly TextBlock warning = Ui.Text("", 13, "Danger");
    private readonly TextBlock sourceWarning = Ui.Text("", 13, "Danger");
    private readonly TextBlock status = Ui.Text("", 13, "Muted");
    private readonly TabControl tabs = new();
    private readonly Expander sourceSettings = new() { Margin = new(0, 0, 0, 10) };
    private readonly Button add, addSelected, rename, forget, stopWatching, newSession, cancel, watch;
    private readonly CompilationList contents = new(CompilationList.Mode.Contents), watched;
    private readonly FrameworkElement setup, workspace, sourceField;
    private readonly HashSet<Guid> adding = [];
    private CompilationSession? displayed;
    private CompilationMonitor? sourceMonitor, targetMonitor;
    private bool draft, updating, renaming;
    private int selectedCount;

    internal CompilationView(MainWindow host)
    {
        this.host = host;
        store = host.Compilations;
        AutomationProperties.SetName(picker, "Compilation sessions");
        picker.SelectionChanged += (_, _) =>
        {
            if (!updating && picker.SelectedItem is CompilationSession session && session != store.Active)
                Try(() => store.Select(session.Id));
        };

        newSession = Ui.Button("New session", () =>
        {
            draft = true;
            destination.Clear();
            ShowSession();
            destination.Focus();
        });
        cancel = Ui.Button("Cancel", () => { draft = false; ShowSession(); });
        var lockIn = Ui.Button("Lock in folder", LockIn, true);
        lockIn.IsEnabled = store.Warning.Length == 0;
        var explanation = Ui.Text("Use an empty folder to start fresh. Adding clips shuffles and numbers every MP4 in the compilation folder. Your original clips stay in place.", 14, "Muted");
        explanation.Margin = new(0, 5, 0, 18);
        setup = Ui.Scroll(Ui.Stack(Ui.Card(Ui.Stack(
            Ui.Text("Choose a compilation folder", 19, "Text", true),
            explanation,
            Ui.PathField("Compilation folder", destination),
            Ui.Row(lockIn, cancel))), Ui.Text(store.Warning, 13, "Danger")));

        add = Ui.Button("Add clips…", Browse, true);
        rename = Ui.Button("Rename folder…", async () => await RenameAsync());
        forget = Ui.Button("Forget session…", Forget);
        duration.Margin = new(4, 0, 0, 4);
        folder.Margin = new(0, 4, 0, 6);
        folder.TextWrapping = TextWrapping.NoWrap;
        folder.TextTrimming = TextTrimming.CharacterEllipsis;
        status.Visibility = warning.Visibility = sourceWarning.Visibility = Visibility.Collapsed;
        var header = Ui.Stack(Ui.Card(Ui.Stack(
            Ui.Row(picker, newSession, duration), folder,
            Ui.Row(add, Ui.Button("Open folder", () => Ui.Open(displayed!.Folder)),
                Ui.Button("Refresh", Refresh), rename, forget),
            Ui.Text("Drop MP4s here. Adding clips verifies each copy, then shuffles and renumbers the compilation.", 13, "Muted"),
            warning, status)));
        var compilation = Ui.Split(Ui.Row(
            Ui.Button("Save compilation state", () => host.OpenCompilationHistory(true, displayed!.Folder)),
            Ui.Button("Check clips recency", () => host.OpenCompilationHistory(false, displayed!.Folder))), contents);
        addSelected = Ui.Button("Add selected clips", async () =>
        {
            var items = watched!.Selection.ToArray();
            await AddAsync(items.Select(i => i.Path).ToArray(), items.Select(i => i.File!).ToArray());
        }, true);
        watched = new(CompilationList.Mode.Watched, addSelected);
        watched.CheckChanged += count => { selectedCount = count; EnableActions(); };
        sourceField = Ui.PathField("Watch MP4s directly in this source folder", source);
        sourceField.Margin = new(0, 10, 0, 10);
        watch = Ui.Button("Watch folder", () => SetSource(source.Text.Trim()));
        stopWatching = Ui.Button("Stop watching", () => SetSource(""));
        sourceSettings.Content = Ui.Stack(sourceField, Ui.Row(watch, stopWatching));
        sourceSettings.Expanded += (_, _) => ResizeTabs();
        sourceSettings.Collapsed += (_, _) => ResizeTabs();
        var watchedClips = Ui.Split(Ui.Stack(sourceSettings, sourceWarning), watched);
        tabs.Items.Add(new TabItem { Header = "Compilation", Content = compilation });
        tabs.Items.Add(new TabItem { Header = "Watched clips", Content = watchedClips });
        tabs.SelectedIndex = 0;
        tabs.SelectionChanged += (_, e) => { if (ReferenceEquals(e.Source, tabs)) ResizeTabs(); };
        workspace = CompilationLayout.Fit(header, tabs, 392);

        AllowDrop = true;
        PreviewDragOver += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths || !paths.All(VideoFiles.IsMp4)) return;
            e.Effects = CanAdd ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        PreviewDrop += async (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths || !paths.All(VideoFiles.IsMp4)) return;
            e.Handled = true;
            if (CanAdd) await AddAsync(paths);
        };
        store.Changed += SessionChanged;
        Loaded += (_, _) => { ShowSession(); StartMonitoring(); };
        Unloaded += (_, _) => StopMonitoring();
        ShowSession();
    }

    private bool CanAdd => displayed != null && !renaming && !adding.Contains(displayed.Id) && store.Warning.Length == 0;

    private void ResizeTabs() => tabs.MinHeight = tabs.SelectedIndex == 1 && sourceSettings.IsExpanded ? 540 : 392;

    private void ShowSession()
    {
        updating = true;
        try
        {
            var session = draft ? null : store.Active;
            picker.ItemsSource = store.Sessions;
            picker.SelectedItem = session;
            cancel.Visibility = store.Active == null ? Visibility.Collapsed : Visibility.Visible;
            Content = session == null ? setup : workspace;
            if (session != displayed)
            {
                StopMonitoring();
                bool sameDestination = session?.Folder == displayed?.Folder;
                displayed = session;
                status.Text = warning.Text = sourceWarning.Text = "";
                status.Visibility = warning.Visibility = sourceWarning.Visibility = Visibility.Collapsed;
                watched.SetRows([]);
                source.Text = session?.SourceFolder ?? "";
                sourceSettings.Header = Ui.Text(source.Text.Length == 0 ? "Choose a watched source" : "Watching   " + source.Text, 13, "Muted");
                sourceSettings.IsExpanded = source.Text.Length == 0;
                folder.Text = session?.Folder ?? "";
                folder.ToolTip = folder.Text;
                if (!sameDestination)
                {
                    contents.SetRows([]);
                    duration.Text = "Calculating duration…";
                }
                StartMonitoring();
            }
            EnableActions();
        }
        finally { updating = false; }
    }

    private void EnableActions()
    {
        picker.IsEnabled = newSession.IsEnabled = !renaming;
        add.IsEnabled = rename.IsEnabled = forget.IsEnabled = sourceField.IsEnabled = CanAdd;
        watch.IsEnabled = CanAdd;
        watched.IsEnabled = CanAdd && displayed?.SourceFolder.Length > 0;
        addSelected.IsEnabled = CanAdd && selectedCount > 0;
        stopWatching.IsEnabled = CanAdd && displayed?.SourceFolder.Length > 0;
    }

    private void SessionChanged()
    {
        if (Dispatcher.CheckAccess()) ShowSession();
        else Dispatcher.InvokeAsync(ShowSession);
    }

    private void LockIn() => Try(() =>
    {
        string path = destination.Text.Trim();
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("Enter a full folder path or browse for one.");
        var session = store.LockIn(path);
        draft = false;
        ShowSession();
        tabs.SelectedIndex = 0;
        host.RememberPath(session.Folder);
    });

    private void SetSource(string path) => Try(() =>
    {
        if (!CanAdd || displayed == null) return;
        if (path.Length != 0 && !Path.IsPathFullyQualified(path))
            throw new ArgumentException("Enter a full source path or browse for a folder.");
        store.WatchSource(displayed.Id, path);
        if (path.Length != 0) host.RememberPath(path);
    });

    private void Forget() => Try(() =>
    {
        if (CanAdd && displayed is { } session &&
            Ui.Confirm("Forget session?", $"Remove “{session.Name}” from your sessions? Its folder and clips will stay in place.\n\n{session.Folder}", "Forget session"))
            store.Forget(session.Id);
    });

    private async Task RenameAsync()
    {
        if (!CanAdd || displayed is not { } session) return;
        var name = Ui.Prompt("Rename compilation folder", "New name for " + session.Folder, session.Name)?.Trim();
        if (name == null || name == session.Name) return;
        try
        {
            BatchDestinationResolver.ValidateName(name);
            string target = Path.Combine(Path.GetDirectoryName(session.Folder)!, name);
            renaming = true;
            EnableActions();
            StopMonitoring();
            var result = await host.RunAsync("Rename compilation folder", $"{session.Folder}\n→ {target}",
                [], [session.Folder, target, Path.Combine(host.DataFolder, "compilation_sessions.json")],
                (_, ct) => JobOutcome.Complete("Renamed folder to " + store.Rename(session.Id, name, ct).Folder));
            ShowSession();
            if (result.State == JobState.Completed) host.RememberPath(target);
            SetStatus(result.Details);
        }
        catch (Exception ex) { Ui.Error(ex.Message); }
        finally
        {
            renaming = false;
            EnableActions();
            StartMonitoring();
        }
    }

    private async void Browse()
    {
        if (!CanAdd || displayed == null) return;
        var dialog = new OpenFileDialog
        {
            Title = $"Add clips to {displayed.Name}",
            Multiselect = true,
            CheckFileExists = true,
            Filter = VideoFiles.PickerFilter
        };
        if (dialog.ShowDialog(host) == true) await AddAsync(dialog.FileNames);
    }

    // Also called by the search tools. Freeze the selected session before enqueuing,
    // so switching sessions does not redirect an in-flight copy.
    internal Task AddAsync(string[] paths, Action<CancellationToken>? verify = null) => AddAsync(paths, [], verify);

    private async Task AddAsync(string[] paths, RenameFile[] reviewed, Action<CancellationToken>? verify = null)
    {
        if (store.Active is not { } session || draft)
        {
            host.Navigate("compilation");
            host.Notify("Choose a folder and lock it in, then add your selected clips.");
            return;
        }
        if (!CanAdd || !adding.Add(session.Id))
        {
            host.Notify("This session is busy. You can work on another session in the meantime.");
            return;
        }
        EnableActions();
        SetStatus($"Adding {paths.Length:N0} clips to {session.Name}…");
        try
        {
            var result = await host.RunAsync("Add to compilation", $"{session.Name}\n{session.Folder}\n" + string.Join("\n", paths),
                paths, [session.Folder], (progress, ct) =>
                {
                    verify?.Invoke(ct);
                    foreach (var file in reviewed) file.Verify(ct);
                    return JobOutcome.Complete(CompilationPreparer.Add(session, paths, progress, ct));
                });
            if (displayed?.Id == session.Id)
            {
                if (result.State == JobState.Completed && reviewed.Length != 0) watched.ClearSelection();
                SetStatus(result.Details);
                targetMonitor?.Refresh();
            }
        }
        catch (Exception ex) { Ui.Error(ex.Message); }
        finally
        {
            adding.Remove(session.Id);
            EnableActions();
        }
    }

    private void StartMonitoring()
    {
        if (!IsLoaded || renaming || displayed is not { } session) return;
        targetMonitor ??= new(host, session.Folder, result =>
        {
            contents.SetRows(Rows(result), true);
            duration.Text = $"{CompilationCatalog.FormatDuration(result.TotalDuration)}   ·   {result.Clips.Count:N0} {(result.Clips.Count == 1 ? "clip" : "clips")}"
                + (result.Errors.Count == 0 ? "" : " (partial)");
            ShowErrors(warning, result);
        });
        if (session.SourceFolder.Length != 0)
            sourceMonitor ??= new(host, session.SourceFolder, result =>
            {
                watched.SetRows(Rows(result), true);
                ShowErrors(sourceWarning, result);
            });
    }

    private static CompilationItem[] Rows(CompilationCatalogResult result) => result.Clips
        .Select(c => new CompilationItem(c.File.Path, c.File.Length)
        {
            File = c.File,
            Runtime = c.Duration,
            CanSelect = c.Duration.HasValue,
            Details = $"Last modified {c.File.LastWrite.ToLocalTime():g}\n{c.File.Physical}"
        }).ToArray();

    private void StopMonitoring()
    {
        targetMonitor?.Dispose();
        targetMonitor = null;
        sourceMonitor?.Dispose();
        sourceMonitor = null;
    }

    private void Refresh()
    {
        targetMonitor?.Refresh();
        sourceMonitor?.Refresh();
    }

    private static void ShowErrors(TextBlock block, CompilationCatalogResult result)
    {
        block.Visibility = result.Errors.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        block.Text = result.Errors.Count == 0 ? "" : $"Scan warning. {result.Errors[0]}";
        block.ToolTip = result.Errors.Count == 0 ? null : string.Join("\n", result.Errors.Take(12));
    }

    private void SetStatus(string message)
    {
        status.Visibility = Visibility.Visible;
        status.Text = message.Split('\n')[0];
        status.ToolTip = message;
    }

    private void Try(Action action)
    {
        try { action(); }
        catch (Exception ex) { ShowSession(); Ui.Error(ex.Message); }
    }
}
