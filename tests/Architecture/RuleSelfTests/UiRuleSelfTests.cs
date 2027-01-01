using AngleSharp.Css.Parser;
using RealtimeDebugger.Tests.Architecture.Governance.Rules.Code;
using RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs;
using RealtimeDebugger.Tests.Architecture.Governance.Rules.UI;

namespace RealtimeDebugger.Tests.Architecture.RuleSelfTests;

/// <summary>Self-tests of the detection mechanism of the UI rules itself (fixes, with allowed and forbidden examples, that the judgment has neither vacuous passes nor false detections).</summary>
public class UiRuleSelfTests
{
    private static readonly string[] AllowedKeywords = ["transparent", "currentColor"];

    /// <summary>
    /// The reason parsing was chosen over a regular expression appears here as it is.
    /// `red` cannot be picked up with `#rrggbb|rgb\(`, while `url(#gradient)` and colors in comments would be picked up.
    /// </summary>
    [Fact]
    public void LiteralColorRule_ShouldDistinguish_TokenReferenceFromLiteralColor()
    {
        const string Allowed = """
            /* #ff0000 in a comment is not a violation */
            .a { color: var(--fg); border: 1px solid var(--border); }
            .b { background: transparent; }
            .c { stroke: currentColor; }
            .d { background-image: url(#gradient); }
            .e { padding: 4px; }
            """;

        const string Banned = """
            .a { color: #ff0000; }
            .b { color: red; }
            .c { background-color: rgba(0, 0, 0, 0.5); }
            .d { --local-color: #00ff00; }
            @media (min-width: 600px) { .e { color: #0000ff; } }
            """;

        Assert.Empty(Find(Allowed));
        Assert.Equal(5, Find(Banned).Count);
    }

    /// <summary>Picks up only static methods with a previous parameter (not arguments of calls or local variables). A Projection without a test, and a test without a target, are violations.</summary>
    [Fact]
    public void CachedProjectionRule_ShouldFindMethodsTakingPrevious_AndRequireATestForEach()
    {
        const string Projection = """
            internal static class RowsProjection
            {
                public static RowIndex BuildIndex(
                    IReadOnlyList<Source> sources,
                    RowIndex? previous = null,
                    bool flag = false)
                {
                    var previous = Other(sources, previous);
                    return Merge(sources, previous);
                }

                public static Row RowAt(RowIndex index, int row) => index.Rows[row];

                internal static RowIndex Slide(RowIndex? previous) => previous ?? RowIndex.Empty;
            }
            """;
        const string Test = """
            [Fact]
            [Trait("Cache", "RowsProjection.BuildIndex")]
            public void BuildIndex_ShouldMatch() { }

            [Fact]
            [Trait("Cache", "GoneProjection.BuildIndex")]
            public void Gone_ShouldMatch() { }
            """;

        Assert.Equal(["RowsProjection.BuildIndex", "RowsProjection.Slide"], CachedProjectionRule.CachedMethods(Projection));
        Assert.Equal(["RowsProjection.BuildIndex", "GoneProjection.BuildIndex"], CachedProjectionRule.ClaimedMethods(Test));

        var findings = CachedProjectionRule.Find(
            [.. CachedProjectionRule.CachedMethods(Projection).Select(method => (method, "Rows.cs"))],
            [.. CachedProjectionRule.ClaimedMethods(Test).Select(method => (method, "RowsTests.cs"))]);
        Assert.Equal(["Rows.cs", "RowsTests.cs"], findings.Select(finding => finding.Location));
    }

