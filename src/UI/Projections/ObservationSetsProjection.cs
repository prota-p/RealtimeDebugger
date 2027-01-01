using System.Globalization;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Observation.Public.TraceValueExpressions;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.UI.Projections;

/// <summary>The position, in the Map of the run of the Focus, of the statement an entry points to (where a row click jumps to). A statement not in the Map (Unbound) has none.</summary>
public sealed record ObservationConfigurationLocation(Guid RunId, Guid BuildId, int FileIndex, string File, int Line, string Method, int StatementId);

/// <summary>The reason there is no judgment (splits the slot mark into as is, faint, and overlaid with a spinning mark).</summary>
public enum ObservationConfigurationUnjudged
{
    /// <summary>Not sent (the row's value recording is off, and there is no wait).</summary>
    NotSent,

    /// <summary>The run of the Focus does not have the project (also when no run is selected).</summary>
    NotInRun,

    /// <summary>Sent, and the project is there, but the report of the judgment has not arrived yet.</summary>
    Pending,
}

/// <summary>The target of a `Screenshot` (chosen in the popover). `window` is a fragment of the title and, optionally, the process name (both when chosen from the list of windows; when a title fragment is typed, the current name is carried over).</summary>
public sealed record ScreenshotTargetDraft(ScreenshotTargetKind Target, string? TitleContains, string? ProcessName = null);

/// <summary>The heading of the Observation Sets pane: the current set.</summary>
/// <param name="RowCount">The number of rows.</param>
/// <param name="Problems">The number of problems in the rows (Unbound, Invalid, compile rejection, in the focused run only).</param>
public sealed record ObservationSetHeading(string SetId, string Name, string? Note, int RowCount, int Problems);

/// <summary>One row of the `▾` list: the name of a set and its number of rows.</summary>
/// <param name="IsCurrent">Whether it is the current set.</param>
/// <param name="Problems">The number of problems. Only the rows of the current set have judgments, so only the current set has it (null for the others).</param>
public sealed record ObservationSetChoice(string SetId, string Name, int RowCount, bool IsCurrent, int? Problems);

/// <summary>One row of the current set with the judgment of the run of the Focus (binding, compile feedback) and the position applied.</summary>
/// <param name="HasTrace">Whether it has value recording (whether the value recording slot has a mark).</param>
/// <param name="IsTracing">Whether value recording is on.</param>
/// <param name="Wait">The length of the wait. Null if there is no wait.</param>
/// <param name="Expressions">The expressions of the value recording (in configuration order. Shown on the second line of the row). Holds the sequence of the configuration row as is (the same reference while the configuration does not change).</param>
/// <param name="Note">The note attached by a human / AI. The route pane shows it on the second line and edits it in place.</param>
/// <param name="Binding">The judgment of what is being sent. The worse of value recording and wait. Null if there is no judgment, and the reason is <paramref name="Unjudged"/>.</param>
/// <param name="Unjudged">The reason there is no judgment. Null when there is a judgment.</param>
/// <param name="TraceBinding">The judgment of the value recording (breakdown).</param>
/// <param name="WaitBinding">The judgment of the wait (breakdown).</param>
/// <param name="Builds">The number of builds with the same Key in the run of the Focus, and the number of those in effect. Has a value only when there are two or more ("M of N builds").</param>
/// <param name="StatementText">The text of the statement where it was placed (the anchor held by the configuration. Can be shown even without a run).</param>
/// <param name="AnchorFile">The file of the statement where it was placed (anchor. Shown instead of the position by a row whose project is not in the run).</param>
/// <param name="AnchorMethod">The method of the statement where it was placed (anchor. Shown on hover).</param>
/// <param name="RejectedExpressions">Expressions whose compilation the debuggee rejected (expression rows are not shown, so the `!` of the value recording slot and the hover say it).</param>
/// <param name="Heat">The heat at the tick of the Focus (all statements at the start). Null for a row not in the run of the Focus or not in the Map (does not light up).</param>
/// <param name="Held">The threads held there (the number of infinite and finite, the time of the earliest held, the limit. The same mark as the Values heading). Null if none is held.</param>
public sealed record ObservationRowItem(
    string ProjectStableKey,
    int StatementId,
    bool HasTrace,
    bool IsTracing,
    TimeSpan? Wait,
    IReadOnlyList<string> Expressions,
    string? Note,
    ObservationConfigurationEntryBindingStatus? Binding = null,
    string? BindingReason = null,
    ObservationConfigurationUnjudged? Unjudged = null,
    ObservationConfigurationEntryBindingStatus? TraceBinding = null,
    ObservationConfigurationEntryBindingStatus? WaitBinding = null,
    ObservationConfigurationLocation? Location = null,
    ObservationConfigurationBuildSpread? Builds = null,
    string? StatementText = null,
    string? AnchorFile = null,
    string? AnchorMethod = null,
    IReadOnlyList<TraceValueExpressionCompilationResult>? RejectedExpressions = null,
    HeatSummary? Heat = null,
    HeldMarker? Held = null);

