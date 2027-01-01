using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.UI.Operations;
using RealtimeDebugger.UI.Operations.Menus;
using RealtimeDebugger.UI.State.Problems;
using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;

namespace RealtimeDebugger.Tests.Unit.UI.Operations;

/// <summary>
/// The operation menu per target (unit tests): from the row of the current set (what is placed), only the items possible now are listed in a fixed order.
/// The statement menu is sections per target (statement → value recording → wait → remove all; the note is in the statement section), and the content of a section is the same as the menu of that target itself.
/// <c>OperationSurfacePaneTests</c> covers the names of the items and what a click requests.
/// </summary>
public sealed class StatementOperationsTests
{
    private const string Key = "src/App";
    private static readonly StatementOperationTarget Statement = new(Key, 0, 0, new StatementPlace(Guid.NewGuid(), Guid.NewGuid(), 3, "src/App/Program.cs", 12));

    /// <summary>A statement with nothing placed: 1 statement section, with only go, add, copy (`Watch…`, the entry for choosing expressions, is also in the statement section). Edit, on / off, and remove are not shown.</summary>
    [Fact]
    public void Menu_ShouldBeOneStatementSection_WhenNothingIsPlaced()
    {
        var section = Assert.Single(StatementOperations.Menu(Statement, null, RequestOrigin.ObservationSets));

        Assert.Equal(Statement, section.Target);
        Assert.Equal(
            [
                OperationKind.ShowInCode, OperationKind.FilterTraceLogHere,
                OperationKind.AddTracepoint, OperationKind.Watch, OperationKind.AddWaitpoint, OperationKind.AddNote,
                OperationKind.CopyLocation,
            ],
            section.Items.Select(item => item.Kind));
    }

    /// <summary>
    /// A statement with everything placed: split into the sections statement → value recording → wait → `Remove all from this statement`. The note does not become a section but goes into the statement section (edit, remove).
    /// What exists disappears from "add" in the statement section and appears in the section of its target. The order in a section is go → add → edit → on / off → copy → remove.
    /// </summary>
    [Fact]
    public void Menu_ShouldSplitIntoSectionsPerTarget_InTheFixedOrder_WhenEverythingIsPlaced()
    {
        var row = Row(Key, 0, "x") with { Wait = TimeSpan.FromMilliseconds(250), Note = "look here" };

        var sections = StatementOperations.Menu(Statement, row, RequestOrigin.ObservationSets);

        Assert.Equal(
            [
                (typeof(StatementOperationTarget), true, "ShowInCode FilterTraceLogHere EditNote CopyLocation RemoveNote"),
                (typeof(TracepointOperationTarget), true, "Watch SkipLocals TurnTracepointOff RemoveTracepoint"),
                (typeof(WaitpointOperationTarget), true, "WaitLength RemoveWaitpoint"),
                (typeof(StatementOperationTarget), false, "RemoveAllFromStatement"),
            ],
            sections.Select(section => (section.Target.GetType(), section.Headed, string.Join(" ", section.Items.Select(item => item.Kind)))));
        Assert.All(sections, section => Assert.Equal(Statement, ObjectOperations.StatementOf(section.Target)));
    }

    /// <summary>The content of a section is the same as the menu of the target itself (the right-click menu of a gutter mark = the value recording section of the statement menu).</summary>
    [Fact]
    public void Section_ShouldEqualTheTargetsOwnMenu()
    {
        var row = Row(Key, 0, "x") with { Wait = Timeout.InfiniteTimeSpan, Note = "look here" };
        var sections = StatementOperations.Menu(Statement, row, RequestOrigin.Code);

        foreach (var placed in new OperationTarget[] { new TracepointOperationTarget(Statement), new WaitpointOperationTarget(Statement) })
        {
            var own = Assert.Single(StatementOperations.Menu(placed, row, RequestOrigin.Code));
            Assert.Equal(own.Items, sections.Single(section => section.Target == placed).Items);
        }

        // The note has no section. The items of the menu of the note itself (right-click on the note) are also in the statement section.
        var note = Assert.Single(StatementOperations.Menu(new NoteOperationTarget(Statement), row, RequestOrigin.Code));
        Assert.Equal([OperationKind.EditNote, OperationKind.RemoveNote], note.Items.Select(item => item.Kind));
        Assert.DoesNotContain(sections, section => section.Target is NoteOperationTarget);
        Assert.All(note.Items, item => Assert.Contains(item, sections[0].Items));
    }

    /// <summary>No menu is made for a target that is not placed (the value recording of a row without one, an expression not in the row).</summary>
    [Fact]
    public void Menu_ShouldBeEmpty_ForATargetThatIsNotPlaced()
    {
        var waitOnly = WaitRow(Key, 0, Timeout.InfiniteTimeSpan);

        Assert.Empty(StatementOperations.Menu(new TracepointOperationTarget(Statement), waitOnly, RequestOrigin.Code));
        Assert.Empty(StatementOperations.Menu(new NoteOperationTarget(Statement), waitOnly, RequestOrigin.Code));
        Assert.Empty(StatementOperations.Menu(new ExpressionOperationTarget(Statement, "order.Total"), Row(Key, 0, "order.Count"), RequestOrigin.Values));
    }

