using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.UI.Projections;

/// <summary>The kind of a token (decides only the text color. <see cref="SourceSyntax"/> classifies them).</summary>
public enum CodeTokenKind
{
    Default,
    Keyword,
    String,
    Comment,
}

/// <summary>A token piece within a segment (the unit of appearance). The segment holds the meaning (statement); the token carries only the color.</summary>
public sealed record CodeToken(string Text, CodeTokenKind Kind = CodeTokenKind.Default);

/// <summary>One row of the current set (for a Watch Expression, an expression) shown in the gutter (the breakdown on hover).</summary>
public sealed record GutterEntry(string? Expression, ObservationConfigurationEntryBindingStatus Status, string? Reason);

/// <summary>The tone of a gutter mark (ui/observation-settings.md「ガターのアイコン」).</summary>
public enum GutterTone
{
    /// <summary>A row of the current set is being sent.</summary>
    Own,

    /// <summary>The current set has value recording, but it is off (not sent).</summary>
    Off,
}

/// <summary>
/// An aggregated glyph shown in the gutter of a line. T (Tracepoint) / W (WaitPoint) groups the entries that point to statements starting on that line.
/// State is the worst state (Invalid &gt; Unbound &gt; Bound), and is null for a mark with nothing being sent (<see cref="GutterTone.Off"/>).
/// The binding is "the judgment made when the payload to send is materialized" and does not mean it has been applied.
/// </summary>
public sealed record CodeGutterMark(string Glyph, ObservationConfigurationEntryBindingStatus? State, IReadOnlyList<GutterEntry> Entries, GutterTone Tone = GutterTone.Own)
{
    /// <summary>Expressions whose compilation the debuggee rejected (only for value recording marks). If any exist, the mark has a problem even when the binding is bound (the same judgment as the slot of an Observation Set Row).</summary>
    public IReadOnlyList<RealtimeDebugger.Observation.Public.TraceValueExpressions.TraceValueExpressionCompilationResult> Rejected { get; init; } = [];

    /// <summary>The length of the wait that is placed (only for wait marks. Looked up from the rows of the current set. If one line has several, infinite wins). Null if the row cannot be looked up.</summary>
    public TimeSpan? Wait { get; init; }

    public bool Equals(CodeGutterMark? other) =>
        other is not null && Glyph == other.Glyph && State == other.State && Tone == other.Tone && Wait == other.Wait && Entries.SequenceEqual(other.Entries) && Rejected.SequenceEqual(other.Rejected);

    public override int GetHashCode() => HashCode.Combine(Glyph, State, Tone, Entries.Count);
}

/// <summary>The intent (rows) of the current set for one project. The material for deciding the off marks and the rows to rewrite from the gutter.</summary>
/// <param name="RowsByStatement">The rows that point to the project. Looked up by statement.</param>
internal sealed record GutterIntent(IReadOnlyDictionary<int, ObservationSetRow> RowsByStatement)
{
    private static readonly IReadOnlyDictionary<int, ObservationSetRow> NoRows = new Dictionary<int, ObservationSetRow>();

    /// <summary>When there are no rows for the project.</summary>
    public static readonly GutterIntent None = new(NoRows);

    public static GutterIntent Of(AcceptedObservationConfiguration configuration, string projectStableKey)
    {
        Dictionary<int, ObservationSetRow>? rows = null;
        foreach (var row in configuration.CurrentSet.Rows)
        {
            if (string.Equals(row.ProjectStableKey, projectStableKey, StringComparison.Ordinal))
            {
                (rows ??= []).TryAdd(row.StatementId, row);
            }
        }

        return rows is null ? None : new GutterIntent(rows);
    }
}

/// <summary>The mark of the threads held at a statement (or at a group of statements with the same start). The count (infinite and finite separately), the time they were held, and the limit.</summary>
/// <param name="Since">The real time at which the earliest held thread was held.</param>
/// <param name="LimitMs">The longest limit among the threads in a finite wait (ms). Null if there is no thread in a finite wait.</param>
public sealed record HeldMarker(HeldCount Threads, DateTimeOffset Since, int? LimitMs)
{
    public static HeldMarker Of(HeldStatement statement)
    {
        int? limit = null;
        foreach (var thread in statement.Threads)
        {
            if (thread.LimitMs is { } ms)
            {
                limit = Math.Max(ms, limit ?? 0);
            }
        }

        return new HeldMarker(HeldCount.Of(statement), statement.Since, limit);
    }

