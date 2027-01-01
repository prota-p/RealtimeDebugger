using System.Text.RegularExpressions;
using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Governance.Docs;

namespace RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs;

/// <summary>
/// Rule that checks that the Japanese documents are written with the words of ordinary technical writing
/// (no coined Japanese words, no personification, no common nouns left in English). The words are the ones in writing-style.md.
/// Only the text outside code spans, code blocks and link targets is checked.
/// </summary>
/// <remarks>
/// Only words that can be told apart mechanically are checked; a word with an ordinary meaning that is common in these documents
/// is left to the writer. The caller passes the documents to check, so that documents not yet rewritten do not turn red.
/// </remarks>
public static partial class PlainWordingRule
{
    public static RuleResult Scan(DocumentTree tree, IReadOnlyList<DocumentEntry> documents, IReadOnlyCollection<string> wordingChecked,
        IReadOnlyList<DocumentException> exceptions, RuleIdentity identity)
    {
        ScanGuard.EnsureNotEmpty(Checked(documents, wordingChecked).Count(), $"Documents to check for {identity.Id}");
        return RuleResults.From(identity, DocumentExceptions.Apply(Find(tree, documents, wordingChecked), exceptions));
    }

    /// <summary>Returns all the words that must not be written (public for self-tests).</summary>
    /// <param name="wordingChecked">Documents whose words are checked. Path of a folder (ends with <c>/</c>) or a file.</param>
    public static IReadOnlyList<DocumentViolation> Find(DocumentTree tree, IReadOnlyList<DocumentEntry> documents, IReadOnlyCollection<string> wordingChecked)
    {
        var violations = new List<DocumentViolation>();
        foreach (var document in Checked(documents, wordingChecked))
        {
            var text = MarkdownText.MaskCodeAndLinks(tree.Read(document.Path), linkText: false);
            Collect(violations, document.Path, text, CoinedWord(),
                "This word is not used in ordinary technical writing, or reads in more than one way. Use the word in the table 「使わない語」 of writing-style.md");
            Collect(violations, document.Path, text, EnglishCommonNoun(),
                "Write a common technical noun in Japanese (デバッガ, デバッグ対象, プロジェクト, プロセス, スレッド, モジュール, 文). Write the English word only as code, when it is a name in the code");
        }

        return violations;
    }

    private static IEnumerable<DocumentEntry> Checked(IReadOnlyList<DocumentEntry> documents, IReadOnlyCollection<string> wordingChecked) =>
        documents.Where(document => document.Kind == DocumentKind.Current
            && wordingChecked.Any(place => place.EndsWith('/') ? document.Path.StartsWith(place, StringComparison.Ordinal) : document.Path == place));

    private static void Collect(List<DocumentViolation> violations, string document, string text, Regex pattern, string reason)
    {
        foreach (Match match in pattern.Matches(text))
            violations.Add(new DocumentViolation(document, MarkdownText.LineAt(text, match.Index), match.Value, $"\"{match.Value}\": {reason}"));
    }

    /// <summary>Coined words, personification and kanji spellings of auxiliary words. The lookarounds leave out ordinary compounds (an arrow, a time slot, a judgment).</summary>
    [GeneratedRegex("(?<=の|読み|受け|つの)口(?![頭調座])|窓(?!口)|(?<![目矢刻調押捺])印(?![刷象字加鑑])|(?<![間携世一地])帯(?!域)|置き場|写し|持ち主|守り|穴|門番|" +
                    "黙[らりるっれ]|名乗|頼[まみむめん]|(?<![判診横中遮切決独裁])断[らりるっ]|走[らりるっれ]|取りこぼ|在[るりっ]|無[いくけ]|無かっ")]
    private static partial Regex CoinedWord();

    /// <summary>Common nouns left in English. Lower case only, and not part of a name (a path, an identifier, an option).</summary>
    [GeneratedRegex(@"(?<![A-Za-z0-9_.\-/])(?:debugger|debuggee|project|process|thread|module|statement)s?(?![A-Za-z0-9_.\-/])")]
    private static partial Regex EnglishCommonNoun();
}
