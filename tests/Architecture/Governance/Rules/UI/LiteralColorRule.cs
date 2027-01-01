using AngleSharp.Css.Dom;
using AngleSharp.Css.Parser;
using AngleSharp.Css.Values;
using RealtimeDebugger.Tests.Architecture.Governance.Core;

namespace RealtimeDebugger.Tests.Architecture.Governance.Rules.UI;

/// <summary>
/// Rule that checks that no raw color value (a color that does not go through a theme token) is written in CSS.
/// </summary>
/// <remarks>
/// <para>
/// Judges <b>after parsing the CSS</b>, not by string matching. The parser returns values as types, so
/// <c>var(--fg)</c> (correct use) and <c>#ff0000</c> / <c>rgba(...)</c> / <c>red</c> (violations) can be reliably told apart.
/// A regular expression would miss named colors such as <c>color: red</c>, and conversely would falsely detect <c>url(#gradient)</c> and colors
/// in comments.
/// </para>
/// <para>
/// The position is shown as "selector + property name", not a line number (because CSSOM does not hold positions in the source text).
/// As a clue for searching, this is more direct, and it does not go stale when lines shift.
/// </para>
/// </remarks>
public static class LiteralColorRule
{
    /// <summary>Standard property that only the value is put into, to judge whether it can be interpreted as a color.</summary>
    /// <remarks>`color` is not used, because `color: currentColor` is a self-reference and is not interpreted as a color.</remarks>
    private const string ColorProbeProperty = "background-color";

    /// <param name="allowedKeywords">
    /// Values allowed because they carry no theme color (such as `transparent` / `currentColor`). What is allowed is policy, so the caller passes it.
    /// </param>
    public static RuleResult Scan(
        string repositoryRoot,
        IEnumerable<string> styleSheetFiles,
        IReadOnlyCollection<string> allowedKeywords,
        RuleIdentity identity)
    {
        var parser = new CssParser();
        var files = styleSheetFiles.OrderBy(path => path, StringComparer.Ordinal).ToList();

        ScanGuard.EnsureNotEmpty(files.Count, $"Style sheets to check for {identity.Id}");

        var findings = files
            .SelectMany(path => Find(
                parser, File.ReadAllText(path), Path.GetRelativePath(repositoryRoot, path), allowedKeywords))
            .ToList();

        return RuleResults.From(identity, findings);
    }

    /// <summary>Returns the violations of one style sheet (public for self-tests of allowed and forbidden examples).</summary>
    public static IReadOnlyList<RuleFinding> Find(
        CssParser parser,
        string css,
        string location,
        IReadOnlyCollection<string> allowedKeywords)
    {
        var sheet = parser.ParseStyleSheet(css);

        // Allowed keywords are also passed through the parser before comparing. `transparent` is normalized to `rgba(0, 0, 0, 0)`,
        // so matching by the spelling in the source text would miss other notations of the same meaning.
        var allowed = allowedKeywords
            .Select(keyword => NormalizedColor(parser, keyword))
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return
        [
            .. EnumerateStyleRules(sheet.Rules)
                .SelectMany(rule => rule.Style
                    .Where(property => IsLiteralColor(parser, property) && !allowed.Contains(property.Value))
                    .Select(property => new RuleFinding(
                        $"{location.Replace('\\', '/')} {rule.SelectorText} {{ {property.Name} }}",
                        $"Literal color value: {property.Value}")))
        ];
    }

    /// <summary>Also looks inside grouping rules such as `@media` (collects nested style rules flat).</summary>
    private static IEnumerable<ICssStyleRule> EnumerateStyleRules(ICssRuleList rules)
    {
        foreach (var rule in rules)
        {
            if (rule is ICssStyleRule styleRule)
            {
                yield return styleRule;
            }

            if (rule is ICssGroupingRule groupingRule)
            {
                foreach (var nested in EnumerateStyleRules(groupingRule.Rules))
                {
                    yield return nested;
                }
            }
        }
    }

    private static bool IsLiteralColor(CssParser parser, ICssProperty property)
    {
        // The parser has already interpreted a standard property as a color.
        if (property.RawValue is CssColorValue)
        {
            return true;
        }

        // The value of a custom property (`--x: #ff0000`) is returned as an uninterpreted token sequence, so it cannot be judged by type.
        // Only the value is put into a standard property and interpreted, and judged by whether it becomes a color (no string matching here either).
        return property.Name.StartsWith("--", StringComparison.Ordinal)
            && NormalizedColor(parser, property.Value) is not null;
    }

    /// <summary>Puts only the value into a standard property to have it interpreted, and returns the normalized CSS notation if it could be read as a color.</summary>
    private static string? NormalizedColor(CssParser parser, string value)
    {
        // For a value that cannot be interpreted, the declaration itself is not returned (such as when `4px` is put in as a color).
        var declaration = parser.ParseDeclaration($"{ColorProbeProperty}:{value}");
        if (declaration is null)
        {
            return null;
        }

        var probe = declaration.OfType<ICssProperty>().FirstOrDefault();

        return probe?.RawValue is CssColorValue ? probe.Value : null;
    }
}