    /// <summary>Combines the marks of several statements into one: adds the counts per kind, takes the earliest time, and takes the longer limit.</summary>
    public static HeldMarker Combine(HeldMarker? current, HeldMarker next) => current is null
        ? next
        : new HeldMarker(
            current.Threads + next.Threads,
            current.Since <= next.Since ? current.Since : next.Since,
            current.LimitMs is { } a ? (next.LimitMs is { } b ? Math.Max(a, b) : a) : next.LimitMs);
}

/// <summary>
/// The fact that the innermost statement of the segment last waited (waited, of a finite WaitPoint). The length of the wait, the real time the wait started, and
/// the closeness to the tick being drawn (<see cref="Intensity"/> = 1 to 10. When it reaches 0, the mark itself is not shown).
/// </summary>
/// <remarks>held is a state that remains until released, but waited is an event that "happened in that tick", so it is shown only within the recent window, by the same formula as the heat.</remarks>
public sealed record WaitedMarker(int WaitMs, DateTimeOffset At, int Intensity);

/// <summary>One value shown in the value area of a line (the value of an expression. `name=summary`. name is the short name of the expression; summary is already cut at the limit).</summary>
/// <param name="Expression">The full text of the expression (`Copy expression`, `Add to watch`).</param>
/// <param name="Value">The full text of the value (`Copy value`). Empty if the hit was recorded without the expression.</param>
public sealed record InlineValue(string Name, string Summary, string Expression, string Value, WatchGap? Gap = null);

/// <summary>The expression values of the hit being viewed, for one statement starting on this line. IsTruncated holds whether it was cut by the budget (the trailing `…`), and FullText holds all of them for hover.</summary>
/// <param name="Values">The expression values (in the order placed). Empty means neither the hit nor the current set has expressions (<see cref="IsNoWatch"/>).</param>
/// <param name="IsTruncated">Whether any expression value was dropped because it did not fit in the budget.</param>
/// <param name="TickSeq">The tick in which the values were recorded (added to the hover so that old values can be recognized as such).</param>
/// <param name="HitAt">The real time at which the values were recorded.</param>
public sealed record InlineValueGroup(int StatementId, IReadOnlyList<InlineValue> Values, bool IsTruncated, string FullText, ulong TickSeq, DateTimeOffset HitAt)
{
    /// <summary>A hit without expressions, of a statement without expressions in the current set (shows `no watch` instead of values).</summary>
    public bool IsNoWatch => Values.Count == 0;

    public bool Equals(InlineValueGroup? other) =>
        other is not null && StatementId == other.StatementId && IsTruncated == other.IsTruncated && FullText == other.FullText
        && TickSeq == other.TickSeq && HitAt == other.HitAt && Values.SequenceEqual(other.Values);

    public override int GetHashCode() => HashCode.Combine(StatementId, IsTruncated, Values.Count);
}

/// <summary>
/// A contiguous character range within a line where the set of covering statements is the same (the unit of meaning).
/// </summary>
/// <param name="Tokens">The token pieces of this range (concatenated, they are the text of the range).</param>
/// <param name="StatementChain">The statements covering this range, ordered from innermost to outermost. Empty means outside any statement.</param>
/// <param name="Intensity">The intensity of the innermost statement (0 = cold / outside any statement).</param>
/// <param name="IsSelected">Whether the statement of the Focus covers this range (if an outer statement is selected, everything under it is selected).</param>
/// <param name="Held">The mark, if the innermost statement is held. Shown independently of the Age (Intensity).</param>
/// <param name="Waited">The mark, if the innermost statement waited within the recent window (finite WaitPoint). Null once it leaves the window.</param>
public sealed record CodeSegment(
    IReadOnlyList<CodeToken> Tokens,
    IReadOnlyList<int> StatementChain,
    int Intensity,
    bool IsSelected,
    HeldMarker? Held = null,
    WaitedMarker? Waited = null)
{
    /// <summary>The innermost statement. Null outside any statement.</summary>
    public int? StatementId => StatementChain.Count > 0 ? StatementChain[0] : null;

    public string Text => string.Concat(Tokens.Select(token => token.Text));

    // By default a record compares lists by reference. Compare by content so that a part's ShouldRender can skip rendering by value comparison.
    public bool Equals(CodeSegment? other) =>
        other is not null
        && Intensity == other.Intensity
        && IsSelected == other.IsSelected
        && Equals(Held, other.Held)
        && Equals(Waited, other.Waited)
        && StatementChain.SequenceEqual(other.StatementChain)
        && Tokens.SequenceEqual(other.Tokens);

    public override int GetHashCode() => HashCode.Combine(Intensity, IsSelected, Held, Waited, StatementChain.Count, Tokens.Count);
}

