using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Trace;

/// <summary>
/// The values of every tick are summaries: both strings and an object's <c>ToString()</c> are cut at 256 characters (so that recording many long <c>ToString()</c> results
/// does not exceed the limit of one message and get the connection closed).
/// </summary>
public sealed class TraceValueNodeTests
{
    [Fact]
    public void From_ShouldTruncateLongString()
    {
        var node = TraceValueNode.From("s", new string('a', 300));

        Assert.Equal(new string('a', 256) + "…", node.Summary);
    }

    [Fact]
    public void From_ShouldTruncateLongObjectSummary()
    {
        var node = TraceValueNode.From("o", new LongText(new string('b', 5000)));

        Assert.Equal(TraceValueKind.Object, node.Kind);
        Assert.Equal(new string('b', 256) + "…", node.Summary);
    }

    [Fact]
    public void From_ShouldKeepShortObjectSummary()
    {
        var node = TraceValueNode.From("o", new LongText("short"));

        Assert.Equal("short", node.Summary);
    }

    /// <summary>When ToString() is null, the type name is not used instead (it could not be told apart from the default display of a type that does not write ToString()).</summary>
    [Fact]
    public void From_ShouldSayToStringReturnedNull_InsteadOfTheTypeName()
    {
        var node = TraceValueNode.From("o", new NullText());

        Assert.Equal("<ToString() returned null>", node.Summary);
        Assert.Equal(TraceValueKind.Object, node.Kind);
    }

    private sealed class LongText(string text)
    {
        public override string ToString() => text;
    }

    private sealed class NullText
    {
        public override string ToString() => null!;
    }
}
