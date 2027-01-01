using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.UI.Projections;

namespace RealtimeDebugger.Tests.Unit.UI.Values;

/// <summary>
/// Judges whether a child read later by Inspect was a getter exception (the ones whose hover shows the reason and what to do).
/// </summary>
/// <remarks>
/// The protocol has no evaluation status, so it is told by the summary string of the debuggee. The expected string is a copy of the text of
/// TraceValueInspectionService in the debuggee, and changing that turns this red (TraceValueInspectionServiceTests of
/// Instrumentation locks in the same text on the debuggee side).
/// </remarks>
public sealed class ValueNodeGetterFailureTests
{
    private const string DebuggeeGetterThrew = "<get threw ObjectDisposedException>";

    [Fact]
    public void IsLiveGetterFailure_ShouldHold_ForLiveChildWhoseGetterThrew()
    {
        Assert.True(Node(DebuggeeGetterThrew, ValueSource.Live).IsLiveGetterFailure);
    }

    /// <summary>A getter exception in a recorded value is a fact at the time of the hit, so the guidance on the reason for values read later does not apply.</summary>
    [Fact]
    public void IsLiveGetterFailure_ShouldNotHold_ForRecordedValue_OrOrdinarySummary()
    {
        Assert.False(Node(DebuggeeGetterThrew, ValueSource.Recorded).IsLiveGetterFailure);
        Assert.False(Node("\"<get threw> in a string\"", ValueSource.Live).IsLiveGetterFailure);
        Assert.False(Node("{HttpContext}", ValueSource.Live).IsLiveGetterFailure);
    }

    private static ValueNode Node(string summary, ValueSource source) =>
        new(new VariableNode("User", "ClaimsPrincipal", summary, VariableKind.Unspecified, []), ValueOrigin.Local, "context.User", source);
}