/// <summary>One always-on `Screenshot` (per project) with the judgment of the `Screenshot Coverage` of the run of the Focus applied.</summary>
/// <param name="Binding">The coverage mapped to the vocabulary of the list. Null if there is no judgment, and the reason is <paramref name="Unjudged"/>.</param>
/// <param name="TargetTitle">The title of the resolved window (null if unresolved). Shown instead of the position (file:line).</param>
public sealed record AlwaysScreenshotItem(
    string ProjectStableKey,
    ScreenshotTargetKind Target,
    WindowSelector? Window,
    int? LongEdge,
    string? Note,
    ObservationConfigurationEntryBindingStatus? Binding,
    string? BindingReason,
    ObservationConfigurationUnjudged? Unjudged,
    string? TargetTitle);

/// <summary>The number of builds in effect when the run of the Focus has several builds with the same Key (<paramref name="Effective"/> / <paramref name="Total"/>).</summary>
public readonly record struct ObservationConfigurationBuildSpread(int Effective, int Total);

/// <summary>The display content of the Observation Sets pane: the current set (heading and rows), the `▾` list, the always-on group, and the state-type problems of the debugger scope (persistence failure, whether there is an output location).</summary>
/// <param name="Rows">The rows of the current set (in configuration order).</param>
/// <param name="Screenshots">The always-on `Screenshot`s (all projects. In the order of the project Key).</param>
/// <param name="Sets">All sets listed in the `▾` list (in the order of id).</param>
public sealed record ObservationSetsView(
    ObservationSetHeading Heading,
    IReadOnlyList<ObservationRowItem> Rows,
    IReadOnlyList<AlwaysScreenshotItem> Screenshots,
    IReadOnlyList<ObservationSetChoice> Sets,
    ObservationConfigurationPersistenceFailure? PersistenceFailure,
    string? PersistenceDirectoryPath,
    bool IsOutputAvailable)
{
    public static readonly ObservationSetsView Empty = new(
        new ObservationSetHeading(ObservationSet.DefaultId, ObservationSet.DefaultId, null, 0, 0), [], [], [], null, null, IsOutputAvailable: true);
}

/// <summary>The mapping to a list in which the intent (the rows of the current set and the always-on ones) is primary and the judgment of the run of the Focus is secondary (ui/problems.md「問題の表示 > 全件を見る場所」). Pure functions.</summary>
/// <remarks>
/// The judgment is looked up by (statement, expression) from the project with the same <c>ProjectStableKey</c> in the run of the Focus (all builds if several. The worst judgment).
/// Only the rows of the current set appear in the report, so other sets show only the number of rows. If the run of the Focus lacks the project, the judgment is null (outside the run); all intent is shown even without a run.
/// A row whose value recording is off and that has no wait is not sent, so the judgment is null.
/// The vocabulary for displaying and entering Wait is the same as the configuration file (an integer in milliseconds or <see cref="InfiniteWait"/>).
/// Only `Screenshot` takes its judgment from elsewhere: not the per-Build binding report but the per-run `Screenshot Coverage` (because the debugger itself realizes it).
/// </remarks>
internal static class ObservationSetsProjection
{
    /// <summary>The word for an infinite Wait (the same as `wait.ms` in the Observation Set file).</summary>
    public const string InfiniteWait = "infinite";

