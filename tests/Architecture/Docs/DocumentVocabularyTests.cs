using System.Text.Json;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs;
using RealtimeDebugger.Tests.Architecture.Policies;
using static RealtimeDebugger.Tests.Architecture.Governance.Core.SourceScan;
using static RealtimeDebugger.Tests.Architecture.Support.ArchitectureTestHelpers;

namespace RealtimeDebugger.Tests.Architecture.Docs;

/// <summary>
/// Words of reasons and kinds shown on the screen are written in the documents of the screen (if a value is added to an enum and not written in the document, the meaning of the word on the screen is unknown).
/// </summary>
/// <remarks>
/// The meaning of the vocabulary of the Control API and files is in the docs of the External Shape types (RTD1903 checks for missing ones). This checks only the promises of the documents of the screen.
/// Which enum is confirmed in which document is kept in one place, <see cref="Vocabularies"/> below. It is not tied to a position in the document.
/// </remarks>
public class DocumentVocabularyTests
{
    /// <summary>Display semantics of the screen (explanation that the bell = someone's request was rejected, and the vocabulary of data-*).</summary>
    private const string UiDesign = "docs/ja/reference/ui/problems.md";

    /// <summary>Enums, and the documents where all their values (camelCase) must be written.</summary>
    private static readonly (Type Enum, string[] Documents, string[] Excluded)[] Vocabularies =
    [
        // A Notice is a bell only for when "someone's request was rejected". When a kind is added, it is also written in the document of the screen (the kinds of notice bars and the explanation of the bell).
        (typeof(NoticeKind), [UiDesign], []),
        // The reason the table of contents cannot be read is shown only on the screen. Being written is a different mark (data-recording-writing), so it is excluded from the vocabulary.
        (typeof(UnreadableRecordingReason), [UiDesign], [nameof(UnreadableRecordingReason.Writing)]),
    ];

    [Fact]
    public void ReasonVocabulary_ShouldBeDocumented()
    {
        var required = Vocabularies
            .SelectMany(vocabulary => Enum.GetNames(vocabulary.Enum)
                .Where(name => !vocabulary.Excluded.Contains(name))
                .SelectMany(name => vocabulary.Documents.Select(document => (Term: JsonNamingPolicy.CamelCase.ConvertName(name), Document: document))))
            .ToList();

        AssertSatisfied(DocumentVocabularyRule.Scan(FindRepositoryRoot(), required, ArchitecturePolicies.Docs.ReasonVocabularyDocumented));
    }
}
