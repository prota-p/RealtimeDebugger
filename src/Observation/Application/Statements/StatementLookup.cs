using RealtimeDebugger.Observation.Public.FocusLinks;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Observation.Application.Statements;

/// <summary>Range of lines (1-based, both ends inclusive). A single line has From == To.</summary>
internal readonly record struct LineRange(int From, int To);

/// <summary>Looks up the Instrumentation Map by "file and lines" or "method name". The matching rules that let AI place observations without reading the Map itself.</summary>
internal static class StatementLookup
{
    /// <summary>Returns the statementIds that match the conditions in ascending order. The caller requires at least one of <paramref name="file"/> and <paramref name="method"/>.</summary>
    /// <param name="file">The tail of a relative path in the project, or an absolute path. Treats `/` and `\` as the same, and is case-insensitive.</param>
    /// <param name="lines">Range of lines (1-based, both ends inclusive). Narrows to statements that overlap the range by at least one line. Does not substitute a nearby statement for a line without one.</param>
    /// <param name="method">Partial match on the method name in the Map (case-sensitive).</param>
    public static IReadOnlyList<int> Find(ProjectInstrumentationMap map, string? file, LineRange? lines, string? method)
    {
        var fileMatches = new bool[map.FileMappings.Count];
        for (var fileId = 0; fileId < fileMatches.Length; fileId++)
        {
            fileMatches[fileId] = file == null || FileMatches(map.FileMappings[fileId].FileRelativePath, file);
        }

        var result = new List<int>();
        for (var statementId = 0; statementId < map.StatementMappings.Count; statementId++)
        {
            var statement = map.StatementMappings[statementId];
            if (!fileMatches[statement.FileId])
            {
                continue;
            }

            if (lines is { } range && (range.To < statement.Span.StartLine || range.From > statement.Span.EndLine))
            {
                continue;
            }

            if (method != null && !MethodNameOf(map, statement).Contains(method, StringComparison.Ordinal))
            {
                continue;
            }

            result.Add(statementId);
        }

        return result;
    }

    /// <summary>Reads `42` (one line) or `40-45` (a range, both ends inclusive). 1-based; cannot be read if the end is before the start.</summary>
    public static bool TryParseLines(string text, out LineRange lines)
    {
        lines = default;
        var separator = text.IndexOf('-');
        var fromText = separator < 0 ? text : text[..separator];
        var toText = separator < 0 ? text : text[(separator + 1)..];
        if (!int.TryParse(fromText, out var from) || !int.TryParse(toText, out var to) || from < 1 || to < from)
        {
            return false;
        }

        lines = new LineRange(from, to);
        return true;
    }

    /// <summary>Name of the method the statement belongs to. Empty for a statement that belongs to no method (top-level statements, initializers; methodId in the Map is -1).</summary>
    public static string MethodNameOf(ProjectInstrumentationMap map, StatementMapping statement)
        => statement.MethodId < 0 ? string.Empty : map.FileMappings[statement.FileId].MethodMappings[statement.MethodId].MethodName;

    /// <summary>
    /// URL that opens the statement in the UI (live Focus: run, build, project, relative path of the file, method, statement; recording and tick are not included).
    /// For a statement that belongs to no method, method is omitted; for a project without a key, project is omitted. null if <paramref name="uiUrl"/> is null (there is no UI).
    /// </summary>
    public static string? FocusLinkOf(string? uiUrl, Guid runId, Guid buildId, ProjectInstrumentationMap map, int statementId)
    {
        if (uiUrl == null)
        {
            return null;
        }

        var statement = map.StatementMappings[statementId];
        var link = new FocusLink(null, runId, buildId, statement.MethodId < 0 ? null : statement.MethodId, statementId, null)
        {
            ProjectStableKey = map.ProjectStableKey is { Length: > 0 } key ? key : null,
            FileRelativePath = NormalizePath(map.FileMappings[statement.FileId].FileRelativePath),
        };
        return link.ApplyTo(uiUrl);
    }

    /// <summary>Normalizes a relative path of the Map to the `/` separator used in responses (the Map keeps the separator of the OS that wrote it).</summary>
    public static string NormalizePath(string path) => path.Replace('\\', '/');

    /// <summary>
    /// Whether the tail of the relative path matches the request (`Checkout.cs`, `Services/Checkout.cs`), or the tail of the request (an absolute path) matches the relative path.
    /// Matching is done at path separator boundaries (`Checkout.cs` does not match `MyCheckout.cs`).
    /// </summary>
    internal static bool FileMatches(string fileRelativePath, string requested)
    {
        var relative = NormalizePath(fileRelativePath).TrimStart('/');
        var query = NormalizePath(requested.Trim()).TrimStart('.', '/');
        if (relative.Length == 0 || query.Length == 0)
        {
            return false;
        }

        return string.Equals(relative, query, StringComparison.OrdinalIgnoreCase)
               || EndsWithSegment(relative, query)
               || EndsWithSegment(query, relative);
    }

    private static bool EndsWithSegment(string path, string suffix)
        => path.Length > suffix.Length
           && path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
           && path[path.Length - suffix.Length - 1] == '/';
}