/// <summary>The position of a line relative to the method of the Focus. A mark that lets the reader see in Code how far the method of the Focus extends.</summary>
public enum CodeMethodMark
{
    /// <summary>Outside the method of the Focus (including when there is no Focus).</summary>
    None,

    /// <summary>The line where the method of the Focus starts.</summary>
    Start,

    /// <summary>Within the range of the method of the Focus (excluding the first line).</summary>
    Body,
}

/// <summary>The source line range occupied by the method of the Focus (1-based, both ends included).</summary>
public sealed record MethodLineRange(int StartLine, int EndLine);

/// <summary>The display content of one line of the Code pane (line numbers are 1-based).</summary>
/// <remarks>
/// Intensity is the maximum of the segments in the line. <see cref="HeldKind"/> is the color kind of the held segments in the line (infinite if any is infinite. Null if none). Gutter is the marks of the settings on statements starting on this line. InlineValues is the Latest Recorded Values of the statements starting on this line (the Layer 2 overlay). HasStatementStart is whether a statement starts on this line (a line that shows the clickable gutter slots). IsWaited is whether the line has a waited segment. MethodMark is the position relative to the method of the Focus. StartingHeld is the total of the held statements starting on this line (the mark is shown only on the line where a statement starts).
/// </remarks>
public sealed record CodeLine(int Number, IReadOnlyList<CodeSegment> Segments, int Intensity, HeldKind? HeldKind = null, IReadOnlyList<CodeGutterMark>? Gutter = null, IReadOnlyList<InlineValueGroup>? InlineValues = null, bool HasStatementStart = false, bool IsWaited = false, CodeMethodMark MethodMark = CodeMethodMark.None)
{
    private static readonly IReadOnlyList<CodeGutterMark> NoGutter = [];
    private static readonly IReadOnlyList<InlineValueGroup> NoInlineValues = [];

    public IReadOnlyList<CodeGutterMark> Gutter { get; init; } = Gutter ?? NoGutter;

    public IReadOnlyList<InlineValueGroup> InlineValues { get; init; } = InlineValues ?? NoInlineValues;

    public HeldMarker? StartingHeld { get; init; }

    public bool IsHeld => HeldKind is not null;

    public string Text => string.Concat(Segments.Select(segment => segment.Text));

    public bool Equals(CodeLine? other) =>
        other is not null
        && Number == other.Number
        && Intensity == other.Intensity
        && HeldKind == other.HeldKind
        && Equals(StartingHeld, other.StartingHeld)
        && IsWaited == other.IsWaited
        && HasStatementStart == other.HasStatementStart
        && MethodMark == other.MethodMark
        && Gutter.SequenceEqual(other.Gutter)
        && InlineValues.SequenceEqual(other.InlineValues)
        && Segments.SequenceEqual(other.Segments);

    public override int GetHashCode() => HashCode.Combine(Number, Intensity, HeldKind, IsWaited, MethodMark, Gutter.Count, InlineValues.Count, Segments.Count);
}

/// <summary>The mapping from the Observation State Store + source lines + Focus → the Code pane.</summary>
/// <remarks>
/// <para>
/// line → statement is looked up in the Map index (<see cref="InstrumentationMapIndex"/>), so the cost is proportional only to the number of lines requested.
/// The caller reads the current tick once beforehand and passes it (the reader's rule. <see cref="RunState.TickSeq"/>).
/// </para>
/// <para>
/// A line is split into <b>segments</b> by statement spans (ui/overview.md「文単位の表示と選択」). If one line has several statements,
/// they light up individually; a multi-line statement belongs to the same statement on each line; in nesting (such as a lambda body) the innermost wins.
/// Columns are the Map's <see cref="StatementSpan"/> (1-based, end exclusive). A span without columns (0) is treated as the whole line.
/// </para>
/// <para>
/// Called for every visible line on every render, so allocation per line is kept low (no LINQ or SortedSet, only small arrays sized by the number of statements).
/// </para>
/// </remarks>
internal static class CodeProjection
{
    private static readonly IReadOnlyList<int> NoStatements = [];

    // The character budget of a line's value area, and the limit of one value's summary (ui/overview.md「Layer 2 の重ね描き」. Held by the projection; the width is not measured in JS. Adjusted by feel in use).
    internal const int InlineValueBudget = 60;
    internal const int InlineSummaryMaxLength = 24;

