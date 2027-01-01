using RealtimeDebugger.Observation.Public.FocusLinks;

namespace RealtimeDebugger.Tests.Unit.Observation.FocusLinks;

/// <summary>
/// Pins the form of a Focus Link (a pure function): the format and order of the components, applying it to a URL (queries outside the Focus vocabulary are kept), and reading (broken values are treated as absent).
/// <c>FocusUrlPolicyTests</c> of the UI owns how it is resolved at the place it is read from.
/// </summary>
public sealed class FocusLinkTests
{
    private const string RecordingId = "2026-09-09_120000";
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>The components are in a fixed order from outer to inner, and absent components are not written. What is written reads back to the same value.</summary>
    [Fact]
    public void ApplyTo_ShouldWriteComponentsInFixedOrder_AndParseShouldReadThemBack()
    {
        var link = new FocusLink(RecordingId, RunId, BuildId, MethodIndex: null, StatementId: 42, TickSeq: 1200) { FileRelativePath = "A.cs" };

        var url = link.ApplyTo("http://localhost:5100/");

        Assert.Equal($"http://localhost:5100/?recording={RecordingId}&run={RunId}&build={BuildId}&path=A.cs&statement=42&tick=1200", url);
        Assert.Equal(link, FocusLink.Parse(url));
        Assert.Equal("http://localhost:5100/", FocusLink.Empty.ApplyTo("http://localhost:5100/"));
        Assert.Equal(FocusLink.Empty, FocusLink.Parse("http://localhost:5100/"));
    }

    /// <summary>
    /// The project is written as <c>project=&lt;ProjectStableKey&gt;</c> right after build, and the file as <c>path=&lt;relative path&gt;</c>.
    /// Even a link without build can carry just project and path. Empty values are read as absent.
    /// The fileId of the Map is not written to the URL, and is not read even if the URL has it (a file is referred to only by its relative path).
    /// </summary>
    [Fact]
    public void ApplyTo_ShouldWriteTheProjectAfterTheBuild_AndTheFileAsItsPath()
    {
        var link = new FocusLink(null, RunId, BuildId, MethodIndex: 1, StatementId: 42, TickSeq: null)
        {
            ProjectStableKey = "src/App",
            FileRelativePath = "Services/Order Service.cs",
        };

        var url = link.ApplyTo("http://localhost:5100/?project=old&path=old");

        Assert.Equal(
            $"http://localhost:5100/?run={RunId}&build={BuildId}&project=src%2FApp&path=Services%2FOrder%20Service.cs&method=1&statement=42",
            url);
        Assert.Equal(link, FocusLink.Parse(url));
        Assert.Equal(new FocusLink(null, RunId, BuildId, null, null, null), FocusLink.Parse($"http://localhost:5100/?run={RunId}&build={BuildId}&file=3"));

        var namesOnly = new FocusLink(null, RunId, null, null, null, null) { ProjectStableKey = "src/App", FileRelativePath = "A.cs" };
        Assert.Equal($"http://localhost:5100/?run={RunId}&project=src%2FApp&path=A.cs", namesOnly.ApplyTo("http://localhost:5100/"));
        Assert.Equal(namesOnly, FocusLink.Parse($"http://localhost:5100/?run={RunId}&project=src%2FApp&path=A.cs"));
        Assert.Equal(new FocusLink(null, RunId, null, null, null, null), FocusLink.Parse($"http://localhost:5100/?run={RunId}&project=&path="));
    }

    /// <summary>
    /// <c>set</c> is not in the Focus vocabulary (the configuration holds the current set, and the URL does not carry it). Like an unknown key, it is neither read nor removed, and is left as is.
    /// </summary>
    [Fact]
    public void Set_ShouldBeAForeignQueryKey_LeftUntouched()
    {
        var link = new FocusLink(null, RunId, null, null, null, TickSeq: 7);

        var url = link.ApplyTo("http://localhost:5100/?set=old&run=x");

        Assert.Equal($"http://localhost:5100/?set=old&run={RunId}&tick=7", url);
        Assert.Equal(link, FocusLink.Parse(url));
        Assert.True(FocusLink.Parse("http://localhost:5100/?set=probe").IsEmpty);
    }

