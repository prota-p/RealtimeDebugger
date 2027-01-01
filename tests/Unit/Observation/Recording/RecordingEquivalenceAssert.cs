using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;

namespace RealtimeDebugger.Tests.Unit.Observation.Recording;

/// <summary>Asserts that what an opened Recording returns is equivalent to the live Capture. Derived values and memory estimates that are not saved in a Recording are not compared.</summary>
internal static class RecordingEquivalenceAssert
{
    public static void AssertDiffEqual(ActivityDiff expected, ActivityDiff actual)
    {
        Assert.Equal(expected.TickSeq, actual.TickSeq);
        Assert.Equal(expected.TickAt, actual.TickAt);
        Assert.Equal(expected.ExecutedBitWords, actual.ExecutedBitWords);
    }

    public static void AssertTraceEqual(TraceTickHistory expected, TraceTickHistory? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.RetainedFromTickSeq, actual.RetainedFromTickSeq);
        Assert.Equal(expected.LatestObservedTickSeq, actual.LatestObservedTickSeq);
        Assert.Equal(expected.Records.Count, actual.Records.Count);
        for (var i = 0; i < expected.Records.Count; i++)
        {
            AssertTraceRecordEqual(expected.Records[i], actual.Records[i]);
        }
    }

    public static void AssertSnapshotEqual(ObservationSnapshot? expected, ObservationSnapshot? actual)
    {
        if (expected == null)
        {
            Assert.Null(actual);
            return;
        }

        Assert.NotNull(actual);
        Assert.Equal(expected.TickSeq, actual.TickSeq);
        Assert.Equal(expected.TraceUnknownRange, actual.TraceUnknownRange);
        Assert.Equal(expected.LatestObservedTickSeq, actual.LatestObservedTickSeq);
        Assert.Equal(expected.StatementCount, actual.StatementCount);
        for (var statementId = 0; statementId < expected.StatementCount; statementId++)
        {
            Assert.Equal(expected.LastHitSeqOf(statementId), actual.LastHitSeqOf(statementId));
            Assert.Equal(expected.LatestTraceStatusOf(statementId), actual.LatestTraceStatusOf(statementId));
            var expectedTrace = expected.LatestTraceOf(statementId);
            var actualTrace = actual.LatestTraceOf(statementId);
            if (expectedTrace == null)
            {
                Assert.Null(actualTrace);
            }
            else
            {
                Assert.NotNull(actualTrace);
                Assert.Equal(expectedTrace.TickSeq, actualTrace.TickSeq);
                AssertHitEqual(expectedTrace.Hit, actualTrace.Hit);
            }
        }

        if (expected.Activity == null)
        {
            Assert.Null(actual.Activity);
        }
        else
        {
            Assert.NotNull(actual.Activity);
            AssertDiffEqual(expected.Activity, actual.Activity);
        }

        if (expected.Trace == null)
        {
            Assert.Null(actual.Trace);
        }
        else
        {
            Assert.NotNull(actual.Trace);
            AssertTraceRecordEqual(expected.Trace, actual.Trace);
        }
    }

    private static void AssertTraceRecordEqual(TraceTickRecord expected, TraceTickRecord actual)
    {
        Assert.Equal(expected.TickSeq, actual.TickSeq);
        Assert.Equal(expected.TickAt, actual.TickAt);
        Assert.Equal(expected.Losses, actual.Losses);
        Assert.Equal(expected.Held is null, actual.Held is null);
        if (expected.Held is { } held)
        {
            Assert.True(HeldEquality.AreSame(held, actual.Held!), "The held list must round-trip.");
        }

        Assert.Equal(expected.Events.Count, actual.Events.Count);
        for (var i = 0; i < expected.Events.Count; i++)
        {
            if (expected.Events[i] is TraceHitEntry hit)
            {
                AssertHitEqual(hit, Assert.IsType<TraceHitEntry>(actual.Events[i]));
            }
            else
            {
                Assert.Equal(expected.Events[i], actual.Events[i]);
            }
        }
    }

    // The value tree remains in the Recording with its order, same names, children, and evaluation status (the line format of trace-log).
    private static void AssertHitEqual(TraceHitEntry expected, TraceHitEntry actual)
    {
        Assert.Equal(
            (expected.BuildId, expected.StatementId, expected.ThreadId, expected.At, expected.ExecutionNodeId, expected.Seq),
            (actual.BuildId, actual.StatementId, actual.ThreadId, actual.At, actual.ExecutionNodeId, actual.Seq));
        AssertVariablesEqual(expected.Locals, actual.Locals);
    }

    private static void AssertVariablesEqual(IReadOnlyList<VariableNode> expected, IReadOnlyList<VariableNode> actual)
    {
        Assert.Equal(
            expected.Select(variable => (variable.Name, variable.TypeName, variable.Summary, variable.Kind, variable.EvaluationStatus)),
            actual.Select(variable => (variable.Name, variable.TypeName, variable.Summary, variable.Kind, variable.EvaluationStatus)));
        for (var i = 0; i < expected.Count; i++)
        {
            AssertVariablesEqual(expected[i].Children, actual[i].Children);
        }
    }
}
