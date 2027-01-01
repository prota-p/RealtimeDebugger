using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Fixtures.UI;

/// <summary>
/// The Code projection for multiple lines. Only calls <see cref="CodeProjection.BuildLine"/>, the same as the Code pane of the product, for each line and lists the results; it has no projection rules.
/// </summary>
internal static class CodeProjectionLines
{
    /// <summary>All lines of the file.</summary>
    public static IReadOnlyList<CodeLine> All(
        RunProjectState project,
        ulong currentTickSeq,
        int fileIndex,
        IReadOnlyList<string> sourceLines,
        int? selectedStatementId = null,
        bool inlineValues = true,
        bool showIntent = true,
        MethodLineRange? focusedMethod = null,
        SourceSyntax? syntax = null) =>
        Range(project, currentTickSeq, fileIndex, sourceLines, startLine: 1, count: sourceLines.Count, selectedStatementId, inlineValues, showIntent, focusedMethod, syntax);

    /// <summary><paramref name="count"/> lines from line number <paramref name="startLine"/> (1-based). Anything outside the range of the source is truncated.</summary>
    public static IReadOnlyList<CodeLine> Range(
        RunProjectState project,
        ulong currentTickSeq,
        int fileIndex,
        IReadOnlyList<string> sourceLines,
        int startLine,
        int count,
        int? selectedStatementId = null,
        bool inlineValues = true,
        bool showIntent = true,
        MethodLineRange? focusedMethod = null,
        SourceSyntax? syntax = null)
    {
        var first = Math.Max(startLine, 1);
        var lastExclusive = (int)Math.Min((long)startLine + count, sourceLines.Count + 1L);
        if (lastExclusive <= first)
        {
            return [];
        }

        var lines = new List<CodeLine>(lastExclusive - first);
        for (var line = first; line < lastExclusive; line++)
        {
            lines.Add(CodeProjection.BuildLine(project, currentTickSeq, fileIndex, sourceLines, line, selectedStatementId, inlineValues, showIntent, focusedMethod, syntax: syntax));
        }

        return lines;
    }
}
