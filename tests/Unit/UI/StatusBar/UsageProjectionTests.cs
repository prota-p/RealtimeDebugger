using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Domain.Models.Usage;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.StatusBar;

/// <summary>How the usage item and popover are made (the numbers of reference/observation-usage.md, into one in the status bar and 4 groups).</summary>
public sealed class UsageProjectionTests
{
    private static readonly DateTimeOffset ReadAt = DateTimeOffset.UnixEpoch;

    /// <summary>The item is the highest % among the hits and data of all live runs, with its name.</summary>
    [Fact]
    public void Build_ShouldShowTheHighestAmountAcrossLiveRuns()
    {
        var busy = RunWith(Usage(hits: 492, bytes: 840));
        var other = RunWith(Usage(hits: 2_048));

        var item = UsageProjection.Build([busy, other], CreateFocus()).Item;

        Assert.Equal((84, UsageKind.Data, UsageLevel.Warning), (item.Percent, item.Kind, item.Level));
    }

    /// <summary>Warning at 80% or more, loss at 100% or more. The % is rounded down, so the shown number and the color boundary do not disagree.</summary>
    [Theory]
    [InlineData(3_276, 79, UsageLevel.Normal)]
    [InlineData(3_277, 80, UsageLevel.Warning)]
    [InlineData(4_095, 99, UsageLevel.Warning)]
    [InlineData(4_096, 100, UsageLevel.Over)]
    [InlineData(5_000, 122, UsageLevel.Over)]
    public void Build_ShouldColorAtEightyAndHundredPercent(long hits, int percent, UsageLevel level)
    {
        var view = UsageProjection.Build([RunWith(Usage(hits: hits))], CreateFocus());

        Assert.Equal((percent, level), (view.Item.Percent, view.Item.Level));
        var meter = Assert.Single(view.Runs).Hits;
        Assert.Equal((percent, level, hits, 4_096L), (meter.Percent, meter.Level, meter.Used, meter.Limit));
    }

    /// <summary>The send cycle causes no loss, so it is a candidate only while it exceeds 100%, and its color goes no further than warning.</summary>
    [Fact]
    public void Build_ShouldCountTheCycle_OnlyWhileItIsOver_AndStopAtWarning()
    {
        var within = UsageProjection.Build([RunWith(Usage(hits: 410, cycleMicros: 99_000))], CreateFocus());
        Assert.Equal((10, UsageKind.Hits, UsageLevel.Normal), (within.Item.Percent, within.Item.Kind, within.Item.Level));
        Assert.False(Assert.Single(within.Runs).Cycle.IsOver);

        var over = UsageProjection.Build([RunWith(Usage(hits: 410, cycleMicros: 130_000))], CreateFocus());
        Assert.Equal((130, UsageKind.Cycle, UsageLevel.Warning), (over.Item.Percent, over.Item.Kind, over.Item.Level));
        Assert.True(Assert.Single(over.Runs).Cycle.IsOver);
    }

    /// <summary>If no run has usage (an ended run has no usage), the item is `–` and the popover is empty.</summary>
    [Fact]
    public void Build_ShouldShowNothing_WhenNoRunHasUsage()
    {
        var notYet = new UiProjectStateBuilder().WithFile("A.cs").Build();
        var ended = RunWith(Usage(hits: 4_096));
        ended.MarkTerminated();

        var view = UsageProjection.Build([notYet, ended], CreateFocus());

        Assert.Equal(UsageStatusItem.None, view.Item);
        Assert.Empty(view.Runs);
    }

