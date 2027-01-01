using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.View;

namespace RealtimeDebugger.Tests.Unit.UI.TraceLog;

/// <summary>The view options of the Trace Log (columns, width of Place), and the character count of Place measured when fitting the width.</summary>
public sealed class TraceLogColumnsTests
{
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>Place and Values cannot be removed. The others can be turned on / off, and are held separately per order.</summary>
    [Fact]
    public void Columns_ShouldKeepPlaceAndValues_AndBeHeldPerOrder()
    {
        var view = TraceLogOrderView.Default.Toggle(TraceLogColumn.Place).Toggle(TraceLogColumn.Values).Toggle(TraceLogColumn.Time).Toggle(TraceLogColumn.Tick);

        Assert.Equal([TraceLogColumn.Tick, TraceLogColumn.Place, TraceLogColumn.Values], Enum.GetValues<TraceLogColumn>().Where(view.Shows));

        var settings = TraceLogViewSettings.Default with { Order = TraceLogOrder.Time };
        settings = settings.WithCurrent(view);
        Assert.Same(view, settings.Time);
        Assert.Same(TraceLogOrderView.Default, settings.Tree);
    }

    /// <summary>An automatic width is refitted to the content (the limit is 40% of the pane), and a width fixed by hand is not refitted. After returning to automatic, the next operation fits it.</summary>
    [Fact]
    public void PlaceWidth_ShouldFitOnlyWhileAuto()
    {
        var width = TraceLogPlaceWidth.Initial.Fit(20, 16);
        Assert.Equal("min(calc(20ch + 16px), 40%)", width.Css);

        var dragged = width.Drag(30).Drag(-5);
        Assert.Equal("max(4ch, min(calc(min(calc(20ch + 16px), 40%) + 25px), 90%))", dragged.Css);
        Assert.Same(dragged, dragged.Fit(50, 0));

        Assert.Equal("min(calc(50ch + 0px), 40%)", dragged.Auto().Fit(50, 0).Css);
    }

    /// <summary>
    /// Character count of Place: a node is the kind mark, the name, and the ▸ that opens / closes (and the project it names, without the Project column); a folded stretch of rows is its text; a trace event in the tree is the line number;
    /// time order is file name:line (and the method, without the Method column). Value rows are not measured.
    /// </summary>
    [Fact]
    public void PlaceLength_ShouldCountWhatThePlaceColumnShows()
    {
        var withoutMethod = TraceLogOrderView.Default;
        var withMethod = withoutMethod.Toggle(TraceLogColumn.Method).Toggle(TraceLogColumn.Project);
        var location = new TraceLogLocation(RunId, BuildId, "App", 3, 0, "src/Worker.cs", 12, "Run", 100);
        var full = new TraceLogRow(TraceLogRowKind.Hit, 100, DateTimeOffset.UnixEpoch, location, null, null, null, null);
        var node = new TraceLogRow(TraceLogRowKind.MethodNode, 0, default, null, null, null, null, null)
        {
            Node = new TraceLogNode(1, "Run", 10, 0, 1, "App", [], false, 0, false, false),
        };

        int Length(TraceLogRow row, TraceLogOrderView view) =>
            TraceLogPlaceText.Length(row, view, node => node.Label, _ => "3 more", line => $":{line}");

        Assert.Equal("Worker.cs:12 Run".Length, Length(full, withoutMethod));
        Assert.Equal("Worker.cs:12".Length, Length(full, withMethod));
        Assert.Equal(":12".Length, Length(full with { PlaceForm = TraceLogPlaceForm.Line }, withoutMethod));
        Assert.Equal(3 + 3 + "Run App".Length, Length(node, withoutMethod));
        Assert.Equal(3 + 3 + "Run".Length, Length(node, withMethod));
        Assert.Equal(0, Length(new TraceLogRow(TraceLogRowKind.SetSwitch, 100, default, null, null, null, null, null), withoutMethod));
    }
}
