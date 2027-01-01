using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Observation.Application.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Tests.Unit.Observation.Registration;

namespace RealtimeDebugger.Tests.Unit.Observation.ObservationConfiguration;

/// <summary>
/// The rules for fitting the current set to one build: only the rows of the current set are sent, the order of the expressions,
/// rows for the same statement in one set are Invalid, a trace that is switched off is not reported, an anchor mismatch is Unbound.
/// </summary>
public sealed class ObservationConfigurationBindingJudgeTests
{
    private const string ProjectStableKey = ObservedProcessBuilder.DefaultProjectStableKey;

    [Fact]
    public void Judge_ShouldSendOnlyTheRowsOfTheCurrentSet()
    {
        var binding = Judge(
            Set("human", Row(ProjectStableKey, 1).OnBuilder(), Row(ProjectStableKey, 3).OnBuilder()),
            Set("ai-probe", Row(ProjectStableKey, 3, "x").OnBuilder(), Row(ProjectStableKey, 5).OnBuilder(), WaitRow(ProjectStableKey, 6, TimeSpan.FromMilliseconds(10)).OnBuilder()));

        // Rows of a set that is not the current set can be placed, but are neither sent nor reported in the binding results.
        Assert.Equal(0b1010, Assert.Single(binding.TracepointBits));
        Assert.Equal([1, 3], binding.TracepointResults.Select(result => result.StatementId));
        Assert.All(binding.TracepointResults, result => Assert.Equal(ObservationConfigurationEntryBindingStatus.Bound, result.Status));
        Assert.Empty(binding.WatchExpressionResults);
        Assert.Empty(binding.WaitPoints);
        Assert.Empty(binding.WaitPointResults);
    }

    [Fact]
    public void Judge_ShouldSendExpressions_InRowAndExpressionOrder()
    {
        var binding = Judge(Set("b", Row(ProjectStableKey, 3, "y", "z").OnBuilder(), Row(ProjectStableKey, 4, "x").OnBuilder()));

        Assert.Equal([(3, "y"), (3, "z"), (4, "x")], binding.WatchExpressions.Select(watchExpression => (watchExpression.StatementId, watchExpression.WatchExpression.Expression)));
        Assert.Equal(
            [(3, "y"), (3, "z"), (4, "x")],
            binding.WatchExpressionResults.Select(result => (result.StatementId, result.Expression!)));
        Assert.All(binding.WatchExpressionResults, result => Assert.Equal(ObservationConfigurationEntryBindingStatus.Bound, result.Status));
    }

    [Fact]
    public void Judge_ShouldMarkBothRowsInvalid_WhenTheCurrentSetHasTwoRowsForTheSameStatement()
    {
        var binding = Judge(
            Set("broken", Row(ProjectStableKey, 3, "a").OnBuilder(), WaitRow(ProjectStableKey, 3, TimeSpan.FromMilliseconds(10)).OnBuilder(), Row(ProjectStableKey, 4).OnBuilder()));

        var broken = binding.TracepointResults.Where(result => result.StatementId == 3)
            .Concat(binding.WatchExpressionResults)
            .Concat(binding.WaitPointResults)
            .ToList();
        Assert.Equal(3, broken.Count);
        Assert.All(broken, result =>
        {
            Assert.Equal(ObservationConfigurationEntryBindingStatus.Invalid, result.Status);
            Assert.Contains("duplicate row for StatementId 3 in set 'broken'", result.Reason);
        });
        Assert.Empty(binding.WatchExpressions);
        Assert.Empty(binding.WaitPoints);
        // The other statements of the same set stay alive.
        Assert.Equal(ObservationConfigurationEntryBindingStatus.Bound, Assert.Single(binding.TracepointResults, result => result.StatementId == 4).Status);
        Assert.Equal(0b1_0000, Assert.Single(binding.TracepointBits));
    }

    [Fact]
    public void Judge_ShouldLeaveOutSwitchedOffTraces()
    {
        var binding = Judge(
            Set("current", Row(ProjectStableKey, 3, "y").OnBuilder() with { Trace = TraceIntent.Of("y") with { Enabled = false } }, Row(ProjectStableKey, 4).OnBuilder() with { Trace = new TraceIntent(Enabled: false, []) }));

        // A trace that is switched off is neither sent nor reported in the binding results (Bound means "could be put into the form to send").
        Assert.Equal(0, Assert.Single(binding.TracepointBits));
        Assert.Empty(binding.TracepointResults);
        Assert.Empty(binding.WatchExpressions);
        Assert.Empty(binding.WatchExpressionResults);
        Assert.Empty(binding.WaitPoints);
        Assert.Empty(binding.WaitPointResults);
    }