    /// <summary>One line. The unit in which the list requests only the lines in the visible range.</summary>
    /// <param name="inlineValues">Whether to show expression values to the right of the line (Inline values on/off).</param>
    /// <param name="showIntent">Whether to show the marks of intent (the gutter marks (value recording, wait) and their slots, and how the inline values differ from the current set). Not shown in Recording (ui/problems.md「問題の表示 > Recording モードでの扱い」). The marks of facts are the same either way.</param>
    /// <param name="syntax">The tokens of the file. Splits the inside of segments (text color only. If absent, everything is the default).</param>
    /// <param name="notRecordedValue">The value text of an expression the hit was recorded without.</param>
    public static CodeLine BuildLine(
        RunProjectState project,
        ulong currentTickSeq,
        int fileIndex,
        IReadOnlyList<string> sourceLines,
        int lineNumber,
        int? selectedStatementId,
        bool inlineValues = true,
        bool showIntent = true,
        MethodLineRange? focusedMethod = null,
        GutterIntent? intent = null,
        SourceSyntax? syntax = null,
        string notRecordedValue = "")
    {
        var text = sourceLines[lineNumber - 1];
        var statements = project.Index.StatementsOnLine(fileIndex, lineNumber);
        var methodMark = MethodMarkOf(focusedMethod, lineNumber);
        syntax ??= SourceSyntax.Plain;

        if (statements.Length == 0)
        {
            return new CodeLine(lineNumber, [new CodeSegment(syntax.Tokens(lineNumber, text, 0, text.Length), NoStatements, 0, false)], 0, MethodMark: methodMark);
        }

        // When intent is not shown, the slots are absent too (a slot without a mark is also a surface of intent, "can be placed here", so it is not shown).
        var gutter = showIntent ? BuildGutter(project, statements, lineNumber, intent ?? GutterIntent.None) : null;
        var hasStatementStart = showIntent && HasStatementStartingAt(project.InstrumentationMap, statements, lineNumber);
        var values = inlineValues ? BuildInlineValues(project, statements, lineNumber, showIntent, notRecordedValue) : null;
        var map = project.InstrumentationMap;
        // held / waited are dictionaries of at most a few entries. Take the reference once and reuse it within the line (before and after do not mix during a swap).
        var held = project.Held;
        var startingHeld = held.Count > 0 ? StartingHeld(map, held, statements, lineNumber) : null;
        var ranges = CollectRanges(map, statements, lineNumber, text);
        if (ranges.Length == 0)
        {
            return new CodeLine(lineNumber, [new CodeSegment(syntax.Tokens(lineNumber, text, 0, text.Length), NoStatements, 0, false)], 0, Gutter: gutter, InlineValues: values, HasStatementStart: hasStatementStart, MethodMark: methodMark)
            {
                StartingHeld = startingHeld,
            };
        }

        // Cuts = both ends of each range + both ends of the line. At most 2n + 2 for n ranges.
        var cuts = new int[ranges.Length * 2 + 2];
        cuts[0] = 1;
        cuts[1] = text.Length + 1;
        for (var i = 0; i < ranges.Length; i++)
        {
            cuts[2 + i * 2] = ranges[i].Start;
            cuts[3 + i * 2] = ranges[i].EndExclusive;
        }

        Array.Sort(cuts);

        var waited = project.Waited;
        var segments = new List<CodeSegment>(ranges.Length * 2 + 1);
        var lineIntensity = 0;
        HeldKind? lineHeld = null;
        var lineWaited = false;
        var previousCut = cuts[0];
        var segmentStart = previousCut;
        IReadOnlyList<int>? previousChain = null;

        for (var i = 1; i < cuts.Length; i++)
        {
            var cut = cuts[i];
            if (cut <= previousCut)
            {
                continue;
            }

            var chain = ChainCovering(ranges, previousCut, cut);

            // Merge adjacent intervals with the same set of statements (cuts are made mechanically from the set of ends, so cuts that do not change the meaning remain).
            if (previousChain is not null && SameChain(previousChain, chain))
            {
                // Split the tokens again over the joined range (even if the same token spans both sides of the cut, it becomes one piece).
                segments[^1] = segments[^1] with { Tokens = syntax.Tokens(lineNumber, text, segmentStart - 1, cut - 1) };
            }
            else
            {
                // What is painted is the innermost statement and the statements with the same start (same start position, such as the two ctors on a record's name). Painted if any of them ran.
                var intensity = 0;
                var isSelected = selectedStatementId is { } selected && chain.Contains(selected);
                HeldMarker? marker = null;
                WaitedMarker? waitedMarker = null;
                for (var c = 0; c < chain.Count; c++)
                {
                    var statementId = chain[c];
                    if (c > 0 && !project.StatementStarts.AreSameStart(statementId, chain[0]))
                    {
                        continue;
                    }

                    intensity = Math.Max(intensity, HeatIntensity.FromLastHit(currentTickSeq, project.LastHitSeqOfStatement(statementId)));
                    if (marker is null && held.Count > 0 && held.TryGetValue(statementId, out var heldStatement))
                    {
                        marker = HeldMarker.Of(heldStatement);
                        lineHeld = lineHeld == HeldKind.Infinite ? HeldKind.Infinite : marker.Threads.Kind;
                    }

                    // "Last waited" is a fact that does not disappear, so the mark decays by the same formula as the heat (not shown once it leaves the window). If several waited at the same place, the newer one.
                    if (waited.Count > 0 && waited.TryGetValue(statementId, out var waitedStatement))
                    {
                        var waitedIntensity = HeatIntensity.FromAge(currentTickSeq, waitedStatement.TickSeq);
                        if (waitedIntensity > 0 && (waitedMarker is null || waitedIntensity > waitedMarker.Intensity))
                        {
                            waitedMarker = new WaitedMarker(waitedStatement.WaitMs, waitedStatement.At, waitedIntensity);
                            lineWaited = true;
                        }
                    }
                }

                segmentStart = previousCut;
                segments.Add(new CodeSegment(syntax.Tokens(lineNumber, text, previousCut - 1, cut - 1), chain, intensity, isSelected, marker, waitedMarker));
                lineIntensity = Math.Max(lineIntensity, intensity);
            }

            previousChain = chain;
            previousCut = cut;
        }

        return new CodeLine(lineNumber, segments, lineIntensity, lineHeld, gutter, values, hasStatementStart, lineWaited, methodMark)
        {
            StartingHeld = startingHeld,
        };
    }

