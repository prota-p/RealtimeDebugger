using RealtimeDebugger.Governance;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Observation.Domain.Models.Processes;

/// <summary>Table of the anchors (<see cref="StatementAnchor"/>) per statement of one build.</summary>
/// <remarks>The source text is made from the source that arrived at registration. A statement whose source text could not be made is compared only by file and method name, and no new row can be placed on it.</remarks>
[DomainRole(DomainRole.ValueObject)]
public sealed class StatementAnchorTable
{
    private readonly ProjectInstrumentationMap _map;

    // Indexed by statementId. null for a statement whose source text could not be made.
    private readonly string?[] _texts;
    private readonly int[] _occurrences;

    private StatementAnchorTable(ProjectInstrumentationMap map, string?[] texts, int[] occurrences)
    {
        _map = map;
        _texts = texts;
        _occurrences = occurrences;
    }

    public static StatementAnchorTable WithoutSource(ProjectInstrumentationMap map)
    {
        ArgumentNullException.ThrowIfNull(map);
        return new StatementAnchorTable(map, new string?[map.StatementMappings.Count], new int[map.StatementMappings.Count]);
    }

    /// <param name="linesOfFile">fileId → the lines of that file (without line breaks). null for a file that could not be read.</param>
    public static StatementAnchorTable Build(ProjectInstrumentationMap map, Func<int, IReadOnlyList<string>?> linesOfFile)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(linesOfFile);

        var statements = map.StatementMappings;
        var texts = new string?[statements.Count];
        var occurrences = new int[statements.Count];
        var lineCache = new Dictionary<int, IReadOnlyList<string>?>();

        // Count the same source text in the same method, in number order.
        var seen = new Dictionary<(int FileId, int MethodId, string Text), int>();
        for (var statementId = 0; statementId < statements.Count; statementId++)
        {
            var statement = statements[statementId];
            if (!lineCache.TryGetValue(statement.FileId, out var lines))
            {
                lines = linesOfFile(statement.FileId);
                lineCache[statement.FileId] = lines;
            }

            var text = lines == null ? null : SliceText(lines, statement.Span);
            if (text == null)
            {
                continue;
            }

            texts[statementId] = text;
            var key = (statement.FileId, statement.MethodId, text);
            seen.TryGetValue(key, out var count);
            occurrences[statementId] = count;
            seen[key] = count + 1;
        }

        return new StatementAnchorTable(map, texts, occurrences);
    }

    /// <summary>null for a number outside the Map or a statement whose source text could not be made.</summary>
    public StatementAnchor? AnchorOf(int statementId)
    {
        if (statementId < 0 || statementId >= _texts.Length || _texts[statementId] is not { } text)
        {
            return null;
        }

        var (file, method) = PlaceOf(statementId);
        return new StatementAnchor(file, method, text, _occurrences[statementId]);
    }

    /// <summary>Reason for the mismatch. null if it matches. The caller checks that the number is inside the Map.</summary>
    public string? MismatchOf(int statementId, StatementAnchor anchor)
    {
        ArgumentNullException.ThrowIfNull(anchor);

        var (file, method) = PlaceOf(statementId);
        if (!string.Equals(file, StatementAnchor.NormalizeFile(anchor.File), StringComparison.Ordinal))
        {
            return $"the statement is in '{file}', not in '{anchor.File}'";
        }

        if (!string.Equals(method, anchor.Method, StringComparison.Ordinal))
        {
            return $"the statement is in method '{method}', not in '{anchor.Method}'";
        }

        if (_texts[statementId] is not { } text)
        {
            return null;
        }

        if (!string.Equals(text, StatementAnchor.NormalizeText(anchor.Text), StringComparison.Ordinal))
        {
            return $"the statement text is now '{text}'";
        }

        return _occurrences[statementId] == anchor.Occurrence
            ? null
            : $"the statement is occurrence {_occurrences[statementId]} of the same text in the method, not {anchor.Occurrence}";
    }

    private (string File, string Method) PlaceOf(int statementId)
    {
        var statement = _map.StatementMappings[statementId];
        var file = _map.FileMappings[statement.FileId];
        // For a statement outside any method (such as a field initializer), MethodId is -1. Leave the method name empty.
        var method = (uint)statement.MethodId < (uint)file.MethodMappings.Count ? file.MethodMappings[statement.MethodId].MethodName : string.Empty;
        return (StatementAnchor.NormalizeFile(file.FileRelativePath), method);
    }

    /// <summary>Both lines and columns of a Span are 1-based, and the end column is exclusive. null if the range does not fit in the source.</summary>
    private static string? SliceText(IReadOnlyList<string> lines, StatementSpan span)
    {
        if (span.StartLine < 1 || span.EndLine < span.StartLine || span.EndLine > lines.Count)
        {
            return null;
        }

        var builder = new System.Text.StringBuilder();
        for (var lineNumber = span.StartLine; lineNumber <= span.EndLine; lineNumber++)
        {
            var line = lines[lineNumber - 1];
            var start = lineNumber == span.StartLine ? Math.Clamp(span.StartColumn - 1, 0, line.Length) : 0;
            var end = lineNumber == span.EndLine ? Math.Clamp(span.EndColumn - 1, start, line.Length) : line.Length;
            builder.Append(line, start, end - start).Append('\n');
        }

        var text = StatementAnchor.NormalizeText(builder.ToString());
        return text.Length == 0 ? null : text;
    }
}