    [Fact]
    public void Judge_ShouldApplyTheWait_OfARowWithoutTraceOrWithASwitchedOffTrace()
    {
        // A wait takes effect independently of whether there is a trace and whether it is on or off.
        var binding = Judge(Set(
            "human",
            WaitRow(ProjectStableKey, 3, Timeout.InfiniteTimeSpan).OnBuilder(),
            WaitRow(ProjectStableKey, 5, TimeSpan.FromMilliseconds(20)).OnBuilder() with { Trace = new TraceIntent(Enabled: false, []) }));

        Assert.Empty(binding.TracepointResults);
        Assert.Equal([(3, Timeout.InfiniteTimeSpan), (5, TimeSpan.FromMilliseconds(20))], binding.WaitPoints.Select(waitPoint => (waitPoint.StatementId, waitPoint.Wait)));
        Assert.All(binding.WaitPointResults, result => Assert.Equal(ObservationConfigurationEntryBindingStatus.Bound, result.Status));
        Assert.Equal(2, binding.WaitPointResults.Count);
    }

    [Fact]
    public void Judge_ShouldIgnoreRowsOfOtherProjects()
    {
        var binding = Judge(Set("human", Row("other/Project", 3).OnBuilder()));

        Assert.Empty(binding.TracepointResults);
        Assert.Equal(0, Assert.Single(binding.TracepointBits));
    }

    [Fact]
    public void Judge_ShouldReportUnbound_WhenTheStatementIsOutsideTheMap()
    {
        var binding = Judge(Set("human", Row(ProjectStableKey, 10, "x").OnBuilder(), WaitRow(ProjectStableKey, 11, TimeSpan.FromMilliseconds(5)).OnBuilder()));

        Assert.All(
            binding.TracepointResults.Concat(binding.WatchExpressionResults).Concat(binding.WaitPointResults),
            result =>
            {
                Assert.Equal(ObservationConfigurationEntryBindingStatus.Unbound, result.Status);
                Assert.Contains("outside the instrumentation map", result.Reason);
            });
        Assert.Empty(binding.WatchExpressions);
        Assert.Empty(binding.WaitPoints);
    }

    [Fact]
    public void Judge_ShouldReportUnbound_WhenTheAnchorDoesNotMatchTheStatementOfThisBuild()
    {
        // Adding a statement before it shifts the numbers, and the statement with that number becomes a different one. Never attach to a different statement silently.
        var project = new ObservedProcessBuilder().WithProject(StatementAnchorTableTests.CheckoutMap).Build().Projects.Values.Single();
        project.StatementAnchors = StatementAnchorTable.Build(StatementAnchorTableTests.CheckoutMap, fileId => fileId == 0 ? StatementAnchorTableTests.CheckoutSource : null);
        var key = StatementAnchorTableTests.CheckoutMap.ProjectStableKey;
        var configuration = ObservationConfigurationTestData.CurrentObservationConfiguration(Set(
            "human",
            Row(key, 0) with { Anchor = project.StatementAnchors.AnchorOf(0) },
            Row(key, 2, "x") with { Anchor = project.StatementAnchors.AnchorOf(1) }));

        var binding = ObservationConfigurationBindingJudge.Judge(project, configuration);

        Assert.Equal(ObservationConfigurationEntryBindingStatus.Bound, binding.TracepointResults[0].Status);
        var shifted = binding.TracepointResults[1];
        Assert.Equal(ObservationConfigurationEntryBindingStatus.Unbound, shifted.Status);
        Assert.Contains("the anchor does not match StatementId 2 of this build", shifted.Reason);
        Assert.Equal(ObservationConfigurationEntryBindingStatus.Unbound, Assert.Single(binding.WatchExpressionResults).Status);
        Assert.Equal(0b1, Assert.Single(binding.TracepointBits));
    }

