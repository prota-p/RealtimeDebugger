using RealtimeDebugger.Observation.Application.Statements;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Fixtures.Protocol;

namespace RealtimeDebugger.Tests.Unit.Observation.ControlApi;

/// <summary>The statement lookup of the Control API: file (suffix match, absolute path, regardless of separator and case), line (contained in the span), method name (substring match).</summary>
public sealed class StatementLookupTests
{
    // statements 0 to 1: Submit in Services\Checkout.cs (1 spans 2 lines), 2: Cancel in the same file, 3: MyCheckout.cs (only the end of the name is similar)
    private static readonly ProjectInstrumentationMap Map = InstrumentationMapFactory.Map(
        files:
        [
            InstrumentationMapFactory.File(
                @"Services\Checkout.cs",
                [InstrumentationMapFactory.Method("App.Services.Checkout.Submit(int)", 0), InstrumentationMapFactory.Method("App.Services.Checkout.Cancel()", 2)]),
            InstrumentationMapFactory.File("MyCheckout.cs", [InstrumentationMapFactory.Method("App.MyCheckout.Run()", 3)]),
        ],
        statements:
        [
            InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 10),
            InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 11, endLine: 12),
            InstrumentationMapFactory.Statement(fileId: 0, methodId: 1, startLine: 20),
            InstrumentationMapFactory.Statement(fileId: 1, methodId: 0, startLine: 5),
        ]);

    [Theory]
    [InlineData("Checkout.cs")]
    [InlineData("Services/Checkout.cs")]
    [InlineData(@"services\checkout.cs")]
    [InlineData("./Services/Checkout.cs")]
    [InlineData(@"D:\repo\src\App\Services\Checkout.cs")]
    [InlineData("/home/me/repo/src/App/Services/Checkout.cs")]
    public void Find_ShouldMatchFileBySuffixOrAbsolutePath(string file)
    {
        Assert.Equal([0, 1, 2], StatementLookup.Find(Map, file, lines: null, method: null));
    }

    [Theory]
    [InlineData("eckout.cs")]
    [InlineData("Other/Checkout.cs")]
    [InlineData("Checkout")]
    public void Find_ShouldNotMatchPartialSegments(string file)
    {
        Assert.Empty(StatementLookup.Find(Map, file, lines: null, method: null));
    }

    [Fact]
    public void Find_ShouldReturnStatementsWhoseSpanContainsTheLine()
    {
        Assert.Equal([0], StatementLookup.Find(Map, "Checkout.cs", Lines(10, 10), method: null));
        Assert.Equal([1], StatementLookup.Find(Map, "Checkout.cs", Lines(12, 12), method: null));
        Assert.Empty(StatementLookup.Find(Map, "Checkout.cs", Lines(13, 13), method: null));
    }

    [Fact]
    public void Find_ShouldReturnEveryStatementOverlappingTheLineRange_WithoutGuessingForEmptyLines()
    {
        // Lines 12 to 19: only the last line (12) of the statement that spans 2 lines overlaps. Nearby statements are not pulled into lines 13 to 19, which have no statement
        Assert.Equal([1], StatementLookup.Find(Map, "Checkout.cs", Lines(12, 19), method: null));
        Assert.Equal([0, 1, 2], StatementLookup.Find(Map, "Checkout.cs", Lines(9, 20), method: null));
        Assert.Empty(StatementLookup.Find(Map, "Checkout.cs", Lines(13, 19), method: null));
    }

    [Theory]
    [InlineData("42", 42, 42)]
    [InlineData("40-45", 40, 45)]
    [InlineData("7-7", 7, 7)]
    public void TryParseLines_ShouldReadSingleLineOrRange(string text, int from, int to)
    {
        Assert.True(StatementLookup.TryParseLines(text, out var lines));
        Assert.Equal(new LineRange(from, to), lines);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("45-40")]
    [InlineData("40-")]
    [InlineData("a")]
    [InlineData("-3")]
    public void TryParseLines_ShouldRejectInvalidText(string text)
    {
        Assert.False(StatementLookup.TryParseLines(text, out _));
    }

    private static LineRange Lines(int from, int to) => new(from, to);

    [Fact]
    public void Find_ShouldFilterByMethodNameSubstring_CaseSensitive()
    {
        Assert.Equal([0, 1], StatementLookup.Find(Map, file: null, lines: null, method: "Checkout.Submit"));
        Assert.Equal([3], StatementLookup.Find(Map, file: null, lines: null, method: "MyCheckout"));
        Assert.Empty(StatementLookup.Find(Map, file: null, lines: null, method: "checkout.submit"));
        Assert.Equal([2], StatementLookup.Find(Map, "Services/Checkout.cs", lines: null, method: "Cancel"));
    }

    /// <summary>A statement that belongs to no method (a top-level statement, an initializer; methodId is -1) has an empty method name and does not match a lookup by method name.</summary>
    [Fact]
    public void Find_ShouldSkipStatementsOutsideMethods_WhenFilteringByMethod()
    {
        var map = InstrumentationMapFactory.Map(
            files: [InstrumentationMapFactory.File("Program.cs", [InstrumentationMapFactory.Method("Program.Main()", 1)])],
            statements:
            [
                InstrumentationMapFactory.Statement(fileId: 0, methodId: -1, startLine: 1),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 5),
            ]);

        Assert.Equal([1], StatementLookup.Find(map, file: null, lines: null, method: "Main"));
        Assert.Equal(string.Empty, StatementLookup.MethodNameOf(map, map.StatementMappings[0]));
    }

    /// <summary>
    /// A Focus Link is a live Focus (without recording and tick), and holds the project as both build and ProjectStableKey, and the file as a relative path separated by `/`.
    /// A statement that belongs to no method omits method, and a project without a key omits project. Without the UI it is null.
    /// </summary>
    [Fact]
    public void FocusLinkOf_ShouldPointAtTheStatement_WithThePlaceNames_OmittingMethodOutsideMethods_AndNullWithoutUi()
    {
        var runId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var buildId = Guid.Parse("22222222-2222-2222-2222-222222222222");
        List<FileMapping> files = [InstrumentationMapFactory.File("A.cs", []), InstrumentationMapFactory.File(@"Hosting\Program.cs", [InstrumentationMapFactory.Method("Program.Main()", 1)])];
        List<StatementMapping> statements =
        [
            InstrumentationMapFactory.Statement(fileId: 1, methodId: -1, startLine: 1),
            InstrumentationMapFactory.Statement(fileId: 1, methodId: 0, startLine: 5),
        ];
        var map = InstrumentationMapFactory.Map(projectStableKey: "src/App", files: files, statements: statements);
        var keyless = InstrumentationMapFactory.Map(projectStableKey: string.Empty, files: files, statements: statements);

        Assert.Equal(
            $"http://localhost:5100/?run={runId}&build={buildId}&project=src%2FApp&path=Hosting%2FProgram.cs&method=0&statement=1",
            StatementLookup.FocusLinkOf("http://localhost:5100/", runId, buildId, map, statementId: 1));
        Assert.Equal(
            $"http://localhost:5100/?run={runId}&build={buildId}&project=src%2FApp&path=Hosting%2FProgram.cs&statement=0",
            StatementLookup.FocusLinkOf("http://localhost:5100/", runId, buildId, map, statementId: 0));
        Assert.Equal(
            $"http://localhost:5100/?run={runId}&build={buildId}&path=Hosting%2FProgram.cs&statement=0",
            StatementLookup.FocusLinkOf("http://localhost:5100/", runId, buildId, keyless, statementId: 0));
        Assert.Null(StatementLookup.FocusLinkOf(uiUrl: null, runId, buildId, map, statementId: 1));
    }

    [Fact]
    public void NormalizePath_ShouldUseForwardSlashes()
    {
        Assert.Equal("Services/Checkout.cs", StatementLookup.NormalizePath(@"Services\Checkout.cs"));
    }
}
