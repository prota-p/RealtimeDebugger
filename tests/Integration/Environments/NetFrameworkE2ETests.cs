using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Protocol.Messages.Encoding;
using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.Tests.Integration.Support;
using RealtimeDebugger.Tests.Fixtures.Observation;

namespace RealtimeDebugger.Tests.Integration.Environments;

/// <summary>
/// A .NET Framework 4.8 debuggee (NetFrameworkApp) can be instrumented and observed: registration, statement execution (Heatmap), values and expressions (Tracepoint, Watch Expression) and waits (WaitPoint) arrive.
/// </summary>
/// <remarks>.NET Framework runs only on Windows, so this is skipped on other OSes.</remarks>
[Collection(DebuggeeIntegrationCollections.D)]
[Trait("Category", "Integration")]
public sealed class NetFrameworkE2ETests : DebuggerIntegrationTestBase
{
    private const string PayloadNameExpression = "payload.Name";

    [Fact]
    public async Task TracepointWithExpression_ShouldRecordValues_AndMarkTheStatementExecuted()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), ".NET Framework runs only on Windows.");
        var ct = TestContext.Current.CancellationToken;
        var callback = new RecordingObservationTickCallback();
        Fixture.Client.ObservationTickReceived += callback.OnObservationTick;
        await using var handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync(TestConstants.NetFrameworkAppProjectPath);
        var (observedProcess, project) = await RegisterAsync(handle, ct);
        var tracedAt = StatementAt(project, "var total = Add(payload.Count, 1);");

        var acceptance = await Fixture.Client.PutObservationSetAsync(
            Default(Unanchored(project.ProjectStableKey, tracedAt, PayloadNameExpression)),
            ct);
        Assert.True(acceptance.IsAccepted);

        var hit = (await SendTraceOnceAfterAppliedAsync(
            handle,
            observedProcess,
            acceptance.Revision,
            () => callback.TraceHits.FirstOrDefault(traceHit =>
                traceHit.BuildId == project.BuildId
                && traceHit.StatementId == tracedAt
                && traceHit.WatchExpressions.Any(variable => variable.Name == PayloadNameExpression)),
            traceHit => traceHit is not null,
            "a TraceHit with the evaluated expression received",
            ct))!;

        // The variable is recorded as an object, and the expression is compiled on .NET Framework and returns a value
        Assert.Equal(VariableKind.Object, Assert.Single(hit.Locals, variable => variable.Name == "payload").Kind);
        var name = Assert.Single(hit.WatchExpressions, variable => variable.Name == PayloadNameExpression);
        Assert.Equal((EvaluationStatus.Ok, "net48"), (name.EvaluationStatus, name.Summary));

        // Layer 1 of the same tick has the execution of the statement
        var activity = Fixture.Client.CaptureActivityTickHistory(observedProcess.RunId, project.BuildId, hit.TickSeq, hit.TickSeq);
        var diff = Assert.Single(activity!.Diffs);
        Assert.Contains(tracedAt, StatementFlagBuffer.EnumerateSetBits(diff.ExecutedBitWords, project.InstrumentationMap!.StatementMappings.Count));

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);
    }

    [Fact]
    public async Task FiniteWaitPoint_ShouldMakeTheThreadWait_AndReportIt()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), ".NET Framework runs only on Windows.");
        var ct = TestContext.Current.CancellationToken;
        await using var handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync(TestConstants.NetFrameworkAppProjectPath);
        var (observedProcess, project) = await RegisterAsync(handle, ct);
        var waitAt = StatementAt(project, "var sum = a + b;");

        var acceptance = await Fixture.Client.PutObservationSetAsync(
            Default(Unanchored(project.ProjectStableKey, waitAt) with { Trace = null, Wait = TimeSpan.FromMilliseconds(1) }),
            ct);
        Assert.True(acceptance.IsAccepted);

        var waited = await SendTraceOnceAfterAppliedAsync(
            handle,
            observedProcess,
            acceptance.Revision,
            () => (Fixture.Client.CaptureTraceTickHistory(observedProcess.RunId, project.BuildId, 1, ulong.MaxValue)?.Records ?? [])
                .SelectMany(record => record.Waits())
                .FirstOrDefault(wait => wait.StatementId == waitAt && wait is WaitEndEntry),
            wait => wait is WaitEndEntry && wait.StatementId == waitAt,
            "a wait end event at the WaitPoint received",
            ct);

        Assert.True(waited.ThreadId > 0);

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);
    }

    private async Task<(ObservedProcess Process, ObservedProject Project)> RegisterAsync(DebuggeeProcessHandle handle, CancellationToken ct)
    {
        var observedProcess = await DebuggerAssertions.AssertProcessReceivedAsync(Fixture.Client, handle.ProcessId);
        var project = await DebuggerAssertions.AssertProjectWithInstrumentationMapReceivedAsync(observedProcess, TestConstants.NetFrameworkAppProjectName, ct);
        return (observedProcess, project);
    }

    /// <summary>Looks up, from the text of a line, the statement that starts on that line (so that it follows changes in the debuggee source instead of hard-coding a statement id).</summary>
    private static int StatementAt(ObservedProject project, string text)
    {
        var map = project.InstrumentationMap!;
        var statements = map.StatementMappings;
        var lines = File.ReadAllLines(Path.Combine(project.ProjectRootPath, map.FileMappings[statements[0].FileId].FileRelativePath));
        return Enumerable.Range(0, statements.Count).Single(id => lines[statements[id].Span.StartLine - 1].Contains(text, StringComparison.Ordinal));
    }

    /// <summary>Waits by the Applied Report until the placed revision has taken effect, then sends trace only once, and waits until the observed value satisfies the condition.</summary>
    private async Task<T> SendTraceOnceAfterAppliedAsync<T>(
        DebuggeeProcessHandle handle,
        ObservedProcess observedProcess,
        long revision,
        Func<T> observe,
        Func<T, bool> condition,
        string description,
        CancellationToken ct)
    {
        await DebuggerAssertions.WaitForObservationConfigurationAppliedAsync(Fixture.Client, observedProcess, revision, ct);
        await handle.SendLineAsync(TestConstants.DebugeeCommands.Trace);
        return await TestWait.UntilAsync(observe, condition, description, ct);
    }
}
