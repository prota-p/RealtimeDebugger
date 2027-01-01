using System.Text.Json;
using System.Text.Json.Serialization;
using RealtimeDebugger.Observation.Application.Files;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;

namespace RealtimeDebugger.Observation.Application.Screenshots;

/// <summary>The single owner of the schema knowledge of `screenshots.jsonl` (shared by the session writer and the reader / writer of Recordings).</summary>
/// <remarks>
/// There are 3 kinds of records: meta, the first single row; frame, left for a tick where the screen changed; and coverage, which marks the boundaries of the intervals where capture is in effect.
/// The meaning of a tick without a frame row follows coverage (inside an interval, "no change"; outside, "was not captured").
/// The rows have the times (the same manner as trace-log).
/// </remarks>
internal static class ScreenshotIndexFormatter
{
    private static readonly JsonSerializerOptions SerializerOptions = AiReadableFileJson.Options;

    /// <summary>First row of the index (which run, and with which settings, was captured). The size of a screenshot varies with the intent, so the frame rows have it.</summary>
    /// <param name="Type">Kind of the row (<see cref="ScreenshotIndexLineType.Meta"/>).</param>
    /// <param name="RunId">Run that was captured.</param>
    /// <param name="ProcessId">Process id of the run. The field is absent for a run where it cannot be read.</param>
    /// <param name="ThumbnailLongEdgePixels">Long edge of the thumbnails (in pixels).</param>
    /// <param name="JpegQuality">JPEG quality (0–100).</param>
    /// <param name="StartedAt">Real time when the index was started.</param>
    [Governance.ExternalShape]
    private sealed record MetaRecord(ScreenshotIndexLineType Type, Guid RunId, int? ProcessId, int ThumbnailLongEdgePixels, int JpegQuality, DateTimeOffset StartedAt);

    /// <summary>One screenshot of a tick where the screen changed. If it does not change, no row is added.</summary>
    /// <param name="Type">Kind of the row (<see cref="ScreenshotIndexLineType.Frame"/>).</param>
    /// <param name="Tick">Latest tick of the run that the debugger knew when capturing ("the screen right after tick T").</param>
    /// <param name="At">Real time of the capture.</param>
    /// <param name="File">File name of the full-size image (in the same folder).</param>
    /// <param name="Thumb">File name of the thumbnail (in the same folder).</param>
    /// <param name="Width">Full-size width (in pixels).</param>
    /// <param name="Height">Full-size height (in pixels).</param>
    /// <param name="Bytes">Size of the full-size image (in bytes).</param>
    [Governance.ExternalShape]
    private sealed record FrameRecord(ScreenshotIndexLineType Type, ulong Tick, DateTimeOffset At, string File, string Thumb, int Width, int Height, long Bytes);

    /// <summary>Boundary of an interval where capture is in effect. The screen of tick T may be answered only when T is within started to stopped.</summary>
    /// <param name="Type">Kind of the row (<see cref="ScreenshotIndexLineType.Coverage"/>).</param>
    /// <param name="Tick">Tick of the interval boundary.</param>
    /// <param name="At">Real time of the boundary.</param>
    /// <param name="State">Whether it is the start or the end of the interval.</param>
    /// <param name="Target">Kind of the target to capture.</param>
    /// <param name="Title">Title of the window when its capture started. Only started rows have it.</param>
    /// <param name="Reason">Reason why capture stopped. Only stopped rows have it.</param>
    [Governance.ExternalShape]
    private sealed record CoverageRecord(
        ScreenshotIndexLineType Type, ulong Tick, DateTimeOffset At, CoverageState State, ScreenshotTargetKind Target, string? Title, CoverageStopReason? Reason);

    public static string FormatMetaLine(Guid runId, int? processId, int thumbnailLongEdgePixels, int jpegQuality, DateTimeOffset startedAt)
        => Serialize(new MetaRecord(ScreenshotIndexLineType.Meta, runId, processId, thumbnailLongEdgePixels, jpegQuality, startedAt));

    public static string FormatFrameLine(ulong tickSeq, DateTimeOffset at, string fileName, string thumbnailFileName, int width, int height, long bytes)
        => Serialize(new FrameRecord(ScreenshotIndexLineType.Frame, tickSeq, at, fileName, thumbnailFileName, width, height, bytes));

    /// <summary>Row for capture started. `target` is the kind of the target, and `title` is the title of the resolved window.</summary>
    public static string FormatCoverageStartedLine(ulong tickSeq, DateTimeOffset at, ScreenshotTargetKind target, string title)
        => Serialize(new CoverageRecord(ScreenshotIndexLineType.Coverage, tickSeq, at, CoverageState.Started, target, title, Reason: null));

    /// <summary>Row for capture stopped. From here on, the answer falls to "unknown" (the upper limit of as-of).</summary>
    public static string FormatCoverageStoppedLine(ulong tickSeq, DateTimeOffset at, ScreenshotTargetKind target, CoverageStopReason? reason)
        => Serialize(new CoverageRecord(ScreenshotIndexLineType.Coverage, tickSeq, at, CoverageState.Stopped, target, Title: null, reason));

    /// <summary>Turns one row back into its type. An unreadable row (a broken row, a missing required field, an unknown kind or state) gives an unreadable result (the caller counts it).</summary>
    /// <remarks>
    /// Keeping the reading side in the same owner as the writing side prevents the accident of a schema change going into only one side.
    /// Never fills missing fields with the default values of the type (tick 0, the year 0001, an empty name). Never reads a state other than `started` / `stopped` as "stopped" (the interval would be misjudged).
    /// </remarks>
    public static ReadResult<ScreenshotRow> ParseRow(string line)
    {
        if (line.Length == 0)
        {
            return Unreadable;
        }

        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String
                || !ExternalVocabulary.TryParse<ScreenshotIndexLineType>(type.GetString(), out var lineType))
            {
                return Unreadable;
            }

