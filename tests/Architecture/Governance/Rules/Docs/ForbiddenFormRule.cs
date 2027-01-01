using System.Text.RegularExpressions;
using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Governance.Docs;

namespace RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs;

/// <summary>
/// Rule that checks forms that must not be written in the documents of the current rules (line numbers, absolute paths of this PC, dates, other spellings of words decided to be uniform).
/// Line numbers, dates and words are checked only outside code spans and code blocks; absolute paths are also checked inside code.
/// </summary>
/// <remarks>
/// A line number shifts every time the code is fixed, an absolute path cannot be followed on another PC, and a date (when it was decided) is history, not a current rule.
/// A document whose role is to hold dates, such as the source of measurements, is passed by the caller as a document where only dates are not checked.
/// Words are checked only in Japanese documents (English documents are written with other words). The caller passes the locations to check.
/// </remarks>
public static partial class ForbiddenFormRule
{
    public static RuleResult Scan(DocumentTree tree, IReadOnlyList<DocumentEntry> documents, IReadOnlyCollection<string> datesAllowed,
        IReadOnlyCollection<string> wordingChecked, IReadOnlyList<DocumentException> exceptions, RuleIdentity identity)
    {
        ScanGuard.EnsureNotEmpty(documents.Count(document => document.Kind == DocumentKind.Current), $"Documents to check for {identity.Id}");
        return RuleResults.From(identity, DocumentExceptions.Apply(Find(tree, documents, datesAllowed, wordingChecked), exceptions));
    }

    /// <summary>Returns all the forms that must not be written in the documents of the current rules (public for self-tests).</summary>
    /// <param name="wordingChecked">Documents whose words are checked. Path of a folder (ends with <c>/</c>) or a file.</param>
    public static IReadOnlyList<DocumentViolation> Find(DocumentTree tree, IReadOnlyList<DocumentEntry> documents, IReadOnlyCollection<string> datesAllowed,
        IReadOnlyCollection<string> wordingChecked)
    {
        var violations = new List<DocumentViolation>();
        foreach (var document in documents.Where(document => document.Kind == DocumentKind.Current))
        {
            var text = tree.Read(document.Path);
            var withoutTargets = MarkdownText.MaskCodeAndLinks(text, linkText: false);
            Collect(violations, document.Path, withoutTargets, LineNumber(), "A line number shifts when the code is fixed. Point with the name of a symbol or a section of a document");
            // An absolute path cannot be followed even when written inside code, so the inside of code and links is also checked
            Collect(violations, document.Path, text, AbsolutePath(),"An absolute path of this PC cannot be followed on another PC. Write it relative to the repository root, or move steps for this PC only to AGENTS.local.md (outside git)");
            if (!datesAllowed.Contains(document.Path))
                Collect(violations, document.Path, MarkdownText.MaskCodeAndLinks(text, linkText: true), Date(),
                    "Do not write a date (when it was decided) in the current rules. git holds the history. Write the current form and the reason");
            if (wordingChecked.Any(place => place.EndsWith('/') ? document.Path.StartsWith(place, StringComparison.Ordinal) : document.Path == place))
            {
                Collect(violations, document.Path, withoutTargets, Abbreviation(),
                    "Write the product name as RealtimeDebugger (and the running program as「デバッガ」). Write RTD inside a name (such as an environment variable or a diagnostic ID) as code");
                Collect(violations, document.Path, withoutTargets, OtherSpelling(),
                    "Use the words of the glossary and the text of the headings on the screen (RealtimeDebugger, デバッガ, debuggee, statement, Timeline, Observation Sets, Values, Methods)");
            }
        }

        return violations;
    }

    private static void Collect(List<DocumentViolation> violations, string document, string text, Regex pattern, string reason)
    {
        foreach (Match match in pattern.Matches(text))
            violations.Add(new DocumentViolation(document, MarkdownText.LineAt(text, match.Index), match.Value, $"\"{match.Value}\": {reason}"));
    }

    /// <summary>Form of <c>Foo.cs:12</c>. The extension is letters only (does not pick up <c>127.0.0.1:5000</c>).</summary>
    [GeneratedRegex(@"(?<![\w.\-])[\w\-]+(?:\.[\w\-]+)*\.[A-Za-z]{1,10}:\d+")]
    private static partial Regex LineNumber();

    /// <summary><c>D:\</c>, <c>D:/</c>, <c>/mnt/d/</c>, <c>/home/</c>. <c>http://</c> of a URL has a letter before it, so it does not match.</summary>
    /// <remarks>Matches up to the end of the path (whitespace, brackets, punctuation) so that each can be allowed one by one in the exception table.</remarks>
    [GeneratedRegex(@"(?:(?<![\w/])[A-Za-z]:[\\/]|(?<![\w.])/mnt/[a-z]/|(?<![\w.])/home/)[^\s`)」（）、。,]*")]
    private static partial Regex AbsolutePath();

    /// <summary>Abbreviation of the product name. Does not match part of a name (<c>RTD_TOKEN_DIR</c>, <c>RTD1801</c>, <c>[RTD]</c>, <c>RTD/Build</c>).</summary>
    [GeneratedRegex(@"(?<![A-Za-z0-9_\[./\-])RTD(?![A-Za-z0-9_\]\-/])")]
    private static partial Regex Abbreviation();

    /// <summary>Other spellings of the words of the glossary and of the text of pane headings.</summary>
    [GeneratedRegex("リアルタイムデバッガ|デバッガー|デバッギー|ステートメント|タイムライン|観測セットの一覧|値ペイン|メソッド一覧")]
    private static partial Regex OtherSpelling();

    /// <summary>Date (form of <c>2026-01-31</c>).</summary>
    [GeneratedRegex(@"(?<![0-9])20\d\d-\d\d-\d\d(?![0-9])")]
    private static partial Regex Date();
}
