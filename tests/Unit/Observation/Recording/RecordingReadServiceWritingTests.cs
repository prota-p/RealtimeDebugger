using RealtimeDebugger.Observation.Application.Recording;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.Recording;
using static RealtimeDebugger.Tests.Unit.Observation.Recording.RecordingReadServiceHarness;

namespace RealtimeDebugger.Tests.Unit.Observation.Recording;

/// <summary>Losses are not silent in the list: a Recording being written is not said to be "unreadable", and the reason Freeze left something out can be read from the index.</summary>
public sealed class RecordingReadServiceWritingTests
{
    /// <summary>
    /// While Freeze is writing there is no index, so with the reader alone it would be "unreadable". The id the writer is writing now turns it into "being written".
    /// Once the writing finishes, the writer becomes empty and the Recording is listed normally.
    /// </summary>
    [Fact]
    public async Task RecordingList_ShouldSayBeingWritten_WhileFreezeIsWriting()
    {
        var ct = TestContext.Current.CancellationToken;
        var (freezeService, readService, store, project) = CreateServices();
        RecordDiff(project, tickSeq: 11, 0);
        RecordingList? midway = null;
        string? writing = null;
        store.BeforeWrite = path =>
        {
            if (midway is null && path.EndsWith("recording-info.json", StringComparison.Ordinal))
            {
                // Right before writing the index = the contents are written but cannot be read from the list yet. The fake store returns synchronously.
                writing = freezeService.WritingRecordingId;
                midway = RecordingListWriting.Mark(readService.GetRecordingsAsync(ct).GetAwaiter().GetResult(), writing, freezeService.WritingRecordingId);
            }
        };

        var frozen = await freezeService.FreezeAsync(note: null, ct);

        var recordingId = frozen!.Summary.RecordingId;
        Assert.Equal(recordingId, writing);
        Assert.Equal(new UnreadableRecording(recordingId, UnreadableRecordingReason.Writing), Assert.Single(midway!.Unreadable));
        Assert.Null(freezeService.WritingRecordingId);
        var after = RecordingListWriting.Mark(await readService.GetRecordingsAsync(ct), freezeService.WritingRecordingId, freezeService.WritingRecordingId);
        Assert.Empty(after.Unreadable);
        Assert.Equal(recordingId, Assert.Single(after.Recordings).RecordingId);
    }

    /// <summary>An "unreadable" that does not match the writer's id stays as is (one left unfinished by a crash is really unreadable).</summary>
    [Fact]
    public void RecordingListWriting_ShouldLeaveOtherUnreadableRecordings()
    {
        var list = new RecordingList([], [new UnreadableRecording("old", UnreadableRecordingReason.Unreadable), new UnreadableRecording("now", UnreadableRecordingReason.Unreadable)]);

        var marked = RecordingListWriting.Mark(list, writingBefore: "now", writingAfter: null);

        Assert.Equal([UnreadableRecordingReason.Unreadable, UnreadableRecordingReason.Writing], marked.Unreadable.Select(recording => recording.Reason));
    }

    /// <summary>The reasons for leaving something out (too large, other, empty) are written to the index and read back the same ("other" is not silently dropped either).</summary>
    [Fact]
    public void RecordingInfo_ShouldRoundTripTheNotFrozenReasons()
    {
        RecordingNotFrozenProject[] notFrozen =
        [
            new(Guid.Parse("eeeeeeee-0000-4000-8000-000000000001"), "Big", RecordingNotFrozenReason.TooLarge),
            new(Guid.Parse("eeeeeeee-0000-4000-8000-000000000002"), "Odd", RecordingNotFrozenReason.Other),
            new(Guid.Parse("eeeeeeee-0000-4000-8000-000000000003"), "Idle", RecordingNotFrozenReason.Empty),
        ];
        var info = new RecordingJsonlFormatter.RecordingInfo(
            BaseTime,
            Note: null,
            [new RecordingJsonlFormatter.RecordingInfoRun("run-1", RunId, 100, "App", RunStartedAt, null, [], Array.Empty<UnrecordedObservation>(), notFrozen)]);

        Assert.True(RecordingJsonlFormatter.ParseRecordingInfo(RecordingJsonlFormatter.FormatRecordingInfo(info), out _).TryGetValue(out var parsed));

        Assert.Equal(notFrozen, Assert.Single(RecordingJsonlFormatter.ToSummary("r", parsed).Runs).NotFrozen);
    }