    public static ObservationSetsView Build(ObservationConfigurationState configuration, RtdRootState rtdRoot, RunState? focusedRun)
    {
        // Read the judgment only once per project (immutable values are swapped, so it does not change midway), and index it before making the rows. Searching the report linearly per row would be quadratic in the number of rows.
        var judgements = new Dictionary<string, KeyJudgement?>(StringComparer.Ordinal);
        var accepted = configuration.Snapshot.Accepted;
        var current = accepted.CurrentSet;
        var rows = new List<ObservationRowItem>(current.Rows.Count);
        var problems = 0;
        foreach (var row in current.Rows)
        {
            var key = row.ProjectStableKey;
            if (!judgements.TryGetValue(key, out var judgement))
            {
                judgements[key] = judgement = focusedRun is null ? null : Judge(focusedRun, key);
            }

            var item = RowItem(row, judgement, focusedRun, out var rowProblems);
            problems += rowProblems;
            rows.Add(item);
        }

        var sets = new List<ObservationSetChoice>(accepted.Sets.Count);
        foreach (var set in accepted.Sets.Values)
        {
            var isCurrent = set.Id == current.Id;
            sets.Add(new ObservationSetChoice(set.Id, set.Name, set.Rows.Count, isCurrent, isCurrent ? problems : null));
        }

        var screenshots = new List<AlwaysScreenshotItem>(accepted.Screenshots.Count);
        foreach (var screenshot in accepted.Screenshots.Values)
        {
            screenshots.Add(ScreenshotItem(screenshot, focusedRun));
        }

        return new ObservationSetsView(
            new ObservationSetHeading(current.Id, current.Name, current.Note, current.Rows.Count, problems),
            rows,
            screenshots,
            sets,
            configuration.Persistence.LastFailure,
            configuration.Persistence.DirectoryPath,
            rtdRoot.IsAvailable);
    }

    /// <summary>One row. The judgments of expressions are folded into the row (the `!` of the value recording slot and the hover say a compile rejection). Problems are counted as one for the row (the worse of value recording and wait), plus one per expression.</summary>
    private static ObservationRowItem RowItem(ObservationSetRow row, KeyJudgement? judgement, RunState? focusedRun, out int problems)
    {
        var location = focusedRun is not null && judgement is not null ? Locate(focusedRun, judgement.Primary, row.StatementId) : null;
        var isTracing = row.IsTracing;
        var trace = isTracing ? JudgeEntry(judgement, ObservationConfigurationKind.Tracepoint, row.StatementId, null) : default;
        var wait = row.Wait != null ? JudgeEntry(judgement, ObservationConfigurationKind.WaitPoint, row.StatementId, null) : default;
        var worst = !wait.IsJudged || (trace.IsJudged && Rank(trace.Binding) <= Rank(wait.Binding)) ? trace : wait;
        var isSent = isTracing || row.Wait != null;

        problems = IsProblem(worst.Binding) ? 1 : 0;
        List<TraceValueExpressionCompilationResult>? rejected = null;
        if (isTracing)
        {
            foreach (var expression in row.Expressions)
            {
                var judged = JudgeEntry(judgement, ObservationConfigurationKind.WatchExpression, row.StatementId, expression);
                var isRejected = judged.Feedback is { Status: not TraceValueExpressionCompilationStatus.Accepted };
                if (isRejected)
                {
                    (rejected ??= []).Add(judged.Feedback!);
                }

                if (isRejected || IsProblem(judged.Binding))
                {
                    problems++;
                }
            }
        }

        var (heat, held) = location is not null && focusedRun?.FindProject(location.BuildId) is { } located
            ? HeatAndHeld(located, focusedRun.TickSeq, row.StatementId)
            : ((HeatSummary?)null, (HeldMarker?)null);
        return new ObservationRowItem(
            row.ProjectStableKey,
            row.StatementId,
            HasTrace: row.Trace != null,
            IsTracing: isTracing,
            Wait: row.Wait,
            Expressions: row.Expressions,
            Note: row.Note,
            Binding: worst.Binding,
            BindingReason: worst.Reason,
            Unjudged: worst.Binding is null ? UnjudgedOf(isSent, judgement is not null) : null,
            TraceBinding: trace.Binding,
            WaitBinding: wait.Binding,
            Location: location,
            Builds: Spread(judgement, trace, wait),
            StatementText: row.Anchor?.Text,
            AnchorFile: row.Anchor?.File,
            AnchorMethod: row.Anchor?.Method,
            RejectedExpressions: rejected ?? [],
            Heat: heat,
            Held: held);
    }

    /// <summary>The heat of the row (all statements at the start. The difference between the tick of the Focus and the last hit), and the tag of the threads held there.</summary>
    private static (HeatSummary Heat, HeldMarker? Held) HeatAndHeld(RunProjectState project, ulong tickSeq, int statementId)
    {
        var members = project.StatementStarts.Of(statementId);
        HeldMarker? held = null;
        foreach (var member in members)
        {
            if (project.Held.TryGetValue(member, out var statement))
            {
                held = HeldMarker.Combine(held, HeldMarker.Of(statement));
            }
        }

        return (HeatRollup.OfStatements(project, tickSeq, members), held);
    }

