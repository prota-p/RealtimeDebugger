using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.UI.Components.TraceLog;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.View;
using RealtimeDebugger.UI.Text;

namespace RealtimeDebugger.Tests.Unit.UI.TraceLog;

/// <summary>Verifies the DOM drawn by one Trace Log row (the part alone, without DI).</summary>
public sealed class TraceLogRowViewTests
{
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>A hit row gives tick / statement / thread / expansion state in data-*. A click on the row selects the hit, and the expand button only requests expansion without selecting. If the Thread column is chosen, shows the thread.</summary>
    [Fact]
    public void HitRow_ShouldExposeDataAttributes_AndSeparateExpandFromJump()
    {
        using var context = new BunitContext();
        var location = new TraceLogLocation(RunId, BuildId, "App", 12, 0, "Worker.cs", 10, "Run", 100);
        var key = new TraceLogHitKey(BuildId, 100, 1);
        var row = new TraceLogRow(
            TraceLogRowKind.Hit, 100, DateTimeOffset.UnixEpoch, location,
            new TraceLogHit(key, 7, [new VariableNode("x", "System.Int32", "5", VariableKind.Primitive, [])], IsExpanded: false) { ExpressionCount = 1 }, null, null, null);
        TraceLogRow? jumped = null;
        TraceLogHitKey? toggled = null;

        var cut = context.Render<TraceLogRowView>(parameters => parameters
            .Add(p => p.Row, row)
            .Add(p => p.View, TraceLogOrderView.Default.Toggle(TraceLogColumn.Thread))
            .Add(p => p.OnSelectHit, target => jumped = target)
            .Add(p => p.OnToggleExpand, target => toggled = target));

        var element = cut.Find("[data-row-kind=hit]");
        Assert.Equal("100", element.GetAttribute("data-tick"));
        Assert.Equal("12", element.GetAttribute("data-stmt-id"));
        Assert.Equal("7", element.GetAttribute("data-thread"));
        Assert.Equal("false", element.GetAttribute("data-expanded"));
        Assert.Equal("x", cut.Find(".trace-value").GetAttribute("data-name"));
        // The Thread column is only the number (the column heading tells the name).
        Assert.Equal("7", cut.Find("[data-column=thread]").TextContent);

        cut.Find("[data-row-action=expand]").Click();
        Assert.Equal(key, toggled);
        Assert.Null(jumped);

        element.Click();
        Assert.Equal(row, jumped);
    }

    /// <summary>
    /// The default columns are Time, Place, Values. Place is file name:line and the dimmed method, and Values is only expression values (Locals are not shown) with one expression mark at the head.
    /// A value whose summary is only a type name shows the short type name (the hover has the full name). The thread, statement, and folder, which have no column, are read in the hover of the place.
    /// </summary>
    [Fact]
    public void HitRow_ShouldSplitIntoDefaultColumns_AndPutTheRestInThePlaceHover()
    {
        using var context = new BunitContext();
        var location = new TraceLogLocation(RunId, BuildId, "App", 12, 0, "src/Worker.cs", 10, "Run", 100);
        var row = HitRow(location, expressionCount: 1);

        var cut = context.Render<TraceLogRowView>(parameters => parameters
            .Add(p => p.Row, row)
            .Add(p => p.PlaceTitle, text => text)
            .Add(p => p.ExpressionsTitle, "recorded here")
            .Add(p => p.ThreadText, thread => $"thread {thread}")
            .Add(p => p.StatementText, statement => $"statement {statement}"));

        var values = cut.FindAll(".trace-value");
        Assert.Equal(["cart=Cart"], values.Select(value => value.TextContent));
        Assert.Equal(["watch-expression"], values.Select(value => value.GetAttribute("data-origin")));
        Assert.Empty(cut.FindAll("[data-no-watch]"));
        Assert.Equal("cart = Shop.Cart Shop.Cart", values[0].GetAttribute("title"));
        Assert.Equal(["time", "place", "values"], cut.FindAll("[data-column]").Select(cell => cell.GetAttribute("data-column")));
        Assert.Equal(("Worker.cs:10", "Run"), (cut.Find(".trace-location").TextContent, cut.Find(".trace-method").TextContent));
        // There are 2 marks: value recording at the head of the row (the Place column), and the head of the expression group (first in the sequence of values).
        var expressionMark = Assert.Single(cut.FindAll(".trace-values [data-mark]"));
        Assert.Equal("expression", expressionMark.GetAttribute("data-mark"));
        Assert.Null(expressionMark.PreviousElementSibling);
        Assert.Equal("recorded here", expressionMark.QuerySelector("title")!.TextContent);
        // The hover tells the RTD id and the thread with their names.
        Assert.Equal("src/Worker.cs:10 Run · statement 12 · thread 7", cut.Find("[data-row-target=place]").GetAttribute("title"));
    }

