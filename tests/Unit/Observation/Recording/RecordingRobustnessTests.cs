using System.Text.Json.Nodes;
using RealtimeDebugger.Observation.Application.Recording;
using RealtimeDebugger.Observation.Application.Registration;
using RealtimeDebugger.Observation.Application.Screenshots;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Infrastructure.Recording;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Observation.Application.Files;
using static RealtimeDebugger.Tests.Unit.Observation.Recording.RecordingRobustnessHarness;

namespace RealtimeDebugger.Tests.Unit.Observation.Recording;

/// <summary>
/// A Recording is something people hand over or put into a repository (untrusted input). Broken or huge contents do not affect the list or other projects:
/// one broken Recording is listed as unreadable with its reason, a broken project makes only that project "unreadable", and a small file never causes a huge allocation.
/// A Recording written by the real Freeze is modified and read. IO uses real files (in a temporary folder).
/// </summary>
public sealed class RecordingRobustnessTests : IDisposable
{
    private readonly RecordingRobustnessHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    public static TheoryData<string> BrokenRecordingInfos => new()
    {
        "not json",
        "[]",
        "null",
        """{"frozenAt":"2026-09-06T12:10:00+00:00","runs":5}""",
        """{"frozenAt":"2026-09-06T12:10:00+00:00","runs":[null]}""",
        """{"frozenAt":"2026-09-06T12:10:00+00:00","runs":[{"directory":null,"runId":"aaaaaaaa-3333-4444-8555-666666666666","processId":1,"processName":"App","startedAt":"2026-09-06T12:00:00+00:00","projects":[]}]}""",
        """{"frozenAt":"2026-09-06T12:10:00+00:00","runs":[{"directory":"x","runId":"aaaaaaaa-3333-4444-8555-666666666666","processId":1,"processName":"App","startedAt":"2026-09-06T12:00:00+00:00","projects":null}]}""",
        """{"frozenAt":"2026-09-06T12:10:00+00:00","runs":[{"directory":"x","runId":"aaaaaaaa-3333-4444-8555-666666666666","processId":1,"processName":"App","startedAt":"2026-09-06T12:00:00+00:00","projects":[null]}]}""",
        """{"frozenAt":"2026-09-06T12:10:00+00:00","runs":[{"directory":"x","runId":"aaaaaaaa-3333-4444-8555-666666666666","processId":1,"processName":"App","startedAt":"2026-09-06T12:00:00+00:00","projects":[{"project":"p","buildId":"b2b2b2b2-0000-4000-8000-00000000000b","tickRange":null}]}]}""",
        """{"frozenAt":"2026-09-06T12:10:00+00:00","runs":[{"directory":"x","runId":"aaaaaaaa-3333-4444-8555-666666666666","processId":1,"processName":null,"startedAt":"2026-09-06T12:00:00+00:00","projects":[]}]}""",
    };

