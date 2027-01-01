using RealtimeDebugger.UI.Operations;
using RealtimeDebugger.UI.Operations.Menus;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Problems;
using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;

namespace RealtimeDebugger.Tests.Unit.UI.Operations;

/// <summary>
/// The operation menus of facts (values, trace events) (unit tests): a value has add → copy; a trace event has the statement menu after the trace event section.
/// `Add to watch` appears only when the intent can be requested, the value can be added as an expression, and the statement in the current set does not record it yet.
/// </summary>
public sealed class FactOperationsTests
{
    private const string Key = "src/App";
    private static readonly StatementOperationTarget Statement = new(Key, 0, 0, new StatementPlace(Guid.NewGuid(), Guid.NewGuid(), 3, "src/App/Program.cs", 12));
    private static readonly ValueOperationTarget Member = new(Statement, "order.Total", "9.5", ValueOrigin.Local, CanWatch: true);

    /// <summary>A value that can be added: `Add to watch` → `Copy value` → `Copy expression`.</summary>
    [Fact]
    public void Value_ShouldOfferAddThenCopies_ForAWatchableValue()
    {
        var section = Assert.Single(FactOperations.Value(Member, null, canRequestIntent: true));

        Assert.Equal(Member, section.Target);
        Assert.Equal(
            [(OperationKind.AddValueToWatch, OperationGroup.Add), (OperationKind.CopyValue, OperationGroup.Copy), (OperationKind.CopyValueExpression, OperationGroup.Copy)],
            section.Items.Select(item => (item.Kind, item.Group)));
    }

    /// <summary>When `Add to watch` is not shown: the intent cannot be requested (Recording), a value that cannot be added as an expression, a project without a key, or the row of the current set already records the expression.</summary>
    [Fact]
    public void Value_ShouldNotOfferAdd_WhenItCannotOrNeedNotBeAdded()
    {
        Assert.DoesNotContain(OperationKind.AddValueToWatch, Kinds(FactOperations.Value(Member, null, canRequestIntent: false)));
        Assert.DoesNotContain(OperationKind.AddValueToWatch, Kinds(FactOperations.Value(Member with { CanWatch = false }, null, canRequestIntent: true)));
        Assert.DoesNotContain(OperationKind.AddValueToWatch, Kinds(FactOperations.Value(Member with { Statement = null }, null, canRequestIntent: true)));
        Assert.DoesNotContain(OperationKind.AddValueToWatch, Kinds(FactOperations.Value(Member, Row(Key, 0, "order.Total"), canRequestIntent: true)));

        // The expressions of an off row are not recorded, so adding one turns the recording on (the same judgment as `Watch` in the input of Values).
        Assert.Contains(OperationKind.AddValueToWatch, Kinds(FactOperations.Value(Member, Row(Key, 0, "order.Total") with { Trace = Row(Key, 0, "order.Total").Trace! with { Enabled = false } }, canRequestIntent: true)));
    }

    /// <summary>
    /// The expression of a value row is built from names sent by the debuggee. `Add to watch` is not shown for an expression that is not in the navigation form (member, index, cast)
    /// (even if a fake debuggee writes a call in a name, it does not get into the configuration). It is shown for an expression navigated from an expression in the row of the current set.
    /// </summary>
    [Fact]
    public void Value_ShouldOfferAdd_OnlyForExpressionsSafeToSave()
    {
        var injected = Member with { Expression = "order.Total + System.IO.File.ReadAllText(\"a\").Length" };
        var child = Member with { Expression = "this.GetOrders()[0].Name" };

        Assert.DoesNotContain(OperationKind.AddValueToWatch, Kinds(FactOperations.Value(injected, null, canRequestIntent: true)));
        Assert.DoesNotContain(OperationKind.AddValueToWatch, Kinds(FactOperations.Value(child, null, canRequestIntent: true)));
        Assert.Contains(OperationKind.AddValueToWatch, Kinds(FactOperations.Value(child, Row(Key, 0, "this.GetOrders()"), canRequestIntent: true)));
        Assert.Contains(OperationKind.CopyValueExpression, Kinds(FactOperations.Value(injected, null, canRequestIntent: true)));
    }

