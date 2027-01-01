using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.Code;

/// <summary>The syntax coloring of Code: how tokens are split (C# and Razor), and how the inside of statement segments is split by tokens.</summary>
public sealed class SourceSyntaxTests
{
    [Fact]
    public void CSharp_ShouldColorKeywordsStringsAndComments()
    {
        Assert.Equal(
            [("var", "Keyword"), (" x = ", "Default"), ("\"a\\\"b\"", "String"), ("; ", "Default"), ("// note", "Comment")],
            Pieces("Program.cs", "var x = \"a\\\"b\"; // note"));
    }

    [Fact]
    public void CSharp_ShouldNotColorIdentifiersThatContainKeywords_OrVerbatimIdentifiers()
    {
        Assert.Equal([("format + @class + ", "Default"), ("'i'", "String")], Pieces("Program.cs", "format + @class + 'i'"));
    }

    /// <summary>A line where a comment is still open cannot be recognized from the line alone. The state is carried over from the lines above to color it.</summary>
    [Fact]
    public void CSharp_ShouldCarryBlockCommentAcrossLines()
    {
        var syntax = SourceSyntax.For("Program.cs", ["/* read", "   for each item */ if (x)"]);

        Assert.Equal([("/* read", "Comment")], Pieces(syntax, 1, "/* read"));
        Assert.Equal([("   for each item */", "Comment"), (" ", "Default"), ("if", "Keyword"), (" (x)", "Default")], Pieces(syntax, 2, "   for each item */ if (x)"));
    }

    [Theory]
    [InlineData("var s = @\"a", "  b\"\"c\"; return")]
    [InlineData("var s = \"\"\"", "  \"\" b \"\"\"; return")]
    [InlineData("var s = $@\"{x}", "  b\"; return")]
    public void CSharp_ShouldCarryMultiLineStringsAcrossLines(string first, string second)
    {
        var syntax = SourceSyntax.For("Program.cs", [first, second]);

        var pieces = Pieces(syntax, 2, second);

        Assert.Equal("String", pieces[0].Kind);
        Assert.Equal(("return", "Keyword"), pieces[^1]);
    }

    [Fact]
    public void CSharp_ShouldColorOnlyTheDirectiveWord()
    {
        Assert.Equal([("#if", "Keyword"), (" DEBUG", "Default")], Pieces("Program.cs", "#if DEBUG"));
    }

    /// <summary>English words in the body text (markup) of Razor are not treated as keywords. Only comments are colored.</summary>
    [Fact]
    public void Razor_ShouldColorOnlyCommentsOutsideCSharpBlocks()
    {
        var syntax = SourceSyntax.For("Page.razor", ["<p>for each item in the list, don't</p>", "@* note", "*@ <!-- html --> if"]);

        Assert.Equal([("<p>for each item in the list, don't</p>", "Default")], Pieces(syntax, 1, "<p>for each item in the list, don't</p>"));
        Assert.Equal([("@* note", "Comment")], Pieces(syntax, 2, "@* note"));
        Assert.Equal([("*@", "Comment"), (" ", "Default"), ("<!-- html -->", "Comment"), (" if", "Default")], Pieces(syntax, 3, "*@ <!-- html --> if"));
    }

    /// <summary>Only the inside of the @code block (even if `{` is on the next line) is split as C#, and it returns to markup when the brace closes.</summary>
    [Fact]
    public void Razor_ShouldLexCSharpInsideCodeBlock_UntilItsBraceCloses()
    {
        string[] source = ["@code", "{", "    void F() { return; }", "}", "<p>return</p>"];
        var syntax = SourceSyntax.For("Page.razor", source);

        Assert.Equal([("@code", "Keyword")], Pieces(syntax, 1, source[0]));
        Assert.Contains(("void", "Keyword"), Pieces(syntax, 3, source[2]));
        Assert.Contains(("return", "Keyword"), Pieces(syntax, 3, source[2]));
        Assert.Equal([("<p>return</p>", "Default")], Pieces(syntax, 5, source[4]));
    }

    [Fact]
    public void Razor_ShouldLexCSharpInsideCodeExpressionBlock()
    {
        var syntax = SourceSyntax.For("Page.razor", ["@{ var n = 1; } var"]);

        Assert.Equal([("@{ ", "Default"), ("var", "Keyword"), (" n = 1; } var", "Default")], Pieces(syntax, 1, "@{ var n = 1; } var"));
    }

    /// <summary>The pane rereads the file on every re-render. If the content is the same, it is not split again.</summary>
    [Fact]
    public void For_ShouldReuseThePrevious_OnlyWhenThePathAndLinesAreTheSame()
    {
        var first = SourceSyntax.For("A.cs", ["var a;"]);

        Assert.Same(first, SourceSyntax.For("A.cs", ["var a;"], first));
        Assert.NotSame(first, SourceSyntax.For("A.cs", ["var b;"], first));
        Assert.NotSame(first, SourceSyntax.For("B.cs", ["var a;"], first));
    }

    /// <summary>Statement segments are outside, tokens are inside them. Even if a token is split at a statement boundary, the tokens concatenated are the text of the statement range.</summary>
    [Fact]
    public void BuildLine_ShouldSplitEachSegmentByTokens_KeepingTheStatementSegments()
    {
        IReadOnlyList<string> source = ["if (ok) return \"done\";"];
        var run = new UiProjectStateBuilder()
            .WithFile("Worker.cs")
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1, startColumn: 1, endColumn: 9)
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1, startColumn: 9, endColumn: 23)
            .AtTick(100)
            .Build();

        var line = CodeProjection.BuildLine(run.Projects.Single(), run.TickSeq, fileIndex: 0, source, lineNumber: 1, selectedStatementId: null,
            syntax: SourceSyntax.For("Worker.cs", source));

        Assert.Equal(["if (ok) ", "return \"done\";"], line.Segments.Select(segment => segment.Text));
        Assert.Equal([("if", "Keyword"), (" (ok) ", "Default")], line.Segments[0].Tokens.Select(Piece));
        Assert.Equal([("return", "Keyword"), (" ", "Default"), ("\"done\"", "String"), (";", "Default")], line.Segments[1].Tokens.Select(Piece));
    }

    [Fact]
    public void BuildLine_ShouldKeepOnePlainToken_WhenNoSyntaxIsGiven()
    {
        IReadOnlyList<string> source = ["return 1;"];
        var run = new UiProjectStateBuilder().WithFile("Worker.cs").Build();

        var line = CodeProjection.BuildLine(run.Projects.Single(), run.TickSeq, fileIndex: 0, source, lineNumber: 1, selectedStatementId: null);

        Assert.Equal([("return 1;", "Default")], line.Segments.Single().Tokens.Select(Piece));
    }

    private static List<(string Text, string Kind)> Pieces(string path, string line) => Pieces(SourceSyntax.For(path, [line]), 1, line);

    private static List<(string Text, string Kind)> Pieces(SourceSyntax syntax, int lineNumber, string line) =>
        [.. syntax.Tokens(lineNumber, line, 0, line.Length).Select(Piece)];

    private static (string Text, string Kind) Piece(CodeToken token) => (token.Text, token.Kind.ToString());
}