    /// <summary>
    /// A hit without expressions shows `no watch` (data-no-watch) instead of values, and neither the expression mark nor Locals values.
    /// ▸ can still open it (once opened, all expressions and Locals can be read). The count (`+N`) is not shown.
    /// </summary>
    [Fact]
    public void HitRow_ShouldSayNoWatch_WhenTheHitHasNoExpressions()
    {
        using var context = new BunitContext();
        var location = new TraceLogLocation(RunId, BuildId, "App", 12, 0, "src/Worker.cs", 10, "Run", 100);
        var withoutExpression = HitRow(location, expressionCount: 0);

        var cut = context.Render<TraceLogRowView>(parameters => parameters.Add(p => p.Row, withoutExpression).Add(p => p.NoWatchText, "no watch"));

        Assert.Equal("no watch", cut.Find("[data-column=values] [data-no-watch]").TextContent);
        Assert.Empty(cut.FindAll(".trace-value"));
        Assert.Empty(cut.FindAll("[data-column=values] [data-mark]"));
        Assert.DoesNotContain("+", cut.Find("[data-column=values]").TextContent);
        Assert.False(cut.Find("[data-row-action=expand]").HasAttribute("disabled"));
    }

    private static TraceLogRow HitRow(TraceLogLocation location, int expressionCount)
    {
        var first = new VariableNode("cart", "Shop.Cart", "Shop.Cart", VariableKind.Object, []);
        var second = new VariableNode("count", "System.Int32", "3", VariableKind.Primitive, []);
        return new TraceLogRow(
            TraceLogRowKind.Hit, 100, DateTimeOffset.UnixEpoch, location,
            new TraceLogHit(new TraceLogHitKey(BuildId, 100, 1), 7, [first, second], IsExpanded: false) { ExpressionCount = expressionCount }, null, null, null);
    }

    /// <summary>The "now here" row has data-cursor. When it is no longer "now here", the mark disappears (it redraws even if only that changes).</summary>
    [Fact]
    public void Row_ShouldMarkTheCursor_AndRedrawWhenItMovesAway()
    {
        using var context = new BunitContext();
        var row = HitRow(new TraceLogLocation(RunId, BuildId, "App", 12, 0, "Worker.cs", 10, "Run", 100), expressionCount: 1);

        var cut = context.Render<TraceLogRowView>(parameters => parameters.Add(p => p.Row, row with { IsCursor = true }));
        Assert.Equal("true", cut.Find("[data-row-kind=hit]").GetAttribute("data-cursor"));

        cut.Render(parameters => parameters.Add(p => p.Row, row));
        Assert.False(cut.Find("[data-row-kind=hit]").HasAttribute("data-cursor"));
    }

