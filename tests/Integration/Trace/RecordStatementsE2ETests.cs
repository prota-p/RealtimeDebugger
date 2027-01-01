using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Integration.Support;
using RealtimeDebugger.Tests.Fixtures.Observation;

namespace RealtimeDebugger.Tests.Integration.Trace;

/// <summary>
/// Runs a positional record (a line break after each argument) with a real debuggee: the primary ctor, copy ctor, get and init made from 1 declaration are each separate statements,
/// and only those that ran become hits.
/// </summary>
[Collection(DebuggeeIntegrationCollections.A)]
[Trait("Category", "Integration")]
public sealed class RecordStatementsE2ETests : DebuggerIntegrationTestBase
{
    [Fact]
    public async Task PositionalRecord_ShouldHitOnlyTheMembersThatRan_WithGetAndInitAsSeparateStatements()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        var observedProcess = await DebuggerAssertions.AssertProcessReceivedAsync(Fixture.Client, handle.ProcessId);
        var project = await DebuggerAssertions.AssertProjectWithInstrumentationMapReceivedAsync(observedProcess, "WorkloadApp", ct);
        var revision = await DebuggeeScenario.EnableAllTracepointsAsync(Fixture.Client, project, ct);
        var map = project.InstrumentationMap!;
        var methods = map.FileMappings.SelectMany(file => file.MethodMappings).ToList();
        int EntryOf(string suffix) => Assert.Single(methods, method => method.MethodName.EndsWith(suffix, StringComparison.Ordinal)).StatementId;
        var (nameGet, nameInit, roleGet, idGet) = (EntryOf("Member.Name.get"), EntryOf("Member.Name.init"), EntryOf("Member.Role.get"), EntryOf("Member.Id.get"));
        var constructors = methods.Where(method => method.MethodName.Contains("Member.Member(", StringComparison.Ordinal)).ToList();
        var primary = Assert.Single(constructors, method => method.MethodName.Contains(',', StringComparison.Ordinal)).StatementId;
        var copy = Assert.Single(constructors, method => !method.MethodName.Contains(',', StringComparison.Ordinal)).StatementId;

        // get and init are separate statements of the same span. The span of the primary ctor is not cut by the getters inside, and continues to the line of `)`
        Assert.NotEqual(nameGet, nameInit);
        static (int, int, int, int) SpanOf(StatementMapping statement) =>
            (statement.Span.StartLine, statement.Span.StartColumn, statement.Span.EndLine, statement.Span.EndColumn);
        Assert.Equal(SpanOf(map.StatementMappings[nameGet]), SpanOf(map.StatementMappings[nameInit]));
        Assert.Equal(map.StatementMappings[roleGet].Span.EndLine, map.StatementMappings[primary].Span.EndLine);

        // Wait by the Applied Report until it takes effect, then send record only once
        await DebuggerAssertions.WaitForObservationConfigurationAppliedAsync(Fixture.Client, observedProcess, revision, ct);
        await handle.SendLineAsync("record");
        IReadOnlySet<int> hit = new HashSet<int>();
        await TestWait.UntilAsync(
            () =>
            {
                var records = Fixture.Client.CaptureTraceTickHistory(observedProcess.RunId, project.BuildId, 1, ulong.MaxValue)?.Records ?? [];
                hit = records.SelectMany(record => record.Hits()).Select(traceHit => traceHit.StatementId).ToHashSet();
                return hit.Contains(primary) && hit.Contains(nameGet) && hit.Contains(roleGet);
            },
            "hits of the 'record' command received",
            ct);

        // The getter of Id, which is not read, init, which is not called (the primary ctor writes directly to the backing field), and the copy ctor, as there is no with expression, do not run
        Assert.DoesNotContain(idGet, hit);
        Assert.DoesNotContain(nameInit, hit);
        Assert.DoesNotContain(copy, hit);

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);
    }

    /// <summary>
    /// A row applies to everything at the Statement Start of the named statement: even when the copy ctor, which does not run, is named on the record's name, the hit of the primary ctor that starts at the same place is recorded.
    /// The binding is reported with the named statement.
    /// </summary>
    [Fact]
    public async Task RowNamingTheCopyConstructor_ShouldRecordThePrimaryConstructorOfTheSameStart()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        var observedProcess = await DebuggerAssertions.AssertProcessReceivedAsync(Fixture.Client, handle.ProcessId);
        var project = await DebuggerAssertions.AssertProjectWithInstrumentationMapReceivedAsync(observedProcess, "WorkloadApp", ct);
        var methods = project.InstrumentationMap!.FileMappings.SelectMany(file => file.MethodMappings).ToList();
        var constructors = methods.Where(method => method.MethodName.Contains("Member.Member(", StringComparison.Ordinal)).ToList();
        var primary = Assert.Single(constructors, method => method.MethodName.Contains(',', StringComparison.Ordinal)).StatementId;
        var copy = Assert.Single(constructors, method => !method.MethodName.Contains(',', StringComparison.Ordinal)).StatementId;

        var acceptance = await Fixture.Client.PutObservationSetAsync(Default(Unanchored(project.ProjectStableKey, copy)), ct);
        Assert.True(acceptance.IsAccepted);

        await DebuggerAssertions.WaitForObservationConfigurationAppliedAsync(Fixture.Client, observedProcess, acceptance.Revision, ct);
        await handle.SendLineAsync("record");
        await TestWait.UntilAsync(
            () => (Fixture.Client.CaptureTraceTickHistory(observedProcess.RunId, project.BuildId, 1, ulong.MaxValue)?.Records ?? [])
                .SelectMany(record => record.Hits()).Any(traceHit => traceHit.StatementId == primary),
            "a hit of the primary constructor received",
            ct);

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);
    }
}
