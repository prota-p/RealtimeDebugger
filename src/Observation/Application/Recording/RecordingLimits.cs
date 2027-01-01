using RealtimeDebugger.Protocol.Messages.Encoding;

namespace RealtimeDebugger.Observation.Application.Recording;

/// <summary>Limits on the amount that may be put in one Recording. The writer (Freeze) and the reader (opening) use the same values and the same judgment.</summary>
/// <remarks>
/// The reader rejects by the limits so that a Recording handed over by people (untrusted input) does not cause a huge allocation. The writer does not write a project that exceeds the same limits.
/// Keeping the limits in one place and sharing the judgment makes "what Freeze wrote can be opened" hold (except for tampered or corrupted Recordings).
/// </remarks>
internal static class RecordingLimits
{
    /// <summary>Limit on the size of `recording-info.json` (an index that holds only the lists of runs and projects).</summary>
    public const long MaxRecordingInfoBytes = 16L * 1024 * 1024;

    /// <summary>Limit on the size of one file of a project's record (`execution-timeline.jsonl`, the trace-log extract). The same order of magnitude as the size the writer can build as one string.</summary>
    public const long MaxProjectFileBytes = 1024L * 1024 * 1024;

    /// <summary>Limit on the statement count decided from the numbers in the record when there is no bundled Map.</summary>
    public const int MaxFallbackStatementCount = 1_000_000;

    /// <summary>Limit on the estimate of the Layer 1 (bits per tick) to restore.</summary>
    public const long MaxRestoredActivityBytes = 1024L * 1024 * 1024;

    /// <summary>Whether the estimate for restoring Layer 1 (one sequence of words per tick with hits; the same formula as the live ring) fits in the limit.</summary>
    public static bool FitsRestoredActivity(int statementCount, int tickCount)
        => (long)tickCount * (((long)StatementFlagBuffer.WordCountOf(statementCount) * sizeof(int)) + 64) <= MaxRestoredActivityBytes;

    /// <summary>Whether it can be read as a Recording without a bundled Map (the numbers in the record are the only basis for the statement count).</summary>
    public static bool FitsWithoutBundledMap(long statementCount) => statementCount <= MaxFallbackStatementCount;
}
