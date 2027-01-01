using System.Text.RegularExpressions;
using RealtimeDebugger.Tests.Architecture.Analyzers;
using RealtimeDebugger.Tests.Architecture.Analyzers.Comments;
using RealtimeDebugger.Tests.Architecture.Docs;
using RealtimeDebugger.Tests.Architecture.Governance.Comments;
using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Governance.Rules.Code;
using RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs;
using RealtimeDebugger.Tests.Architecture.Policies;
using static RealtimeDebugger.Tests.Architecture.Support.ArchitectureTestHelpers;

namespace RealtimeDebugger.Tests.Architecture.Comments;

/// <summary>Volume of comments (length of a single one for .razor, .css and .js; ratio of modules and tests; duplication with documents; how type names are written). The scope is the product and the tests.</summary>
public partial class CommentVolumeTests
{
    private static readonly string[] Roots = ["src/", "tests/"];

    private const string Today = "Current value. Lower it when the ratio decreases";

    /// <summary>Current values of the comment ratio of modules and tests (%). Only ever decrease.</summary>
    private static readonly CommentRatioAllowance[] Ratios =
    [
        new("Governance", 40.6, Today), new("Hosts", 43.8, Today), new("Instrumentation", 33.7, Today), new("Observation", 36.7, Today), new("Protocol", 41.7, Today),
        new("Transformation", 27.2, Today), new("UI", 46.8, Today), new("UnityCodeGen", 30.6, Today), new("WindowsScreenCapture", 12.8, Today), new("tests", 19.8, Today),
    ];

    /// <summary>Limit of the ratio for a new module (%). For a group that has a current value, that value is the limit. Matched to the current maximum (a little under 48%).</summary>
    private const double CeilingPercent = 48.0;

    /// <summary>The authority for the rule on the length of a single one is the Analyzer diagnostic (RTD1702). This checks code invisible to the Analyzer with the same limit.</summary>
    private static readonly RuleIdentity ShortCommentsInMarkup = new(
        GovernanceRules.ArchId(GovernanceRules.Comments.ShortComments),
        GovernanceRules.Comments.ShortComments.Title + " (.razor, .css and .js. For .cs, the Analyzer diagnostic RTD1702)",
        GovernanceRules.Comments.ShortComments.Description.ToString());

    [Fact]
    public void RazorStyleAndScriptComments_ShouldBeShort()
    {
        AssertSatisfied(CommentVolumeRule.Result(ShortCommentsInMarkup,
            CommentVolumeRule.FindLongBlocks(Files(), CommentLengthAnalyzer.MaxLineCommentLines)));
    }

    [Fact]
    public void CommentRatios_ShouldNotGrow()
    {
        var ratios = CommentVolumeRule.Ratios(Files(), GroupOf);
        ScanGuard.EnsureNotEmpty(ratios.Count, "Groups of the comment ratio");
        AssertSatisfied(CommentVolumeRule.Result(ArchitecturePolicies.Comments.VolumeBounded,
            CommentVolumeRule.FindRatioChanges(ratios, Ratios, CeilingPercent)));
    }

    [Fact]
    public void Comments_ShouldNotCopyDocumentSentences()
    {
        var repository = DocumentPolicy.Repository;
        AssertSatisfied(CommentVolumeRule.Result(ArchitecturePolicies.Comments.NotCopiedFromDocuments,
            CommentVolumeRule.FindDocumentDuplicates(Files(), repository.Tree, repository.Documents)));
    }

