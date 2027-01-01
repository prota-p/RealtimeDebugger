using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.Observation;
using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Application.Screenshots;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Infrastructure.Screenshots;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Tests.Unit.Observation.Support;

namespace RealtimeDebugger.Tests.Unit.Observation.Screenshots;

/// <summary>
/// The readers of `Screenshot History` (as-of and tick range), and that the copy at Freeze makes as-of work even at the start of the range.
/// The capture is a fake, and IO uses real files (going through the path as is, including compaction and rename).
/// </summary>
public sealed class ScreenshotQueryServiceTests : IDisposable
{
    private const int ProcessId = 8765;

    private readonly string _rootPath = Path.Combine(Path.GetTempPath(), "rtd-screenshot-query-tests", Guid.NewGuid().ToString("N"));
    private readonly Guid _runId = Guid.NewGuid();
    private readonly DateTimeOffset _startTime = new(2026, 9, 11, 12, 0, 0, TimeSpan.Zero);
    private readonly ProcessRepository _processes = new();
    private readonly FakeScreenshotCapturer _capturer = new();
    private readonly ManualTimeProvider _timeProvider = new(new DateTimeOffset(2026, 9, 11, 12, 0, 1, TimeSpan.Zero));
    private readonly FileScreenshotStore _store = new();

    public void Dispose()
    {
        if (Directory.Exists(_rootPath))
        {
            Directory.Delete(_rootPath, recursive: true);
        }
    }

    [Fact]
    public void AsOf_ShouldReturnTheLastFrameAtOrBeforeTheTick()
    {
        var (worker, query) = CreateWorker();
        CaptureFramesAt(worker, 10, 20);

        // Even for a tick without a change (15), the screen right before it is returned if it is inside the interval
        var atChange = query.GetScreenshotAt(_runId, 10);
        var between = query.GetScreenshotAt(_runId, 15);

        Assert.Equal(ScreenshotAsOfStatus.Available, atChange.Status);
        Assert.Equal(10UL, atChange.Frame!.TickSeq);
        Assert.Equal(ScreenshotAsOfStatus.Available, between.Status);
        Assert.Equal(10UL, between.Frame!.TickSeq);
        Assert.False(between.Frame.Image.IsEmpty);
    }

    [Fact]
    public void AsOf_OutsideTheCoveredInterval_ShouldNotReturnTheLastFrame()
    {
        var (worker, query) = CreateWorker();
        CaptureFramesAt(worker, 10);

        // Minimizing closes the interval. From here on it is "was not capturing", not "no change"
        worker.RecordLatestTick(_runId, 20);
        _capturer.Capture(ProcessId).State = ScreenshotCaptureState.TargetHidden;
        worker.RunOnce();

        Assert.Equal(ScreenshotAsOfStatus.NotCovered, query.GetScreenshotAt(_runId, 30).Status);
        Assert.Equal(ScreenshotAsOfStatus.Available, query.GetScreenshotAt(_runId, 15).Status);
    }

    [Fact]
    public void AsOf_BeforeTheOldestFrame_ShouldSayBeforeWindow()
    {
        var (worker, query) = CreateWorker();
        CaptureFramesAt(worker, 50);

        // The interval starts at tick 0, but there is no image from that time (before capturing / evicted)
        Assert.Equal(ScreenshotAsOfStatus.BeforeWindow, query.GetScreenshotAt(_runId, 10).Status);
    }

    [Fact]
    public void AsOf_ForAnUnknownRun_ShouldSayNoHistory()
    {
        var (_, query) = CreateWorker();

        Assert.Equal(ScreenshotAsOfStatus.NoHistory, query.GetScreenshotAt(Guid.NewGuid(), 1).Status);
    }

    [Fact]
    public void History_ShouldReturnThumbnailsInRange_AndTheCoverageBoundaryBeforeIt()
    {
        var (worker, query) = CreateWorker();
        CaptureFramesAt(worker, 10, 20, 30);

        var history = query.GetScreenshotHistory(_runId, 20, 40);

        Assert.NotNull(history);
        Assert.Equal([20UL, 30UL], history.Frames.Select(frame => frame.TickSeq));
        Assert.All(history.Frames, frame => Assert.False(frame.Image.IsEmpty));

        // One boundary before the range is included (whether the start of the range is inside an interval is decided by the line before it)
        Assert.Single(history.Coverage);
        Assert.True(history.Coverage[0].Started);
        Assert.True(history.Coverage[0].TickSeq < 20);
    }

