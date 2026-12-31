using System.Windows.Threading;

namespace VideoTrayApp;

// One monitor per visible source or compilation. A broken source must not prevent
// the compilation duration from updating, and vice versa.
internal sealed class CompilationMonitor : IDisposable
{
    private readonly MainWindow host;
    private readonly string folder;
    private readonly Action<CompilationCatalogResult> display;
    private readonly CompilationCatalog catalog = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly CancellationTokenSource stop = new();
    private FileSystemWatcher? watcher;
    private long due;
    private int restart;
    private bool reading;

    internal CompilationMonitor(MainWindow host, string folder, Action<CompilationCatalogResult> display)
    {
        this.host = host;
        this.folder = folder;
        this.display = display;
        timer.Tick += Tick;
        timer.Start();
        Refresh();
    }

    private void Signal(object? sender, FileSystemEventArgs e) =>
        Interlocked.Exchange(ref due, Environment.TickCount64 + 350);

    private void WatchError(object? sender, ErrorEventArgs e)
    {
        Interlocked.Exchange(ref restart, 1);
        Interlocked.Exchange(ref due, 0);
    }

    internal void Refresh()
    {
        Interlocked.Exchange(ref due, 0);
        Tick(null, EventArgs.Empty);
    }

    private async void Tick(object? sender, EventArgs e)
    {
        if (reading || stop.IsCancellationRequested || Environment.TickCount64 < Interlocked.Read(ref due)) return;
        var ct = stop.Token;
        reading = true;
        try
        {
            using var lease = host.TryAcquireRead([folder]);
            if (lease == null) return;
            if (Interlocked.Exchange(ref restart, 0) != 0)
            {
                watcher?.Dispose();
                watcher = null;
            }
            Interlocked.Exchange(ref due, Environment.TickCount64 + 120_000);
            if (watcher == null)
            {
                var next = await Task.Run(Watch, ct);
                if (ct.IsCancellationRequested) { next?.Dispose(); return; }
                watcher = next;
            }
            var result = await Task.Run(() => catalog.Read(folder, ct), ct);
            if (ct.IsCancellationRequested) return;
            if (watcher == null || result.Errors.Count > 0)
            {
                Retry();
                if (watcher == null)
                    result = result with { Errors = [.. result.Errors, "Live updates unavailable. Retrying in five seconds."] };
            }
            display(result);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            Retry();
            display(new([], [$"{ex.Message} Retrying in five seconds."]));
        }
        finally { reading = false; }
    }

    private void Retry()
    {
        long next = Interlocked.Read(ref due);
        if (next > Environment.TickCount64 + 5_000)
            Interlocked.CompareExchange(ref due, Environment.TickCount64 + 5_000, next);
    }

    private FileSystemWatcher? Watch()
    {
        FileSystemWatcher? next = null;
        try
        {
            ActionPreset.ValidateFolder(folder);
            ArchivePaths.RejectLinks(folder);
            next = new(folder)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite
            };
            next.Created += Signal;
            next.Changed += Signal;
            next.Renamed += Signal;
            next.Deleted += Signal;
            next.Error += WatchError;
            next.EnableRaisingEvents = true;
            return next;
        }
        catch
        {
            next?.Dispose();
            return null; // A periodic scan remains available if the filesystem cannot supply events.
        }
    }

    public void Dispose()
    {
        timer.Stop();
        timer.Tick -= Tick;
        stop.Cancel();
        watcher?.Dispose();
        stop.Dispose();
    }
}
