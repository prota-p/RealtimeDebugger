using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.View;

namespace RealtimeDebugger.Tests.Unit.UI.TraceLog;

/// <summary>
/// What makes a Trace Log row an operation target (unit tests): the text of `Copy row` (the text of the shown columns, in column order, separated by tabs), and
/// the full expression of an expanded value row (composed as in Values), the origin of its root, and the statement that recorded the value.
/// </summary>
public sealed class TraceLogRowTextTests
{
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly DateTimeOffset At = DateTimeOffset.Parse("2026-12-16T12:00:00+00:00");
    private static readonly TraceLogLocation Location = new(RunId, BuildId, "App", 4, 0, "src/App/Worker.cs", 12, "Run", 100);

    /// <summary>
    /// A hit row: the text of the default columns (Time, Place, Values), in column order, with tabs. Values are the same short text as in the row, expression values only (Locals are not included).
    /// A hit without expressions gives the `no watch` text shown in the row.
    /// </summary>
    [Fact]
    public void Hit_ShouldJoinTheShownColumns_WithTabs()
    {
        var hit = new TraceLogHit(new TraceLogHitKey(BuildId, 100, 1), 7, [Value("order.Customer.Name", "\"Ann\""), Value("total", "9"), Value("count", "3")], IsExpanded: false) { ExpressionCount = 2 };
        var row = new TraceLogRow(TraceLogRowKind.Hit, 100, At, Location, hit, null, null, null);
        var view = TraceLogOrderView.Default;

        var text = TraceLogRowText.Of(row, view, hideLocation: false, "no watch", Time, Wait, Line);
        var noWatch = TraceLogRowText.Of(row with { Hit = hit with { ExpressionCount = 0 } }, view, hideLocation: false, "no watch", Time, Wait, Line);

        var cells = text.Split('\t');
        Assert.Equal(Expected(view, "12:00:00", "100", "7", "App", "Worker.cs:12" + (view.Shows(TraceLogColumn.Method) ? "" : " Run"), "Run", "4", "order.Customer.Name=\"Ann\", total=9"), cells);
        Assert.EndsWith("\tno watch", noWatch);
    }

    /// <summary>The Values column of a wait row is the wait text. In an order that does not show the place, and in the tree (line number only), the text is the same as in the row. An added column is included too.</summary>
    [Fact]
    public void Wait_ShouldUseTheWaitText_AndThePlaceAsShown()
    {
        var row = new TraceLogRow(TraceLogRowKind.WaitStart, 100, At, Location, null, null, new TraceLogWait(7, 250, null, null), null);
        var every = TraceLogOrderView.Default;
        foreach (var column in TraceLogOrderView.Optional)
        {
            every = every.Shows(column) ? every : every.Toggle(column);
        }

        Assert.Equal("12:00:00\t100\t7\tApp\tWorker.cs:12\tRun\t4\twaits", TraceLogRowText.Of(row, every, hideLocation: false, "no watch", Time, Wait, Line));
        Assert.Equal("12:00:00\t100\t7\tApp\t\tRun\t4\twaits", TraceLogRowText.Of(row, every, hideLocation: true, "no watch", Time, Wait, Line));
        Assert.Contains("\tline 12\t", TraceLogRowText.Of(row with { PlaceForm = TraceLogPlaceForm.Line }, every, hideLocation: false, "no watch", Time, Wait, Line));
    }

