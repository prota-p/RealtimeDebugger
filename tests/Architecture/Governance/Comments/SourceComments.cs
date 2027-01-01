using System.Text.RegularExpressions;

namespace RealtimeDebugger.Tests.Architecture.Governance.Comments;

/// <summary>One comment (its content, and its start position in the file).</summary>
public sealed record SourceComment(string Text, int Index);

/// <summary>
/// Extracts the comments of code as text. Used by the checks on the volume of comments in code the Analyzer cannot see (<c>.razor</c>, <c>.css</c>, <c>.js</c>).
/// Can also extract from <c>.cs</c> (used by checks kept outside the repository to look at the text of comments).
/// </summary>
/// <remarks>
/// Does not parse the syntax. For <c>.razor</c>: <c>@* *@</c>, <c>&lt;!-- --&gt;</c>, and <c>//</c> and <c>/* */</c> inside <c>@code</c>;
/// for <c>.css</c>: <c>/* */</c>; for <c>.js</c> and <c>.cs</c>: <c>//</c> and <c>/* */</c>. <c>https://</c> of a URL comes after <c>:</c>, so it is not treated as a comment.
/// One regular expression takes them from the left, so a comment inside a comment (<c>@* // *@</c>) is not counted twice.
/// </remarks>
public static partial class SourceComments
{
    /// <summary>Extensions of code the Analyzer cannot see.</summary>
    public static readonly string[] Extensions = [".razor", ".css", ".js"];

    public static IReadOnlyList<SourceComment> Extract(string path, string text)
    {
        var pattern = path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase) ? RazorComment()
            : path.EndsWith(".css", StringComparison.OrdinalIgnoreCase) ? CssComment()
            : path.EndsWith(".js", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? ScriptComment()
            : throw new ArgumentException($"Comments cannot be extracted from a file with this extension: {path}", nameof(path));
        return [.. pattern.Matches(text).Select(match => new SourceComment(match.Value, match.Index))];
    }

    [GeneratedRegex(@"@\*.*?\*@|<!--.*?-->|/\*.*?\*/|(?<![:\w""'/\\])//[^\r\n]*", RegexOptions.Singleline)]
    private static partial Regex RazorComment();

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex CssComment();

    [GeneratedRegex(@"/\*.*?\*/|(?<![:\w""'/\\])//[^\r\n]*", RegexOptions.Singleline)]
    private static partial Regex ScriptComment();
}