    /// <summary>Applying to a URL replaces only the components of the Focus, and queries outside the Focus vocabulary (added by outside tools) stay in front. The fragment is not kept.</summary>
    [Fact]
    public void ApplyTo_ShouldReplaceOnlyFocusComponents_AndKeepForeignQuery()
    {
        var link = new FocusLink(null, RunId, null, null, null, null);

        Assert.Equal($"http://localhost:5100/?tab=a&run={RunId}", link.ApplyTo("http://localhost:5100/?tab=a&run=old&statement=3#x"));
        Assert.Equal("http://localhost:5100/?tab=a", FocusLink.Empty.ApplyTo("http://localhost:5100/?tab=a&run=old"));
        Assert.Equal("http://localhost:5100/", FocusLink.Empty.ApplyTo("http://localhost:5100/?run=old"));
    }

    /// <summary>An unreadable value (not a GUID, not an integer, negative) is read as if the component were absent. Unknown keys and the fragment are ignored.</summary>
    [Fact]
    public void Parse_ShouldTreatMalformedValuesAsAbsent()
    {
        var link = FocusLink.Parse($"http://localhost:5100/?recording=&run=not-a-guid&build={BuildId}&method=x&statement=7&tick=1.5&other=1#frag");

        Assert.Equal(new FocusLink(null, null, BuildId, null, 7, null), link);
    }

    /// <summary>The node of the Focus is written to <c>node</c> (after statement), and the hit of the Focus to <c>hit</c> (after tick). The order is statement, node, tick, hit. What is written reads back to the same value.</summary>
    [Fact]
    public void ApplyTo_ShouldWriteTheNodeAfterTheStatement_AndTheHitAfterTheTick()
    {
        var link = new FocusLink(RecordingId, RunId, BuildId, MethodIndex: null, StatementId: 42, TickSeq: 1200) { FileRelativePath = "A.cs", ExecutionNodeId = 9, HitSeq = 2 };

        var url = link.ApplyTo("http://localhost:5100/?node=1&hit=1");

        Assert.Equal($"http://localhost:5100/?recording={RecordingId}&run={RunId}&build={BuildId}&path=A.cs&statement=42&node=9&tick=1200&hit=2", url);
        Assert.Equal(link, FocusLink.Parse(url));

        var nodeOnly = new FocusLink(null, RunId, BuildId, MethodIndex: 1, StatementId: null, TickSeq: null) { FileRelativePath = "A.cs", ExecutionNodeId = 9 };
        Assert.Equal($"http://localhost:5100/?run={RunId}&build={BuildId}&path=A.cs&method=1&node=9", nodeOnly.ApplyTo("http://localhost:5100/"));
        Assert.Equal(nodeOnly, FocusLink.Parse(nodeOnly.ApplyTo("http://localhost:5100/")));
    }

    /// <summary>A hit belongs to a tick, so a hit without a tick is not written, and is not read even if the URL has it.</summary>
    [Fact]
    public void HitWithoutTick_ShouldNeitherBeWrittenNorRead()
    {
        var link = new FocusLink(null, RunId, BuildId, MethodIndex: null, StatementId: 4, TickSeq: null) { HitSeq = 2 };

        Assert.Equal($"http://localhost:5100/?run={RunId}&build={BuildId}&statement=4", link.ApplyTo("http://localhost:5100/"));
        Assert.Null(FocusLink.Parse($"http://localhost:5100/?run={RunId}&build={BuildId}&statement=4&hit=2").HitSeq);
        Assert.Equal(2UL, FocusLink.Parse($"http://localhost:5100/?run={RunId}&statement=4&tick=5&hit=2").HitSeq);
    }

    /// <summary>An unreadable node or hit (not an integer, 0 or less; trace event numbers start from 1) is read as absent. The other components are read as they are.</summary>
    [Theory]
    [InlineData("node=0&hit=0")]
    [InlineData("node=0&hit=-1")]
    [InlineData("node=-3&hit=x")]
    [InlineData("node=x&hit=1.5")]
    [InlineData("node=&hit=")]
    public void Parse_ShouldTreatMalformedNodeAndHitAsAbsent(string query)
    {
        var link = FocusLink.Parse($"http://localhost:5100/?run={RunId}&statement=4&tick=5&{query}");

        Assert.Null(link.ExecutionNodeId);
        Assert.Null(link.HitSeq);
        Assert.Equal(new FocusLink(null, RunId, null, null, 4, 5), link);
    }
}