    /// <summary>A hit row passes the row itself (which has the tick and the trace event number of the hit). It does not raise the request of a wait row (jump).</summary>
    [Fact]
    public void HitRow_ShouldCarryTheRowTickAndHitSeq_OnSelectHit()
    {
        using var context = new BunitContext();
        var location = new TraceLogLocation(RunId, BuildId, "App", 12, 0, "Worker.cs", 10, "Run", 140);
        var jumped = false;
        TraceLogRow? selected = null;

        var cut = context.Render<TraceLogRowView>(parameters => parameters
            .Add(p => p.Row, new TraceLogRow(TraceLogRowKind.Hit, 140, DateTimeOffset.UnixEpoch, location, new TraceLogHit(new TraceLogHitKey(BuildId, 140, 2), 1, [], IsExpanded: false), null, null, null))
            .Add(p => p.OnSelectHit, target => selected = target)
            .Add(p => p.OnJump, _ => jumped = true));

        cut.Find("[data-row-kind=hit]").Click();

        Assert.Equal(140UL, selected!.TickSeq);
        Assert.Equal(2UL, selected.Hit!.Key.HitSeq);
        Assert.False(jumped);
    }

    /// <summary>A value tree row gives its depth and evaluation status in data-*. It has no statement, so a click does not jump.</summary>
    [Fact]
    public void VariableRow_ShouldExposeDepthAndEvaluationStatus()
    {
        using var context = new BunitContext();
        var node = new VariableNode("Items[2]", "Item", "?", VariableKind.Unspecified, [], EvaluationStatus.IndexOutOfRange);
        var jumped = false;

        var cut = context.Render<TraceLogRowView>(parameters => parameters
            .Add(p => p.Row, new TraceLogRow(TraceLogRowKind.Variable, 100, DateTimeOffset.UnixEpoch, null, null, new TraceLogVariable(2, node), null, null))
            .Add(p => p.OnJump, _ => jumped = true));

        var element = cut.Find("[data-row-kind=variable]");
        Assert.Equal("2", element.GetAttribute("data-depth"));
        Assert.Equal("indexOutOfRange", cut.Find(".trace-variable").GetAttribute("data-eval-status"));

        element.Click();
        Assert.False(jumped);
    }

    /// <summary>
    /// The shape at the head of a wait row is chosen by indefinite or finite: both the start and the end are decided by whether the wait has a limit.
    /// The reason for the end (released, shutdown, disconnected) does not decide it (a finite wait also ends as "released" if removed midway).
    /// </summary>
    [Theory]
    [InlineData(TraceLogRowKind.WaitStart, null, null, "waitInfinite")]
    [InlineData(TraceLogRowKind.WaitStart, 250, null, "waitFinite")]
    [InlineData(TraceLogRowKind.WaitEnd, 250, WaitEndReason.Elapsed, "waitFinite")]
    [InlineData(TraceLogRowKind.WaitEnd, null, WaitEndReason.Resume, "waitInfinite")]
    [InlineData(TraceLogRowKind.WaitEnd, 250, WaitEndReason.Resume, "waitFinite")]
    [InlineData(TraceLogRowKind.WaitEnd, null, WaitEndReason.Shutdown, "waitInfinite")]
    [InlineData(TraceLogRowKind.WaitEnd, 250, WaitEndReason.Disconnect, "waitFinite")]
    [InlineData(TraceLogRowKind.WaitEnd, null, WaitEndReason.Unspecified, "waitInfinite")]
    public void WaitRows_ShouldChooseTheShape_ByWhetherTheWaitIsInfinite(TraceLogRowKind kind, int? limitMs, WaitEndReason? reason, string shape)
    {
        using var context = new BunitContext();
        var row = new TraceLogRow(
            kind, 100, DateTimeOffset.UnixEpoch,
            new TraceLogLocation(RunId, BuildId, "App", 3, 0, "Worker.cs", 4, "Run", 100), null, null,
            new TraceLogWait(9, limitMs, reason, reason is null ? null : 40), null);

        var cut = context.Render<TraceLogRowView>(parameters => parameters.Add(p => p.Row, row).Add(p => p.WaitText, _ => "wait").Add(p => p.KindTitle, new EnglishUiText().TraceLogKindTooltip));

        Assert.Equal(shape, cut.FindAll("[data-mark]").SingleOrDefault()?.GetAttribute("data-mark"));
        Assert.Equal(limitMs is null ? "Wait until released" : "Wait with a time limit", cut.Find("[data-mark] title").TextContent);
    }

