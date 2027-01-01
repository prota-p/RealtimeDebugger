using System.Globalization;
using System.Text;
using RealtimeDebugger.UI.State.View;

namespace RealtimeDebugger.UI.Projections;

/// <summary>The text of the visible columns of a trace event row (hit, wait) (copied by `Copy row`. Separated by tabs in column order so that it can be pasted into a table).</summary>
internal static class TraceLogRowText
{
    /// <param name="hideLocation">An order that does not show the place (time order, filtered down to the statement level). The Place column is empty.</param>
    /// <param name="noWatchText">The text shown on the row of a hit without expressions.</param>
    public static string Of(
        TraceLogRow row,
        TraceLogOrderView view,
        bool hideLocation,
        string noWatchText,
        Func<DateTimeOffset, string> timeText,
        Func<TraceLogRow, string> waitText,
        Func<int, string> lineText)
    {
        var cells = new List<string>(8);
        var location = row.Location;
        if (view.Shows(TraceLogColumn.Time))
        {
            cells.Add(timeText(row.At));
        }

        if (view.Shows(TraceLogColumn.Tick))
        {
            cells.Add(row.TickSeq.ToString(CultureInfo.InvariantCulture));
        }

        if (view.Shows(TraceLogColumn.Thread))
        {
            cells.Add((row.Hit?.ThreadId ?? row.Wait?.ThreadId) is { } thread ? thread.ToString(CultureInfo.InvariantCulture) : string.Empty);
        }

        if (view.Shows(TraceLogColumn.Project))
        {
            cells.Add(location?.ProjectName ?? string.Empty);
        }

        cells.Add(hideLocation || location is null ? string.Empty : Place(row, location, view, lineText));
        if (view.Shows(TraceLogColumn.Method))
        {
            cells.Add(location?.Method ?? string.Empty);
        }

        if (view.Shows(TraceLogColumn.StatementId))
        {
            cells.Add(location is null ? string.Empty : location.StatementId.ToString(CultureInfo.InvariantCulture));
        }

        cells.Add(row.Hit is { } hit ? (hit.ExpressionCount == 0 ? noWatchText : Values(hit)) : row.Wait is not null ? waitText(row) : string.Empty);
        return string.Join('\t', cells);
    }

    // The same text as the row's Place column (only the line number in the tree; otherwise "file name:line", plus the method if there is no Method column).
    private static string Place(TraceLogRow row, TraceLogLocation location, TraceLogOrderView view, Func<int, string> lineText)
    {
        if (row.PlaceForm == TraceLogPlaceForm.Line)
        {
            return lineText(location.Line);
        }

        var place = $"{TraceLogPlaceText.FileName(location.File)}:{location.Line}";
        return view.Shows(TraceLogColumn.Method) || location.Method.Length == 0 ? place : place + " " + location.Method;
    }

    // The same text as the expression values of the row (short name `=` short summary, `, ` between values).
    private static string Values(TraceLogHit hit)
    {
        var count = hit.ExpressionCount;
        var text = new StringBuilder();
        for (var i = 0; i < count; i++)
        {
            if (i > 0)
            {
                text.Append(", ");
            }

            var variable = hit.Variables[i];
            text.Append(ExpressionShortName.Of(variable.Name)).Append('=').Append(CompactValueText.Of(variable));
        }

        return text.ToString();
    }
}