    // Problem = Unbound, Invalid, compile rejection.
    private static bool IsProblem(ObservationConfigurationEntryBindingStatus? binding) =>
        binding is ObservationConfigurationEntryBindingStatus.Unbound or ObservationConfigurationEntryBindingStatus.Invalid;

    private static ObservationConfigurationUnjudged UnjudgedOf(bool isSent, bool isInRun) =>
        !isSent ? ObservationConfigurationUnjudged.NotSent : !isInRun ? ObservationConfigurationUnjudged.NotInRun : ObservationConfigurationUnjudged.Pending;

    /// <summary>Expresses the target of a `Screenshot` in one line (shown in the position column). For `window` the selector is added, and the size only when specified.</summary>
    public static string TargetText(ScreenshotTargetKind target, WindowSelector? window, int? longEdge = null)
    {
        var name = ScreenshotTargetNames.Of(target);
        var size = longEdge is { } pixels ? $" · {pixels}px" : string.Empty;
        if (window is null)
        {
            return name + size;
        }

        return window.ProcessName is { } processName
            ? $"{name}: \"{window.TitleContains}\" ({processName}){size}"
            : $"{name}: \"{window.TitleContains}\"{size}";
    }

    public static string WaitText(TimeSpan wait) =>
        wait == Timeout.InfiniteTimeSpan ? InfiniteWait : ((long)wait.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);

    /// <summary>Parses the input into a Wait. Looks only at the form (integer milliseconds or `infinite`), and leaves the range (1 to the limit) to the debugger's input validation (a rejection appears in the notice bar of Notices).</summary>
    public static bool TryParseWait(string? text, out TimeSpan wait)
    {
        var trimmed = text?.Trim() ?? string.Empty;
        if (string.Equals(trimmed, InfiniteWait, StringComparison.OrdinalIgnoreCase))
        {
            wait = Timeout.InfiniteTimeSpan;
            return true;
        }

        if (long.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var milliseconds))
        {
            wait = TimeSpan.FromMilliseconds(milliseconds);
            return true;
        }

