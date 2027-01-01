using System.Text.RegularExpressions;
using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Governance.Docs;

namespace RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs;

/// <summary>
/// Rule that matches the IDs of promises of the external specification (<c>Spec.…</c>) and the marks of the tests that protect them (<c>[Trait("Spec", "Spec.…")]</c>) against each other in both directions.
/// </summary>
/// <remarks>
/// A promise is something that misleads the judgment of users when broken, and that is easy to break by fixing the test side. Its ID is written at the end of the document line, and the test that protects it gets a mark with the same ID.
/// Both an ID without a test and a test ID that is not in the documents are red (when a test turns red, a grep for the ID gets to the sentence of the promise).
/// </remarks>
public static partial class SpecPromiseRule
{
    public static RuleResult Scan(DocumentTree tree, IReadOnlyList<DocumentEntry> documents, IReadOnlyList<string> testSources,
        RuleIdentity identity)
    {
        ScanGuard.EnsureNotEmpty(testSources.Count, $"Test sources for {identity.Id}");
        return RuleResults.From(identity, Find(tree, documents, testSources));
    }

    public static IReadOnlyList<RuleFinding> Find(DocumentTree tree, IReadOnlyList<DocumentEntry> documents, IReadOnlyList<string> testSources)
    {
        var promises = documents
            .Where(document => document.Kind == DocumentKind.Current)
            .SelectMany(document => Promise().Matches(tree.Read(document.Path)).Select(match => (Id: match.Groups[1].Value, document.Path)))
            .ToList();
        var traits = testSources
            .SelectMany(source => Trait().Matches(tree.Read(source)).Select(match => (Id: match.Groups[1].Value, Path: source)))
            .ToList();

        var promised = promises.Select(promise => promise.Id).ToHashSet(StringComparer.Ordinal);
        var tested = traits.Select(trait => trait.Id).ToHashSet(StringComparer.Ordinal);
        return
        [
            .. promises
                .Where(promise => !tested.Contains(promise.Id))
                .DistinctBy(promise => promise.Id)
                .Select(promise => new RuleFinding(promise.Path, $"No test protects the promise {promise.Id} (put [Trait(\"Spec\", \"{promise.Id}\")] on one)")),
            .. traits
                .Where(trait => !promised.Contains(trait.Id))
                .Select(trait => new RuleFinding(trait.Path, $"The promise of the test mark {trait.Id} is not in any document")),
        ];
    }

    /// <summary>ID of a promise written as code in a document (<c>`Spec.Area.Name`</c>).</summary>
    [GeneratedRegex(@"`(Spec\.[A-Z][A-Za-z]*\.[A-Z][A-Za-z]*)`")]
    private static partial Regex Promise();

    [GeneratedRegex(@"\[Trait\(""Spec"",\s*""([^""]+)""\)\]")]
    private static partial Regex Trait();
}