    // The total of the held statements starting on this line (a multi-line statement is counted only on the line where it starts).
    private static HeldMarker? StartingHeld(ProjectInstrumentationMap map, IReadOnlyDictionary<int, HeldStatement> held, ReadOnlySpan<int> statements, int lineNumber)
    {
        HeldMarker? total = null;
        foreach (var statementId in statements)
        {
            if (map.StatementMappings[statementId].Span.StartLine == lineNumber && held.TryGetValue(statementId, out var statement))
            {
                total = HeldMarker.Combine(total, HeldMarker.Of(statement));
            }
        }

        return total;
    }

    /// <summary>
    /// The line range occupied by the method of the Focus. Resolved from the method the statement belongs to if a statement is selected, otherwise from the selected method.
    /// </summary>
    /// <remarks>
    /// The reverse lookup from the statement is needed because the Focus's <c>JumpToStatement</c> drops the method
    /// (by the division of work, the reverse lookup is the projection's job. ui/overview.md「関心（FocusState）と連動規約」). The range is from the start line of the first statement
    /// to the end line of the last statement, and **if the declaration line has no statement, the declaration line is not included**.
    /// The Code pane also uses the start line of this range as the first line when scrolling to a method.
    /// </remarks>
    public static MethodLineRange? FocusedMethodLines(RunProjectState project, int fileIndex, int? methodIndex, int? statementId)
    {
        var map = project.InstrumentationMap;
        if (ResolveMethodIndex(map, fileIndex, methodIndex, statementId) is not { } method)
        {
            return null;
        }

        var statements = project.Index.StatementsOfMethod(fileIndex, method);
        if (statements.Length == 0)
        {
            return null;
        }

        var startLine = int.MaxValue;
        var endLine = 0;
        foreach (var id in statements)
        {
            var span = map.StatementMappings[id].Span;
            startLine = Math.Min(startLine, span.StartLine);
            endLine = Math.Max(endLine, span.EndLine);
        }

        return new MethodLineRange(startLine, endLine);
    }

    private static int? ResolveMethodIndex(ProjectInstrumentationMap map, int fileIndex, int? methodIndex, int? statementId)
    {
        if (statementId is not { } selected)
        {
            return methodIndex;
        }

        if ((uint)selected >= (uint)map.StatementMappings.Count)
        {
            return methodIndex;
        }

        // When a statement in another file is selected, it is not material for this line's band.
        var statement = map.StatementMappings[selected];
        return statement.FileId == fileIndex ? statement.MethodId : null;
    }

    private static CodeMethodMark MethodMarkOf(MethodLineRange? focusedMethod, int lineNumber)
    {
        if (focusedMethod is not { } range || lineNumber < range.StartLine || lineNumber > range.EndLine)
        {
            return CodeMethodMark.None;
        }

        return lineNumber == range.StartLine ? CodeMethodMark.Start : CodeMethodMark.Body;
    }