        wait = default;
        return false;
    }

    /// <summary>The judgment, in the run of the Focus, of one thing being sent (value recording, expression, wait).</summary>
    /// <param name="IsJudged">Whether it is subject to judgment (it is sent, and the run of the Focus has the project).</param>
    /// <param name="Effective">The number of builds in effect (Bound and, for an expression, its compilation accepted too).</param>
    private readonly record struct EntryJudgement(
        bool IsJudged,
        ObservationConfigurationEntryBindingStatus? Binding,
        string? Reason,
        TraceValueExpressionCompilationResult? Feedback,
        int Effective);

    private static EntryJudgement JudgeEntry(KeyJudgement? judgement, ObservationConfigurationKind kind, int statementId, string? expression)
    {
        if (judgement is null)
        {
            return default;
        }

        ObservationConfigurationEntryBindingStatus? binding = null;
        string? reason = null;
        TraceValueExpressionCompilationResult? feedback = null;

        // Fold the judgments of the builds into the worst one (Invalid > Unbound > not reported yet > Bound). The reason is that of the build whose judgment remains.
        var effective = 0;
        var worst = int.MaxValue;
        foreach (var build in judgement.Builds)
        {
            ObservationConfigurationEntryBindingStatus? status = null;
            string? statusReason = null;
            if (build.Bindings.TryGetValue(new BindingKey(kind, statementId, expression), out var entry))
            {
                status = entry.Status;
                statusReason = entry.Reason;
            }

            TraceValueExpressionCompilationResult? result = null;
            if (kind == ObservationConfigurationKind.WatchExpression && expression is not null)
            {
                result = build.Project.ObservationConfigurationStatus.CompilationFeedback.ResultOf(statementId, expression);
                // For compile, a rejection takes priority (rejected if even one is rejected). If all are accepted, the first one.
                if (feedback is null || (feedback.Status == TraceValueExpressionCompilationStatus.Accepted && result is { Status: not TraceValueExpressionCompilationStatus.Accepted }))
                {
                    feedback = result ?? feedback;
                }
            }

            var rank = Rank(status);
            if (rank < worst)
            {
                worst = rank;
                binding = status;
                reason = statusReason;
            }

            if (status == ObservationConfigurationEntryBindingStatus.Bound && (kind != ObservationConfigurationKind.WatchExpression || result is { Status: TraceValueExpressionCompilationStatus.Accepted }))
            {
                effective++;
            }
        }

        return new EntryJudgement(true, binding, reason, feedback, effective);
    }

    /// <summary>"M of N builds" when there are several builds. For a row, the smaller of the things being sent (value recording, wait).</summary>
    private static ObservationConfigurationBuildSpread? Spread(KeyJudgement? judgement, EntryJudgement first, EntryJudgement second)
    {
        if (judgement is not { Builds.Count: > 1 } || (!first.IsJudged && !second.IsJudged))
        {
            return null;
        }

        var effective = !second.IsJudged ? first.Effective : !first.IsJudged ? second.Effective : Math.Min(first.Effective, second.Effective);
        return new ObservationConfigurationBuildSpread(effective, judgement.Builds.Count);
    }

    // Smaller is worse. If any build has not reported yet, never say "in effect".
    private static int Rank(ObservationConfigurationEntryBindingStatus? status) => status switch
    {
        ObservationConfigurationEntryBindingStatus.Invalid => 0,
        ObservationConfigurationEntryBindingStatus.Unbound => 1,
        null => 2,
        _ => 3,
    };

    /// <summary>One item of the always-on `Screenshot`s. Only the source of the judgment differs from a row: it is applied from the `Screenshot Coverage` (run × project) of the run of the Focus.</summary>
    /// <remarks>
    /// It does not point to a statement, so it has no position (and nowhere to jump to on click). Instead it shows the target and the title of the resolved window
    /// (ui/observation-settings.md「Observation Sets」). If the run of the Focus is not running the project, the judgment is null (outside the run).
    /// </remarks>
    private static AlwaysScreenshotItem ScreenshotItem(ScreenshotEntry entry, RunState? run)
    {
        ScreenshotEntryBinding binding = default;
        var isInRun = run is not null && run.Projects.Any(project => string.Equals(project.InstrumentationMap.ProjectStableKey, entry.ProjectStableKey, StringComparison.Ordinal));
        if (run is not null && run.ScreenshotCoverage.TryGetValue(new ScreenshotCoverageKey(run.RunId, entry.ProjectStableKey), out var coverage))
        {
            binding = ToBinding(coverage);
        }

        return new AlwaysScreenshotItem(
            entry.ProjectStableKey,
            entry.Target,
            entry.Window,
            entry.LongEdge,
            entry.Note,
            binding.Status,
            binding.Reason,
            binding.Status is null ? UnjudgedOf(true, isInRun) : null,
            binding.Title);
    }

    /// <summary>Maps the coverage to the vocabulary of the Observation Sets list (bound / unbound / invalid). Minimized means "not being captured now", so it is on the Unbound side (distinguishable by the reason).</summary>
    private static ScreenshotEntryBinding ToBinding(ScreenshotCoverage coverage) => coverage.State switch
    {
        ScreenshotCoverageState.Capturing => new(ObservationConfigurationEntryBindingStatus.Bound, null, NullIfEmpty(coverage.TargetTitle)),
        ScreenshotCoverageState.Minimized => new(ObservationConfigurationEntryBindingStatus.Unbound, ReasonOf(coverage.State), NullIfEmpty(coverage.TargetTitle)),
        ScreenshotCoverageState.Invalid => new(ObservationConfigurationEntryBindingStatus.Invalid, ReasonOf(coverage.State), null),
        _ => new(ObservationConfigurationEntryBindingStatus.Unbound, null, null),
    };

    private readonly record struct ScreenshotEntryBinding(ObservationConfigurationEntryBindingStatus? Status, string? Reason, string? Title);

    /// <summary>The reason shown on the hover of the row. Treated the same as `Reason` of the binding report: the debugger-side word is added as is, as diagnostic data.</summary>
    private static string ReasonOf(ScreenshotCoverageState state) => state.ToString().ToLowerInvariant();

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    /// <summary>
    /// Collects all builds with the same Key in the run of the Focus as the material for the judgment (null if none = outside the run). The position and jump target are of the build that ran last (larger last hit tick.
    /// The order is not fixed, so a tie is decided by BuildId order to keep the display steady). The same Key has several builds only when a host that reloads plugins loads a rebuilt DLL within the same launch (rare).
    /// </summary>
    private static KeyJudgement? Judge(RunState run, string projectStableKey)
    {
        var builds = new List<Judgement>();
        foreach (var project in run.Projects)
        {
            if (string.Equals(project.InstrumentationMap.ProjectStableKey, projectStableKey, StringComparison.Ordinal))
            {
                builds.Add(new Judgement(project, IndexBindings(project.ObservationConfigurationStatus.Bindings), []));
            }
        }

        if (builds.Count == 0)
        {
            return null;
        }

        builds.Sort((left, right) => left.Project.BuildId.CompareTo(right.Project.BuildId));
        var primary = builds[0];
        if (builds.Count > 1)
        {
            var latest = LastHitSeq(primary.Project);
            foreach (var build in builds.Skip(1))
            {
                var seq = LastHitSeq(build.Project);
                if (seq > latest)
                {
                    latest = seq;
                    primary = build;
                }
            }
        }

        return new KeyJudgement(builds, primary);
    }

    private static ulong LastHitSeq(RunProjectState project)
    {
        ulong latest = 0;
        foreach (var seq in project.LastHitByStatement)
        {
            latest = Math.Max(latest, seq);
        }

        return latest;
    }

    /// <summary>The material for the judgment of the builds with the same Key (all of them), and the build from which the position is looked up.</summary>
    private sealed record KeyJudgement(IReadOnlyList<Judgement> Builds, Judgement Primary);

    /// <summary>A project of the run of the Focus and the index of its bindings. Lives only during one projection.</summary>
    /// <param name="SharedPrefixLengthByFile">File index → the length of the shared prefix of method display names. Filled only for the files that the rows needed.</param>
    private sealed record Judgement(
        RunProjectState Project,
        IReadOnlyDictionary<BindingKey, BindingEntrySnapshot> Bindings,
        Dictionary<int, int> SharedPrefixLengthByFile);

    /// <summary>The key for looking up one entry of the report. Only a Watch Expression has an expression.</summary>
    private readonly record struct BindingKey(ObservationConfigurationKind Kind, int StatementId, string? Expression);

    /// <summary>Makes the report searchable by key. For duplicates of the same key (two rows for the same statement in one set = Invalid), the first one is used (both have the same judgment, so the display of the row does not change).</summary>
    private static IReadOnlyDictionary<BindingKey, BindingEntrySnapshot> IndexBindings(ProjectBindings bindings)
    {
        var index = new Dictionary<BindingKey, BindingEntrySnapshot>();
        foreach (var (kind, report) in bindings.ByKind)
        {
            foreach (var entry in report.Entries)
            {
                index.TryAdd(new BindingKey(kind, entry.StatementId, kind == ObservationConfigurationKind.WatchExpression ? entry.Expression : null), entry);
            }
        }

        return index;
    }

    private static ObservationConfigurationLocation? Locate(RunState run, Judgement judgement, int statementId)
    {
        var project = judgement.Project;
        var map = project.InstrumentationMap;
        if ((uint)statementId >= (uint)map.StatementMappings.Count)
        {
            return null;
        }

        var statement = map.StatementMappings[statementId];
        var file = (uint)statement.FileId < (uint)map.FileMappings.Count ? map.FileMappings[statement.FileId] : null;
        if (file is null)
        {
            return null;
        }

        if (!judgement.SharedPrefixLengthByFile.TryGetValue(statement.FileId, out var sharedPrefixLength))
        {
            sharedPrefixLength = MethodDisplayName.SharedPrefixLength(file.MethodMappings);
            judgement.SharedPrefixLengthByFile.Add(statement.FileId, sharedPrefixLength);
        }

        // A row applies to all statements at the start of the statement it names, so show the methods of all statements at the start (such as a record's get and init)
        var names = new List<string>();
        foreach (var member in project.StatementStarts.Of(statementId))
        {
            var methodId = map.StatementMappings[member].MethodId;
            names.Add((uint)methodId < (uint)file.MethodMappings.Count ? MethodDisplayName.Shorten(file.MethodMappings[methodId].MethodName, sharedPrefixLength) : string.Empty);
        }

        var method = MethodDisplayName.JoinSameStart(names);

        return new ObservationConfigurationLocation(run.RunId, project.BuildId, statement.FileId, file.FileRelativePath, statement.Span.StartLine, method, statementId);
    }
}