    /// <summary>
    /// An expanded value row has the full expression from the root (children are joined by `.` or an index, and a child that needs a cast casts its parent).
    /// The origin of a root is decided by whether it is in the expression group or the variable group, and the rows below inherit it. A reason child (without a name) has no expression. The row also has the statement that recorded the value.
    /// </summary>
    [Fact]
    public void VariableAt_ShouldCarryTheFullExpression_OriginAndStatement()
    {
        var laser = new VariableNode("Heat", "System.Int32", "12", VariableKind.Primitive, [], NeedsCast: true);
        var weapons = new VariableNode("weapons", "Weapon[]", "{Weapon[1]}", VariableKind.Object, [new VariableNode("[0]", "Weapon", "{Laser}", VariableKind.Object, [laser], ChildCastTypeName: "Game.Laser")]);
        var failed = new VariableNode("order", "Order", "{Order}", VariableKind.Object, [new VariableNode("", "", "<cannot list members>", VariableKind.Unspecified, [], EvaluationStatus.EvaluationThrew)]);
        var hit = new TraceHitEntry(BuildId, 4, 7, At, [weapons]) { WatchExpressions = [failed] };

        // Order: the expression group (order → reason child) → the Locals group row → the variable group (weapons → [0] → Heat). All are opened.
        var key = new TraceLogHitKey(BuildId, 1, hit.Seq);
        var opened = new HashSet<TraceLogValueKey> { new(key, "0"), new(key, TraceLogValueKey.LocalsPath), new(key, "1"), new(key, "1.0") };
        var rows = Enumerable.Range(0, 6).Select(offset => TraceLogProjection.VariableAt(hit, key, opened, offset)!).Where(row => row.IsValue).ToList();

        Assert.Equal(["order", null, "weapons", "weapons[0]", "((Game.Laser)weapons[0]).Heat"], rows.Select(row => row.Expression));
        Assert.Equal([ValueOrigin.WatchExpression, ValueOrigin.WatchExpression, ValueOrigin.Local, ValueOrigin.Local, ValueOrigin.Local], rows.Select(row => row.Origin));
        Assert.Equal([0, 1, 1, 2, 3], rows.Select(row => row.Depth));
        Assert.All(rows, row => Assert.Equal((BuildId, 4), (row.BuildId, row.StatementId)));
    }

    /// <summary>
    /// A hit that did not record Locals: the expanded tree has one "not recorded" row after the expression values (it is not a value and has no expression). Even a hit without expressions can be expanded.
    /// Not shown for a hit that recorded them.
    /// </summary>
    [Fact]
    [Trait("Spec", "Spec.Trace.LocalsCanBeLeftOut")]
    public void VariableAt_ShouldEndWithTheNotRecordedRow_WhenTheHitDidNotRecordLocals()
    {
        var skipped = new TraceHitEntry(BuildId, 4, 7, At, []) { WatchExpressions = [Value("calc.LastResult", "30")], LocalsNotRecorded = true };
        var key = new TraceLogHitKey(BuildId, 1, skipped.Seq);
        var none = TraceLogProjection.NoOpenedValues;

        Assert.Equal(2, TraceLogProjection.ValueRowCount(skipped, key, none));
        Assert.Equal(("calc.LastResult", false), (TraceLogProjection.VariableAt(skipped, key, none, 0)!.Expression, TraceLogProjection.VariableAt(skipped, key, none, 0)!.IsLocalsNotRecorded));
        var last = TraceLogProjection.VariableAt(skipped, key, none, 1)!;
        Assert.Equal((true, (string?)null, 0), (last.IsLocalsNotRecorded, last.Expression, last.Depth));
        Assert.Null(TraceLogProjection.VariableAt(skipped, key, none, 2));

        var noWatch = new TraceHitEntry(BuildId, 4, 7, At, []) { LocalsNotRecorded = true };
        Assert.True(TraceLogProjection.HitOf(noWatch, key, isExpanded: false).CanExpand);
        Assert.False(TraceLogProjection.HitOf(new TraceHitEntry(BuildId, 4, 7, At, []), key, isExpanded: false).CanExpand);

        var recorded = new TraceHitEntry(BuildId, 4, 7, At, [Value("calc", "{Calculator}")]);
        Assert.Equal(2, TraceLogProjection.ValueRowCount(recorded, key, none));
        Assert.DoesNotContain(Enumerable.Range(0, 2), offset => TraceLogProjection.VariableAt(recorded, key, none, offset)!.IsLocalsNotRecorded);
    }

    private static string[] Expected(TraceLogOrderView view, string time, string tick, string thread, string project, string place, string method, string statement, string values)
    {
        var cells = new List<string>();
        if (view.Shows(TraceLogColumn.Time))
        {
            cells.Add(time);
        }

        if (view.Shows(TraceLogColumn.Tick))
        {
            cells.Add(tick);
        }

        if (view.Shows(TraceLogColumn.Thread))
        {
            cells.Add(thread);
        }

        if (view.Shows(TraceLogColumn.Project))
        {
            cells.Add(project);
        }

        cells.Add(place);
        if (view.Shows(TraceLogColumn.Method))
        {
            cells.Add(method);
        }

        if (view.Shows(TraceLogColumn.StatementId))
        {
            cells.Add(statement);
        }

        cells.Add(values);
        return [.. cells];
    }

    private static VariableNode Value(string name, string summary) => new(name, "T", summary, VariableKind.Primitive, []);

    private static string Time(DateTimeOffset at) => at.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    private static string Wait(TraceLogRow row) => "waits";

    private static string Line(int line) => $"line {line}";
}
