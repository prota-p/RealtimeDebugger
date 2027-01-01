using RealtimeDebugger.Tests.Architecture.Governance.Core;

namespace RealtimeDebugger.Tests.Architecture.Governance.Docs;

/// <summary>Reads a tab-separated table row by row after confirming the column names.</summary>
public static class TsvTable
{
    /// <summary>
    /// Returns the rows as (column name → value, place). Different column names and rows with a different number of columns are added to <paramref name="findings"/> and skipped.
    /// An empty last column may be omitted together with the trailing tab (editors trim trailing whitespace).
    /// </summary>
    public static IEnumerable<(Dictionary<string, string> Row, string Where)> Read(DocumentTree tree, string path, IReadOnlyList<string> columns,
        List<RuleFinding> findings)
    {
        var lines = tree.Read(path).TrimStart('\uFEFF').Replace("\r", string.Empty).Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0)
            lines.RemoveAt(lines.Count - 1);
        if (lines.Count == 0 || !lines[0].Split('\t').SequenceEqual(columns))
        {
            findings.Add(new RuleFinding($"{path}:1", $"The column names are not {string.Join('/', columns)}"));
            yield break;
        }

        for (var index = 1; index < lines.Count; index++)
        {
            var where = $"{path}:{index + 1}";
            var cells = lines[index].Split('\t').ToList();
            if (cells.Count == columns.Count - 1)
                cells.Add(string.Empty);
            if (cells.Count != columns.Count)
            {
                findings.Add(new RuleFinding(where, $"The number of columns is {cells.Count} (expected {columns.Count})"));
                continue;
            }

            yield return (columns.Zip(cells).ToDictionary(pair => pair.First, pair => pair.Second, StringComparer.Ordinal), where);
        }
    }
}