    [Fact]
    public void Freeze_ShouldCarryTheLastFrameBeforeBegin_SoAsOfWorksAtTheStartOfTheRange()
    {
        var (worker, _) = CreateWorker();

        // The screen changed only at tick 10. The extracted range is after it (200 to 500)
        CaptureFramesAt(worker, 10);

        var recordingDirectory = Path.Combine(_rootPath, "recording");
        var copier = new ScreenshotFreezeCopier(_store);
        var copied = copier.Copy(
            worker.Indexes[_runId], recordingDirectory, SessionFileLayout.BuildRunDirectoryName(_startTime, _runId), 200, 500);

        Assert.NotNull(copied);
        Assert.Equal(1, copied.Frames);

        // In the reopened Recording, the screen appears even when seeking to the start of the range (it does not become "nothing captured yet")
        var recordingIndex = ReadCopiedIndex(recordingDirectory);
        var query = new ScreenshotQueryService(worker, _store);
        var asOf = query.GetScreenshotAt(recordingIndex, 200);

        Assert.Equal(ScreenshotAsOfStatus.Available, asOf.Status);
        Assert.Equal(10UL, asOf.Frame!.TickSeq);
    }

    /// <summary>Even with 0 images, the capture intervals (the start and stop lines) are copied. Otherwise, the side that opens it would read "was not capturing".</summary>
    [Fact]
    public void Freeze_WithNoFrames_ShouldStillCopyTheCoverage()
    {
        var (worker, _) = CreateWorker();
        worker.RunOnce();
        var recordingDirectory = Path.Combine(_rootPath, "recording");

        var copied = new ScreenshotFreezeCopier(_store).Copy(
            worker.Indexes[_runId], recordingDirectory, SessionFileLayout.BuildRunDirectoryName(_startTime, _runId), 0, 100);

        Assert.NotNull(copied);
        Assert.Equal((0, 0L), (copied.Frames, copied.Bytes));
        var index = ReadCopiedIndex(recordingDirectory);
        Assert.Contains(index.Index.Rows, row => row is ScreenshotCoverageRow { Started: true });
        Assert.Equal(ScreenshotAsOfStatus.BeforeWindow, new ScreenshotQueryService(worker, _store).GetScreenshotAt(index with { IsFrozen = true }, 50).Status);
    }

    /// <summary>If there is no capture line at all (a run before an intent is placed), there is nothing to copy, so the whole field of the run is not written.</summary>
    [Fact]
    public void Freeze_WithNoRows_ShouldNotWriteTheRunEntry()
    {
        var copied = new ScreenshotFreezeCopier(_store).Copy(
            new RunScreenshotIndex(new ScreenshotIndex("{\"type\":\"meta\"}", []), Path.Combine(_rootPath, "nowhere")),
            Path.Combine(_rootPath, "recording"),
            SessionFileLayout.BuildRunDirectoryName(_startTime, _runId),
            0,
            100);

        Assert.Null(copied);
    }

    /// <summary>
    /// When the image a line points to is missing, live means it was evicted (before the window), and a Recording (where eviction does not happen) means "unreadable".
    /// If the image exists but cannot be read (too large), both are "unreadable", and the previous screen is not returned.
    /// </summary>
    [Fact]
    public void AsOf_ShouldSayUnreadable_WhenTheFramesImageCannotBeRead()
    {
        var (worker, query) = CreateWorker();
        CaptureFramesAt(worker, 10, 20);
        var live = worker.Indexes[_runId];
        File.Delete(Path.Combine(live.ScreenshotsDirectory, "tick-00000020.jpg"));

        Assert.Equal(ScreenshotAsOfStatus.BeforeWindow, query.GetScreenshotAt(live, 25).Status);
        Assert.Equal(ScreenshotAsOfStatus.Unreadable, query.GetScreenshotAt(live with { IsFrozen = true }, 25).Status);

        using (var stream = File.Create(Path.Combine(live.ScreenshotsDirectory, "tick-00000020.jpg")))
        {
            stream.SetLength(IScreenshotStore.MaxImageBytes + 1);
        }

        Assert.Equal(ScreenshotAsOfStatus.Unreadable, query.GetScreenshotAt(live, 25).Status);
    }

    /// <summary>A run whose index itself cannot be read is "unreadable", not "was not capturing" (NoHistory). The history says so too.</summary>
    [Fact]
    public void AsOfAndHistory_ShouldSayUnreadable_WhenTheIndexCannotBeRead()
    {
        var (worker, query) = CreateWorker();
        var unreadable = new RunScreenshotIndex(ScreenshotIndex.Empty, _rootPath, IsIndexUnreadable: true, IsFrozen: true);

        Assert.Equal(ScreenshotAsOfStatus.Unreadable, query.GetScreenshotAt(unreadable, 10).Status);
        Assert.True(query.GetScreenshotHistory(unreadable, _runId, 0, 100)!.IsIndexUnreadable);
    }

