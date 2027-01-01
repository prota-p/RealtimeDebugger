using RealtimeDebugger.Observation.Domain.Models.Usage;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.UI.Projections;

/// <summary>The name of the amount shown as the single one in the status bar.</summary>
public enum UsageKind
{
    /// <summary>The number of trace events per cycle (when exceeded, hits are lost).</summary>
    Hits,

    /// <summary>The size of one tick message (when exceeded, hits are lost).</summary>
    Data,

    /// <summary>The time of the send cycle (nothing is lost even when exceeded. A candidate only while above 100%).</summary>
    Cycle,
}

/// <summary>The level of usage.</summary>
public enum UsageLevel
{
    /// <summary>No run has usage.</summary>
    None,

    Normal,

    /// <summary>80% or more.</summary>
    Warning,

    /// <summary>100% or more (loss occurs). The send cycle never goes up to this level.</summary>
    Over,
}

/// <summary>The groups of the popover (divided by the questions of the person looking).</summary>
public enum UsageGroup
{
    /// <summary>Whether everything is captured without loss.</summary>
    Room,

    /// <summary>How much the app is being slowed down.</summary>
    Slowdown,

    /// <summary>How far back one can go.</summary>
    SeekBack,

    /// <summary>Which ones are heavy.</summary>
    Statements,
}

/// <summary>The usage item of the status bar.</summary>
/// <param name="Percent">The % of the highest amount (decimals are truncated). Null if no run has usage.</param>
/// <param name="BackSeconds">The seconds of the shortest project, only while the time one can go back is shortened by the memory for value recording.</param>
public sealed record UsageStatusItem(UsageLevel Level, int? Percent, UsageKind? Kind, double? BackSeconds)
{
    public static readonly UsageStatusItem None = new(UsageLevel.None, null, null, null);
}

/// <summary>The usage item and the content of the popover (one block per run. The run of the Focus comes first).</summary>
public sealed record UsageView(UsageStatusItem Item, IReadOnlyList<UsageRunBlock> Runs)
{
    public static readonly UsageView Empty = new(UsageStatusItem.None, []);
}

/// <summary>One run's part of the popover (four groups).</summary>
/// <param name="Data">The size of one tick message. Null if there was no tick with trace events during the observed period.</param>
/// <param name="BusiestThread">The thread that spent the most time capturing values. Null if there are no hits.</param>
public sealed record UsageRunBlock(
    Guid RunId,
    string RunLabel,
    double WindowSeconds,
    UsageMeter Hits,
    UsageMeter? Data,
    UsageThreadLine? BusiestThread,
    UsageCycleLine Cycle,
    IReadOnlyList<UsageSeekBackLine> SeekBack,
    IReadOnlyList<UsageStatementRow> Statements);

/// <summary>An amount that causes loss when exceeded (shows a bar).</summary>
public sealed record UsageMeter(int Percent, UsageLevel Level, long Used, long Limit);

/// <summary>The ratio of time an app thread spent capturing values (there is no limit, so neither a bar nor a color).</summary>
public sealed record UsageThreadLine(int ThreadId, int Percent);

/// <summary>The time of the send cycle. The warning color while <paramref name="IsOver"/>.</summary>
public sealed record UsageCycleLine(long UsedMicros, long LimitMicros, int Percent, bool IsOver);

/// <summary>How far back one can go with the in-memory record that the screen and the Control API read.</summary>
public enum UsageScreenState
{
    /// <summary>It has not yet run for the length of the window (shows an estimate).</summary>
    Filling,

    /// <summary>The memory limit has been hit, and the oldest records are being discarded.</summary>
    MemoryFull,

    /// <summary>The window is full.</summary>
    Full,
}

/// <summary>The time one can go back for one project (the screen and the files).</summary>
/// <param name="ProjectLabel">The name shown at the head of the row, only when the run has several projects.</param>
/// <param name="AtMostSeconds">The estimate while not full (current seconds × limit ÷ used amount. Up to the length of the window). Null if the used amount is 0.</param>
/// <param name="Files">The time one can go back with the session's trace-log files. Null if they are not written.</param>
public sealed record UsageSeekBackLine(
    Guid BuildId,
    string? ProjectLabel,
    UsageScreenState State,
    double Seconds,
    double WindowSeconds,
    double? AtMostSeconds,
    long MemoryUsed,
    long MemoryLimit,
    UsageFilesLine? Files);