    /// <summary>
    /// A sequence row (a value that has what is needed to read it): the 2 items that go and read come first. `Inspect count` is only for a sequence whose count is unknown (it has a counting expression).
    /// They also appear in the value section for an expression row of the current set.
    /// </summary>
    [Fact]
    public void Value_ShouldOfferSequenceQueries_WhenTheRowCanBeRead()
    {
        var counted = Member with { Queries = new SequenceQueries("order.Lines.TakeLast(10)", null, (_, _) => Task.CompletedTask) };
        var uncounted = Member with { Queries = new SequenceQueries("order.Lines.TakeLast(10)", "order.Lines.Count()", (_, _) => Task.CompletedTask) };

        Assert.Equal(
            [OperationKind.InspectLastElements, OperationKind.AddValueToWatch, OperationKind.CopyValue, OperationKind.CopyValueExpression],
            Kinds(FactOperations.Value(counted, null, canRequestIntent: true)));
        Assert.Equal(
            [(OperationKind.InspectLastElements, OperationGroup.Go), (OperationKind.InspectCount, OperationGroup.Go)],
            FactOperations.Value(uncounted, null, canRequestIntent: false).Single().Items.Take(2).Select(item => (item.Kind, item.Group)));
        Assert.Equal(
            [OperationKind.InspectLastElements, OperationKind.InspectCount, OperationKind.CopyValue],
            FactOperations.Value(uncounted with { IsSetExpression = true }, Row(Key, 0, "order.Total"), canRequestIntent: true)[1].Items.Select(item => item.Kind));
    }

    /// <summary>For a variable of Locals itself (a root row) too, `Add to watch` is shown if the variable is not yet among the expressions of the statement in the current set.</summary>
    [Fact]
    public void Value_ShouldOfferAdd_ForALocalUntilItIsWatched()
    {
        var local = new ValueOperationTarget(Statement, "order", "{Order}", ValueOrigin.Local, CanWatch: true);

        Assert.Contains(OperationKind.AddValueToWatch, Kinds(FactOperations.Value(local, Row(Key, 0, "order.Total"), canRequestIntent: true)));
        Assert.DoesNotContain(OperationKind.AddValueToWatch, Kinds(FactOperations.Value(local, Row(Key, 0, "order"), canRequestIntent: true)));
    }

    /// <summary>What has no value (rejected at compile, not read yet) does not show `Copy value`, and what has no expression (the child of a reason) does not show `Copy expression` and `Add to watch`.</summary>
    [Fact]
    public void Value_ShouldDropCopies_ForMissingParts()
    {
        Assert.Equal([OperationKind.AddValueToWatch, OperationKind.CopyValueExpression], Kinds(FactOperations.Value(Member with { Value = "" }, null, canRequestIntent: true)));
        Assert.Equal([OperationKind.CopyValue], Kinds(FactOperations.Value(Member with { Expression = null }, null, canRequestIntent: true)));
    }

    /// <summary>An expression row of the current set: after the expression section (the same as the menu of the expression itself), a value section that only copies the value. If the expression is gone from the row, it returns to the ordinary value menu.</summary>
    [Fact]
    public void Value_ShouldFollowTheExpressionSection_ForASetExpression()
    {
        var row = Row(Key, 0, "order.Total");
        var setExpression = Member with { Origin = ValueOrigin.WatchExpression, IsSetExpression = true };

        var sections = FactOperations.Value(setExpression, row, canRequestIntent: true);

        Assert.Equal(2, sections.Count);
        Assert.Equal(new ExpressionOperationTarget(Statement, "order.Total"), sections[0].Target);
        Assert.Equal(StatementOperations.Expression(row, "order.Total"), sections[0].Items);
        Assert.Equal([OperationKind.CopyValue], sections[1].Items.Select(item => item.Kind));
        Assert.Equal(Kinds(FactOperations.Value(Member, null, canRequestIntent: true)), Kinds(FactOperations.Value(setExpression, null, canRequestIntent: true)));
    }

    /// <summary>A trace event: after the trace event section (`Copy row`), the statement menu (opened from Trace Log). Only the trace event section if the intent cannot be requested.</summary>
    [Fact]
    public void Event_ShouldAppendTheStatementMenu_OnlyWhenIntentCanBeRequested()
    {
        var hit = new EventOperationTarget(Statement, EventOperationKind.Hit, "row");
        var row = Row(Key, 0, "x");

        var sections = FactOperations.Event(hit, row, canRequestIntent: true);

        Assert.Equal([OperationKind.CopyRow], sections[0].Items.Select(item => item.Kind));
        Assert.Equal(
            StatementOperations.Menu(Statement, row, RequestOrigin.TraceLog).Select(section => (section.Target, Kinds([section]))),
            sections.Skip(1).Select(section => (section.Target, Kinds([section]))));
        Assert.Contains(OperationKind.ShowInCode, sections[1].Items.Select(item => item.Kind));
        Assert.Single(FactOperations.Event(hit, row, canRequestIntent: false));
        Assert.Single(FactOperations.Event(hit with { Statement = null }, row, canRequestIntent: true));
    }

    private static IReadOnlyList<OperationKind> Kinds(IReadOnlyList<OperationSection> sections) =>
        [.. sections.SelectMany(section => section.Items).Select(item => item.Kind)];
}
