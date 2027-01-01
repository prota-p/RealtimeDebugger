using RealtimeDebugger.UI.Arrangement;

namespace RealtimeDebugger.Tests.Unit.UI.Layout;

/// <summary>The mapping between the selected arrangement and the URL (`arrangement=trace`). The code-centered one is not written.</summary>
public sealed class PaneArrangementUrlTests
{
    /// <summary>Code-centered when the key is missing or the value is unknown. The same text mixed into another key or the fragment is not read.</summary>
    [Theory]
    [InlineData("http://localhost/", "code")]
    [InlineData("http://localhost/?arrangement=trace", "trace")]
    [InlineData("http://localhost/?run=1&arrangement=trace&statement=2#top", "trace")]
    [InlineData("http://localhost/?arrangement=code", "code")]
    [InlineData("http://localhost/?arrangement=unknown", "code")]
    [InlineData("http://localhost/?arrangement", "code")]
    [InlineData("http://localhost/?path=arrangement%3Dtrace", "code")]
    [InlineData("http://localhost/#arrangement=trace", "code")]
    public void Parse_ShouldReadTheArrangement_AndFallBackToCode(string uri, string expected)
    {
        Assert.Equal(expected, PaneArrangementUrl.Parse(uri).Name);
    }

    /// <summary>Copies the arrangement: other keys keep their order and values. For code-centered, the key is removed (an unknown value disappears too). The fragment is kept.</summary>
    [Theory]
    [InlineData("http://localhost/", "trace", "http://localhost/?arrangement=trace")]
    [InlineData("http://localhost/?run=1&path=A%20b.cs", "trace", "http://localhost/?run=1&path=A%20b.cs&arrangement=trace")]
    [InlineData("http://localhost/?arrangement=trace&run=1#top", "trace", "http://localhost/?run=1&arrangement=trace#top")]
    [InlineData("http://localhost/?run=1&arrangement=trace", "code", "http://localhost/?run=1")]
    [InlineData("http://localhost/?arrangement=unknown", "code", "http://localhost/")]
    [InlineData("http://localhost/?run=1", "code", "http://localhost/?run=1")]
    public void ApplyTo_ShouldWriteOnlyTheArrangementKey(string uri, string arrangement, string expected)
    {
        Assert.Equal(expected, PaneArrangementUrl.ApplyTo(uri, PaneArrangements.Find(arrangement)!));
    }
}