    /// <summary>In the history of a Recording, counts the images whose line exists but whose thumbnail cannot be read (they are not silently dropped). It also carries the number of unreadable lines.</summary>
    [Fact]
    public void History_ShouldCountFramesWhoseThumbnailCannotBeRead_InARecording()
    {
        var (worker, query) = CreateWorker();
        CaptureFramesAt(worker, 10, 20);
        var frozen = worker.Indexes[_runId] with { IsFrozen = true };
        frozen = frozen with { Index = frozen.Index with { UnreadableLines = 2 } };
        File.Delete(Path.Combine(frozen.ScreenshotsDirectory, "tick-00000010.thumb.jpg"));

        var history = query.GetScreenshotHistory(frozen, _runId, 0, 100)!;

        Assert.Equal([20UL], history.Frames.Select(frame => frame.TickSeq));
        Assert.Equal((1, 2), (history.UnreadableFrames, history.UnreadableLines));
        Assert.Equal(2, query.GetScreenshotAt(frozen, 20).UnreadableLines);
    }

    /// <summary>
    /// Unreadable lines of the index (broken JSON, missing required fields, unknown states) are dropped but counted. Missing fields are not filled with default values, and
    /// a state other than `started` / `stopped` is not read as "stopped".
    /// </summary>
    [Fact]
    public void ParseIndex_ShouldCountLinesItCannotRead()
    {
        var index = ScreenshotIndexFormatter.ParseIndex(
        [
            """{"type":"meta","runId":"00000000-0000-0000-0000-000000000001"}""",
            """{"type":"coverage","tick":1,"at":"2026-09-11T12:00:00+00:00","state":"started","target":"process","title":"App"}""",
            """{"type":"frame","tick":2,"at":"2026-09-11T12:00:01+00:00","file":"tick-00000002.jpg","thumb":"tick-00000002.thumb.jpg","width":1,"height":1,"bytes":1}""",
            """{"type":"frame","tick":3,"file":"tick-00000003.jpg","thumb":"tick-00000003.thumb.jpg","width":1,"height":1,"bytes":1}""",
            """{"type":"coverage","tick":4,"at":"2026-09-11T12:00:02+00:00","state":"paused","target":"process"}""",
            """{"type":"frame","tick":5,""",
            "",
        ]);

        Assert.Equal(2, index.Rows.Count);
        Assert.Equal(3, index.UnreadableLines);
        Assert.True(index.IsCovered(10));
    }

    private RunScreenshotIndex ReadCopiedIndex(string recordingDirectory)
    {
        var directory = Path.Combine(
            recordingDirectory,
            SessionFileLayout.BuildRunScreenshotsRelativePath(SessionFileLayout.BuildRunDirectoryName(_startTime, _runId)));
        Assert.True(_store.ReadIndexLines(Path.Combine(directory, SessionFileLayout.ScreenshotIndexFileName)).TryGetValue(out var lines));
        return new RunScreenshotIndex(ScreenshotIndexFormatter.ParseIndex(lines), directory);
    }

    /// <summary>Makes it capture as if the screen changed at the given ticks.</summary>
    private void CaptureFramesAt(ScreenshotCaptureWorker worker, params ulong[] tickSeqs)
    {
        worker.RunOnce();
        foreach (var tickSeq in tickSeqs)
        {
            _timeProvider.Advance(TimeSpan.FromMilliseconds(100));
            worker.RecordLatestTick(_runId, tickSeq);
            _capturer.Capture(ProcessId).Enqueue();
            worker.RunOnce();
        }
    }

    private (ScreenshotCaptureWorker Worker, ScreenshotQueryService Query) CreateWorker()
    {
        var options = new DebuggerHostOptions { RtdRootPath = _rootPath };

        var worker = new ScreenshotCaptureWorker(
            NullLogger<ScreenshotCaptureWorker>.Instance, options, _processes, ScreenshotTestData.ProcessIntent(), _store, _timeProvider, _capturer);
        Assert.True(worker.TryBegin());

        var process = new ObservedProcessBuilder()
            .WithProcessId(ProcessId)
            .WithRunId(_runId)
            .WithStartTime(_startTime)
            .WithProject(Guid.NewGuid(), statementCount: 1)
            .Build();
        _processes.Register(process, process.WebSocketClientId);

        return (worker, new ScreenshotQueryService(worker, _store));
    }
}
