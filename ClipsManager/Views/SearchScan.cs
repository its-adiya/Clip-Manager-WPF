namespace VideoTrayApp;

// A request is captured on the UI thread. Workers never read a live form or selection.
internal sealed record SearchRequest(PresetAction? Action, string Folder, string Second, bool Recursive,
    ClipSeekOptions? Filters, string Context, string? Previous)
{
    internal string Title => Action is { } action ? ActionPreset.Label(action) : "Seek clips";
    internal string[] Inputs => Second.Length == 0 ? [Folder] : [Folder, Second];
    private static string Count(int number, string singular, string plural) =>
        number == 1 ? "1 " + singular : $"{number:N0} {plural}";

    internal SearchScan Run(IOperationProgress progress, CancellationToken ct)
    {
        ActionPreset.ValidateFolder(Folder);
        return Action switch
        {
            null => Seek(progress, ct),
            PresetAction.IdentifyClip => Identify(progress, ct),
            PresetAction.SeekDuplications => Compare(progress, ct),
            PresetAction.RemoveDuplicates => Clean(progress, ct),
            _ => throw new InvalidOperationException("Unsupported search.")
        };
    }

    private SearchScan Seek(IOperationProgress progress, CancellationToken ct)
    {
        var options = Filters!;
        var scan = ClipSeekLookup.Find(Folder, options, Recursive, TimeZoneInfo.Local, progress, ct, Previous);
        var rows = scan.Matches.Select(clip =>
        {
            var file = clip.File;
            var duration = clip.Duration is { } value ? options.Duration!.Format(value, clip.FrameRate) : "";
            var description = file.Created.HasValue ? "Embedded MP4 creation time" : "No embedded creation date";
            if (clip.Duration is { } length) description += $"  ·  {length.TotalSeconds:0.###} seconds";
            return new SearchRow(file.Path, file.Size, file.LastWriteUtc, file.Physical, description,
                duration, clip.Duration, Dated: file, Fps: clip.FrameRate);
        }).ToArray();
        string summary = $"{Count(scan.Eligible, "match", "matches")} in {Count(scan.Scanned, "MP4 file", "MP4 files")}. "
            + (options.OneRandom && scan.Eligible > 0 ? "Showing one random match. " : "")
            + $"Unknown dates: {scan.Unknown:N0}  ·  Unknown FPS: {scan.UnknownFrameRates:N0}";
        if (options.Duration is { UseClipFrameRate: true, FrameField: > 0 } && scan.UnknownFrameRates > 0)
            summary += "\nNonzero frames need a known frame rate. Set a timecode FPS to include clips with unknown FPS.";
        return new(this, rows, summary, scan.Errors, Rates: scan.FrameRates);
    }

    private SearchScan Identify(IOperationProgress progress, CancellationToken ct)
    {
        var scan = ClipIdentifier.Find(Second, Folder, VideoFiles.CreateExtensions(), progress, ct);
        var reference = PlannedFile.ReadExpected(Second, scan.Reference, ct);
        var matches = new List<PlannedFile>();
        var rows = new List<SearchRow>();
        foreach (string path in scan.Matches)
        {
            ct.ThrowIfCancellationRequested();
            var match = PlannedFile.ReadExpected(path, scan.Reference, ct);
            if (match.Physical == reference.Physical) continue;
            matches.Add(match);
            rows.Add(new(path, match.Length, match.LastWrite, match.Physical, "Reference: " + reference.Path,
                Ui.Duration(scan.Reference.Duration), scan.Reference.Duration, Hash: match.Hash));
        }
        return new(this, rows, $"{Count(matches.Count, "exact copy", "exact copies")}. The reference and its aliases are excluded.",
            scan.Errors, Identify: new(reference, matches));
    }

    private SearchScan Compare(IOperationProgress progress, CancellationToken ct)
    {
        var scan = ClipDuplicationSeeker.Find(Folder, Second, Recursive, VideoFiles.CreateExtensions(), progress, ct);
        var rows = scan.Groups.SelectMany((group, i) => group.Copies.Select(copy =>
            new SearchRow(copy.Path, copy.Size, copy.LastWriteTime, copy.Physical,
                copy.HardLink ? "Hard-link alias. This path stays kept." : $"Folder {copy.Side}  ·  {copy.Root}",
                Ui.Duration(copy.Duration), copy.Duration, Hash: group.Identity.Hash, Group: i + 1,
                Side: copy.Side, Locked: copy.HardLink, DefaultMark: copy.RecycleByDefault))).ToArray();
        var summary = $"{Count(scan.Groups.Count, "group", "groups")} with exact copies in both folders. "
            + "Click Keep or Recycle to change a choice. Keep at least one copy in each group.";
        return new(this, rows, summary, scan.Errors, Comparison: scan);
    }

    private SearchScan Clean(IOperationProgress progress, CancellationToken ct)
    {
        var scan = ClipDuplicateCleaner.Find(Folder, VideoFiles.CreateExtensions(), progress, ct);
        var guards = new List<PlannedFile>();
        var rows = new List<SearchRow>();
        foreach (var (index, group) in scan.Groups.Index())
        {
            foreach (string path in group.Duplicates.Prepend(group.Keep))
            {
                ct.ThrowIfCancellationRequested();
                var file = PlannedFile.ReadExpected(path, group.Identity, ct);
                guards.Add(file);
                rows.Add(new(path, file.Length, file.LastWrite, file.Physical, "Kept copy: " + group.Keep,
                    Ui.Duration(group.Identity.Duration), group.Identity.Duration, Hash: file.Hash, Group: index + 1,
                    Locked: true, DefaultMark: path != group.Keep));
            }
        }
        return new(this, rows, $"{Count(scan.DuplicateCount, "extra copy", "extra copies")} in {Count(scan.Groups.Count, "group", "groups")}. "
            + "The first full path alphabetically stays in each group.", scan.Errors, Cleanup: scan, Guards: guards);
    }
}

