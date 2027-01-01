using RealtimeDebugger.Observation.Application.Problems;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Public.Screenshots;

namespace RealtimeDebugger.Observation.Application.Screenshots;

/// <summary>Writes and evicts the `Screenshot`s of one run.</summary>
/// <remarks>
/// **Owned solely by the capture worker thread**, so it has no exclusion. It holds only the rows of the index in memory, never the images.
/// Eviction only deletes files and does not touch the index; dead rows are cleaned up together by compaction (to keep appending O(1).
/// "The file a row points to does not exist" is part of the reader's contract: configuration-persistence.md「観測事実の run 次元」).
/// If writing the index fails, the rows in memory are taken as correct and the whole index is rewritten at the next write; the first failure puts a mark on the run.
/// </remarks>
internal sealed class RunScreenshotWriter
{
    /// <summary>Minimum interval of compaction (even if evictions continue, the index is rewritten only once per this number of them).</summary>
    private const int CompactionEvictionThreshold = 32;

    private readonly IScreenshotStore _store;
    private readonly string _screenshotsDirectory;
    private readonly string _indexFilePath;
    private readonly int _ringTicks;
    private readonly long _storageLimitBytes;

    /// <summary>Rows of the index (in the order written). Compaction rewrites from here, so the file is never read back.</summary>
    private readonly List<ScreenshotRow> _rows = [];

    /// <summary>File names of rows whose image was deleted but that are not yet cleaned from the index.</summary>
    private readonly HashSet<string> _evictedFiles = new(StringComparer.Ordinal);

    private string _metaLine = string.Empty;
    private long _liveBytes;
    private int _evictionsSinceCompaction;

    // The index on disk is inconsistent with the rows in memory (the previous write failed). The next write rewrites the whole index.
    private bool _indexRewritePending;

    private readonly Guid _runId;
    private readonly ISessionOutputGapReporter? _gapReporter;
    private bool _indexBehindReported;

    public RunScreenshotWriter(
        Guid runId,
        ISessionOutputGapReporter? gapReporter,
        IScreenshotStore store,
        string sessionDirectory,
        string runDirectoryName,
        int ringTicks,
        long storageLimitBytes)
    {
        _runId = runId;
        _gapReporter = gapReporter;
        _store = store;
        _screenshotsDirectory = Path.Combine(sessionDirectory, SessionFileLayout.BuildRunScreenshotsRelativePath(runDirectoryName));
        _indexFilePath = Path.Combine(_screenshotsDirectory, SessionFileLayout.ScreenshotIndexFileName);
        _ringTicks = ringTicks;
        _storageLimitBytes = storageLimitBytes;
    }

    /// <summary>Folder for reading the images (where the read port goes to get the bytes).</summary>
    public string ScreenshotsDirectory => _screenshotsDirectory;

    /// <summary>The index on disk has not caught up with the rows in memory (a write failed, and the next write rewrites it).</summary>
    public bool IsIndexRewritePending => _indexRewritePending;

    /// <summary>Immutable snapshot of the current index. The live read port looks at this (never rereads the file).</summary>
    /// <remarks>
    /// Rows whose image was deleted are excluded here. The index on disk has dead rows until compaction (to keep appending O(1)), but
    /// that intermediate state is never shown to live readers.
    /// </remarks>
    public ScreenshotIndex Snapshot()
        => new(_metaLine, [.. _rows.Where(row => row is not ScreenshotFrameRow frame || !_evictedFiles.Contains(frame.FileName))]);

    /// <summary>Writes the meta row (once per run; later rows are added after it).</summary>
    public void WriteMeta(Guid runId, int? processId, ScreenshotEncodingOptions encoding, DateTimeOffset startedAt)
    {
        _metaLine = ScreenshotIndexFormatter.FormatMetaLine(
            runId, processId, encoding.ThumbnailLongEdgePixels, encoding.JpegQuality, startedAt);
        PersistIndex(() => _store.AppendIndexLine(_indexFilePath, _metaLine));
    }

    public void WriteCoverageStarted(ulong tickSeq, DateTimeOffset at, ScreenshotTargetKind target, string title)
        => Append(new ScreenshotCoverageRow(tickSeq, at, target, Started: true, title, Reason: null));

    /// <summary>Puts down the boundary of an interval where capture stopped. Without it, as-of would have no upper limit and would return an old screen for a tick that was not captured.</summary>
    public void WriteCoverageStopped(ulong tickSeq, DateTimeOffset at, ScreenshotTargetKind target, CoverageStopReason reason)
        => Append(new ScreenshotCoverageRow(tickSeq, at, target, Started: false, Title: null, reason));

