namespace RealtimeDebugger.Observation.Public.Screenshots;

/// <summary>`Screenshot Frame`: the fact of one image that remains at a tick in which the screen changed (includes the bytes of the image).</summary>
/// <remarks>The image is returned as bytes, not a file path. The UI does not know the file system (the rule on environment dependence in module-structure.md「UI（デバッガ UI）」).</remarks>
public sealed record ScreenshotFrame(ulong TickSeq, DateTimeOffset At, int Width, int Height, ReadOnlyMemory<byte> Image);

/// <summary>Answer for "the screen at tick T". Has the reason when it cannot be returned.</summary>
/// <remarks>
/// With a plain null, the reader could not tell "was watching but it did not change" from "was not capturing"
/// (recording.md「外部観測: Screenshot」). <see cref="Frame"/> is set only when <see cref="ScreenshotAsOfStatus.Available"/>.
/// </remarks>
/// <param name="UnreadableLines">Number of unreadable lines in the index of the run. If not 0, the ranges and the as-of answer may differ by the missing lines.</param>
public sealed record ScreenshotAsOf(ScreenshotFrame? Frame, ScreenshotAsOfStatus Status, int UnreadableLines = 0)
{
    public static ScreenshotAsOf None(ScreenshotAsOfStatus status, int unreadableLines = 0) => new(Frame: null, status, unreadableLines);
}

/// <summary>Whether "the screen at tick T" could be returned, and if not, why.</summary>
public enum ScreenshotAsOfStatus
{
    /// <summary>Within a range in which capture was in effect, the latest image at or before T was found.</summary>
    Available,

    /// <summary>The tick is in a range in which capture was not in effect (minimized, Unbound, after the run ended, after the intent was removed).</summary>
    NotCovered,

    /// <summary>Before the head of the window (evicted by rolling / before the recorded range of the Recording).</summary>
    BeforeWindow,

    /// <summary>The run has no `Screenshot` history (was not capturing).</summary>
    NoHistory,

    /// <summary>Was capturing but cannot be read (the index is broken or too large, or the image of that tick is unreadable or not in the Recording). Kept separate from "was not capturing" and "before the window".</summary>
    Unreadable,
}

/// <summary>`Screenshot History`: the sequence of `Screenshot Frame`s (thumbnails) and the rows of `Screenshot Coverage` for run × tick range.</summary>
/// <remarks>The external observation counterpart of `Trace Tick History` (ubiquitous-language.md「E'. 外部観測」). Does not include full-size images (not needed to draw the track).</remarks>
/// <param name="UnreadableFrames">Number of images in the range that have a row but whose thumbnail could not be read (live eviction is not counted).</param>
/// <param name="IsIndexUnreadable">The index of the run itself cannot be read (the rows are empty).</param>
/// <param name="UnreadableLines">Number of unreadable lines in the index of the run.</param>
public sealed record ScreenshotHistory(
    Guid RunId,
    ulong FromTickSeq,
    ulong ToTickSeq,
    IReadOnlyList<ScreenshotThumbnail> Frames,
    IReadOnlyList<ScreenshotCoverageChange> Coverage,
    int UnreadableFrames = 0,
    bool IsIndexUnreadable = false,
    int UnreadableLines = 0);

/// <summary>One image lined up in the track (bytes of the thumbnail).</summary>
public sealed record ScreenshotThumbnail(ulong TickSeq, DateTimeOffset At, int Width, int Height, ReadOnlyMemory<byte> Image);

/// <summary>Boundary of a range in which capture is in effect. as-of holds only inside the range.</summary>
/// <param name="Started">true = start of the range, false = end.</param>
/// <param name="Reason">Reason for the end (null for a start).</param>
public sealed record ScreenshotCoverageChange(ulong TickSeq, DateTimeOffset At, bool Started, string? Reason);
