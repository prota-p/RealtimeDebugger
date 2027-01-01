using RealtimeDebugger.Instrumentation.Application.Conversion;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Observation.Application.ObservationConfiguration;
using RealtimeDebugger.Observation.Application.Conversion;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Fixtures.Instrumentation;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Unit.Instrumentation.Support;
using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;

namespace RealtimeDebugger.Tests.Unit.Contract.Protocol;

/// <summary>The round trip of the 2 kinds of debugger → debuggee message (the 3 contents of the single configuration message, and the Inspect request). Pins that the debugger's conversion → the Envelope bytes → the debuggee's receiving side reads the same meaning as the input.</summary>
public sealed class DebuggerToDebuggeeRoundTripTests
{
    private static readonly Guid BuildA = Guid.Parse("b1b1b1b1-0000-4000-8000-00000000000a");
    private static readonly Guid BuildB = Guid.Parse("b2b2b2b2-0000-4000-8000-00000000000b");
    private const string KeyA = "src/Shop.Core";
    private const string KeyB = "src/Shop.Web";

    /// <summary>The debuggee applies the enabled bits to the registry without converting how they are read. How they are read (bit position → statement id) is checked by the enabled check of the hot path.</summary>
    [Fact]
    public void TracepointObservationConfiguration_ShouldEnableSameStatements_ThroughBitPositions()
    {
        // Includes the word boundary (31 / 32) and the tail (70 = the third word).
        const int statementCountA = 71;
        const int statementCountB = 8;
        int[] enabledA = [0, 31, 32, 63, 70];
        int[] enabledB = [5];
        var process = new ObservedProcessBuilder()
            .WithProject(BuildA, statementCountA, KeyA)
            .WithProject(BuildB, statementCountB, KeyB)
            .Build();
        var configuration = AcceptedObservationConfiguration.FromSets(
        [
            Default([.. enabledA.Select(statementId => Row(KeyA, statementId).OnBuilder()), .. enabledB.Select(statementId => Row(KeyB, statementId).OnBuilder())]),
        ]);
        var bitsA = ObservationConfigurationBindingJudge.Judge(process.GetProject(BuildA)!, configuration).TracepointBits;
        var bitsB = ObservationConfigurationBindingJudge.Judge(process.GetProject(BuildB)!, configuration).TracepointBits;

        var decoded = EnvelopeWire.RoundTrip(ObservationConfigurationMessageConverter.Convert(1, [new(BuildA, bitsA, [], [], []), new(BuildB, bitsB, [], [], [])]));

        Assert.Equal([BuildA, BuildB], decoded.ProjectSnapshots.Select(snapshot => snapshot.BuildIdGuid));
        Assert.Equal(enabledA, EnabledStatementsOf(decoded.ProjectSnapshots[0], statementCountA));
        Assert.Equal(enabledB, EnabledStatementsOf(decoded.ProjectSnapshots[1], statementCountB));
    }

    /// <summary>A row with <c>locals: false</c> arrives at the debuggee as "do not capture Locals", and only the hits of that statement build no summaries.</summary>
    [Fact]
    public void TracepointObservationConfiguration_ShouldLeaveOutLocals_OnlyAtRowsThatSaySo()
    {
        const int statementCount = 8;
        var process = new ObservedProcessBuilder().WithProject(BuildA, statementCount, KeyA).Build();
        var configuration = AcceptedObservationConfiguration.FromSets(
        [
            Default([Row(KeyA, 2).OnBuilder(), (Row(KeyA, 5) with { Trace = TraceIntent.On with { RecordLocals = false } }).OnBuilder()]),
        ]);
        var binding = ObservationConfigurationBindingJudge.Judge(process.GetProject(BuildA)!, configuration);

        var decoded = EnvelopeWire.RoundTrip(ObservationConfigurationMessageConverter.Convert(1, [new(BuildA, binding.TracepointBits, binding.LocalsNotRecordedBits, [], [])]));
        var snapshot = Assert.Single(decoded.ProjectSnapshots);
        var projectState = ProjectRuntimeStateFactory.Create(statementCount);
        projectState.ApplyTracepointSnapshot(snapshot.EnabledTracepointBits, snapshot.LocalsNotRecordedBits);

        Assert.Equal(
            [(2, false), (5, true)],
            new[] { 2, 5 }.Select(statementId => (statementId, projectState.CaptureTraceValues(statementId, [], CaptureContextToken.None)!.Value.LocalsNotRecorded)));
    }