    /// <summary>The text of lost and wait rows comes from the pane (the part has no prose).</summary>
    [Fact]
    public void LostAndWaitRows_ShouldRenderTextFromPane()
    {
        using var context = new BunitContext();
        var lost = new TraceLogRow(TraceLogRowKind.Lost, 100, DateTimeOffset.UnixEpoch, null, null, null, null, new TraceLogLoss(ObservationLossOrigin.Source, ObservationLossKind.TraceEvent, 90, 99, 12));
        var wait = new TraceLogRow(
            TraceLogRowKind.WaitEnd, 100, DateTimeOffset.UnixEpoch,
            new TraceLogLocation(RunId, BuildId, "App", 3, 0, "Worker.cs", 4, "Run", 100), null, null, new TraceLogWait(9, LimitMs: null, WaitEndReason.Resume, WaitedMs: 40), null);

        var lostCut = context.Render<TraceLogRowView>(parameters => parameters.Add(p => p.Row, lost).Add(p => p.LossText, loss => $"lost {loss.Count}"));
        var waitCut = context.Render<TraceLogRowView>(parameters => parameters.Add(p => p.Row, wait).Add(p => p.WaitText, _ => "released"));

        Assert.Equal("12", lostCut.Find(".trace-lost").GetAttribute("data-lost-count"));
        Assert.Equal("lost 12", lostCut.Find(".trace-lost").TextContent);
        Assert.Equal("9", waitCut.Find("[data-row-kind=waitEnd]").GetAttribute("data-thread"));
        Assert.Equal("released", waitCut.Find(".trace-wait").TextContent);
    }

    /// <summary>
    /// A node row that is given another kind of row before its open / close button has drawn still draws (the button draws later in the same batch than the row).
    /// A list reuses the row parts by position, and draws twice in one batch when renders were held back (the browser was slow to acknowledge).
    /// </summary>
    [Fact]
    public void NodeRow_ShouldDraw_WhenReplacedByAnotherRowBeforeItsButtonDraws()
    {
        using var context = new BunitContext();
        var node = new TraceLogRow(TraceLogRowKind.MethodNode, 0, default, null, null, null, null, null)
        {
            Node = new TraceLogNode(1, "Run", 10, 0, 1, "App", [], false, 0, false, false),
        };
        var hit = HitRow(new TraceLogLocation(RunId, BuildId, "App", 12, 0, "Worker.cs", 10, "Run", 100), expressionCount: 1);

        var cut = context.Render<ReplacesTheRowInTheSameBatch>(parameters => parameters.Add(p => p.First, node).Add(p => p.Second, hit));

        Assert.Single(cut.FindAll("[data-row-kind=hit]"));
        Assert.Empty(cut.FindAll("[data-row-action=toggle-node]"));
    }

    // Draws the row with First, and gives it Second in the same batch: the second render of this host is queued while the first is in progress,
    // so it runs after the row has drawn and before the parts inside the row draw.
    private sealed class ReplacesTheRowInTheSameBatch : ComponentBase
    {
        private bool _replaced;

        [Parameter, EditorRequired]
        public TraceLogRow First { get; set; } = default!;

        [Parameter, EditorRequired]
        public TraceLogRow Second { get; set; } = default!;

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<TraceLogRowView>(0);
            builder.AddComponentParameter(1, nameof(TraceLogRowView.Row), _replaced ? Second : First);
            builder.CloseComponent();
            builder.OpenComponent<RunsOnce>(2);
            builder.AddComponentParameter(3, nameof(RunsOnce.Action), (Action)Replace);
            builder.CloseComponent();
        }

        private void Replace()
        {
            _replaced = true;
            StateHasChanged();
        }
    }

    private sealed class RunsOnce : ComponentBase
    {
        private bool _ran;

        [Parameter, EditorRequired]
        public Action Action { get; set; } = default!;

        protected override void OnParametersSet()
        {
            if (!_ran)
            {
                _ran = true;
                Action();
            }
        }
    }
}