    /// <summary>`back` gives the seconds of the shortest project, only while the memory of value recording shortens the time that can be seeked back.</summary>
    [Fact]
    public void Build_ShouldAddBack_OnlyWhileMemoryShortensTheSeekBack()
    {
        var filling = RunWith(Usage(seekBack: [SeekBack(60, SeekBackShortenedBy.NotYetFull)]));
        Assert.Null(UsageProjection.Build([filling], CreateFocus()).Item.BackSeconds);

        var full = RunWith(Usage(seekBack: [SeekBack(200, SeekBackShortenedBy.Memory), SeekBack(150, SeekBackShortenedBy.Memory), SeekBack(30, SeekBackShortenedBy.NotYetFull)]));
        Assert.Equal(150, UsageProjection.Build([full, filling], CreateFocus()).Item.BackSeconds);
    }

    /// <summary>Shows "how far back it could go" only while not yet full: current seconds × limit ÷ amount used, up to the length of the window.</summary>
    [Fact]
    public void Build_ShouldEstimateHowFarTheScreenCanGo_CappedAtTheWindow()
    {
        var view = UsageProjection.Build(
            [
                RunWith(Usage(seekBack:
                [
                    SeekBack(60, SeekBackShortenedBy.NotYetFull, memoryUsed: 30, memoryLimit: 64),
                    SeekBack(200, SeekBackShortenedBy.NotYetFull, memoryUsed: 10, memoryLimit: 100),
                    SeekBack(5, SeekBackShortenedBy.NotYetFull, memoryUsed: 0, memoryLimit: 100),
                    SeekBack(200, SeekBackShortenedBy.Memory, memoryUsed: 100, memoryLimit: 100),
                    SeekBack(310, shortenedBy: null, memoryUsed: 50, memoryLimit: 100),
                ])),
            ],
            CreateFocus());

        var expected = new (UsageScreenState, double?)[]
        {
            (UsageScreenState.Filling, 128),
            (UsageScreenState.Filling, 300),
            (UsageScreenState.Filling, null),
            (UsageScreenState.MemoryFull, null),
            (UsageScreenState.Full, null),
        };
        Assert.Equal(expected, Assert.Single(view.Runs).SeekBack.Select(line => (line.State, line.AtMostSeconds)));
    }

    /// <summary>Only projects that are writing files have the files line, and it tells the reason only when cut by size and shortened. The name is put at the head only when there are several projects.</summary>
    [Fact]
    public void Build_ShouldDescribeTheFiles_AndNameProjectsOnlyWhenThereAreSeveral()
    {
        var view = UsageProjection.Build(
            [
                RunWith(Usage(seekBack:
                [
                    SeekBack(60, null, files: new SessionFileSeekBack(95, 600, SeekBackShortenedBy.FileSize), project: "src/App"),
                    SeekBack(60, null, files: new SessionFileSeekBack(40, 600, SeekBackShortenedBy.NotYetFull), project: "src/Lib"),
                    SeekBack(60, null, project: "src/Tool"),
                ])),
            ],
            CreateFocus());

        var lines = Assert.Single(view.Runs).SeekBack;
        Assert.Equal(["src/App", "src/Lib", "src/Tool"], lines.Select(line => line.ProjectLabel));
        Assert.Equal(new UsageFilesLine(95, 600, ShortenedBySize: true), lines[0].Files);
        Assert.Equal(new UsageFilesLine(40, 600, ShortenedBySize: false), lines[1].Files);
        Assert.Null(lines[2].Files);

        var single = UsageProjection.Build([RunWith(Usage(seekBack: [SeekBack(60, null, project: "src/App")]))], CreateFocus());
        Assert.Null(Assert.Single(Assert.Single(single.Runs).SeekBack).ProjectLabel);
    }

