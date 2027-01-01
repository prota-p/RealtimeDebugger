using RealtimeDebugger.UI.State.View;

namespace RealtimeDebugger.UI.Projections;

/// <summary>The length of the text shown in the Place column of Trace Log (measured when fitting the column width to its content. Indentation is separate).</summary>
public static class TraceLogPlaceText
{
    // The ▸ and the marks of a node row are not characters, so add them converted to character widths (a square of the row height ≒ 2 characters and a gap).
    private const int ButtonChars = 3;
    private const int MarkChars = 3;

    /// <summary>The number of characters of the row's Place. 0 for rows that show nothing in Place (set switches, notices, the tree of opened values).</summary>
    public static int Length(
        TraceLogRow row,
        TraceLogOrderView view,
        Func<TraceLogNode, string> nodeText,
        Func<TraceLogFold, string> foldText,
        Func<int, string> lineText)
    {
        switch (row.Kind)
        {
            case TraceLogRowKind.MethodNode:
            case TraceLogRowKind.IterationNode:
            {
                var node = row.Node!;
                var length = MarkChars + ButtonChars + nodeText(node).Length;
                length += (node.IsOrphan ? MarkChars : 0) + (node.IsLoopUnanalyzed ? MarkChars : 0);
                if (!view.Shows(TraceLogColumn.Project) && node.ProjectName is { Length: > 0 } project)
                {
                    length += 1 + project.Length;
                }

                return length;
            }

            case TraceLogRowKind.Fold:
                return foldText(row.Fold!).Length;

            case TraceLogRowKind.Variable:
                return 0;
        }

        if (row.Location is not { } location)
        {
            return 0;
        }

        if (row.PlaceForm == TraceLogPlaceForm.Line)
        {
            return lineText(location.Line).Length;
        }

        var place = FileName(location.File).Length + 1 + location.Line.ToString(System.Globalization.CultureInfo.InvariantCulture).Length;
        return view.Shows(TraceLogColumn.Method) ? place : place + 1 + location.Method.Length;
    }

    /// <summary>The file name without folders (Place does not show folders; the full text is read on hover).</summary>
    public static string FileName(string path) => path[(path.LastIndexOfAny(['/', '\\']) + 1)..];
}
