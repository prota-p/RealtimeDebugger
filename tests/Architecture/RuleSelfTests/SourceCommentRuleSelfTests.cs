using RealtimeDebugger.Tests.Architecture.Governance.Comments;

namespace RealtimeDebugger.Tests.Architecture.RuleSelfTests;

/// <summary>Self-tests of extracting comments from code invisible to the Analyzer (<c>.razor</c>, <c>.css</c>, <c>.js</c>) and from <c>.cs</c>.</summary>
public class SourceCommentRuleSelfTests
{
    private const string Razor = """
        @* Outer frame of the pane (outside) *@
        <a href="https://example.com/path">the words of the link are in the sentence</a>
        <!-- added later -->
        @code {
            // measured value
            private string text = "// is a string";
            /* note */
        }
        """;

    private const string Style = """
        /* default color */
        .pane { color: var(--fg); } // not a CSS comment
        """;

    private const string Script = """
        // workaround
        const url = "https://example.com/x"; /* note */
        """;

    [Fact]
    public void Extract_ShouldTakeEachKindOfComment_ButNotUrlsOrStrings()
    {
        Assert.Equal(
            ["@* Outer frame of the pane (outside) *@", "<!-- added later -->", "// measured value", "/* note */"],
            SourceComments.Extract("src/UI/Pane.razor", Razor).Select(comment => comment.Text));
        Assert.Equal(["/* default color */"], SourceComments.Extract("src/UI/Pane.razor.css", Style).Select(comment => comment.Text));
        Assert.Equal(["// workaround", "/* note */"], SourceComments.Extract("src/UI/Pane.razor.js", Script).Select(comment => comment.Text));
        Assert.Equal(["// workaround", "/* note */"], SourceComments.Extract("src/UI/Pane.cs", Script).Select(comment => comment.Text));
    }
}