    /// <summary>The menu of an expression: `Edit…`, `Extent…`, `Copy`, `Remove` (edit → copy → remove). An expression does not become a section of the statement menu.</summary>
    [Fact]
    public void Expression_ShouldOfferEditExtentCopyAndRemove_AndNotBeASectionOfTheStatement()
    {
        var row = Row(Key, 0, "order.Total", "order.Count");

        var own = Assert.Single(StatementOperations.Menu(new ExpressionOperationTarget(Statement, "order.Total"), row, RequestOrigin.ObservationSets));

        Assert.Equal(
            [
                (OperationKind.EditExpression, OperationGroup.Edit),
                (OperationKind.ExpressionExtent, OperationGroup.Edit),
                (OperationKind.CopyExpression, OperationGroup.Copy),
                (OperationKind.RemoveExpression, OperationGroup.Remove),
            ],
            own.Items.Select(item => (item.Kind, item.Group)));
        Assert.DoesNotContain(StatementOperations.Menu(Statement, row, RequestOrigin.ObservationSets), section => section.Target is ExpressionOperationTarget);
    }

    /// <summary>An off value recording shows `Turn on` (only the one possible now). If there is a value recording, the entry for choosing expressions (`Watch…`) moves to the value recording section.</summary>
    [Fact]
    public void Tracepoint_ShouldOfferTurnOn_WhenOff_AndOwnTheWatch()
    {
        var row = Row(Key, 0);
        row = row with { Trace = row.Trace! with { Enabled = false } };

        var sections = StatementOperations.Menu(Statement, row, RequestOrigin.Code);
        var statementKinds = sections[0].Items.Select(item => item.Kind).ToList();
        var traceKinds = sections.Single(section => section.Target is TracepointOperationTarget).Items.Select(item => item.Kind).ToList();

        Assert.Contains(OperationKind.TurnTracepointOn, traceKinds);
        Assert.DoesNotContain(OperationKind.TurnTracepointOff, traceKinds);
        Assert.Contains(OperationKind.Watch, traceKinds);
        Assert.DoesNotContain(OperationKind.Watch, statementKinds);
        Assert.DoesNotContain(OperationKind.AddTracepoint, statementKinds);
    }

    /// <summary>A value recording that does not take Locals shows `Record locals` (as with `Turn off` / `Turn on`, only the one possible now. It comes before on / off).</summary>
    [Fact]
    [Trait("Spec", "Spec.Trace.LocalsCanBeLeftOut")]
    public void Tracepoint_ShouldOfferRecordLocals_WhenLocalsAreSkipped()
    {
        var row = Row(Key, 0);
        row = row with { Trace = row.Trace! with { RecordLocals = false } };

        var section = Assert.Single(StatementOperations.Menu(new TracepointOperationTarget(Statement), row, RequestOrigin.Code));

        Assert.Equal(
            [
                (OperationKind.Watch, OperationGroup.Add),
                (OperationKind.RecordLocals, OperationGroup.Toggle),
                (OperationKind.TurnTracepointOff, OperationGroup.Toggle),
                (OperationKind.RemoveTracepoint, OperationGroup.Remove),
            ],
            section.Items.Select(item => (item.Kind, item.Group)));
    }

    /// <summary>A menu opened in Code does not show `Show in Code` (it is already there). The rest is the same.</summary>
    [Fact]
    public void For_ShouldDropShowInCode_WhenOpenedInCode()
    {
        var fromCode = StatementOperations.For(null, RequestOrigin.Code, hasPlace: true).Select(item => item.Kind).ToList();
        var fromSets = StatementOperations.For(null, RequestOrigin.ObservationSets, hasPlace: true).Select(item => item.Kind).ToList();

        Assert.DoesNotContain(OperationKind.ShowInCode, fromCode);
        Assert.Equal(fromSets.Where(kind => kind != OperationKind.ShowInCode), fromCode);
    }

    /// <summary>A statement not in the focused run (it has no location) does not show go and copy. Place and remove are possible.</summary>
    [Fact]
    public void Menu_ShouldDropGoAndCopy_WhenTheStatementHasNoPlaceInTheRun()
    {
        var unplaced = Statement with { Place = null };

        var groups = StatementOperations.Menu(unplaced, WaitRow(Key, 0, Timeout.InfiniteTimeSpan), RequestOrigin.ObservationSets)
            .SelectMany(section => section.Items).Select(item => item.Group).Distinct().ToList();

        Assert.DoesNotContain(OperationGroup.Go, groups);
        Assert.DoesNotContain(OperationGroup.Copy, groups);
        Assert.Contains(OperationGroup.Remove, groups);
    }

    /// <summary>
    /// `Remove all from this statement` is only for when 2 or more kinds are placed (with 1 kind, it is the same as the item that removes that one).
    /// Items that also delete expressions (removing a value recording with expressions, remove all) have the danger mark.
    /// </summary>
    [Fact]
    public void Menu_ShouldOfferRemoveAll_OnlyWhenTwoOrMoreKindsArePlaced_AndMarkDanger_WhenExpressionsGo()
    {
        static IReadOnlyList<OperationItem> Removes(ObservationSetRow row) =>
            [.. StatementOperations.Menu(Statement, row, RequestOrigin.Code).SelectMany(section => section.Items).Where(item => item.Group == OperationGroup.Remove)];

        var onlyTrace = Removes(Row(Key, 0, "x"));
        var traceAndWait = Removes(Row(Key, 0, "x") with { Wait = Timeout.InfiniteTimeSpan });
        var noExpressions = Removes(Row(Key, 0) with { Wait = Timeout.InfiniteTimeSpan });

        Assert.Equal([(OperationKind.RemoveTracepoint, true)], onlyTrace.Select(item => (item.Kind, item.IsDanger)));
        Assert.Equal(
            [(OperationKind.RemoveTracepoint, true), (OperationKind.RemoveWaitpoint, false), (OperationKind.RemoveAllFromStatement, true)],
            traceAndWait.Select(item => (item.Kind, item.IsDanger)));
        Assert.DoesNotContain(noExpressions, item => item.IsDanger);
    }
}