    [Fact]
    public void XmlDoc_ShouldNameTypesByCref()
    {
        var repository = DocumentPolicy.Repository;
        var sources = Sources().Where(path => path.StartsWith("src/", StringComparison.Ordinal) && path.EndsWith(".cs", StringComparison.Ordinal))
            .Select(path => (path, repository.Tree.Read(path)))
            .ToList();
        var typeNames = sources.SelectMany(source => TypeDeclaration().Matches(source.Item2).Select(match => match.Groups[1].Value))
            .ToHashSet(StringComparer.Ordinal);
        var terms = GlossaryTerm().Matches(repository.Tree.Read("docs/ja/concepts/ubiquitous-language.md"))
            .SelectMany(match => match.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .ToHashSet(StringComparer.Ordinal);
        ScanGuard.EnsureNotEmpty(typeNames.Count, "Type names in src");

        AssertSatisfied(CommentVolumeRule.Result(ArchitecturePolicies.Comments.TypeNamesByCref,
            CommentVolumeRule.FindPlainTypeNames(sources, typeNames, terms)));
    }

    /// <summary>Files whose comments quote the Japanese that the code itself checks (the documents are Japanese). The word is the reason.</summary>
    private static readonly (string Path, string Reason)[] JapaneseInComments =
    [
        ("tests/Architecture/Governance/Rules/Docs/BacklogRule.cs", "Names the state words of the backlog list, which is Japanese"),
        ("tests/Architecture/Governance/Rules/Docs/CodeNameRule.cs", "Shows a path with a Japanese part, which the rule replaces"),
        ("tests/Architecture/Governance/Rules/Docs/UnimplementedMarkRule.cs", "Names the mark the rule looks for in the documents"),
        ("tests/Architecture/RuleSelfTests/DocsRuleSelfTests.cs", "Comments inside the sample source given to the rule, which refers to Japanese headings"),
    ];

    /// <summary>Extensions read as a whole in the product and the tools (comments and the text they output).</summary>
    private static readonly string[] WholeTextExtensions = [".cs", ".razor", ".css", ".js", ".html", ".proto", ".props", ".targets", ".csproj"];

    [Fact]
    public void CommentsAndOutputText_ShouldBeEnglish()
    {
        var repository = DocumentPolicy.Repository;
        var findings = new List<RuleFinding>();

        // The product and the tools: the whole text, because what they output is read by people who do not read Japanese.
        var whole = repository.Files
            .Where(file => file.StartsWith("src/", StringComparison.Ordinal) || file.StartsWith("dev/", StringComparison.Ordinal))
            .Where(file => WholeTextExtensions.Any(extension => file.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
            .Where(file => !file.EndsWith(".g.cs", StringComparison.Ordinal) && !file.Contains("/wwwroot/lib/", StringComparison.Ordinal))
            .ToList();
        ScanGuard.EnsureNotEmpty(whole.Count, "Product and tool sources");
        foreach (var path in whole)
            findings.AddRange(CommentVolumeRule.FindJapanese(path, repository.Tree.Read(path).Split('\n').Select((row, index) => (row, index + 1))));

        // Tests: comments only. Japanese in a string literal is test data (input and expected values).
        foreach (var file in Files().Where(file => file.Path.StartsWith("tests/", StringComparison.Ordinal))
                     .Where(file => JapaneseInComments.All(entry => entry.Path != file.Path)))
        {
            findings.AddRange(CommentVolumeRule.FindJapanese(file.Path, file.Comments.Select(comment => (comment.Text, comment.Line))));
        }

        var unused = JapaneseInComments.Where(entry => !Files().Any(file => file.Path == entry.Path
            && CommentVolumeRule.FindJapanese(file.Path, file.Comments.Select(comment => (comment.Text, comment.Line))).Count > 0));
        findings.AddRange(unused.Select(entry => new RuleFinding(entry.Path, "The exception no longer matches anything. Remove it from the table")));

        AssertSatisfied(CommentVolumeRule.Result(ArchitecturePolicies.Comments.English, findings));
    }

    [Fact]
    public void Japanese_ShouldBeFoundOutsideQuotedHeadings()
    {
        var findings = CommentVolumeRule.FindJapanese("a.cs",
        [
            ("// see the document「観測の意味」 for the rule", 1),
            ("// 値を写す", 2),
            ("// the heading is 「値」 and 値 is copied", 3),
        ]);

        Assert.Equal(["a.cs:2", "a.cs:3"], findings.Select(finding => finding.Location));
    }

    private static IReadOnlyList<string> Sources() =>
        [.. DocumentPolicy.Repository.Files
            .Where(file => Roots.Any(root => file.StartsWith(root, StringComparison.Ordinal)))
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal)
                || SourceComments.Extensions.Any(extension => file.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
            .Where(file => !file.EndsWith(".g.cs", StringComparison.Ordinal) && !file.Contains("/wwwroot/lib/", StringComparison.Ordinal))];

    private static IReadOnlyList<CommentVolumeRule.FileComments> Files()
    {
        var tree = DocumentPolicy.Repository.Tree;
        return [.. Sources().Select(path => CommentVolumeRule.Read(path, tree.Read(path)))];
    }

    /// <summary>Groups whose ratio is checked: <c>src/&lt;module&gt;</c> (hosts are put together into one), and all the tests.</summary>
    private static string? GroupOf(string path)
    {
        if (path.StartsWith("tests/", StringComparison.Ordinal))
            return "tests";
        var parts = path.Split('/');
        return parts.Length > 2 ? parts[1] : null;
    }

    [GeneratedRegex(@"(?:class|record|struct|interface|enum)\s+([A-Z][A-Za-z0-9]+)")]
    private static partial Regex TypeDeclaration();

    /// <summary>Canonical written as code in the glossary (<c>`TraceHit`</c>, <c>`Access Token`</c>). Each word is allowed as a term.</summary>
    [GeneratedRegex(@"`([A-Z][A-Za-z0-9 ]+)`")]
    private static partial Regex GlossaryTerm();
}
