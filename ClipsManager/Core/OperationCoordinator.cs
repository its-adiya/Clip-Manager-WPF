namespace VideoTrayApp;

// Reserve an operation's whole input/output set atomically. This also prevents
// deadlock between opposite-direction moves. Disjoint jobs can pass a waiter.
internal sealed class OperationCoordinator : IDisposable
{
    private readonly object gate = new();
    private readonly List<Request> active = [];
    private readonly List<Request> waiting = [];
    private bool disposed;
    internal static string NormalizePath(string path)
    {
        // Extended drive and UNC spellings can point to the same Windows files.
        path = path.Replace('/', '\\');
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(@"\\.\UNC\", StringComparison.OrdinalIgnoreCase)) path = @"\\" + path[8..];
        else if ((path.StartsWith(@"\\?\") || path.StartsWith(@"\\.\")) && path.Length >= 7 && path[5] == ':')
            path = path[4..];
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private sealed class Request(string[] reads, string[] writes, bool background = false)
    {
        private static string[] Normalize(string[] paths) => paths.Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(NormalizePath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        private readonly string[] input = Normalize(reads);
        private readonly string[] output = Normalize(writes);
        internal readonly CancellationTokenSource? Interrupt = background ? new() : null;
        internal readonly TaskCompletionSource<IDisposable> Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private static bool Overlap(string a, string b) => Contains(a, b) || Contains(b, a);
        private static bool Contains(string root, string path) => path.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            && (path.Length == root.Length || Path.EndsInDirectorySeparator(root) || path[root.Length] == Path.DirectorySeparatorChar);
        private bool Touches(string path) => input.Any(p => Overlap(p, path)) || output.Any(p => Overlap(p, path));
        internal bool Conflicts(Request other) => output.Any(other.Touches) || other.output.Any(Touches);
    }

    internal async Task<IDisposable> AcquireAsync(string[] reads, string[] writes, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var request = new Request(reads, writes);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            waiting.Add(request);
            foreach (var other in active)
                if (other.Interrupt != null && request.Conflicts(other)) other.Interrupt.Cancel();
            Dispatch();
        }
        using var registration = ct.Register(() =>
        {
            lock (gate)
                if (waiting.Remove(request))
                {
                    request.Ready.TrySetCanceled(ct);
                    Dispatch();
                }
        });
        return await request.Ready.Task.ConfigureAwait(false);
    }

    private void Dispatch()
    {
        for (int i = 0; i < waiting.Count;)
        {
            var request = waiting[i];
            if (active.Any(request.Conflicts) || waiting.Take(i).Any(request.Conflicts)) { i++; continue; }
            waiting.RemoveAt(i);
            request.Ready.SetResult(Grant(request));
        }
    }

    private IDisposable Grant(Request request)
    {
        active.Add(request);
        return new Lease(() =>
        {
            lock (gate)
            {
                active.Remove(request);
                request.Interrupt?.Dispose();
                Dispatch();
                Monitor.PulseAll(gate);
            }
        });
    }

    internal IDisposable? TryRead(string[] paths)
    {
        var request = new Request(paths, []);
        lock (gate) return disposed || active.Any(request.Conflicts) || waiting.Any(request.Conflicts) ? null : Grant(request);
    }

    internal bool Blocked(ArchiveSettings settings)
    {
        if (string.IsNullOrEmpty(settings.Destination)) return false;
        lock (gate)
        {
            if (waiting.Count == 0 && active.Count == 0) return false;
            var request = new Request(settings.Sources.ToArray(), [settings.Destination]);
            return active.Any(r => r.Interrupt == null && r.Conflicts(request)) || waiting.Any(request.Conflicts);
        }
    }

    internal IDisposable Background(ArchiveSettings settings, CancellationToken ct, out CancellationToken contentToken)
    {
        var request = new Request(settings.Sources.ToArray(), [settings.Destination], true);
        lock (gate)
        {
            while (active.Any(request.Conflicts) || waiting.Any(request.Conflicts))
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                ct.ThrowIfCancellationRequested();
                Monitor.Wait(gate, 100);
            }
            ObjectDisposedException.ThrowIf(disposed, this);
            ct.ThrowIfCancellationRequested();
            contentToken = request.Interrupt!.Token;
            return Grant(request);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            foreach (var request in waiting) request.Ready.TrySetCanceled();
            waiting.Clear();
            foreach (var request in active) request.Interrupt?.Cancel();
            Monitor.PulseAll(gate);
        }
    }

    private sealed class Lease(Action release) : IDisposable
    {
        private Action? callback = release;
        public void Dispose() => Interlocked.Exchange(ref callback, null)?.Invoke();
    }
}


