namespace VideoTrayApp;

internal sealed record ContextRow(string Key, string Group, string Action, string Path, string Proposed,
    string Context, string Duration, string Size, bool Selectable = false, long Bytes = 0,
    DateTimeOffset? Modified = null, string Identity = "", DateTimeOffset? Created = null, bool SelectedByDefault = false, decimal? FrameRate = null);
internal sealed record JobOutcome(JobState State, string Details)
{
    internal static JobOutcome Complete(string details) => new(JobState.Completed, details);
}
internal sealed record ProgressSnapshot(int Current, int Total, string Message);