    [Fact]
    public void WatchExpressionObservationConfiguration_ShouldCarryRevisionAndEntries()
    {
        const long revision = 9_007_199_254_740_993;
        WatchExpressionBinding[] entriesA = [new(3, new("order.Lines[0].Sku")), new(3, new("order.Total")), new(7, new("new Shop.Money(1).Amount"))];
        WatchExpressionBinding[] entriesB = [new(int.MaxValue, new("cart.Items.Count"))];

        var decoded = EnvelopeWire.RoundTrip(ObservationConfigurationMessageConverter.Convert(
            revision,
            [new ProjectObservationConfigurationPayload(BuildA, [], [], entriesA, []), new ProjectObservationConfigurationPayload(BuildB, [], [], entriesB, [])]));

        Assert.Equal(revision, decoded.Revision);
        Assert.Equal([BuildA, BuildB], decoded.ProjectSnapshots.Select(snapshot => snapshot.BuildIdGuid));
        foreach (var (snapshot, entries) in new[] { (decoded.ProjectSnapshots[0], entriesA), (decoded.ProjectSnapshots[1], entriesB) })
        {
            Assert.Equal(
                entries.Select(entry => (entry.StatementId, entry.WatchExpression.Expression)),
                WatchExpressionSnapshotConverter.ConvertEntries(snapshot).Select(entry => (entry.StatementId, entry.Expression)));
        }
    }

    /// <summary>For the extent and the step limit, only the numbers that were written go on the wire, and the debuggee fills the rest with the Watch Expression defaults (summary only).</summary>
    [Fact]
    public void WatchExpressionObservationConfiguration_ShouldCarryExtentAndSteps_AndFillTheRestWithTheWatchDefaults()
    {
        WatchExpressionBinding[] entries =
        [
            new(3, new("order.Total")),
            new(3, new("order.Lines", Depth: 1, Elements: 10)),
            new(4, new("order.Note", Chars: 4_000, Steps: 500)),
            new(5, new("order.Lines", Depth: 3, Elements: 1_000, Chars: 65_536, Steps: 1_000_000)),
        ];

        var message = EnvelopeWire.RoundTrip(ObservationConfigurationMessageConverter.Convert(1, [new ProjectObservationConfigurationPayload(BuildA, [], [], entries, [])]));
        var snapshot = Assert.Single(message.ProjectSnapshots);

        Assert.Equal([false, true, true, true], snapshot.WatchExpressions.Select(entry => entry.Extent != null));
        Assert.Equal([false, false, true, true], snapshot.WatchExpressions.Select(entry => entry.HasSteps));
        Assert.Equal(
            [(0, 0, 256, 10_000), (1, 10, 256, 10_000), (0, 0, 4_000, 500), (3, 1_000, 65_536, 1_000_000)],
            WatchExpressionSnapshotConverter.ConvertEntries(snapshot).Select(entry => (entry.Extent.Depth, entry.Extent.Elements, entry.Extent.Chars, entry.Steps)));
    }

    /// <summary>The debugger checks the range before sending. Even if an out-of-range step count arrives, the debuggee does not iterate beyond the limit (same as Inspect).</summary>
    [Fact]
    public void WatchExpressionObservationConfiguration_ShouldClampSteps_WhenTheMessageIsOutOfRange()
    {
        var snapshot = new RealtimeDebugger.Protocol.Messages.ProjectObservationConfigurationSnapshot();
        snapshot.WatchExpressions.Add(new RealtimeDebugger.Protocol.Messages.WatchExpressionEntry { StatementId = 1, Expression = "a", Steps = int.MaxValue });
        snapshot.WatchExpressions.Add(new RealtimeDebugger.Protocol.Messages.WatchExpressionEntry { StatementId = 1, Expression = "b", Steps = -5 });

        Assert.Equal([1_000_000, 1], WatchExpressionSnapshotConverter.ConvertEntries(snapshot).Select(entry => entry.Steps));
    }