    /// <summary>Writes one screenshot. If a second one comes for the same tick, overwrites the image and replaces the row too ("the last screen seen during tick T").</summary>
    public void WriteFrame(ulong tickSeq, DateTimeOffset at, ScreenshotImage image)
    {
        var fileName = SessionFileLayout.BuildScreenshotFileName(tickSeq);
        var thumbnailFileName = SessionFileLayout.BuildScreenshotThumbnailFileName(tickSeq);
        var bytes = (long)image.Jpeg.Length + image.Thumbnail.Length;

        // Write the images first. Never create a moment when what a row points to does not exist (in the reverse order, a reader would pick up an incomplete row)
        _store.WriteImage(Path.Combine(_screenshotsDirectory, fileName), image.Jpeg);
        _store.WriteImage(Path.Combine(_screenshotsDirectory, thumbnailFileName), image.Thumbnail);

        var row = new ScreenshotFrameRow(tickSeq, at, fileName, thumbnailFileName, image.Width, image.Height, bytes);
        var existing = _rows.FindLastIndex(candidate => candidate is ScreenshotFrameRow frame && frame.TickSeq == tickSeq);
        if (existing >= 0)
        {
            // Overwrite: replacing a row cannot be expressed by appending, so rewrite the index right here to keep it consistent
            _liveBytes += bytes - ((ScreenshotFrameRow)_rows[existing]).Bytes;
            _rows[existing] = row;
            Rewrite();
        }
        else
        {
            _liveBytes += bytes;
            Append(row);
        }

        Evict(tickSeq);
    }

    /// <summary>Cleanup at stop. So as not to leave anything half-written, cleans up dead rows, if any, exactly once at the end.</summary>
    public void Close()
    {
        if (_evictionsSinceCompaction > 0)
        {
            Compact();
        }
    }

    /// <summary>Discards from the oldest by the tick window (shared with Layer 1) and the capacity limit. Only files are discarded; the rows are left to compaction.</summary>
    private void Evict(ulong latestTickSeq)
    {
        var oldestKeptTick = latestTickSeq > (ulong)_ringTicks ? latestTickSeq - (ulong)_ringTicks : 0UL;

        var evicted = 0;
        while (LiveFrames().FirstOrDefault() is { } oldest
               && (oldest.TickSeq < oldestKeptTick || _liveBytes > _storageLimitBytes))
        {
            _liveBytes -= oldest.Bytes;
            _evictedFiles.Add(oldest.FileName);
            _store.DeleteImage(Path.Combine(_screenshotsDirectory, oldest.FileName));
            _store.DeleteImage(Path.Combine(_screenshotsDirectory, oldest.ThumbnailFileName));
            evicted++;
        }

        if (evicted == 0)
        {
            return;
        }

        _evictionsSinceCompaction += evicted;
        if (_evictionsSinceCompaction >= CompactionEvictionThreshold)
        {
            Compact();
        }
    }

    /// <summary>Drops dead frame rows (rows whose image no longer exists) and rewrites the index. coverage rows are kept.</summary>
    private void Compact()
    {
        _rows.RemoveAll(row => row is ScreenshotFrameRow frame && _evictedFiles.Contains(frame.FileName));
        _evictedFiles.Clear();
        Rewrite();
        _evictionsSinceCompaction = 0;
    }

    /// <summary>frame rows whose image still remains (excluding those already evicted).</summary>
    private IEnumerable<ScreenshotFrameRow> LiveFrames()
        => _rows.OfType<ScreenshotFrameRow>().Where(frame => !_evictedFiles.Contains(frame.FileName));

    private void Append(ScreenshotRow row)
    {
        _rows.Add(row);
        PersistIndex(() => _store.AppendIndexLine(_indexFilePath, ScreenshotIndexFormatter.FormatRow(row)));
    }

    private void Rewrite()
        => PersistIndex(WriteWholeIndex);

    private void WriteWholeIndex()
        => _store.ReplaceIndexAtomic(_indexFilePath, [_metaLine, .. _rows.Select(ScreenshotIndexFormatter.FormatRow)]);

    /// <summary>Writes the index. If the previous write failed, rewrites the whole index instead of doing this write. If it fails, the next write rewrites it.</summary>
    private void PersistIndex(Action write)
    {
        try
        {
            if (_indexRewritePending)
            {
                WriteWholeIndex();
            }
            else
            {
                write();
            }

            _indexRewritePending = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The rows in memory stay correct (live readers look at memory). The disk catches up at the next write
            _indexRewritePending = true;
            ReportIndexBehind(ex);
        }
    }

    /// <summary>The index on disk fell behind memory. Makes it a mark on the run (its scope is the run, so only the first time).</summary>
    [Governance.LeavesMark]
    private void ReportIndexBehind(Exception ex)
    {
        if (_indexBehindReported)
        {
            return;
        }

        _indexBehindReported = true;
        _gapReporter?.ReportNotWrittenToSession(
            _runId,
            buildId: null,
            projectName: null,
            $"The screenshot index could not be written ({ex.GetType().Name}); it is rewritten on the next write, but frames may be missing from the file if the debugger stops first.");
    }
}