/// <summary>The time one can go back with the files. <paramref name="ShortenedBySize"/> means it is shorter than the window because it was cut by size.</summary>
public sealed record UsageFilesLine(double Seconds, double WindowSeconds, bool ShortenedBySize);

/// <summary>The row of a heavy Tracepoint (the Tracepoint itself. Clicking goes to the statement).</summary>
/// <param name="Place">The place of the statement. Null for a statement not in the Map (nowhere to jump).</param>
/// <param name="DataPercent">The ratio to the total amount of the listed rows.</param>
/// <param name="Detail">The ratios to the amount of the statement, per expression → Locals.</param>
public sealed record UsageStatementRow(
    Guid RunId,
    Guid BuildId,
    int StatementId,
    UsageStatementPlace? Place,
    int Hits,
    int DataPercent,
    long CaptureMicros,
    long LongestCaptureMicros,
    IReadOnlyList<UsageShare> Detail);

/// <summary>The place of a statement (file name:line, and the short method name).</summary>
public sealed record UsageStatementPlace(int FileIndex, string FileName, int Line, string MethodName, string FullMethodName);

/// <summary>One item in the breakdown of a statement's amount. Locals if <paramref name="Expression"/> is null.</summary>
public sealed record UsageShare(string? Expression, int Percent);

/// <summary>
/// The usage of live runs → the status bar item and the popover (reference/observation-usage.md). The numbers are the present of the whole debugger and do not follow the time position of the Focus.
/// </summary>
internal static class UsageProjection
{
    private const int WarningPercent = 80;
    private const int OverPercent = 100;

    public static UsageView Build(IReadOnlyList<RunState> runs, FocusState focus)
    {
        var withUsage = runs
            .Where(run => run.Usage is not null)
            .OrderBy(run => run.RunId == focus.RunId ? 0 : 1)
            .Select(run => (Run: run, Usage: run.Usage!))
            .ToList();

        if (withUsage.Count == 0)
        {
            return UsageView.Empty;
        }

        return new UsageView(ItemOf(withUsage.Select(entry => entry.Usage)), [.. withUsage.Select(entry => BlockOf(entry.Run, entry.Usage))]);
    }

    private static UsageStatusItem ItemOf(IEnumerable<ObservationUsageSummary> usages)
    {
        (int Percent, UsageKind Kind)? highest = null;
        double? back = null;
        foreach (var usage in usages)
        {
            Consider(PercentOf(usage.TraceEvents.Used, usage.TraceEvents.Limit), UsageKind.Hits);
            if (usage.TickBytes is { } bytes)
            {
                Consider(PercentOf(bytes.Used, bytes.Limit), UsageKind.Data);
            }

            // The send cycle causes no loss, so it becomes a candidate only while it fails to send once per 100 ms.
            var cycle = PercentOf(usage.Cycle.UsedMicros, usage.Cycle.LimitMicros);
            if (cycle >= OverPercent)
            {
                Consider(cycle, UsageKind.Cycle);
            }

            foreach (var seekBack in usage.SeekBack)
            {
                if (seekBack.ShortenedBy == SeekBackShortenedBy.Memory && (back is null || seekBack.Seconds < back))
                {
                    back = seekBack.Seconds;
                }
            }
        }

        var (percent, kind) = highest!.Value;
        return new UsageStatusItem(LevelOf(percent, kind), percent, kind, back);

        void Consider(int percent, UsageKind kind)
        {
            if (highest is null || percent > highest.Value.Percent)
            {
                highest = (percent, kind);
            }
        }
    }

    private static UsageRunBlock BlockOf(RunState run, ObservationUsageSummary usage) =>
        new(
            run.RunId,
            run.DisplayName,
            usage.WindowSeconds,
            MeterOf(usage.TraceEvents, UsageKind.Hits),
            usage.TickBytes is { } bytes ? MeterOf(bytes, UsageKind.Data) : null,
            usage.BusiestThread is { } thread ? new UsageThreadLine(thread.ThreadId, PercentOf(thread.CaptureMicros, thread.WallMicros)) : null,
            CycleOf(usage.Cycle),
            [.. usage.SeekBack.Select(seekBack => SeekBackOf(run, seekBack, showProject: usage.SeekBack.Count > 1))],
            StatementsOf(run, usage.HeaviestStatements));