internal sealed record SearchScan(SearchRequest Request, IReadOnlyList<SearchRow> Rows, string Summary,
    IReadOnlyList<string> Errors, IReadOnlyList<decimal>? Rates = null, IdentifyClipScan? Identify = null,
    DuplicationScan? Comparison = null, DuplicateClipResult? Cleanup = null, IReadOnlyList<PlannedFile>? Guards = null)
{
    internal bool Blocked => Errors.Count != 0 && (Identify != null || Cleanup != null);
    internal JobOutcome Outcome => Errors.Count == 0 ? JobOutcome.Complete(Summary)
        : new(JobState.CompletedWithIssues, $"Incomplete scan. Read errors: {Errors.Count:N0}. "
            + (Blocked ? "Resolve these before changing files. " : "Only readable results are shown. ")
            + Summary + "\n" + string.Join("\n", Errors.Take(20)));

    // Builds the final selection in scan order, including rows hidden by filtering.
    internal SearchChange Prepare(IReadOnlySet<string> paths, string? destination, IOperationProgress progress, CancellationToken ct)
    {
        if (Blocked || paths.Count == 0) throw new InvalidOperationException("Refresh the scan and choose clips to change.");
        var selected = Rows.Where(r => paths.Contains(r.Path)).ToArray();
        if (selected.Length != paths.Count) throw new InvalidOperationException("Selection is stale. Refresh the scan.");
        if (Comparison is not null || Cleanup is not null)
        {
            if (destination is not null) throw new InvalidOperationException("Duplicate cleanup only supports recycling.");
            return PrepareDuplicates(paths, selected, ct);
        }
        var identified = Identify?.Prepare(paths.ToHashSet(StringComparer.OrdinalIgnoreCase), destination, progress, ct);
        var plan = identified?.Selection ?? ClipDateActionPlan.Create(selected.Select(row => row.Dated!).ToArray(),
            destination, progress, ct);
        return new(plan.ReviewRows(), destination,
            "Files and destinations are verified again. Cancellation or failure attempts to restore the original paths.",
            (p, token) => JobOutcome.Complete(identified?.Execute(p, token) ?? plan.Execute(p, token)));
    }

    private SearchChange PrepareDuplicates(IReadOnlySet<string> paths, SearchRow[] selected, CancellationToken ct)
    {
        var keepers = Rows.Where(row => !paths.Contains(row.Path)).GroupBy(row => row.Group)
            .ToDictionary(group => group.Key, group => group.First().Path);
        var changes = new List<ContextRow>();
        foreach (var row in selected)
        {
            ct.ThrowIfCancellationRequested();
            if (!keepers.TryGetValue(row.Group, out string? keeper))
                throw new InvalidOperationException($"Keep at least one copy in group {row.Group}.");
            if (Comparison != null && row.Locked) throw new InvalidOperationException("Hard links must be kept.");
            changes.Add(new(row.Path, row.Group.ToString(), "Recycle", row.Path, "Keep: " + keeper, row.Folder,
                row.Duration, row.Size, Bytes: row.Bytes));
        }
        if (Comparison is { } comparison)
        {
            var targets = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
            return new(changes, null, "Each kept copy and selected file is verified again. Cancellation leaves completed items in the Recycle Bin.",
                (progress, token) =>
                {
                    var result = ClipDuplicationSeeker.Apply(comparison, targets, progress, token);
                    return new(result.Cancelled ? JobState.Cancelled : result.Errors.Count > 0 ? JobState.CompletedWithIssues : JobState.Completed,
                        result.Summary + "\nCompleted items remain in the Windows Recycle Bin.");
                });
        }
        if (Cleanup is null || Guards is null || !paths.SetEquals(Cleanup.Groups.SelectMany(group => group.Duplicates)))
            throw new InvalidOperationException("Refresh the cleanup plan before continuing.");
        return new(changes, null, "All reviewed files are verified again. Cancellation or failure attempts to restore staged removals.",
            (progress, token) => JobOutcome.Complete(PlanExecution.Transaction(progress, token, () =>
            {
                foreach (var file in Guards) file.Verify(token);
                return ClipDuplicateCleaner.Apply(Cleanup, progress, token, stopBatchOnError: true);
            })));
    }
}

internal sealed record SearchChange(IReadOnlyList<ContextRow> Changes, string? Destination, string Recovery,
    Func<IOperationProgress, CancellationToken, JobOutcome> Execute);