    /// <summary>
    /// Lays out the expression values of the viewed hit of statements starting on this line, within the character budget (ui/overview.md「Layer 2 の重ね描き」).
    /// Expressions are in the same order as in Values (<see cref="ShownWatchExpressions"/>). If neither the hit nor the current set has any, it is a group without values (<see cref="InlineValueGroup.IsNoWatch"/>).
    /// Each statement gets at least 1 value, then the rest fill from the left. What did not fit is one `…` at the end of the group (no count; all on hover).
    /// </summary>
    private static IReadOnlyList<InlineValueGroup>? BuildInlineValues(
        RunProjectState project,
        ReadOnlySpan<int> statements,
        int lineNumber,
        bool withIntent,
        string notRecordedValue)
    {
        List<(int StatementId, List<InlineValue> Candidates, string FullText, RecordedTraceValue Latest)>? groups = null;
        var map = project.InstrumentationMap;
        foreach (var statementId in statements)
        {
            if (map.StatementMappings[statementId].Span.StartLine != lineNumber)
            {
                continue;
            }

            // Shown only when the value of the last run is recorded (never substituted with an earlier value. The same answer as ui/overview.md「Values の意味論」).
            // "Unknown" (a seek inside an interval whose value records were discarded) is also left empty, without a mark per line. One notice bar in Code states the interval.
            var latest = project.LatestRecordedValueOf(statementId);
            if (latest is null || project.LatestValueStatusOfStart(statementId) != LatestTraceStatus.Recorded)
            {
                continue;
            }

            var expressions = ShownWatchExpressions.Of(latest.Hit, project, statementId, withIntent);
            var candidates = new List<InlineValue>(expressions.Count);
            var fullTexts = new List<string>(expressions.Count);
            foreach (var expression in expressions)
            {
                // The mark of a rejected expression belongs to Values and the gutter.
                if (expression.Rejected is not null)
                {
                    continue;
                }

                var name = ExpressionShortName.Of(expression.Expression);
                if (expression.Recorded is not { } node)
                {
                    candidates.Add(new InlineValue(name, notRecordedValue, expression.Expression, string.Empty, expression.Gap));
                    fullTexts.Add(expression.Expression + "=" + notRecordedValue);
                    continue;
                }

                // The same compact text as in Trace Log rows.
                candidates.Add(new InlineValue(name, CompactValueText.Of(node, InlineSummaryMaxLength), expression.Expression, node.Summary, expression.Gap));
                // The hover has all expressions. Values whose content was recorded use the compact text (the same limit as the hover of a Trace Log row).
                fullTexts.Add(expression.Expression + "=" + (CompactValueText.HasContent(node) ? CompactValueText.Of(node) : node.Summary));
            }

            // The statement has only rejected expressions: there is no value, and `no watch` would be untrue.
            if (candidates.Count == 0 && expressions.Count > 0)
            {
                continue;
            }

            (groups ??= []).Add((statementId, candidates, string.Join(" ", fullTexts), latest));
        }

        if (groups is null)
        {
            return null;
        }

        // Budget allocation: first the 1st value of each statement, then pack the rest from the leftmost statement. Stop there once the budget is exceeded.
        var taken = new int[groups.Count];
        var used = 0;
        for (var g = 0; g < groups.Count; g++)
        {
            if (groups[g].Candidates.Count > 0)
            {
                taken[g] = 1;
                used += Width(groups[g].Candidates[0]);
            }
        }

        for (var g = 0; g < groups.Count && used <= InlineValueBudget; g++)
        {
            var candidates = groups[g].Candidates;
            for (var i = 1; i < candidates.Count; i++)
            {
                var width = Width(candidates[i]);
                if (used + width > InlineValueBudget)
                {
                    used = InlineValueBudget + 1;
                    break;
                }

                used += width;
                taken[g] = i + 1;
            }
        }

        var result = new InlineValueGroup[groups.Count];
        for (var g = 0; g < groups.Count; g++)
        {
            var (statementId, candidates, fullText, latest) = groups[g];
            result[g] = new InlineValueGroup(statementId, candidates.GetRange(0, taken[g]), taken[g] < candidates.Count, fullText, latest.TickSeq, latest.Hit.At);
        }

        return result;
    }

    // Name + `=` + summary + the `, ` between values.
    private static int Width(InlineValue value) => value.Name.Length + 1 + value.Summary.Length + 2;

