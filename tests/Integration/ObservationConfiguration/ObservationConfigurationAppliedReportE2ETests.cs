using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.Tests.Integration.Support;

namespace RealtimeDebugger.Tests.Integration.ObservationConfiguration;

/// <summary>
/// Runs the Applied Report through a real debuggee: when a configuration is placed, every build of the run returns "up to which revision it has finished applying",
/// and input sent after that report could be read is observed with that configuration (once is enough, without relying on resending).
/// </summary>
[Collection(DebuggeeIntegrationCollections.A)]
[Trait("Category", "Integration")]
public sealed class ObservationConfigurationAppliedReportE2ETests : DebuggerIntegrationTestBase
{
    [Fact]
    [Trait("Spec", "Spec.ObservationConfiguration.AppliedReportMarksTheBoundary")]
    public async Task AppliedReport_ShouldArriveForEveryBuild_AndOneCommandAfterItIsObserved()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        var observedProcess = await DebuggerAssertions.AssertProcessReceivedAsync(Fixture.Client, handle.ProcessId);
        var project = await DebuggerAssertions.AssertProjectWithInstrumentationMapReceivedAsync(observedProcess, "WorkloadApp", ct);

        var revision = await DebuggeeScenario.EnableAllTracepointsAsync(Fixture.Client, project, ct);
        await DebuggerAssertions.WaitForObservationConfigurationAppliedAsync(Fixture.Client, observedProcess, revision, ct);

        // A build with no expression placed also returns a report (the report is not an attachment to the expression results but the notification of the application itself).
        var reports = Fixture.Client.GetObservationConfiguration().AppliedReports.Where(report => report.RunId == observedProcess.RunId).ToList();
        Assert.Equal(
            observedProcess.Projects.Values.Select(observed => observed.BuildId).Order(),
            reports.Select(report => report.BuildId).Order());
        var applied = Assert.Single(reports, report => report.BuildId == project.BuildId);
        Assert.Equal((revision, project.ProjectStableKey), (applied.Revision, applied.ProjectStableKey));
        Assert.Empty(applied.WatchExpressionResults);

        // The input sent only once after the report becomes a hit. The tick of the hit is later than the tick at the time of application.
        await handle.SendLineAsync(TestConstants.DebugeeCommands.Trace);
        var firstHitTick = await TestWait.UntilAsync(
            () => (Fixture.Client.CaptureTraceTickHistory(observedProcess.RunId, project.BuildId, 1, ulong.MaxValue)?.Records ?? [])
                .Where(record => record.Hits().Any())
                .Select(record => record.TickSeq)
                .FirstOrDefault(),
            tick => tick != 0,
            "a hit of the single 'trace' command received",
            ct);
        Assert.True(firstHitTick > applied.AppliedTickSeq, $"first hit tick {firstHitTick} should be after the applied tick {applied.AppliedTickSeq}");

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);
    }

    [Fact]
    public async Task AppliedReport_ShouldCarryWatchExpressionResults_OfTheSameRevision()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        var observedProcess = await DebuggerAssertions.AssertProcessReceivedAsync(Fixture.Client, handle.ProcessId);
        var project = await DebuggerAssertions.AssertProjectWithInstrumentationMapReceivedAsync(observedProcess, "WorkloadApp", ct);

        var acceptance = await Fixture.Client.PutObservationSetAsync(Default(Unanchored(project.ProjectStableKey, 0, "noSuchVariable")), ct);
        Assert.True(acceptance.IsAccepted);
        await DebuggerAssertions.WaitForObservationConfigurationAppliedAsync(Fixture.Client, observedProcess, acceptance.Revision, ct);

        var applied = Assert.Single(
            Fixture.Client.GetObservationConfiguration().AppliedReports,
            report => report.RunId == observedProcess.RunId && report.BuildId == project.BuildId);
        Assert.Equal(acceptance.Revision, applied.Revision);
        var result = Assert.Single(applied.WatchExpressionResults);
        Assert.Equal("noSuchVariable", result.Expression);
        Assert.NotEqual(RealtimeDebugger.Observation.Public.TraceValueExpressions.TraceValueExpressionCompilationStatus.Accepted, result.Status);

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);
    }
}
