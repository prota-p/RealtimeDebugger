using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.UI.State.Observation;

/// <summary>
/// Immutable index derived from the Instrumentation Map. Holds file / method / line → sequence of statementIds, in Map order.
/// </summary>
/// <remarks>
/// <para>
/// statementId / fileId / methodId are the Map order itself (= array indexes), so nested arrays can be used instead of dictionaries.
/// Built only once at project registration and only read afterward. Projections do not look for "the statements of the displayed file" by a linear scan
/// of all statements; they look them up here by O(1) reference.
/// </para>
/// <para>
/// The line index puts a statement on every line of its span (StartLine to EndLine). A multi-line statement can be reached from each of its lines.
/// Ids inconsistent with the Map (out-of-range FileId, reversed span) are not put in the index.
/// </para>
/// </remarks>
internal sealed class InstrumentationMapIndex
{
    private static readonly int[] Empty = [];

    private readonly int[][] _statementsByFile;
    private readonly int[][][] _statementsByMethod;
    private readonly int[][][] _statementsByLine;

    private InstrumentationMapIndex(int[][] statementsByFile, int[][][] statementsByMethod, int[][][] statementsByLine)
    {
        _statementsByFile = statementsByFile;
        _statementsByMethod = statementsByMethod;
        _statementsByLine = statementsByLine;
    }

    public int FileCount => _statementsByFile.Length;

    /// <summary>Sequence of statementIds of the file (Map order). Empty if out of range.</summary>
    public ReadOnlySpan<int> StatementsOfFile(int fileIndex) =>
        (uint)fileIndex < (uint)_statementsByFile.Length ? _statementsByFile[fileIndex] : Empty;

    /// <summary>Number of methods in the file. 0 if out of range.</summary>
    public int MethodCount(int fileIndex) =>
        (uint)fileIndex < (uint)_statementsByMethod.Length ? _statementsByMethod[fileIndex].Length : 0;

    /// <summary>Sequence of statementIds of the method (Map order). Empty if out of range.</summary>
    public ReadOnlySpan<int> StatementsOfMethod(int fileIndex, int methodIndex)
    {
        if ((uint)fileIndex >= (uint)_statementsByMethod.Length)
        {
            return Empty;
        }

        var methods = _statementsByMethod[fileIndex];
        return (uint)methodIndex < (uint)methods.Length ? methods[methodIndex] : Empty;
    }

    /// <summary>Sequence of statementIds on the line (1-based) (Map order). Empty for a line without statements or out of range.</summary>
    public ReadOnlySpan<int> StatementsOnLine(int fileIndex, int line)
    {
        if ((uint)fileIndex >= (uint)_statementsByLine.Length)
        {
            return Empty;
        }

        var lines = _statementsByLine[fileIndex];
        return (uint)line < (uint)lines.Length ? lines[line] : Empty;
    }

    public static InstrumentationMapIndex Build(ProjectInstrumentationMap map)
    {
        var fileCount = map.FileMappings.Count;
        var statements = map.StatementMappings;

        // In 2 passes (count → fill), allocate only one array per file, sized to its number of statements.
        var fileCounts = new int[fileCount];
        var methodCounts = new int[fileCount][];
        var lastLines = new int[fileCount];
        for (var fileId = 0; fileId < fileCount; fileId++)
        {
            methodCounts[fileId] = new int[map.FileMappings[fileId].MethodMappings.Count];
        }

        for (var statementId = 0; statementId < statements.Count; statementId++)
        {
            var statement = statements[statementId];
            if ((uint)statement.FileId >= (uint)fileCount)
            {
                continue;
            }

            fileCounts[statement.FileId]++;

            var methods = methodCounts[statement.FileId];
            if ((uint)statement.MethodId < (uint)methods.Length)
            {
                methods[statement.MethodId]++;
            }

            if (IsValidSpan(statement.Span))
            {
                lastLines[statement.FileId] = Math.Max(lastLines[statement.FileId], statement.Span.EndLine);
            }
        }

        var statementsByFile = new int[fileCount][];
        var statementsByMethod = new int[fileCount][][];
        var lineCounts = new int[fileCount][];
        for (var fileId = 0; fileId < fileCount; fileId++)
        {
            statementsByFile[fileId] = fileCounts[fileId] == 0 ? Empty : new int[fileCounts[fileId]];
            fileCounts[fileId] = 0;

            var methods = new int[methodCounts[fileId].Length][];
            for (var methodId = 0; methodId < methods.Length; methodId++)
            {
                methods[methodId] = methodCounts[fileId][methodId] == 0 ? Empty : new int[methodCounts[fileId][methodId]];
                methodCounts[fileId][methodId] = 0;
            }

            statementsByMethod[fileId] = methods;
            lineCounts[fileId] = new int[lastLines[fileId] + 1];
        }

        for (var statementId = 0; statementId < statements.Count; statementId++)
        {
            var statement = statements[statementId];
            if ((uint)statement.FileId >= (uint)fileCount)
            {
                continue;
            }

            statementsByFile[statement.FileId][fileCounts[statement.FileId]++] = statementId;

            var methods = statementsByMethod[statement.FileId];
            if ((uint)statement.MethodId < (uint)methods.Length)
            {
                methods[statement.MethodId][methodCounts[statement.FileId][statement.MethodId]++] = statementId;
            }

            if (IsValidSpan(statement.Span))
            {
                for (var line = statement.Span.StartLine; line <= statement.Span.EndLine; line++)
                {
                    lineCounts[statement.FileId][line]++;
                }
            }
        }

        var statementsByLine = new int[fileCount][][];
        for (var fileId = 0; fileId < fileCount; fileId++)
        {
            var lines = new int[lineCounts[fileId].Length][];
            for (var line = 0; line < lines.Length; line++)
            {
                lines[line] = lineCounts[fileId][line] == 0 ? Empty : new int[lineCounts[fileId][line]];
                lineCounts[fileId][line] = 0;
            }

            statementsByLine[fileId] = lines;
        }

        for (var statementId = 0; statementId < statements.Count; statementId++)
        {
            var statement = statements[statementId];
            if ((uint)statement.FileId >= (uint)fileCount || !IsValidSpan(statement.Span))
            {
                continue;
            }

            for (var line = statement.Span.StartLine; line <= statement.Span.EndLine; line++)
            {
                statementsByLine[statement.FileId][line][lineCounts[statement.FileId][line]++] = statementId;
            }
        }

        return new InstrumentationMapIndex(statementsByFile, statementsByMethod, statementsByLine);
    }

    private static bool IsValidSpan(StatementSpan span) => span.StartLine >= 1 && span.EndLine >= span.StartLine;
}
