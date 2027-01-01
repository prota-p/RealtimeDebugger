using RealtimeDebugger.Observation.Domain.Models.Screenshots;

namespace RealtimeDebugger.Observation.Application.Screenshots;

/// <summary>One row of `screenshots.jsonl`. The session writer, the reader of Recordings, and live publishing go through this type.</summary>
/// <remarks>The rows are in the order written (chronological), and readers may depend on that order (as-of is judged by comparing ticks).</remarks>
internal abstract record ScreenshotRow(ulong TickSeq, DateTimeOffset At);

/// <summary>One screenshot left for a tick where the screen changed (`Screenshot Frame`).</summary>
internal sealed record ScreenshotFrameRow(
    ulong TickSeq,
    DateTimeOffset At,
    string FileName,
    string ThumbnailFileName,
    int Width,
    int Height,
    long Bytes) : ScreenshotRow(TickSeq, At);

/// <summary>Boundary of an interval where capture is in effect (`Screenshot Coverage`).</summary>
/// <param name="Started">true = start of the interval, false = end.</param>
internal sealed record ScreenshotCoverageRow(
    ulong TickSeq,
    DateTimeOffset At,
    ScreenshotTargetKind Target,
    bool Started,
    string? Title,
    CoverageStopReason? Reason) : ScreenshotRow(TickSeq, At);

/// <summary>The index of one run and the folder of its images. The same form for live (published by the worker) and Recordings (read when opened).</summary>
/// <param name="IsIndexUnreadable">The index itself is unreadable (too large, IO failure, or broken). The rows are empty, and this is distinct from "was not captured".</param>
/// <param name="IsFrozen">The index of a Recording (eviction never happens). If the image a row points to is missing, it is "unreadable", not "before the window".</param>
internal sealed record RunScreenshotIndex(ScreenshotIndex Index, string ScreenshotsDirectory, bool IsIndexUnreadable = false, bool IsFrozen = false);

/// <summary>The index of one run (the meta row + chronological rows). Immutable; live publishes it by replacement.</summary>
/// <param name="UnreadableLines">Number of rows that could not be read (broken rows, missing required fields, unknown states, image names of the wrong form). Counted, never dropped silently.</param>
internal sealed record ScreenshotIndex(string MetaLine, IReadOnlyList<ScreenshotRow> Rows, int UnreadableLines = 0)
{
    public static ScreenshotIndex Empty { get; } = new(string.Empty, []);

    /// <summary>The last frame row at or before tick T (as-of). null if there is none.</summary>
    public ScreenshotFrameRow? FrameAsOf(ulong tickSeq)
        => Rows.OfType<ScreenshotFrameRow>().LastOrDefault(row => row.TickSeq <= tickSeq);

    /// <summary>Whether capture was in effect as of tick T. Judged by following the interval start / end rows in tick order.</summary>
    public bool IsCovered(ulong tickSeq)
        => Rows.OfType<ScreenshotCoverageRow>().LastOrDefault(row => row.TickSeq <= tickSeq)?.Started ?? false;
}