    /// <summary>Aggregates the configuration entries that point to statements starting on this line into one glyph per kind (T / W). Watch Expression belongs to the values pane and is not shown in the gutter.</summary>
    /// <remarks>
    /// What is being sent (the judgment of the rows of the current set) decides the color of the mark.
    /// A row whose value recording is off is not sent, so the off mark is shown (it does not appear in the judgment, so it is looked up from the intent).
    /// </remarks>
    private static IReadOnlyList<CodeGutterMark>? BuildGutter(RunProjectState project, ReadOnlySpan<int> statements, int lineNumber, GutterIntent intent)
    {
        var bindings = project.ObservationConfigurationStatus.Bindings;
        if (bindings.ByStatement.Count == 0 && intent.RowsByStatement.Count == 0)
        {
            return null;
        }

        List<CodeGutterMark>? marks = null;
        foreach (var glyph in GutterGlyphs)
        {
            List<GutterEntry>? entries = null;
            List<RealtimeDebugger.Observation.Public.TraceValueExpressions.TraceValueExpressionCompilationResult>? rejected = null;
            var worst = ObservationConfigurationEntryBindingStatus.Bound;
            var off = false;
            TimeSpan? wait = null;
            foreach (var statementId in statements)
            {
                if (project.InstrumentationMap.StatementMappings[statementId].Span.StartLine != lineNumber)
                {
                    continue;
                }

                // The shape of the wait (infinite / finite) is chosen by the length placed. The judgment does not carry the length, so look it up from the intent.
                if (glyph.Kind == ObservationConfigurationKind.WaitPoint && intent.RowsByStatement.TryGetValue(statementId, out var waitRow) && waitRow.Wait is { } length)
                {
                    wait = wait == System.Threading.Timeout.InfiniteTimeSpan || length == System.Threading.Timeout.InfiniteTimeSpan
                        ? System.Threading.Timeout.InfiniteTimeSpan
                        : length;
                }

                // The off mark is only for "has value recording, but off". A row that should be sent but whose judgment has not arrived yet gets no mark. A wait has no off.
                if (glyph.Kind == ObservationConfigurationKind.Tracepoint && intent.RowsByStatement.TryGetValue(statementId, out var row))
                {
                    off |= row.Trace != null && !row.IsTracing;

                    // The rejection of an expression does not appear in the binding (the binding is how it attaches to the statement). Look it up from the compile replies of the expressions being sent.
                    if (row.IsTracing)
                    {
                        foreach (var expression in row.Expressions)
                        {
                            if (project.ObservationConfigurationStatus.CompilationFeedback.ResultOf(statementId, expression) is { Status: not RealtimeDebugger.Observation.Public.TraceValueExpressions.TraceValueExpressionCompilationStatus.Accepted } feedback)
                            {
                                (rejected ??= []).Add(feedback);
                            }
                        }
                    }
                }

                if (!bindings.ByStatement.TryGetValue(statementId, out var bound))
                {
                    continue;
                }

                foreach (var entry in bound)
                {
                    if (!bindings.ByKind.TryGetValue(glyph.Kind, out var report) || !report.Entries.Contains(entry))
                    {
                        continue;
                    }

                    (entries ??= []).Add(new GutterEntry(entry.Expression, entry.Status, entry.Reason));
                    worst = Worse(worst, entry.Status);
                }
            }

            if (entries is not null)
            {
                (marks ??= []).Add(new CodeGutterMark(glyph.Glyph, worst, entries, GutterTone.Own) { Rejected = rejected ?? [], Wait = wait });
            }
            else if (off)
            {
                (marks ??= []).Add(new CodeGutterMark(glyph.Glyph, null, [], GutterTone.Off));
            }
        }

        return marks;
    }

    // The gutter order is fixed as T → W. Watch Expression belongs to the values pane and is not shown in the gutter.
    private static readonly (ObservationConfigurationKind Kind, string Glyph)[] GutterGlyphs = [(ObservationConfigurationKind.Tracepoint, "T"), (ObservationConfigurationKind.WaitPoint, "W")];

    /// <summary>The order of the gutter slots (glyphs). The part draws the slots in this order, leaving a slot empty if there is no mark.</summary>
    public static readonly IReadOnlyList<string> GutterGlyphOrder = [.. GutterGlyphs.Select(glyph => glyph.Glyph)];

    /// <summary>Glyph → configuration kind. Null for a glyph not in the gutter.</summary>
    public static ObservationConfigurationKind? KindOfGlyph(string glyph)
    {
        foreach (var (kind, candidate) in GutterGlyphs)
        {
            if (candidate == glyph)
            {
                return kind;
            }
        }

        return null;
    }

