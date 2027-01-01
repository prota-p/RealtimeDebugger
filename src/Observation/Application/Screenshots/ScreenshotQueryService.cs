using RealtimeDebugger.Observation.Application.Files;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.Screenshots;

namespace RealtimeDebugger.Observation.Application.Screenshots;

/// <summary>Read port of `Screenshot History`. Answers in the same form for live (rows published by the capture worker) and Recordings (rows of an opened Recording).</summary>
/// <remarks>
/// It has **the same two-port form as `FlightRecorderQueryService`** (tick range → sequence of rows / tick T → as-of).
/// No common abstraction is made: when a second example of `Plugin` comes, it is extracted by comparing these two, which are already implemented.
/// It is positioned not under the Flight Recorder but as its counterpart; what differs is the direction of observation
/// (`Runtime Observation` = inside / `External Observation` = outside; ubiquitous-language.md「E'. 外部観測」).
/// Rows are read from memory, and images from files on request.
/// </remarks>
internal sealed class ScreenshotQueryService(ScreenshotCaptureWorker worker, IScreenshotStore store)
{
    /// <summary>Live: the screen of the run as of tick T (as-of).</summary>
    public ScreenshotAsOf GetScreenshotAt(Guid runId, ulong tickSeq)
        => GetScreenshotAt(worker.Indexes.GetValueOrDefault(runId), tickSeq);

    /// <summary>Live: `Screenshot History` of a tick range of the run (thumbnails and coverage rows). null if there is no history.</summary>
    public ScreenshotHistory? GetScreenshotHistory(Guid runId, ulong fromTickSeq, ulong toTickSeq)
        => GetScreenshotHistory(worker.Indexes.GetValueOrDefault(runId), runId, fromTickSeq, toTickSeq);

    /// <summary>Recording: the screen of a run in an opened Recording as of tick T (as-of).</summary>
    public ScreenshotAsOf GetScreenshotAt(RunScreenshotIndex? index, ulong tickSeq)
    {
        if (index == null)
        {
            return ScreenshotAsOf.None(ScreenshotAsOfStatus.NoHistory);
        }

        // A run whose index itself is unreadable is not "was not captured"
        if (index.IsIndexUnreadable)
        {
            return ScreenshotAsOf.None(ScreenshotAsOfStatus.Unreadable);
        }

        var unreadableLines = index.Index.UnreadableLines;

        // An interval that was not captured is "unknown". Unless this is judged first, the last screen would be returned outside the interval
        if (!index.Index.IsCovered(tickSeq))
        {
            return ScreenshotAsOf.None(ScreenshotAsOfStatus.NotCovered, unreadableLines);
        }

        var frame = index.Index.FrameAsOf(tickSeq);
        if (frame == null)
        {
            // Inside an interval but no frame at or before T = before the start of the window (dropped by rolling / outside the recorded range)
            return ScreenshotAsOf.None(ScreenshotAsOfStatus.BeforeWindow, unreadableLines);
        }

        var image = ReadImage(index, frame.FileName);
        if (image.TryGetValue(out var bytes))
        {
            return new ScreenshotAsOf(new ScreenshotFrame(frame.TickSeq, frame.At, frame.Width, frame.Height, bytes), ScreenshotAsOfStatus.Available, unreadableLines);
        }

        // A missing image in live is an eviction (before the window). One that exists but is unreadable, or is missing in a Recording (eviction never happens), is "unreadable"
        return ScreenshotAsOf.None(
            image.Status != ReadStatus.Missing || index.IsFrozen ? ScreenshotAsOfStatus.Unreadable : ScreenshotAsOfStatus.BeforeWindow,
            unreadableLines);
    }

    /// <summary>Recording: `Screenshot History` of a tick range of a run in an opened Recording.</summary>
    public ScreenshotHistory? GetScreenshotHistory(RunScreenshotIndex? index, Guid runId, ulong fromTickSeq, ulong toTickSeq)
    {
        if (index == null)
        {
            return null;
        }

        var thumbnails = new List<ScreenshotThumbnail>();
        var unreadableFrames = 0;
        foreach (var frame in index.Index.Rows.OfType<ScreenshotFrameRow>()
                     .Where(frame => frame.TickSeq >= fromTickSeq && frame.TickSeq <= toTickSeq))
        {
            var thumbnail = ReadImage(index, frame.ThumbnailFileName);
            if (thumbnail.TryGetValue(out var bytes))
            {
                thumbnails.Add(new ScreenshotThumbnail(frame.TickSeq, frame.At, frame.Width, frame.Height, bytes));
            }
            else if (thumbnail.Status != ReadStatus.Missing || index.IsFrozen)
            {
                // Count an unreadable one (one missing in live is an eviction, so it is not counted)
                unreadableFrames++;
            }
        }

        // For coverage, include the one row just before the range (whether the start of the range is inside an interval is decided by the boundary before it)
        var coverage = index.Index.Rows.OfType<ScreenshotCoverageRow>().ToList();
        var lastBefore = coverage.LastOrDefault(row => row.TickSeq < fromTickSeq);
        var changes = coverage
            .Where(row => row.TickSeq >= fromTickSeq && row.TickSeq <= toTickSeq)
            .Select(ToChange)
            .ToList();

        if (lastBefore != null)
        {
            changes.Insert(0, ToChange(lastBefore));
        }

        return new ScreenshotHistory(runId, fromTickSeq, toTickSeq, thumbnails, changes, unreadableFrames, index.IsIndexUnreadable, index.Index.UnreadableLines);
    }

    // The image name in a row can also be a value inside a Recording, so read it only when it stays under the folder (otherwise "unreadable").
    private ReadResult<ReadOnlyMemory<byte>> ReadImage(RunScreenshotIndex index, string fileName)
        => ContainedPath.TryCombine(index.ScreenshotsDirectory, fileName, out var path)
            ? store.ReadImage(path)
            : ReadResult<ReadOnlyMemory<byte>>.Unreadable("The image name points outside the screenshots folder.");

    private static ScreenshotCoverageChange ToChange(ScreenshotCoverageRow row)
        => new(row.TickSeq, row.At, row.Started, row.Reason is { } reason ? ExternalVocabulary.NameOf(reason) : null);
}