    [Fact]
    public void Judge_ShouldReportUnbound_WhenTheAnchorPointsToAnotherFile_OnABuildWithoutSource()
    {
        var binding = Judge(Set("human", Row(ProjectStableKey, 3)));

        var result = Assert.Single(binding.TracepointResults);
        Assert.Equal(ObservationConfigurationEntryBindingStatus.Unbound, result.Status);
        Assert.Contains("not in 'Any.cs'", result.Reason);
    }

    [Fact]
    public void Judge_ShouldApplyARowToEveryStatementOfItsPlace_AndReportItOnTheNamedStatement()
    {
        // A row that names init also applies to get at the same statement start (a positional property of a record). The binding result is one entry, for the named statement
        var (project, row) = RecordProject();
        var binding = ObservationConfigurationBindingJudge.Judge(project, ObservationConfigurationTestData.CurrentObservationConfiguration(
            Set("human", row(3, ["value"]) with { Wait = TimeSpan.FromMilliseconds(100) })));

        Assert.Equal(0b1100, Assert.Single(binding.TracepointBits));
        Assert.Equal([(2, "value"), (3, "value")], binding.WatchExpressions.Select(watchExpression => (watchExpression.StatementId, watchExpression.WatchExpression.Expression)));
        Assert.Equal([2, 3], binding.WaitPoints.Select(waitPoint => waitPoint.StatementId));
        Assert.Equal((3, ObservationConfigurationEntryBindingStatus.Bound), (Assert.Single(binding.TracepointResults).StatementId, binding.TracepointResults[0].Status));
        Assert.Equal(3, Assert.Single(binding.WatchExpressionResults).StatementId);
        Assert.Equal(3, Assert.Single(binding.WaitPointResults).StatementId);
    }

    [Fact]
    public void Judge_ShouldMarkBothRowsInvalid_WhenOneSetHasTwoRowsForTheSameStart()
    {
        // The primary ctor and the copy ctor on the name begin at the same position, so they share a statement start. Never pick one of them silently
        var (project, row) = RecordProject();
        var binding = ObservationConfigurationBindingJudge.Judge(project, ObservationConfigurationTestData.CurrentObservationConfiguration(Set("human", row(0, []), row(1, []))));

        Assert.All(binding.TracepointResults, result => Assert.Equal(ObservationConfigurationEntryBindingStatus.Invalid, result.Status));
        Assert.Contains("duplicate row for the statement start of StatementId 0 in set 'human' (also StatementId 1)", binding.TracepointResults[0].Reason);
        Assert.Equal(0, Assert.Single(binding.TracepointBits));
    }

    /// <summary>
    /// The form <c>record User(\n    int Id);</c>: 0 = copy ctor (`User`), 1 = primary ctor (from `User(` to `)`), 2 = get_Id, 3 = init_Id (both `int Id`).
    /// 0 and 1 share a statement start, and so do 2 and 3.
    /// </summary>
    private static (ObservedProject Project, Func<int, string[], ObservationSetRow> Row) RecordProject()
    {
        var map = InstrumentationMapFactory.Map(
            files: [InstrumentationMapFactory.File("User.cs", [
                InstrumentationMapFactory.Method("User.User(User)"), InstrumentationMapFactory.Method("User.User(int)", 1),
                InstrumentationMapFactory.Method("User.Id.get", 2), InstrumentationMapFactory.Method("User.Id.init", 3)])],
            statements:
            [
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 1, startColumn: 15, endColumn: 19),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 1, startLine: 1, endLine: 2, startColumn: 15, endColumn: 12),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 2, startLine: 2, startColumn: 5, endColumn: 11),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 3, startLine: 2, startColumn: 5, endColumn: 11),
            ]);
        var project = new ObservedProcessBuilder().WithProject(map).Build().Projects.Values.Single();
        // The source of this build is not delivered, so the anchor is compared only by file and method name
        return (project, (statementId, expressions) => Row(map.ProjectStableKey!, statementId, expressions) with
        {
            Anchor = new StatementAnchor("User.cs", map.FileMappings[0].MethodMappings[map.StatementMappings[statementId].MethodId].MethodName, AnyAnchor.Text, 0),
        });
    }

    private static ProjectBinding Judge(params ObservationSet[] sets)
    {
        var project = new ObservedProcessBuilder().WithProject(Guid.NewGuid(), statementCount: 10).Build().Projects.Values.Single();
        return ObservationConfigurationBindingJudge.Judge(project, ObservationConfigurationTestData.CurrentObservationConfiguration(sets[0], sets[1..]));
    }
}