    /// <summary>Selects the statements starting on this line (Span.StartLine matches the line number) from the statements on the line.</summary>
    public static int[] StatementsStartingAt(ProjectInstrumentationMap map, ReadOnlySpan<int> statementsOnLine, int lineNumber)
    {
        List<int>? starts = null;
        foreach (var statementId in statementsOnLine)
        {
            if (map.StatementMappings[statementId].Span.StartLine == lineNumber)
            {
                (starts ??= []).Add(statementId);
            }
        }

        return starts is null ? [] : [.. starts];
    }

    private static bool HasStatementStartingAt(ProjectInstrumentationMap map, ReadOnlySpan<int> statementsOnLine, int lineNumber)
    {
        foreach (var statementId in statementsOnLine)
        {
            if (map.StatementMappings[statementId].Span.StartLine == lineNumber)
            {
                return true;
            }
        }

        return false;
    }

    private static ObservationConfigurationEntryBindingStatus Worse(ObservationConfigurationEntryBindingStatus a, ObservationConfigurationEntryBindingStatus b) =>
        (ObservationConfigurationEntryBindingStatus)Math.Max((int)a, (int)b);

    /// <summary>The column range of a statement on this line (1-based, end exclusive), and the size that decides inner and outer in nesting.</summary>
    private readonly record struct StatementRange(int StatementId, int Start, int EndExclusive, long Size);

    private static StatementRange[] CollectRanges(ProjectInstrumentationMap map, ReadOnlySpan<int> statements, int lineNumber, string text)
    {
        var lineLength = text.Length;

        // A statement continuing from the previous line does not own the leading indentation (if the indentation lit up, it would look as if a statement of that line ran).
        var indentEnd = 1;
        while (indentEnd <= lineLength && char.IsWhiteSpace(text[indentEnd - 1]))
        {
            indentEnd++;
        }

        var ranges = new StatementRange[statements.Length];
        var count = 0;
        foreach (var statementId in statements)
        {
            var span = map.StatementMappings[statementId].Span;

            var start = span.StartLine == lineNumber && span.StartColumn >= 1 ? span.StartColumn : indentEnd;
            // On the last line, up to the end column (a span that closes at the start of the line = end column 1 has no characters on this line). A span without columns (0) goes to the end of the line.
            var endExclusive = span.EndLine == lineNumber && span.EndColumn >= 1 ? span.EndColumn : lineLength + 1;
            start = Math.Min(start, lineLength + 1);
            endExclusive = Math.Min(endExclusive, lineLength + 1);
            if (endExclusive <= start)
            {
                // Has no characters on this line (such as when the end of a multi-line statement closes at the start of the line).
                continue;
            }

            // Nesting is decided by the size of the whole span (looking only within the line cannot tell apart an inner and an outer that fit on the same line).
            var size = ((long)(span.EndLine - span.StartLine) << 32) + (uint)(span.EndColumn - span.StartColumn);
            ranges[count++] = new StatementRange(statementId, start, endExclusive, size);
        }

        return count == ranges.Length ? ranges : ranges[..count];
    }

    /// <summary>The statements covering the interval, from innermost (smaller span) to outermost. The shared empty list if none covers it.</summary>
    private static IReadOnlyList<int> ChainCovering(StatementRange[] ranges, int start, int endExclusive)
    {
        var covering = 0;
        foreach (var range in ranges)
        {
            if (range.Start <= start && endExclusive <= range.EndExclusive)
            {
                covering++;
            }
        }

        if (covering == 0)
        {
            return NoStatements;
        }

        var chain = new int[covering];
        var sizes = new long[covering];
        var n = 0;
        foreach (var range in ranges)
        {
            if (range.Start > start || endExclusive > range.EndExclusive)
            {
                continue;
            }

            // Insertion sort (only a few statements cover it. For equal sizes, the larger id = the inner one numbered later comes first).
            var at = n;
            while (at > 0 && (sizes[at - 1] > range.Size || (sizes[at - 1] == range.Size && chain[at - 1] < range.StatementId)))
            {
                chain[at] = chain[at - 1];
                sizes[at] = sizes[at - 1];
                at--;
            }

            chain[at] = range.StatementId;
            sizes[at] = range.Size;
            n++;
        }

        return chain;
    }

    private static bool SameChain(IReadOnlyList<int> a, IReadOnlyList<int> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }

        for (var i = 0; i < a.Count; i++)
        {
            if (a[i] != b[i])
            {
                return false;
            }
        }

        return true;
    }
}