    private static UsageMeter MeterOf(UsageAmount amount, UsageKind kind)
    {
        var percent = PercentOf(amount.Used, amount.Limit);
        return new UsageMeter(percent, LevelOf(percent, kind), amount.Used, amount.Limit);
    }

    private static UsageCycleLine CycleOf(CycleUsage cycle)
    {
        var percent = PercentOf(cycle.UsedMicros, cycle.LimitMicros);
        return new UsageCycleLine(cycle.UsedMicros, cycle.LimitMicros, percent, percent >= OverPercent);
    }

    private static UsageLevel LevelOf(int percent, UsageKind kind) =>
        percent >= OverPercent ? (kind == UsageKind.Cycle ? UsageLevel.Warning : UsageLevel.Over)
        : percent >= WarningPercent ? UsageLevel.Warning
        : UsageLevel.Normal;

    private static UsageSeekBackLine SeekBackOf(RunState run, SeekBackUsage seekBack, bool showProject)
    {
        var state = seekBack.ShortenedBy switch
        {
            SeekBackShortenedBy.Memory => UsageScreenState.MemoryFull,
            SeekBackShortenedBy.NotYetFull => UsageScreenState.Filling,
            _ => UsageScreenState.Full,
        };
        var memory = seekBack.TraceMemory;
        double? atMost = state == UsageScreenState.Filling && memory.Used > 0
            ? Math.Min(seekBack.Seconds * memory.Limit / memory.Used, seekBack.WindowSeconds)
            : null;
        var files = seekBack.SessionFiles is { } sessionFiles
            ? new UsageFilesLine(sessionFiles.Seconds, sessionFiles.WindowSeconds, sessionFiles.ShortenedBy == SeekBackShortenedBy.FileSize)
            : null;
        var label = showProject ? seekBack.Project ?? run.FindProject(seekBack.BuildId)?.ProjectName : null;

        return new UsageSeekBackLine(seekBack.BuildId, label, state, seekBack.Seconds, seekBack.WindowSeconds, atMost, memory.Used, memory.Limit, files);
    }

    private static IReadOnlyList<UsageStatementRow> StatementsOf(RunState run, IReadOnlyList<StatementUsage> statements)
    {
        var total = statements.Sum(statement => statement.Bytes);
        return [.. statements.Select(statement => new UsageStatementRow(
            run.RunId,
            statement.BuildId,
            statement.StatementId,
            PlaceOf(run, statement.BuildId, statement.StatementId),
            statement.Hits,
            ShareOf(statement.Bytes, total),
            statement.CaptureMicros,
            statement.LongestCaptureMicros,
            [
                .. statement.WatchExpressions.Select(watchExpression => new UsageShare(watchExpression.Expression, ShareOf(watchExpression.Bytes, statement.Bytes))),
                new UsageShare(null, ShareOf(statement.LocalsBytes, statement.Bytes)),
            ]))];
    }

    private static UsageStatementPlace? PlaceOf(RunState run, Guid buildId, int statementId)
    {
        var map = run.FindProject(buildId)?.InstrumentationMap;
        if (map is null || (uint)statementId >= (uint)map.StatementMappings.Count)
        {
            return null;
        }

        var statement = map.StatementMappings[statementId];
        if ((uint)statement.FileId >= (uint)map.FileMappings.Count)
        {
            return null;
        }

        var file = map.FileMappings[statement.FileId];
        var method = (uint)statement.MethodId < (uint)file.MethodMappings.Count ? file.MethodMappings[statement.MethodId].MethodName : string.Empty;
        return new UsageStatementPlace(statement.FileId, TraceLogPlaceText.FileName(file.FileRelativePath), statement.Span.StartLine, MemberNameOf(method), method);
    }

    // The list is narrow, so a method is only its member name (parameters and containing types are dropped). The full text is on hover.
    private static string MemberNameOf(string methodName)
    {
        var paren = methodName.IndexOf('(');
        var head = paren < 0 ? methodName : methodName[..paren];
        return head[(head.LastIndexOf('.') + 1)..];
    }

    // The % of the limit is truncated (so that the shown number and the color never disagree at the 80% and 100% boundaries).
    private static int PercentOf(long used, long limit) =>
        limit <= 0 ? 0 : (int)Math.Min(int.MaxValue, Math.Floor(used * 100.0 / limit));

    private static int ShareOf(long part, long whole) =>
        whole <= 0 ? 0 : (int)Math.Round(part * 100.0 / whole, MidpointRounding.AwayFromZero);
}