    /// <summary>
    /// The rows of heavy Tracepoints stay in the order they arrived (largest amount first). The share of the amount is the share in the total of the listed rows, and the breakdown is the shares of expressions → Locals in the amount of the statement.
    /// The place is looked up from the Map (file name:line, member name), and a statement not in the Map has no place (no destination to jump to).
    /// </summary>
    [Fact]
    public void Build_ShouldListTracepointsInOrder_WithShares_AndPlacesFromTheMap()
    {
        var run = new UiProjectStateBuilder()
            .WithFile(@"Domain\Order.cs")
            .WithMethod(fileIndex: 0, "Shop.Domain.Order.Place(int)", statementId: 0)
            .WithMethod(fileIndex: 0, "Shop.Domain.Order.Cancel()", statementId: 1)
            .WithStatement(fileIndex: 0, startLine: 42, endLine: 42, methodIndex: 0)
            .WithStatement(fileIndex: 0, startLine: 17, endLine: 17, methodIndex: 1)
            .Build();
        var buildId = run.Projects.Single().BuildId;
        run.ApplyUsage(
            Usage(statements:
            [
                Statement(buildId, 0, bytes: 7_100, localsBytes: 400, hits: 120, new WatchExpressionUsage("History", 6_700)),
                Statement(buildId, 1, bytes: 2_200, localsBytes: 2_200, hits: 40),
                Statement(buildId, 99, bytes: 700, localsBytes: 700, hits: 3),
            ]),
            ReadAt);

        var rows = Assert.Single(UsageProjection.Build([run], CreateFocus()).Runs).Statements;

        Assert.Equal([(0, 71, 120), (1, 22, 40), (99, 7, 3)], rows.Select(row => (row.StatementId, row.DataPercent, row.Hits)));
        Assert.Equal(new UsageStatementPlace(0, "Order.cs", 42, "Place", "Shop.Domain.Order.Place(int)"), rows[0].Place);
        Assert.Equal("Cancel", rows[1].Place!.MethodName);
        Assert.Null(rows[2].Place);
        Assert.Equal([new UsageShare("History", 94), new UsageShare(null, 6)], rows[0].Detail);
    }

    /// <summary>The popover has one block per run, with the run of the Focus first.</summary>
    [Fact]
    public void Build_ShouldPutTheFocusedRunFirst()
    {
        var first = RunWith(Usage(hits: 1));
        var focused = RunWith(Usage(hits: 2));
        var focus = CreateFocus();
        focus.SelectFile(focused.RunId, focused.Projects.Single().BuildId, fileIndex: 0);

        var view = UsageProjection.Build([first, focused], focus);

        Assert.Equal([focused.RunId, first.RunId], view.Runs.Select(block => block.RunId));
    }

    private static RunState RunWith(ObservationUsageSummary usage)
    {
        var run = new UiProjectStateBuilder().WithFile("A.cs").Build();
        run.ApplyUsage(usage, ReadAt);
        return run;
    }

    /// <summary>Usage with a trace event limit of 4,096, a limit of 1,000 bytes per message, and a cycle of 100 ms.</summary>
    internal static ObservationUsageSummary Usage(
        long hits = 0,
        long? bytes = null,
        long cycleMicros = 8_000,
        ThreadCaptureUsage? thread = null,
        IReadOnlyList<SeekBackUsage>? seekBack = null,
        IReadOnlyList<StatementUsage>? statements = null) =>
        new(
            WindowSeconds: 3,
            new UsageAmount(hits, 4_096),
            bytes is { } used ? new UsageAmount(used, 1_000) : null,
            new CycleUsage(cycleMicros, 100_000),
            thread,
            seekBack ?? [],
            statements ?? []);

    private static SeekBackUsage SeekBack(
        double seconds,
        SeekBackShortenedBy? shortenedBy,
        long memoryUsed = 1,
        long memoryLimit = 100,
        SessionFileSeekBack? files = null,
        string? project = "src/App") =>
        new(project, Guid.NewGuid(), seconds, WindowSeconds: 300, shortenedBy, new UsageAmount(memoryUsed, memoryLimit), files);

    internal static StatementUsage Statement(Guid buildId, int statementId, long bytes, long localsBytes, int hits, params WatchExpressionUsage[] watchExpressions) =>
        new("src/App", buildId, statementId, hits, CaptureMicros: 900_000, LongestCaptureMicros: 400, bytes, localsBytes, watchExpressions);

    private static FocusState CreateFocus() => new(NullLogger<FocusState>.Instance);
}