    [Fact]
    public void WaitPointObservationConfiguration_ShouldCarryFiniteAndInfiniteWaits()
    {
        // Finite waits are the lower end (1 ms) and exactly the limit; the infinite wait is folded from the infinite mark on the wire into the debuggee's single representation (Timeout.Infinite).
        IReadOnlyList<WaitPointBinding> entriesA =
        [
            new(2, TimeSpan.FromMilliseconds(1)),
            new(3, ObservationSetRow.MaxFiniteWait),
            new(4, Timeout.InfiniteTimeSpan),
        ];
        IReadOnlyList<WaitPointBinding> entriesB = [new(int.MaxValue, TimeSpan.FromMilliseconds(250))];

        var decoded = EnvelopeWire.RoundTrip(ObservationConfigurationMessageConverter.Convert(1, [new(BuildA, [], [], [], entriesA), new(BuildB, [], [], [], entriesB)]));

        Assert.Equal([BuildA, BuildB], decoded.ProjectSnapshots.Select(snapshot => snapshot.BuildIdGuid));
        Assert.Equal(
            [(2, 1), (3, (int)ObservationSetRow.MaxFiniteWait.TotalMilliseconds), (4, Timeout.Infinite)],
            WaitPointSnapshotConverter.ConvertEntries(decoded.ProjectSnapshots[0]).Select(entry => (entry.StatementId, entry.WaitMilliseconds)));
        Assert.Equal(
            [(int.MaxValue, 250)],
            WaitPointSnapshotConverter.ConvertEntries(decoded.ProjectSnapshots[1]).Select(entry => (entry.StatementId, entry.WaitMilliseconds)));
    }

    [Fact]
    public void InspectRequest_ShouldCarryTargetAndExpression()
    {
        var decoded = EnvelopeWire.RoundTrip(InspectRequestMessageConverter.Convert(
            "req-0001", BuildA, int.MaxValue, "new Shop.Money(order.Total).ToString(\"N2\")", extent: null));

        // The fields that the debuggee's receiving side (InspectEvaluationService / InspectRequestEvaluator) reads.
        Assert.Equal(
            ("req-0001", BuildA, int.MaxValue, "new Shop.Money(order.Total).ToString(\"N2\")"),
            (decoded.RequestId, decoded.BuildIdGuid, decoded.StatementId, decoded.Expression));
        Assert.Null(decoded.Extent);
    }

    [Fact]
    public void InspectRequest_ShouldCarryOnlyTheWrittenExtentNumbers()
    {
        // Omitted numbers are not sent (the debuggee fills them with the Inspect defaults). 0 arrives as "a written 0".
        var decoded = EnvelopeWire.RoundTrip(InspectRequestMessageConverter.Convert(
            "req-0002", BuildA, 3, "claims", new RealtimeDebugger.Observation.Public.Inspect.TraceValueExtent(Depth: 0, Elements: 1000)));

        Assert.Equal(
            (true, 0, true, 1000, false),
            (decoded.Extent.HasDepth, decoded.Extent.Depth, decoded.Extent.HasElements, decoded.Extent.Elements, decoded.Extent.HasChars));
    }

    /// <summary>Applies the snapshot to the debuggee's project state, and enumerates the enabled statements with the same enabled check as the hot path.</summary>
    private static int[] EnabledStatementsOf(ProjectObservationConfigurationSnapshot snapshot, int statementCount)
    {
        var projectState = ProjectRuntimeStateFactory.Create(statementCount);
        projectState.ApplyTracepointSnapshot(snapshot.EnabledTracepointBits);
        return [.. Enumerable.Range(0, statementCount).Where(projectState.RecordStatementExecution)];
    }
}
