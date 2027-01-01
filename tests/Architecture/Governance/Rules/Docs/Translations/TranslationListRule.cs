using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Governance.Docs;

namespace RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs.Translations;

/// <summary>Where the translations are, and how a translation names its original.</summary>
/// <param name="ListPath">Document that lists every original and every translation.</param>
/// <param name="DocumentsFolder">Folder that holds only originals, translations and the list, without the trailing <c>/</c>.</param>
/// <param name="OriginalsFolder">Folder of the originals, without the trailing <c>/</c>.</param>
/// <param name="OriginalOf">Path of the original of a translation (null if the document is not a translation).</param>
/// <param name="MarkProblem">From the text of a translation and the path of its original: what is wrong with the mark (null if nothing).</param>
public sealed record TranslationConvention(
    string ListPath, string DocumentsFolder, string OriginalsFolder, Func<string, string?> OriginalOf, Func<string, string, string?> MarkProblem);

/// <summary>Rule that checks that the list names every original and every translation, and that each translation has an original and names it.</summary>
/// <remarks>Whether a translation is older than its original is left to <c>dotnet dev.cs docs stale</c>, so that editing an original does not turn the tests red.</remarks>
public static class TranslationListRule
{
    public static RuleResult Scan(DocumentTree tree, IReadOnlyList<DocumentEntry> documents, TranslationConvention convention, RuleIdentity identity)
    {
        ScanGuard.EnsureNotEmpty(documents.Count(document => IsOriginal(document, convention)), $"Documents to check for {identity.Id}");
        return RuleResults.From(identity, Find(tree, documents, convention));
    }

    public static IReadOnlyList<RuleFinding> Find(DocumentTree tree, IReadOnlyList<DocumentEntry> documents, TranslationConvention convention)
    {
        var listed = IndexCoverageRule.LinkTargets(tree, convention.ListPath);
        var findings = new List<RuleFinding>();
        foreach (var document in documents)
        {
            var original = convention.OriginalOf(document.Path);
            if (original is null && !IsOriginal(document, convention))
            {
                if (document.Path != convention.ListPath && document.Path.StartsWith(convention.DocumentsFolder + "/", StringComparison.Ordinal))
                    findings.Add(new RuleFinding(document.Path, "It is neither among the originals nor among the translations"));
                continue;
            }

            if (original is not null && !tree.FileExists(original))
            {
                findings.Add(new RuleFinding(document.Path, $"It has no original at {original}"));
                continue;
            }

            if (!listed.Contains(document.Path))
                findings.Add(new RuleFinding(document.Path, $"It is not linked from {convention.ListPath}"));
            if (original is not null && convention.MarkProblem(tree.Read(document.Path), original) is { } problem)
                findings.Add(new RuleFinding(document.Path, problem));
        }

        return findings;
    }

    private static bool IsOriginal(DocumentEntry document, TranslationConvention convention) =>
        document.Path.StartsWith(convention.OriginalsFolder + "/", StringComparison.Ordinal);
}
