using static VideoTrayApp.Fixture;

namespace VideoTrayApp;

// All sequencing uses actual acquisitions or worker signals. Timeouts only guard
// against deadlocks; there are no assumptions about the speed of a disk or CPU.
internal static class ConcurrencyChecks
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(12);

    internal static async Task Run(MainWindow host, string temp)
    {
        string Folder(string name) => Directory.CreateDirectory(Path.Combine(temp, name)).FullName;
        await Fairness(Folder("Fairness"));
        await HostJobs(host, Folder("Jobs"));
        await ArchivePriority(Folder("Priority"));
        await Aliases(Folder("Aliases"));
        await Shutdown(Folder("Shutdown"));
    }

    private static async Task Fairness(string root)
    {
        using var coordinator = new OperationCoordinator();
        using var stop = new CancellationTokenSource(Timeout);
        var token = stop.Token;
        string a = Path.Combine(root, "A"), b = Path.Combine(root, "B"), c = Path.Combine(root, "C");
        string child = Path.Combine(a, "sub", "clip.mp4");

        using var reader = await coordinator.AcquireAsync([child], [], token);
        using var another = await coordinator.AcquireAsync([a], [], token);
        var first = coordinator.AcquireAsync([a], [b], token);
        using var copy = await first;
        var writer = coordinator.AcquireAsync([b], [a], token);
        var following = coordinator.AcquireAsync([child], [], token);
        var reverse = coordinator.AcquireAsync([a], [b], token);
        Assert(!writer.IsCompleted && !following.IsCompleted && !reverse.IsCompleted && coordinator.TryRead([a]) == null,
            "New readers and reverse transfers cannot cut ahead of a queued writer.");
        using (var bypass = await coordinator.AcquireAsync([], [c], token))
            Assert(!writer.IsCompleted, "Independent requests can pass the waiting transfer.");
        reader.Dispose();
        another.Dispose();
        Assert(!writer.IsCompleted, "A transfer holds its entire input and output set until released.");
        copy.Dispose();
        using var access = await writer;
        Assert(!following.IsCompleted && !reverse.IsCompleted && coordinator.TryRead([child]) == null,
            "Both later conflicts wait while the first transfer owns its destination.");
        access.Dispose();
        access.Dispose(); // A cancellation path can race normal release.
        using var after = await following;
        using var back = await reverse;
        Assert(coordinator.TryRead([b]) == null, "Compatible waiters resume together and retain their own reservations.");
        back.Dispose();
        after.Dispose();

        using var holder = await coordinator.AcquireAsync([], [a], token);
        using var cancel = new CancellationTokenSource();
        var pending = coordinator.AcquireAsync([], [a, b], cancel.Token);
        var blocked = coordinator.AcquireAsync([b], [], token);
        Assert(!pending.IsCompleted && !blocked.IsCompleted, "A waiting two-folder mutation reserves both places in line.");
        cancel.Cancel();
        try { using var unexpected = await pending.WaitAsync(Timeout); throw new Exception("Cancelled request was granted."); }
        catch (OperationCanceledException) when (pending.IsCanceled) { }
        using var unblocked = await blocked;
        Assert(coordinator.TryRead([a]) == null, "Removing a queued mutation immediately releases only the resources it was waiting for.");
    }

    private static async Task HostJobs(MainWindow host, string root)
    {
        string left = Directory.CreateDirectory(Path.Combine(root, "Clips")).FullName;
        string right = Directory.CreateDirectory(Path.Combine(root, "Clips 2")).FullName;
        string a = Path.Combine(left, "one.mp4"), b = Path.Combine(right, "two.mp4");
        string aMoved = Path.Combine(left, "new.mp4"), bMoved = Path.Combine(right, "new.mp4");
        WriteMp4(a, default, 2, 71);
        WriteMp4(b, default, 3, 72);
        using var startA = new ManualResetEventSlim();
        using var startB = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var waitingStarted = new ManualResetEventSlim();

        Task<JobOutcome> Change(string title, string path, string target, ManualResetEventSlim started) =>
            host.RunAsync(title, path, [], [Path.GetDirectoryName(path)!], (progress, ct) =>
            {
                using var transaction = new OperationTransaction();
                OperationTransaction.Move(path, target);
                progress.Report(1, 2, title);
                started.Set();
                if (!release.Wait(Timeout, ct)) throw new TimeoutException("Writer never resumed.");
                transaction.Commit(ct);
                return JobOutcome.Complete(title);
            });

        Task<JobOutcome> Reader(string title, string path, ManualResetEventSlim started) =>
            host.RunAsync(title, path, [path], [], (progress, ct) =>
            {
                progress.SetIndeterminate(title);
                started.Set();
                if (!release.Wait(Timeout, ct)) throw new TimeoutException("Reader never resumed.");
                return JobOutcome.Complete(title);
            }, analyze: true);

        LiveJob Job(string title) => host.Jobs.Single(j => j.Record.Action == title);
        var first = Change("Rollback fixture", a, aMoved, startA);
        var second = Change("Commit fixture", b, bMoved, startB);
        var waiting = Reader("Waiting fixture", aMoved, waitingStarted);
        try
        {
            await Wait(() => startA.IsSet && startB.IsSet, "Independent writers did not overlap.");
            Assert(host.Jobs.Count >= 3 && File.Exists(aMoved) && File.Exists(bMoved) && !waitingStarted.IsSet,
                "Sibling writers run in parallel, while a nested reader waits.");
            Assert(Job("Rollback fixture").Snapshot.Message == "Rollback fixture"
                && Job("Commit fixture").Snapshot.Message == "Commit fixture",
                "Activity exposes a separate progress snapshot for each running action.");
            Job("Waiting fixture").Cancel();
            var cancelled = await waiting.WaitAsync(Timeout);
            Assert(cancelled.State == JobState.Cancelled && !waitingStarted.IsSet && !first.IsCompleted && !second.IsCompleted,
                "Cancelling a queued job never invokes it or cancels either writer.");

            Job("Rollback fixture").Cancel();
            var rollback = await first.WaitAsync(Timeout);
            Assert(rollback.State == JobState.Cancelled && File.Exists(a) && !File.Exists(aMoved)
                && File.Exists(bMoved) && !second.IsCompleted,
                "Cancelling an active transaction restores its own files while the other transaction keeps running.");
            using var regained = host.TryAcquireRead([left]);
            Assert(regained != null && host.TryAcquireRead([right]) == null,
                "A cancelled job releases its own folder after recovery.");
        }
        finally
        {
            release.Set();
            await Task.WhenAll(first, second, waiting).WaitAsync(Timeout);
        }
        Assert((await second).State == JobState.Completed && File.Exists(bMoved) && !File.Exists(b),
            "The surviving transaction commits independently.");

        release.Reset();
        startA.Reset();
        startB.Reset();
        var one = Reader("Read folder fixture", left, startA);
        var two = Reader("Read clip fixture", a, startB);
        var failure = host.RunAsync("Failure fixture", left, [], [left], (_, _) => throw new IOException("Expected fixture error"));
        var follower = host.RunAsync("Recovery fixture", left, [], [left], (_, _) => JobOutcome.Complete("Recovered"));
        try
        {
            await Wait(() => startA.IsSet && startB.IsSet, "Overlapping readers did not run concurrently.");
            Assert(!failure.IsCompleted && !follower.IsCompleted && host.TryAcquireRead([a]) == null,
                "Two readers share a folder, and pending writes prevent later readers starving them.");
        }
        finally
        {
            release.Set();
            await Task.WhenAll(one, two, failure, follower).WaitAsync(Timeout);
        }
        Assert((await one).State == JobState.Completed && (await two).State == JobState.Completed
            && (await failure).State == JobState.Failed && (await follower).State == JobState.Completed,
            "An exception releases the writer reservation and dispatches its successor.");
        var saved = new ActivityHistory(host.DataFolder).Entries;
        Assert(saved.Any(r => r.Action == "Commit fixture" && r.State == JobState.Completed)
            && saved.Any(r => r.Action == "Rollback fixture" && r.State == JobState.Cancelled)
            && saved.Any(r => r.Action == "Failure fixture" && r.State == JobState.Failed)
            && !saved.Any(r => r.Action.EndsWith(" fixture") && r.Finished == null),
            "Independent outcomes survive an Activity reload.");
    }

    private static async Task ArchivePriority(string root)
    {
        using var coordinator = new OperationCoordinator();
        using var stop = new CancellationTokenSource(Timeout);
        using var copying = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        string Folder(string name) => Directory.CreateDirectory(Path.Combine(root, name)).FullName;
        string source = Folder("Source"), destination = Folder("Copies"), path = Path.Combine(source, "input.mp4");
        var route = new ArchiveSettings
        {
            Sources = [source],
            Destination = destination,
            SettlingSeconds = 0,
            PreserveOriginalName = true,
            Speed = ArchiveSpeed.Fast
        };
        var other = new ArchiveSettings { Sources = [Folder("Independent")], Destination = Folder("Other copies") };
        WriteMp4(path, default, 8, 16);
        using var worker = new ArchiveWorker(coordinator, VideoFiles.CreateExtensions(), Folder("Catalog"));
        int attempts = 0;
        worker.CopyStarted += () =>
        {
            Interlocked.Increment(ref attempts);
            copying.Set();
            if (!resume.Wait(Timeout, stop.Token)) throw new TimeoutException("Archive copy was not released.");
        };
        using var independent = coordinator.Background(other, stop.Token, out var otherInterrupt);
        try
        {
            worker.Start(route);
            await Wait(() => copying.IsSet, "Archive route could not run alongside the independent route.");
            using (var shared = await coordinator.AcquireAsync([path], [], stop.Token))
                Assert(!coordinator.Blocked(route), "Reading an archive source can overlap its protected copy.");
            var pending = coordinator.AcquireAsync([], [path], stop.Token);
            Assert(coordinator.Blocked(route) && !pending.IsCompleted && !coordinator.Blocked(other) && !otherInterrupt.IsCancellationRequested,
                "Only the affected archive yields to a foreground write. The job waits for safe cleanup.");
            resume.Set();
            using (var foreground = await pending)
            {
                Assert(worker.Status.Queued == 1 && worker.Status.Copied == 0 && !Directory.EnumerateFiles(destination).Any(),
                    "The interrupted archive retains the pending clip and cleans its partial file.");
            }
            await Wait(() => !worker.Running, "Archive did not resume after the write released its source.");
            string copy = Path.Combine(destination, ArchivePaths.UnknownMonth, Path.GetFileName(path));
            Assert(attempts == 2 && worker.Status.Copied == 1 && File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(copy))
                && !otherInterrupt.IsCancellationRequested, "The interrupted archive restarts, verifies one copy and leaves other routes running.");
            var destinationReader = coordinator.AcquireAsync([Path.Combine(other.Destination, "month")], [], stop.Token);
            Assert(otherInterrupt.IsCancellationRequested && !destinationReader.IsCompleted,
                "Inspecting an archive destination first interrupts its writer.");
            independent.Dispose();
            using var inspection = await destinationReader;
        }
        finally
        {
            resume.Set();
            await worker.StopAsync().WaitAsync(Timeout);
        }
    }

    private static async Task Aliases(string root)
    {
        using var coordinator = new OperationCoordinator();
        using var cancel = new CancellationTokenSource(Timeout);
        using var owner = await coordinator.AcquireAsync([], [root], cancel.Token);
        var variants = new List<string> { root.ToUpperInvariant() + "\\", Path.Combine(root, "child", ".."), root.Replace('\\', '/') };
        if (root.Length >= 3 && root[1] == ':')
        {
            variants.Add(@"\\?\" + root);
            variants.Add(@"\\.\" + root);
        }
        foreach (string alias in variants)
        {
            using var read = coordinator.TryRead([alias]);
            Assert(read == null, "Equivalent folder paths conflict, including " + alias);
        }
        // Purely lexical checks. No server connection is made.
        using var unc = await coordinator.AcquireAsync([], [@"\\example.invalid\share\Clips"], cancel.Token);
        Assert(coordinator.TryRead([@"\\?\UNC\example.invalid\share\clips\A.mp4"]) == null,
            "Extended UNC and normal share paths use the same reservation.");
    }

    private static async Task Shutdown(string root)
    {
        using var coordinator = new OperationCoordinator();
        using var cancel = new CancellationTokenSource(Timeout);
        using var writer = await coordinator.AcquireAsync([], [root], cancel.Token);
        var pending = coordinator.AcquireAsync([root], [], cancel.Token);
        var settings = new ArchiveSettings { Sources = [root], Destination = root + "-archive" };
        var waiting = Task.Run(() =>
        {
            try { using var lease = coordinator.Background(settings, cancel.Token, out _); return false; }
            catch (ObjectDisposedException) { return true; }
        });
        coordinator.Dispose();
        try { using var unexpected = await pending.WaitAsync(Timeout); throw new Exception("A queued job started on shutdown."); }
        catch (OperationCanceledException) when (pending.IsCanceled) { }
        Assert(await waiting.WaitAsync(Timeout) && coordinator.TryRead([root + "-other"]) == null,
            "Shutdown releases queued foreground and archive waiters before active leases are returned.");
    }
}
