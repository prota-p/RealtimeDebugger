using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Unit.Observation.Support;
using static RealtimeDebugger.Tests.Unit.Observation.Support.TraceLogSessionWriterInputs;

namespace RealtimeDebugger.Tests.Unit.Observation.Session;

/// <summary>
/// It is not silent about what could not be written, or is not written, to the trace-log of the session. The writer loop does not stop on an unexpected failure, and a batch that could not be written is written as a loss.
/// A project without an output destination becomes a mark on the run, and the oldest remaining chunk holds the boundary of the chunks deleted beyond the retained count.
/// </summary>
public sealed class TraceLogSessionWriterGapTests
{
    [Fact]
    public async Task BatchThatCannotBeBuilt_ShouldBeWrittenAsLost_ByTheNextBatch()
    {
        var (writer, fileWriter, _) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);
        var project = CreateProject(BuildMap());

        // A trace event whose line cannot be built (unknown kind) makes building this batch fail.
        // If a hit were added to the same tick, the writer could read only the hit in an earlier batch and the count would depend on the batch split, so only the 1 failing event is sent.
        DeliverTick(writer, project, tickSeq: 5, BaseTime, events: [new UnknownTraceEvent(BuildId, 1, 7, BaseTime, 0, 1)]);
        await writer.DisposeAsync();

        var lines = fileWriter.Appends.SelectMany(append => JsonLines.Parse(append.Content)).ToList();
        var lost = Assert.Single(lines, line => line.TryGetProperty("type", out var type) && type.GetString() == "lost");
        Assert.Equal("writer", lost.GetProperty("origin").GetString());
        Assert.Equal("writerFailed", lost.GetProperty("reason").GetString());
        Assert.Equal(5ul, lost.GetProperty("fromTick").GetUInt64());
        Assert.Equal(1, lost.GetProperty("count").GetInt64());

        // The loss line is written by the batch after the failure (the final write at stop). If the loop had stopped, it would not be written.
    }

    [Fact]
    public async Task ProjectWithoutAKey_ShouldBeWrittenUnderItsBuild_WithoutAGapReport()
    {
        var reporter = new CapturingGapReporter();
        var options = new DebuggerHostOptions { RtdRootPath = "fake-root" };
        var fileWriter = new RecordingSessionFileWriter(SessionFileOperation.Append | SessionFileOperation.Delete);
        var writer = new TraceLogSessionWriter(NullLogger<TraceLogSessionWriter>.Instance, options, fileWriter, reporter);
        await writer.StartAsync(TestContext.Current.CancellationToken);
        var map = new ProjectInstrumentationMapBuilder().WithBuildId(BuildId).WithProjectStableKey(string.Empty)
            .AddFile("App\\Order.cs", ("Order.Place", 0)).AddStatement(fileId: 0, methodId: 0, startLine: 10).Build();
        var project = CreateProject(map);

        DeliverTick(writer, project, tickSeq: 5, BaseTime, events: [Hit(0, 1, ("a", "1"))]);
        DeliverTick(writer, project, tickSeq: 6, BaseTime, events: [Hit(0, 1, ("a", "2"))]);
        await writer.DisposeAsync();

        // The folder is decided by the identity (run × BuildId), so it appears in the trace-log that AI reads even without a key (there is nothing that could not be written to the session).
        Assert.Empty(reporter.Reports);
        Assert.NotEmpty(fileWriter.Appends);
        Assert.All(fileWriter.Appends, append => Assert.Contains(
            Path.Combine("projects", "_unkeyed", BuildId.ToString("D"), "trace-log"), append.FilePath, StringComparison.Ordinal));
        var meta = JsonLines.Parse(fileWriter.Appends[0].Content)[0];
        Assert.False(meta.TryGetProperty("project", out _));
    }

    [Fact]
    public async Task ChunksBeyondRetention_ShouldLeaveTheBoundaryInTheOldestRemainingChunk()
    {
        var (writer, fileWriter, options) = CreateWriter();
        options.SessionTraceLogChunkTicks = 10;
        options.SessionTraceLogRetainedChunks = 2;
        await writer.StartAsync(TestContext.Current.CancellationToken);
        var project = CreateProject(BuildMap());

        DeliverTick(writer, project, tickSeq: 5, BaseTime, events: [Hit(0, 1, ("a", "1"))]);
        await fileWriter.WaitForAppendCountAsync(1);
        DeliverTick(writer, project, tickSeq: 15, BaseTime.AddSeconds(1), events: [Hit(0, 1, ("a", "2"))]);
        await fileWriter.WaitForAppendCountAsync(2);
        DeliverTick(writer, project, tickSeq: 25, BaseTime.AddSeconds(2), events: [Hit(0, 1, ("a", "3"))]);
        await writer.DisposeAsync();

        // The chunk of ticks 0 to 9 was deleted. The oldest remaining chunk (10 to 19) holds "deleted through tick 9" (no index file is created).
        var oldestRemaining = fileWriter.Appends
            .Where(append => append.FilePath.EndsWith("ticks-000010-000019.jsonl", StringComparison.Ordinal))
            .SelectMany(append => JsonLines.Parse(append.Content));
        var rotated = Assert.Single(oldestRemaining, line => line.TryGetProperty("type", out var type) && type.GetString() == "rotated");
        Assert.Equal(9ul, rotated.GetProperty("throughTick").GetUInt64());
    }

    [Fact]
    public async Task WriterLoopThatStops_ShouldMarkTheProjectsItCouldNotWrite_AndProjectsInLaterTicks()
    {
        var reporter = new CapturingGapReporter();
        var options = new DebuggerHostOptions { RtdRootPath = "fake-root" };
        var fileWriter = new RecordingSessionFileWriter(SessionFileOperation.Append | SessionFileOperation.Delete);
        // The log in the catch that receives the append failure throws, and the exception escapes the loop and the loop stops.
        var writer = new TraceLogSessionWriter(new FailingLogger<TraceLogSessionWriter>(LogLevel.Warning, failures: 1), options, fileWriter, reporter);
        await writer.StartAsync(TestContext.Current.CancellationToken);
        var project = CreateProject(BuildMap());
        fileWriter.FailNext(SessionFileOperation.Append);

        DeliverTick(writer, project, tickSeq: 5, BaseTime, events: [Hit(0, 1, ("a", "1"))]);
        await reporter.WaitForReportCountAsync(1);

        // A project that first carried a tick after the stop also becomes a mark, because it is not written to the trace-log.
        var laterBuildId = Guid.Parse("2b2b2b2b-0000-4000-8000-000000000004");
        var later = CreateProject(new ProjectInstrumentationMapBuilder().WithBuildId(laterBuildId).WithProjectStableKey("tests/debuggees/Later")
            .AddFile("App\\Later.cs", ("Later.Run", 0)).AddStatement(fileId: 0, methodId: 0, startLine: 10).Build());
        DeliverTick(writer, later, tickSeq: 6, BaseTime, events: []);
        DeliverTick(writer, later, tickSeq: 7, BaseTime, events: []);
        await writer.DisposeAsync();

        Assert.Equal(
            [(RunId, BuildId), (RunId, laterBuildId)],
            reporter.Reports.Select(report => (report.RunId, report.BuildId ?? Guid.Empty)).ToArray());
    }

    /// <summary>A trace event of a kind the writer does not know (imitates a version mismatch or broken input).</summary>
    private sealed record UnknownTraceEvent(Guid BuildId, int StatementId, int ThreadId, DateTimeOffset At, long ExecutionNodeId, ulong Seq)
        : TraceEventEntry(BuildId, StatementId, ThreadId, At, ExecutionNodeId, Seq);
}