    /// <summary>The summary a reader gets says how many `Screenshot` images the run carries (0 for a run without them), so that it is known before the Recording is handed to others.</summary>
    [Theory]
    [InlineData(null, 0)]
    [InlineData(7, 7)]
    public void RecordingSummary_ShouldCarryTheNumberOfScreenshotFrames(int? frames, int expected)
    {
        var info = new RecordingJsonlFormatter.RecordingInfo(
            BaseTime,
            Note: null,
            [new RecordingJsonlFormatter.RecordingInfoRun(
                "run-1", RunId, 100, "App", RunStartedAt, null, [], Array.Empty<UnrecordedObservation>(), [],
                frames is { } count ? new RecordingJsonlFormatter.RecordingInfoScreenshots(count, Bytes: 1000) : null)]);

        Assert.True(RecordingJsonlFormatter.ParseRecordingInfo(RecordingJsonlFormatter.FormatRecordingInfo(info), out _).TryGetValue(out var parsed));

        Assert.Equal(expected, Assert.Single(RecordingJsonlFormatter.ToSummary("r", parsed).Runs).ScreenshotFrames);
    }

    /// <summary>Freeze writes the real time of the first and the last tick of the range to the index, and the list reads the length of the record from it (a person reads minutes and seconds, not the number of ticks).</summary>
    [Fact]
    public async Task RecordingSummary_ShouldCarryTheRealTimeLengthOfTheRun()
    {
        var ct = TestContext.Current.CancellationToken;
        var (freezeService, readService, _, project) = CreateServices();
        RecordDiff(project, tickSeq: 11, 0);
        RecordDiff(project, tickSeq: 12, 1);
        RecordDiff(project, tickSeq: 41, 0);

        var frozen = await freezeService.FreezeAsync(note: null, ct);

        // Ticks 11 and 41 are 100 ms apart per tick in the harness.
        Assert.Equal(TimeSpan.FromSeconds(3), Assert.Single(frozen!.Summary.Runs).Duration);
        Assert.Equal(TimeSpan.FromSeconds(3), Assert.Single(Assert.Single((await readService.GetRecordingsAsync(ct)).Recordings).Runs).Duration);
    }

    /// <summary>
    /// An index without the times (a Recording written before the field existed), or with a value that is not a pair, still reads: only the length is unknown.
    /// A range that runs backwards (the clock was set back during the record) is unknown too, never a negative length.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData(""","timeRange":["2026-09-06T12:00:01+00:00"]""")]
    [InlineData(""","timeRange":["2026-09-06T12:00:05+00:00","2026-09-06T12:00:01+00:00"]""")]
    public void RecordingSummary_ShouldSayTheLengthIsUnknown_WhenTheIndexDoesNotCarryARange(string field)
    {
        var info = new RecordingJsonlFormatter.RecordingInfo(
            BaseTime,
            Note: null,
            [new RecordingJsonlFormatter.RecordingInfoRun("run-1", RunId, 100, "App", RunStartedAt, null, [], Array.Empty<UnrecordedObservation>(), [])]);
        var json = RecordingJsonlFormatter.FormatRecordingInfo(info).Replace(""","notFrozen":[]""", ""","notFrozen":[]""" + field, StringComparison.Ordinal);
        Assert.Equal(field.Length > 0, json.Contains("timeRange", StringComparison.Ordinal));

        Assert.True(RecordingJsonlFormatter.ParseRecordingInfo(json, out _).TryGetValue(out var parsed));

        Assert.Null(Assert.Single(RecordingJsonlFormatter.ToSummary("r", parsed).Runs).Duration);
    }
}