    /// <summary>Even if there is one broken `recording-info.json`, the list returns the other Recordings (only the broken one goes to `Unreadable`). Opening it gives null, not an exception.</summary>
    [Theory]
    [Trait("Threat", "recording-robustness")]
    [MemberData(nameof(BrokenRecordingInfos))]
    public async Task GetRecordings_ShouldListTheOtherRecordings_WhenOneRecordingInfoIsBroken(string brokenInfo)
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, recordingDirectory, _) = await _harness.FreezeAsync(ct);
        var broken = recordingDirectory + "_broken";
        CopyDirectory(recordingDirectory, broken);
        File.WriteAllText(Path.Combine(broken, RecordingFileLayout.RecordingInfoFileName), brokenInfo);

        var recordings = await readService.GetRecordingsAsync(ct);

        Assert.Equal(Path.GetFileName(recordingDirectory), Assert.Single(recordings.Recordings).RecordingId);
        Assert.Equal(Path.GetFileName(broken), Assert.Single(recordings.Unreadable).RecordingId);
        Assert.Null(await readService.OpenRecordingAsync(Path.GetFileName(broken), ct));
    }

    public static TheoryData<string> BrokenTimelineLines => new()
    {
        "[]",
        "5",
        "{}",
        """{"type":1}""",
        """{"type":null}""",
        """{"type":"stmt","file":"App/Order.cs","line":10,"method":"Order.Place","stmtId":0,"lastTickBefore":0,"ticks":null}""",
        """{"type":"meta","project":"p","runId":"aaaaaaaa-3333-4444-8555-666666666666","buildId":"b2b2b2b2-0000-4000-8000-00000000000b","processId":1,"tickRange":null,"frozenAt":"2026-09-06T12:10:00+00:00"}""",

        // Two lines of the same tick (the writer never makes this).
        """{"type":"tick","tick":11,"at":"2026-09-06T12:00:01.1+00:00"}""",

        // Impossibly large tick numbers (more than 100 years).
        """{"type":"tick","tick":31557600001,"at":"2026-09-06T12:00:01.1+00:00"}""",
        """{"type":"stmt","file":"App/Order.cs","line":10,"method":"Order.Place","stmtId":0,"lastTickBefore":0,"ticks":[18446744073709551615]}""",
        """{"type":"stmt","file":"App/Order.cs","line":10,"method":"Order.Place","stmtId":0,"lastTickBefore":18446744073709551615,"ticks":[]}""",
    };

    /// <summary>If `execution-timeline.jsonl` has a line of a form the writer never makes, only that project becomes "unreadable" (its status is `Broken`; no Notice). Opening succeeds and does not throw.</summary>
    [Theory]
    [Trait("Threat", "recording-robustness")]
    [MemberData(nameof(BrokenTimelineLines))]
    public async Task OpenRecording_ShouldSkipOnlyTheProject_WhenTheTimelineHasABrokenLine(string line)
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, recordingDirectory, notices) = await _harness.FreezeAsync(ct);
        File.AppendAllText(Path.Combine(ProjectDirectory(recordingDirectory), RecordingFileLayout.ExecutionTimelineFileName), line + "\n");

        using var lease = await readService.OpenRecordingAsync(Path.GetFileName(recordingDirectory), ct);

        Assert.NotNull(lease);
        Assert.Null(readService.CaptureActivityTickHistory(Path.GetFileName(recordingDirectory), RunId, BuildId, 0, 100));
        Assert.Equal(RecordingProjectReadStatus.Broken, readService.GetRecordingProject(Path.GetFileName(recordingDirectory), RunId, BuildId)?.Status);
        Assert.Empty(notices.GetNotices());
    }

    public static TheoryData<string> BrokenTraceLogLines => new()
    {
        "[]",
        "5",
        "not json",
        """{"type":1}""",
        """{"type":null,"tick":11}""",
        """{"tick":11,"at":"2026-09-06T12:00:01.1+00:00","stmtId":0,"file":"App/Order.cs","line":10,"method":"Order.Place","thread":1,"locals":[null]}""",
        """{"tick":11,"at":"2026-09-06T12:00:01.1+00:00","stmtId":0,"file":"App/Order.cs","line":10,"method":"Order.Place","thread":1,"locals":[{"name":null,"summary":"1"}]}""",
        """{"type":"lost","origin":null,"reason":null,"fromTick":1,"toTick":2,"count":1}""",

        // Missing required fields (counted as broken lines, not filled with the default values of the types = tick 0, 0 ms, 0 items).
        """{"at":"2026-09-06T12:00:01.1+00:00","stmtId":0,"file":"App/Order.cs","line":10,"method":"Order.Place","thread":1,"locals":[]}""",
        """{"type":"waitEnd","tick":11,"seq":3,"at":"2026-09-06T12:00:01.1+00:00","stmtId":0,"file":"App/Order.cs","line":10,"method":"Order.Place","thread":1,"reason":"elapsed"}""",
        """{"type":"lost","origin":"source","reason":"eventBuffer","fromTick":1,"toTick":2,"tick":11,"at":"2026-09-06T12:00:01.1+00:00"}""",
        """{"type":"lost","origin":"source","reason":"eventBuffer","fromTick":1,"toTick":2,"count":1}""",
        """{"type":"unknownKind","tick":11}""",

        // Impossibly large tick numbers.
        """{"tick":18446744073709551615,"at":"2026-09-06T12:00:01.1+00:00","stmtId":0,"file":"App/Order.cs","line":10,"method":"Order.Place","thread":1,"locals":[]}""",
        """{"type":"waitStart","tick":31557600001,"seq":3,"at":"2026-09-06T12:00:01.1+00:00","stmtId":0,"file":"App/Order.cs","line":10,"method":"Order.Place","thread":1}""",
        """{"type":"lost","origin":"source","reason":"eventBuffer","fromTick":1,"toTick":18446744073709551615,"count":1,"tick":11}""",
    };

    /// <summary>For a broken line in the trace-log extract, only that line is not read, and it is counted (the project can be read, and the number of unreadable lines remains).</summary>
    [Theory]
    [Trait("Threat", "recording-robustness")]
    [MemberData(nameof(BrokenTraceLogLines))]
    public async Task OpenRecording_ShouldRestoreTheProject_WhenTheTraceLogHasABrokenLine(string line)
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, recordingDirectory, _) = await _harness.FreezeAsync(ct);
        File.AppendAllText(Path.Combine(ProjectDirectory(recordingDirectory), RecordingFileLayout.TraceLogExtractFileName), line + "\n");

        using var lease = await readService.OpenRecordingAsync(Path.GetFileName(recordingDirectory), ct);

        Assert.NotNull(lease);
        Assert.NotNull(readService.CaptureActivityTickHistory(Path.GetFileName(recordingDirectory), RunId, BuildId, 0, 100));
        Assert.NotNull(readService.CaptureTraceTickHistory(Path.GetFileName(recordingDirectory), RunId, BuildId, 0, 100));
        var opened = readService.GetRecordingProject(Path.GetFileName(recordingDirectory), RunId, BuildId);
        Assert.Equal((RecordingProjectReadStatus.Restored, 1), (opened?.Status, opened?.UnreadableLines));
    }

    /// <summary>With a Recording of the old format (a run in the index has no unrecorded), losses would be read as "none", so it is not opened, and it is listed with the reason.</summary>
    [Fact]
    [Trait("Threat", "recording-robustness")]
    public async Task GetRecordings_ShouldListAnOldFormatRecordingAsUnreadable_AndNotOpenIt()
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, recordingDirectory, _) = await _harness.FreezeAsync(ct);
        var path = Path.Combine(recordingDirectory, RecordingFileLayout.RecordingInfoFileName);
        var info = JsonNode.Parse(File.ReadAllText(path))!;
        info["runs"]![0]!.AsObject().Remove("unrecorded");
        File.WriteAllText(path, info.ToJsonString());

        var list = await readService.GetRecordingsAsync(ct);

        Assert.Empty(list.Recordings);
        Assert.Equal(new UnreadableRecording(Path.GetFileName(recordingDirectory), UnreadableRecordingReason.OldFormat), Assert.Single(list.Unreadable));
        Assert.Null(await readService.OpenRecordingAsync(Path.GetFileName(recordingDirectory), ct));
    }

    /// <summary>A trace-log line with an impossibly large tick is skipped and does not go into the restored record.</summary>
    [Fact]
    [Trait("Threat", "tick-range")]
    public async Task OpenRecording_ShouldDropTraceLogLines_WhenTheTickNumberIsOutOfRange()
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, recordingDirectory, _) = await _harness.FreezeAsync(ct);
        File.AppendAllText(
            Path.Combine(ProjectDirectory(recordingDirectory), RecordingFileLayout.TraceLogExtractFileName),
            """{"tick":18446744073709551615,"at":"2026-09-06T12:00:01.1+00:00","stmtId":0,"file":"App/Order.cs","line":10,"method":"Order.Place","thread":1,"locals":[]}""" + "\n");

        using var lease = await readService.OpenRecordingAsync(Path.GetFileName(recordingDirectory), ct);

        var trace = readService.CaptureTraceTickHistory(Path.GetFileName(recordingDirectory), RunId, BuildId, 0, ulong.MaxValue);
        Assert.NotNull(trace);
        Assert.DoesNotContain(trace.Records, record => record.TickSeq > 100);
    }

    /// <summary>A Recording whose tick range in the index is impossibly large goes to `Unreadable` as `Broken` (the window of the timeline is decided from this value).</summary>
    [Fact]
    [Trait("Threat", "tick-range")]
    public async Task GetRecordings_ShouldLeaveOutTheRecording_WhenItsTickRangeIsOutOfRange()
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, recordingDirectory, _) = await _harness.FreezeAsync(ct);
        var path = Path.Combine(recordingDirectory, RecordingFileLayout.RecordingInfoFileName);
        var info = JsonNode.Parse(File.ReadAllText(path))!;
        info["runs"]![0]!["projects"]![0]!["tickRange"] = new JsonArray(1, 18446744073709551615UL);
        File.WriteAllText(path, info.ToJsonString());

        var list = await readService.GetRecordingsAsync(ct);
        Assert.Empty(list.Recordings);
        Assert.Equal(UnreadableRecordingReason.Broken, Assert.Single(list.Unreadable).Reason);
    }

    /// <summary>
    /// What could be recorded can be played back: the writer (Freeze) never writes a project of a size the reader rejects. The limit and the judgment are the same <c>RecordingLimits</c> as the reader.
    /// The largest record whose estimate fits the limit is written and can be opened, and a record one tick over it is not written (no "unreadable project" remains in the Recording).
    /// </summary>
    [Theory]
    [Trait("Threat", "recording-robustness")]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public async Task Freeze_ShouldWriteOnlyProjectsThatCanBeOpened(int ticksOverTheLimit, bool expectedFrozen)
    {
        var ct = TestContext.Current.CancellationToken;

        // The largest number of ticks that fits the 1 GB limit with 8,000,000 statements (an estimate of 1,000,064 bytes per tick).
        const int StatementCount = 8_000_000;
        var bytesPerTick = (StatementCount / 32 * sizeof(int)) + 64;
        var tickCount = (int)(RecordingLimits.MaxRestoredActivityBytes / bytesPerTick) + ticksOverTheLimit;
        Assert.Equal(expectedFrozen, RecordingLimits.FitsRestoredActivity(StatementCount, tickCount));

        // A launch with a raised ring limit (with the default 64 MB, this amount does not fit in the ring). The record of one tick is only one word (a sequence shorter than the Map).
        var options = new DebuggerHostOptions
        {
            RtdRootPath = _harness.Root,
            FlightRecorderRingTicks = tickCount,
            FlightRecorderMemoryLimitBytesPerProject = 4L * 1024 * 1024 * 1024,
        };
        var (readService, recordingDirectory, notices) = await _harness.FreezeAsync(ct, options: options, statementCount: StatementCount, tickCount: tickCount);

        using var lease = await readService.OpenRecordingAsync(Path.GetFileName(recordingDirectory), ct);

        var history = lease == null ? null : readService.CaptureActivityTickHistory(Path.GetFileName(recordingDirectory), RunId, BuildId, 0, ulong.MaxValue);
        Assert.Equal(expectedFrozen, history != null);
        Assert.Equal(expectedFrozen, File.Exists(Path.Combine(ProjectDirectory(recordingDirectory), RecordingFileLayout.ExecutionTimelineFileName)));

        // Neither leaving out a project that is too large nor opening the Recording issues a Notice.
        Assert.Empty(notices.GetNotices());
    }

    /// <summary>
    /// For a Recording without a bundled Map, the number of statements is decided from the numbers in the record. One line with a huge number must not lead to allocating a huge array;
    /// the project becomes "unreadable" (at the upper limit of <c>int</c>, + 1 wraps around to a negative number).
    /// </summary>
    [Theory]
    [Trait("Threat", "recording-robustness")]
    [InlineData(1_000_000)]
    [InlineData(2_000_000_000)]
    [InlineData(int.MaxValue)]
    public async Task OpenRecording_ShouldSkipTheProject_WhenAStatementIdIsHuge_WithoutABundledMap(int statementId)
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, recordingDirectory, notices) = await _harness.FreezeAsync(ct);
        AppendStatementLine(recordingDirectory, statementId);

        using var lease = await readService.OpenRecordingAsync(Path.GetFileName(recordingDirectory), ct);

        Assert.NotNull(lease);
        Assert.Null(readService.CaptureActivityTickHistory(Path.GetFileName(recordingDirectory), RunId, BuildId, 0, 100));
        Assert.Equal(RecordingProjectReadStatus.TooLarge, readService.GetRecordingProject(Path.GetFileName(recordingDirectory), RunId, BuildId)?.Status);
        Assert.Empty(notices.GetNotices());
    }

    /// <summary>A number within the limit (and a negative number) can be read (positive control).</summary>
    [Theory]
    [InlineData(999_999)]
    [InlineData(-1)]
    public async Task OpenRecording_ShouldRestoreTheProject_WhenTheStatementIdIsWithinTheLimit(int statementId)
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, recordingDirectory, notices) = await _harness.FreezeAsync(ct);
        AppendStatementLine(recordingDirectory, statementId);

        using var lease = await readService.OpenRecordingAsync(Path.GetFileName(recordingDirectory), ct);

        Assert.NotNull(readService.CaptureActivityTickHistory(Path.GetFileName(recordingDirectory), RunId, BuildId, 0, 100));
        Assert.Empty(notices.GetNotices());
    }

    /// <summary>
    /// The restored Layer 1 has, for each tick, a bit sequence for the number of statements. A record whose estimate of statements × ticks exceeds the limit (1 GB)
    /// becomes "unreadable" before allocation (a file of a few hundred KB must not cause an allocation of several GB).
    /// </summary>
    [Fact]
    [Trait("Threat", "recording-robustness")]
    public async Task OpenRecording_ShouldSkipTheProject_WhenTheRestoredActivityWouldExceedTheLimit()
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, recordingDirectory, notices) = await _harness.FreezeAsync(ct);

        // 999,999 statements (about 125 KB per tick) × 9,000 ticks ≒ 1.1 GB.
        AppendStatementLine(recordingDirectory, 999_999);
        var ticks = Enumerable.Range(100, 9_000).Select(tick => $$"""{"type":"tick","tick":{{tick}},"at":"2026-09-06T12:00:01.1+00:00"}""");
        File.AppendAllLines(Path.Combine(ProjectDirectory(recordingDirectory), RecordingFileLayout.ExecutionTimelineFileName), ticks);

        using var lease = await readService.OpenRecordingAsync(Path.GetFileName(recordingDirectory), ct);

        Assert.NotNull(lease);
        Assert.Null(readService.CaptureActivityTickHistory(Path.GetFileName(recordingDirectory), RunId, BuildId, 0, 100));
        Assert.Equal(RecordingProjectReadStatus.TooLarge, readService.GetRecordingProject(Path.GetFileName(recordingDirectory), RunId, BuildId)?.Status);
        Assert.Empty(notices.GetNotices());
    }

    /// <summary>The reader reads by passing a size limit for each kind of file (index 16 MB, project records 1 GB, the bundled Map 64 MB as in registration; the same <c>RecordingLimits</c> as the writer).</summary>
    [Fact]
    [Trait("Threat", "recording-robustness")]
    public async Task OpenRecording_ShouldReadEachFileWithItsSizeLimit()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new SizeLimitSpyStore();
        var (readService, recordingDirectory, _) = await _harness.FreezeAsync(ct, store);

        using var lease = await readService.OpenRecordingAsync(Path.GetFileName(recordingDirectory), ct);

        Assert.NotNull(lease);
        Assert.Equal(RecordingLimits.MaxRecordingInfoBytes, store.LimitByFileName[RecordingFileLayout.RecordingInfoFileName]);
        Assert.Equal(RecordingLimits.MaxProjectFileBytes, store.LimitByFileName[RecordingFileLayout.ExecutionTimelineFileName]);
        Assert.Equal(RecordingLimits.MaxProjectFileBytes, store.LimitByFileName[RecordingFileLayout.TraceLogExtractFileName]);
        Assert.Equal(InstrumentationMapValidation.MaxFileBytes, store.LimitByFileName[InstrumentationMapFile.Name]);
    }

    /// <summary>A file larger than the limit is not read and returns "too large", distinct from "missing" (real IO). A file of exactly the limit is read.</summary>
    [Fact]
    [Trait("Threat", "recording-robustness")]
    public async Task FileSystemRecordingStore_ShouldNotReadAFileLargerThanTheLimit()
    {
        var ct = TestContext.Current.CancellationToken;
        var path = Path.Combine(_harness.Root, "large.jsonl");
        File.WriteAllText(path, "0123456789");
        var store = new FileSystemRecordingStore();

        Assert.True((await store.ReadFileAsync(path, maxBytes: 10, ct)).TryGetValue(out var content));
        Assert.Equal("0123456789", content);
        Assert.Equal(ReadStatus.TooLarge, (await store.ReadFileAsync(path, maxBytes: 9, ct)).Status);
        Assert.Equal(ReadStatus.Missing, (await store.ReadFileAsync(Path.Combine(_harness.Root, "missing.jsonl"), maxBytes: 10, ct)).Status);
    }

    /// <summary>If `screenshots.jsonl` exceeds the limit (64 MB), it is not read and `TooLarge` is returned. This is distinct from a run that was not capturing (empty).</summary>
    [Fact]
    [Trait("Threat", "recording-robustness")]
    public void ScreenshotStore_ShouldNotReadAnIndexLargerThanTheLimit()
    {
        var path = Path.Combine(_harness.Root, SessionFileLayout.ScreenshotIndexFileName);
        using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write))
        {
            // Extends only the length without writing contents (limit + 1 byte).
            stream.SetLength(IScreenshotStore.MaxIndexBytes + 1);
        }

        Assert.Equal(ReadStatus.TooLarge, ObservationServiceFactory.CreateScreenshotStore().ReadIndexLines(path).Status);
    }

    /// <summary>A broken line in `screenshots.jsonl` does not stop opening the Recording or restoring the project.</summary>
    [Theory]
    [Trait("Threat", "recording-robustness")]
    [InlineData("[]")]
    [InlineData("not json")]
    [InlineData("""{"type":1}""")]
    [InlineData("""{"type":"frame","tick":11,"file":null,"thumb":null}""")]
    public async Task OpenRecording_ShouldRestoreTheProject_WhenTheScreenshotIndexHasABrokenLine(string line)
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, recordingDirectory, _) = await _harness.FreezeAsync(ct);
        var directory = Path.Combine(recordingDirectory, "runs", RunDirectoryName, "screenshots");
        Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, SessionFileLayout.ScreenshotIndexFileName),
            ScreenshotIndexFormatter.FormatMetaLine(RunId, 100, 256, 80, BaseTime) + line + "\n");

        using var lease = await readService.OpenRecordingAsync(Path.GetFileName(recordingDirectory), ct);

        Assert.NotNull(lease);
        Assert.NotNull(readService.CaptureActivityTickHistory(Path.GetFileName(recordingDirectory), RunId, BuildId, 0, 100));
    }

    private static void AppendStatementLine(string recordingDirectory, int statementId)
        => File.AppendAllText(
            Path.Combine(ProjectDirectory(recordingDirectory), RecordingFileLayout.ExecutionTimelineFileName),
            $$"""{"type":"stmt","file":"App/Order.cs","line":10,"method":"Order.Place","stmtId":{{statementId}},"lastTickBefore":0,"ticks":[11]}""" + "\n");

    private static void CopyDirectory(string source, string destination)
    {
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    /// <summary>
    /// A file larger than the limit is said to be "too large", not "missing". For a project record the project is TooLarge,
    /// and for the bundled Map the Map is Broken (it is bundled but does not pass validation). Neither may be read as "not bundled" or "missing".
    /// </summary>
    [Theory]
    [Trait("Threat", "recording-robustness")]
    [InlineData(RecordingFileLayout.ExecutionTimelineFileName, RecordingProjectReadStatus.TooLarge, RecordingMapState.NotBundled)]
    [InlineData(RecordingFileLayout.TraceLogExtractFileName, RecordingProjectReadStatus.TooLarge, RecordingMapState.NotBundled)]
    [InlineData(InstrumentationMapFile.Name, RecordingProjectReadStatus.Restored, RecordingMapState.Broken)]
    public async Task OpenRecording_ShouldSayTooLarge_NotMissing_WhenAFileExceedsItsLimit(
        string fileName, RecordingProjectReadStatus expectedStatus, RecordingMapState expectedMapState)
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new SizeLimitSpyStore { TooLargeFileName = fileName };
        var (readService, recordingDirectory, _) = await _harness.FreezeAsync(ct, store);

        using var lease = await readService.OpenRecordingAsync(Path.GetFileName(recordingDirectory), ct);

        var project = readService.GetRecordingProject(Path.GetFileName(recordingDirectory), RunId, BuildId);
        Assert.Equal((expectedStatus, expectedMapState), (project?.Status, project?.MapState));
    }

    /// <summary>Delegates to the real IO while remembering the size limit the reader passed for each file name. The named file is treated as exceeding the limit.</summary>
    private sealed class SizeLimitSpyStore : IRecordingStore
    {
        private readonly FileSystemRecordingStore _inner = new();

        public Dictionary<string, long> LimitByFileName { get; } = [];

        public string? TooLargeFileName { get; init; }

        public Task<string> CreateRecordingDirectoryAsync(string recordingsRoot, string baseName, CancellationToken cancellationToken)
            => _inner.CreateRecordingDirectoryAsync(recordingsRoot, baseName, cancellationToken);

        public Task WriteFileAsync(string filePath, string content, CancellationToken cancellationToken)
            => _inner.WriteFileAsync(filePath, content, cancellationToken);

        public IReadOnlyList<string> EnumerateRecordingDirectoryNames(string recordingsRoot)
            => _inner.EnumerateRecordingDirectoryNames(recordingsRoot);

        public bool DeleteRecordingDirectory(string recordingsRoot, string directoryName)
            => _inner.DeleteRecordingDirectory(recordingsRoot, directoryName);

        public Task<ReadResult<string>> ReadFileAsync(string filePath, long maxBytes, CancellationToken cancellationToken)
        {
            LimitByFileName[Path.GetFileName(filePath)] = maxBytes;
            return Path.GetFileName(filePath) == TooLargeFileName
                ? Task.FromResult(ReadResult<string>.TooLarge("larger than the limit"))
                : _inner.ReadFileAsync(filePath, maxBytes, cancellationToken);
        }
    }
}