    /// <summary>
    /// Whether a pane shown on the screen passes DispatchExceptionAsync for each RenderScheduler (if there are several, each is checked one by one).
    /// Whether an invisible pane wraps with FocusPolicyGuard.Run and does not use DispatchExceptionAsync.
    /// </summary>
    [Fact]
    public void PaneFailureWiringRule_ShouldCheckEverySchedulerAndPolicy()
    {
        const string WiredPane = """
            _render = new RenderScheduler(InvokeAsync, Render, Log, DispatchExceptionAsync);
            _other = new RenderScheduler(
                InvokeAsync,
                Render,
                Log,
                DispatchExceptionAsync);
            """;
        const string HalfWiredPane = """
            _render = new RenderScheduler(InvokeAsync, Render, Log, DispatchExceptionAsync);
            _other = new RenderScheduler(InvokeAsync, Render, Log);
            """;
        const string GuardedPolicy = "_evaluate = new RenderScheduler(InvokeAsync, () => FocusPolicyGuard.Run(Focus, FocusPolicyKind.Seek, Log, Apply), Log);";
        const string UnguardedPolicy = "_evaluate = new RenderScheduler(InvokeAsync, Apply, Log, DispatchExceptionAsync);";

        Assert.Empty(PaneFailureWiringRule.Find(WiredPane, "pane.razor", isPolicy: false));
        Assert.Single(PaneFailureWiringRule.Find(HalfWiredPane, "pane.razor", isPolicy: false));
        Assert.Empty(PaneFailureWiringRule.Find(GuardedPolicy, "policy.razor", isPolicy: true));
        Assert.Equal(2, PaneFailureWiringRule.Find(UnguardedPolicy, "policy.razor", isPolicy: true).Count);
        // A part without a RenderScheduler is out of scope.
        Assert.Empty(PaneFailureWiringRule.Find("<span>@Text</span>", "part.razor", isPolicy: false));
    }

    /// <summary>A raw &lt;button&gt; is allowed only in the files of the exception table, and the joined segment shape is not allowed outside the parts, without exception.</summary>
    [Fact]
    public void SharedControlRule_ShouldFindRawButtonsAndSegmentsOutsideTheParts()
    {
        const string RawButton = """<button type="button" @onclick="Go">Go</button>""";
        const string Segment = """<ToolButton Shape="ToolButtonShape.Segment">Tree</ToolButton>""";
        const string SharedParts = """<SegmentedChoice TValue="Order" Options="Orders" /><ToolButton OnClick="Go">Go</ToolButton>""";

        Assert.Single(SharedControlRule.Find(RawButton, "pane.razor", allowsRawButton: false));
        Assert.Empty(SharedControlRule.Find(RawButton, "pane.razor", allowsRawButton: true));
        Assert.Single(SharedControlRule.Find(Segment, "pane.razor", allowsRawButton: true));
        Assert.Empty(SharedControlRule.Find(SharedParts, "pane.razor", allowsRawButton: false));
    }

    /// <summary>A word may be at any position as long as it is written in the form `word`. The same spelling mixed into prose (without backquotes) does not count as written.</summary>
    [Fact]
    public void DocumentVocabularyRule_ShouldRequireTheCodeSpelling_Anywhere()
    {
        const string Document = """
            # Heading
            The reason is `tooLarge` (too large) or `empty`.
            | Word | Meaning |
            |---|---|
            | `other` | Anything else |
            invalidTick in prose is not counted.
            """;

        var findings = DocumentVocabularyRule.Find(Document, "doc.md", ["tooLarge", "empty", "other", "invalidTick", "tooLarge"]);

        Assert.Equal("`invalidTick` is not written", Assert.Single(findings).Reason);
    }

    [Fact]
    public void JudgedGroupRule_ShouldReportUnjudgedVanishedAndUnexplainedGroups()
    {
        FoundGroup[] found = [new("a.css .x・b.css .y", "skeleton"), new("a.css .x・b.css .y・c.css .z", "a member was added")];
        JudgedGroup[] judged = [new("a.css .x・b.css .y", "container"), new("d.css .w・e.css .v", "fixed"), new("a.css .x・b.css .y", " ")];

        var findings = JudgedGroupRule.Find(found, judged);

        Assert.Equal(["a.css .x・b.css .y・c.css .z", "d.css .w・e.css .v", "a.css .x・b.css .y"], findings.Select(finding => finding.Location));
        Assert.Contains("has not been judged", findings[0].Reason);
        Assert.Contains("no longer appears", findings[1].Reason);
        Assert.Contains("has no reason", findings[2].Reason);
    }

    private static IReadOnlyList<RealtimeDebugger.Tests.Architecture.Governance.Core.RuleFinding> Find(string css) =>
        LiteralColorRule.Find(new CssParser(), css, "probe.css", AllowedKeywords);
}