            // An unknown string in state or target is a JsonException (an unreadable row; the interval is not misjudged). An unknown string in reason is Unspecified (the boundary is kept).
            switch (lineType)
            {
                case ScreenshotIndexLineType.Frame when RequiredJsonProperties.HasAll(root, "tick", "at", "file", "thumb", "width", "height", "bytes"):
                    var frame = root.Deserialize<FrameRecord>(SerializerOptions);
                    return frame is { File: not null, Thumb: not null }
                        ? ReadResult<ScreenshotRow>.Read(new ScreenshotFrameRow(frame.Tick, frame.At, frame.File, frame.Thumb, frame.Width, frame.Height, frame.Bytes))
                        : Unreadable;

                case ScreenshotIndexLineType.Coverage when RequiredJsonProperties.HasAll(root, "tick", "at", "state", "target"):
                    var coverage = root.Deserialize<CoverageRecord>(SerializerOptions);
                    return coverage != null
                        ? ReadResult<ScreenshotRow>.Read(new ScreenshotCoverageRow(
                            coverage.Tick, coverage.At, coverage.Target, coverage.State == CoverageState.Started, coverage.Title, coverage.Reason))
                        : Unreadable;

                default:
                    return Unreadable;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            // A broken row (such as a half-written append cut off midway). The caller counts it
            return ReadResult<ScreenshotRow>.Unreadable(ex.Message);
        }
    }

    private static ReadResult<ScreenshotRow> Unreadable { get; } =
        ReadResult<ScreenshotRow>.Unreadable("The line does not have the shape the writer makes.");

    /// <summary>Turns a sequence of rows (meta first) back into an index. Drops unreadable rows, but leaves their count in the index (so that they are not read as "absent").</summary>
    public static ScreenshotIndex ParseIndex(IEnumerable<string> lines)
    {
        var metaLine = string.Empty;
        var rows = new List<ScreenshotRow>();
        var unreadable = 0;

        foreach (var line in lines)
        {
            if (line.Length == 0)
            {
                continue;
            }

            if (metaLine.Length == 0 && line.Contains($"\"type\":\"{ExternalVocabulary.NameOf(ScreenshotIndexLineType.Meta)}\"", StringComparison.Ordinal))
            {
                metaLine = line;
                continue;
            }

            if (ParseRow(line).TryGetValue(out var row))
            {
                rows.Add(row);
            }
            else
            {
                unreadable++;
            }
        }

        return new ScreenshotIndex(metaLine, rows, unreadable);
    }

    /// <summary>From the type to a row (the inverse of `ParseRow`). Used so that compaction and the Freeze copy reproduce the same spelling.</summary>
    public static string FormatRow(ScreenshotRow row) => row switch
    {
        ScreenshotFrameRow frame => FormatFrameLine(frame.TickSeq, frame.At, frame.FileName, frame.ThumbnailFileName, frame.Width, frame.Height, frame.Bytes),
        ScreenshotCoverageRow coverage when coverage.Started => FormatCoverageStartedLine(coverage.TickSeq, coverage.At, coverage.Target, coverage.Title ?? string.Empty),
        ScreenshotCoverageRow coverage => FormatCoverageStoppedLine(coverage.TickSeq, coverage.At, coverage.Target, coverage.Reason),
        _ => throw new ArgumentOutOfRangeException(nameof(row), row, "Unknown screenshot row."),
    };

    private static string Serialize<T>(T record) => JsonSerializer.Serialize(record, SerializerOptions) + "\n";
}

/// <summary>Kind of a row of `screenshots.jsonl` (the `type` field).</summary>
[Governance.ExternalShape]
internal enum ScreenshotIndexLineType
{
    /// <summary>First single row (the run and the image parameters).</summary>
    Meta,

    /// <summary>One screenshot of a tick where the screen changed.</summary>
    Frame,

    /// <summary>Boundary of an interval where capture is in effect.</summary>
    Coverage,
}

/// <summary>State a `Screenshot Coverage` row takes (the `state` field).</summary>
[Governance.ExternalShape]
internal enum CoverageState
{
    /// <summary>Capture started (the start of the interval).</summary>
    Started,

    /// <summary>Capture stopped (the end of the interval; from here on, "unknown").</summary>
    Stopped,
}

/// <summary>Reason why capture stopped (the `reason` field of the stopped rows of `Screenshot Coverage`).</summary>
[Governance.ExternalShape]
internal enum CoverageStopReason
{
    /// <summary>There is no matching window (Unbound).</summary>
    Unbound,

    /// <summary>Minimized. No frames arrive.</summary>
    Minimized,

    /// <summary>The run ended.</summary>
    [JsonStringEnumMemberName("run-ended")]
    RunEnded,

    /// <summary>Capture failed with an exception (the capture of one run failed, or the capture worker stopped).</summary>
    Failed,

    /// <summary>The intent was removed (capture stopped).</summary>
    Disabled,

    /// <summary>The debugger stopped (the intent was not removed).</summary>
    [JsonStringEnumMemberName("debugger-stopped")]
    DebuggerStopped,

    /// <summary>A reason the reader does not know (version mismatch). The interval boundary is kept. The string is `unknown`.</summary>
    [JsonStringEnumMemberName("unknown")]
    Unspecified,
}
