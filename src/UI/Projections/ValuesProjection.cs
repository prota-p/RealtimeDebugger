using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.TraceValueExpressions;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.UI.Projections;

/// <summary>The state of Values (Watch). Distinguishes the reasons there is no value and changes the text of the empty state.</summary>
public enum ValuesState
{
    /// <summary>The Focus has no statement.</summary>
    NoStatement,

    /// <summary>The statement has no Bound entry of a Tracepoint (recording does not start).</summary>
    NoTracepoint,

    /// <summary>There is a Tracepoint, but no hit yet.</summary>
    NoHit,

    /// <summary>The last hit is before the retention boundary of Layer 2, and no record of the hit remains (cannot distinguish whether there was no record or it was discarded).</summary>
    Unknown,

    /// <summary>The value was not captured the last time it ran. There is a value captured before, but it is not the value as of the tick being viewed, so it is not shown (<see cref="ValuesView.NotRecorded"/>).</summary>
    NotRecorded,

    /// <summary>In the Recording, there is no record of a value of this statement up to this tick (whether there was a Tracepoint at that time is unknown from the Recording).</summary>
    NotInRecording,

    /// <summary>The tick sought to is outside the recorded range of this project (the values have been cleared).</summary>
    OutsideRecordedRange,

    /// <summary>The statement of the Focus is not in the Map (an inconsistency of RTD itself, or a link that does not match).</summary>
    StatementNotInMap,

    /// <summary>There is a latest recorded value.</summary>
    Recorded,
}

/// <summary>The origin of a value node. From a Watch Expression (the evaluation result of a declared expression), the Locals of the statement, or a free expression of Inspect.</summary>
public enum ValueOrigin
{
    Local,
    WatchExpression,
    Inspect,
}

/// <summary>The time axis of the origin of a value node. A recorded value (the Trace Value of the latest hit), or a live evaluation obtained now by Inspect (4 of ui-internals.md「設計原則（骨格）」).</summary>
public enum ValueSource
{
    Recorded,
    Live,
}

/// <summary>One node of the value tree. Expression is the expression from the root (the key of the expansion state, and passed to Inspect as is). Children are made by the pane (recorded children or live children).</summary>
/// <param name="EvaluatedAt">The evaluation time when live (the hover of the mark for values read now, and after the text of the boundary row).</param>
/// <param name="Feedback">The result when the debuggee could not compile the expression. A node with only a mark and no value; it cannot be expanded.</param>
/// <param name="NonPublicGroupOf">For the "Non-Public members" fold, the expression of the parent it groups. A display-only group without an expression (Expression is only the key of the expansion state).</param>
/// <param name="LiveBoundaryOf">For the "read the members now" boundary row, the expression of the target to read now (the recorded value). Opening it Inspects that expression.</param>
/// <param name="IsEditable">An expression of a row of the current set (the root of a Watch Expression), which can be removed with `×` and edited by double-clicking its name. False in a Recording and for rows that are not expressions.</param>
public sealed record ValueNode(
    VariableNode Node,
    ValueOrigin Origin,
    string Expression,
    ValueSource Source = ValueSource.Recorded,
    DateTimeOffset? EvaluatedAt = null,
    TraceValueExpressionCompilationResult? Feedback = null,
    string? NonPublicGroupOf = null,
    string? LiveBoundaryOf = null,
    bool IsEditable = false)
{
    // The prefix of the form in which the debuggee (TraceValueInspectionService of Instrumentation) writes a getter exception in the summary. The evaluation status of such a child is Ok, so tell it apart by the string.
    private const string GetterThrewPrefix = "<get threw ";

    /// <summary>The text shown on the row (<see cref="ExpressionShortName"/>. The full text is <see cref="VariableNode.Name"/>).</summary>
    public string ShortName => ExpressionShortName.Of(Node.Name);

    /// <summary>Whether it is the "Non-Public members" fold. Cannot be selected (cannot be added to Watch as an expression).</summary>
    public bool IsNonPublicGroup => NonPublicGroupOf is not null;

    /// <summary>Whether it is the boundary row between the recorded value and the values read later. Has no expression and cannot be selected.</summary>
    public bool IsLiveBoundary => LiveBoundaryOf is not null;

    /// <summary>The content, when it is the status row after the elements of a node read as a sequence. Not a value, and cannot be selected.</summary>
    public SequenceStatusRow? SequenceRow { get; init; }

    /// <summary>The expression of the sequence, when it is the `Raw view` group of a node read as a sequence (the expressions of the children inside skip the group and connect to this expression). Not a value, and cannot be selected.</summary>
    public string? RawViewOf { get; init; }

    /// <summary>Whether it is the status row of a sequence.</summary>
    public bool IsSequenceStatus => SequenceRow is not null;

    /// <summary>Whether it is the `Raw view` group.</summary>
    public bool IsRawView => RawViewOf is not null;

    /// <summary>Whether it is a value read later that can be added to the Watch Expressions as an expression (rows that are not values have no expression).</summary>
    public bool CanPromote => Source == ValueSource.Live && IsValue;

    /// <summary>Whether it is the row of a recorded value (a root variable, the evaluation result of an expression, their members. Includes the name-only rows of a statement not hit yet).</summary>
    public bool IsRecordedValue => Source == ValueSource.Recorded && Feedback is null && IsValue;

    /// <summary>Whether it is a value row (has the list of value operations and can be selected). Folds, boundary rows, reason children, sequence status rows, and `Raw view` groups are not values.</summary>
    public bool IsValue => !IsNonPublicGroup && !IsLiveBoundary && !IsExpansionFailure && !IsSequenceStatus && !IsRawView;

    /// <summary>Whether it is a value that can be added to the Watch Expressions as an expression: values read later, recorded values (including the Locals variables themselves). Whether it is already among the expressions is checked against the current set by the side that makes the list.</summary>
    public bool CanWatch => CanPromote || IsRecordedValue;

    /// <summary>Whether it is a name-only row (the name comes from the Map or the current set. Has no value and cannot be opened). Also used in a hit, for what it was recorded without.</summary>
    public bool IsBeforeHit { get; init; }

    /// <summary>Null if the hit and the current set agree, and for rows that are not the root of a Watch Expression.</summary>
    public WatchGap? WatchGap { get; init; }

    /// <summary>The boundary row that reads the value of the expression now. The key of the expansion state contains a space and parentheses, so it does not collide with a string that can be written as an expression.</summary>
    public static ValueNode LiveBoundary(ValueNode owner, string label, DateTimeOffset? evaluatedAt) =>
        new(Label(label), owner.Origin, LiveBoundaryKey(owner.Expression), ValueSource.Live, evaluatedAt, LiveBoundaryOf: owner.Expression);

    /// <summary>The key of the expansion state of the expression's boundary row.</summary>
    public static string LiveBoundaryKey(string ownerExpression) => ownerExpression + " (live)";

    /// <summary>
    /// Whether it is the child giving the reason the parent's member list could not be made (the debuggee places one nameless child that cannot be evaluated). Not a member, so it has no expression and cannot be selected.
    /// </summary>
    public bool IsExpansionFailure => Node.Name.Length == 0 && Node.EvaluationStatus != EvaluationStatus.Ok;

    /// <summary>
    /// Whether a child read later by Inspect was a getter exception (such as an `HttpContext` whose request has ended, which can no longer be used after the hit).
    /// Getter exceptions of recorded values are facts at the time of the hit, so they are not included (the guidance on reasons and means applies only when read later).
    /// </summary>
    public bool IsLiveGetterFailure => Source == ValueSource.Live && Node.Summary.StartsWith(GetterThrewPrefix, StringComparison.Ordinal);

    /// <summary>
    /// The expression of a child. Indexes (`[2]`) are concatenated as is, and members and elements referred to by order (`ElementAt(2)`) are joined with `.`. For a child that cannot be bound with the static type of the parent expression (<see cref="VariableNode.NeedsCast"/>),
    /// the parent expression is cast to the type indicated by the debuggee before joining (`((Game.Laser)w).Heat`).
    /// </summary>
    public static string ChildExpression(string parentExpression, VariableNode child, string castTypeName)
    {
        var owner = child.NeedsCast && castTypeName.Length > 0 ? "((" + castTypeName + ")" + parentExpression + ")" : parentExpression;
        return child.Name.StartsWith('[') ? owner + child.Name : owner + "." + child.Name;
    }

    /// <summary>
    /// The child node sequence of a parent. The children and the cast type are taken from the parent of the same response (the recorded parent, or the live Inspect result) (because the actual type may differ between recording and live).
    /// Non-public children are grouped into one "Non-Public members" after the public ones (the same as VS).
    /// </summary>
    /// <remarks>
    /// The expressions of the children inside folds and `Raw view` skip the group and connect directly to the parent expression.
    /// A sequence read later (a node with <see cref="VariableNode.Sequence"/> of the response) is ordered as elements → the status row → the `Raw view` group.
    /// A recorded sequence is elements → the status row (there is no `Raw view`).
    /// </remarks>
    public static IReadOnlyList<ValueNode> ChildrenOf(ValueNode parent, VariableNode owner, ValueSource source, DateTimeOffset? evaluatedAt, ValueTreeLabels labels)
    {
        var castTypeName = owner.ChildCastTypeName;
        if (parent.NonPublicGroupOf is { } groupOwner)
        {
            return [.. owner.Children.Select(child => Child(parent, groupOwner, child, castTypeName, source, evaluatedAt))];
        }

        if (source == ValueSource.Live && !parent.IsRawView
            && owner.Sequence is { Status: SequenceStatus.Taken or SequenceStatus.Threw or SequenceStatus.NotTaken } sequence)
        {
            return SequenceChildrenOf(parent, owner, sequence, evaluatedAt, labels);
        }

        if (source == ValueSource.Recorded && owner.Sequence is { Status: SequenceStatus.Taken or SequenceStatus.Threw } recorded)
        {
            return RecordedSequenceChildrenOf(parent, owner, recorded);
        }

        var memberOwner = parent.RawViewOf ?? parent.Expression;
        var nodes = owner.Children
            .Where(child => !child.IsNonPublic)
            .Select(child => Child(parent, memberOwner, child, castTypeName, source, evaluatedAt))
            .ToList();
        var nonPublic = owner.Children.Where(child => child.IsNonPublic).ToList();
        if (nonPublic.Count > 0)
        {
            // The fold inherits the parent's cast type (the expressions of the children inside connect directly to the parent expression).
            var group = new VariableNode(labels.NonPublicMembers, string.Empty, string.Empty, VariableKind.Unspecified, nonPublic, ChildCastTypeName: castTypeName);
            nodes.Add(new ValueNode(group, parent.Origin, NonPublicGroupKey(parent.Expression), source, evaluatedAt, NonPublicGroupOf: memberOwner));
        }

        return nodes;
    }

    /// <summary>
    /// The children of a sequence read later: elements → the status row (there are more, not enumerated, the enumeration threw. Not shown if none of these) → the `Raw view` group.
    /// The `Raw view` of a sequence that is not enumerated has the members contained in the response (not read again when opened). Otherwise it is empty, and opening it reads with `elements` 0.
    /// </summary>
    private static List<ValueNode> SequenceChildrenOf(ValueNode parent, VariableNode owner, SequenceState sequence, DateTimeOffset? evaluatedAt, ValueTreeLabels labels)
    {
        var notTaken = sequence.Status == SequenceStatus.NotTaken;
        var nodes = new List<ValueNode>(owner.Children.Count + 2);
        if (!notTaken)
        {
            nodes.AddRange(owner.Children.Select(child => Child(parent, parent.Expression, child, owner.ChildCastTypeName, ValueSource.Live, evaluatedAt)));
        }

        if (notTaken || sequence.More || sequence.Status == SequenceStatus.Threw)
        {
            nodes.Add(new ValueNode(Label(string.Empty), parent.Origin, parent.Expression + " (sequence)", ValueSource.Live, evaluatedAt)
            {
                SequenceRow = new SequenceStatusRow(parent.Expression, sequence, notTaken ? 0 : owner.Children.Count),
            });
        }

        var raw = notTaken
            ? new VariableNode(labels.RawView, string.Empty, string.Empty, VariableKind.Unspecified, owner.Children, ChildCastTypeName: owner.ChildCastTypeName, Sequence: sequence)
            : Label(labels.RawView);
        nodes.Add(new ValueNode(raw, parent.Origin, parent.Expression + " (raw)", ValueSource.Live, evaluatedAt) { RawViewOf = parent.Expression });
        return nodes;
    }

    /// <summary>
    /// The children of a recorded sequence: elements → the status row (there are more, the enumeration threw). Has no number field and no `Raw view` (the past cannot be read again, and the copied node does not have the members of the sequence itself).
    /// The current sequence is read from the boundary row that the pane places after it.
    /// </summary>
    private static List<ValueNode> RecordedSequenceChildrenOf(ValueNode parent, VariableNode owner, SequenceState sequence)
    {
        var nodes = new List<ValueNode>(owner.Children.Count + 1);
        nodes.AddRange(owner.Children.Select(child => Child(parent, parent.Expression, child, owner.ChildCastTypeName, ValueSource.Recorded, null)));
        if (RecordedSequence.HasStatusRow(sequence))
        {
            nodes.Add(new ValueNode(Label(string.Empty), parent.Origin, parent.Expression + " (sequence)")
            {
                SequenceRow = new SequenceStatusRow(parent.Expression, sequence, owner.Children.Count, IsRecorded: true),
            });
        }

        return nodes;
    }

    private static ValueNode Child(ValueNode parent, string ownerExpression, VariableNode child, string castTypeName, ValueSource source, DateTimeOffset? evaluatedAt) =>
        new(child, parent.Origin, ChildExpression(ownerExpression, child, castTypeName), source, evaluatedAt);

    private static VariableNode Label(string text) => new(text, string.Empty, string.Empty, VariableKind.Unspecified, []);

    // The key of the expansion state. Contains a space and parentheses, so it does not collide with a string that can be written as an expression (a child expression).
    private static string NonPublicGroupKey(string parentExpression) => parentExpression + " (non-public)";
}

/// <summary>The position of a hit (the tick of the hit and the trace event number). The same way of pointing as the hit of the Focus.</summary>
public readonly record struct ValuesHitPosition(ulong TickSeq, ulong HitSeq);

/// <summary>The header of Values: the record of which statement, when, and on which thread. Also states whether the run is alive (whether Inspect is possible) and held / waited.</summary>
/// <param name="IsRunRunning">Whether the debuggee with the same run id is alive in live (Inspect goes to live even while viewing a Recording).</param>
/// <param name="Waited">The fact that the statement waited in the recent window (a finite WaitPoint). Decays by the same formula as the mark in Code.</param>
/// <remarks>The heading does not say "the statement ran" (no heat bar is placed. Whether it ran is told by Code and the rows of Observation Sets).</remarks>
public sealed record ValuesHeader(
    Guid RunId,
    Guid BuildId,
    int StatementId,
    string File,
    int Line,
    string Method,
    ulong TickSeq,
    DateTimeOffset HitAt,
    int ThreadId,
    bool IsRunRunning,
    HeldMarker? Held,
    WaitedMarker? Waited)
{
    /// <summary>The hit of the same statement before the shown hit (within the window. In time order). Null if there is none.</summary>
    public ValuesHitPosition? PreviousHit { get; init; }

    /// <summary>The hit of the same statement after the shown hit (within the window. Including those after the tick of the Focus). Null if there is none.</summary>
    public ValuesHitPosition? NextHit { get; init; }
}

/// <summary>The content of "ran, but the value was not captured": the tick in which it last ran, and where the last captured value is.</summary>
/// <param name="LastRunTickSeq">The tick in which the statement (the group of statements with the same start) last ran, up to the tick being viewed.</param>
/// <param name="LastRecordedTickSeq">The tick of the last captured value.</param>
/// <param name="LastRecorded">Where to go for the hit of the last captured value (only when it is within the window. A hit that left the window cannot be selected).</param>
public sealed record ValuesNotRecorded(
    Guid RunId, Guid BuildId, int StatementId, ulong LastRunTickSeq, ulong LastRecordedTickSeq, ValuesHitPosition? LastRecorded);

/// <summary>Where the statement that the root rows belong to is (the target to add to and the position when opening the list of operations from a row).</summary>
public sealed record ValuesStatement(Guid RunId, Guid BuildId, int StatementId, string File, int Line);

/// <summary>The display content of the Values pane. The roots are the Watch group → the Locals group (divided by <see cref="ValueNode.Origin"/>).</summary>
public sealed record ValuesView(ValuesState State, ValuesHeader? Header, IReadOnlyList<ValueNode> Roots)
{
    /// <summary>Exists only when <see cref="ValuesState.NotRecorded"/>.</summary>
    public ValuesNotRecorded? NotRecorded { get; init; }

    /// <summary>Exists only when <see cref="ValuesState.NoHit"/> (a statement not hit yet). The roots are name-only rows.</summary>
    public ValuesStatement? NotHit { get; init; }

    /// <summary>Whether the shown hit occurred under a setting that does not capture Locals (the Locals group has only names, and its heading states the reason).</summary>
    public bool LocalsNotRecorded { get; init; }

    public static readonly ValuesView NoStatementView = new(ValuesState.NoStatement, null, []);

    // The same display if the snapshot references are the same. The pane uses this to skip re-rendering (narrows down by comparing snapshots, not by the change set).
    public bool Equals(ValuesView? other) =>
        other is not null && State == other.State && Equals(Header, other.Header) && LocalsNotRecorded == other.LocalsNotRecorded && Equals(NotRecorded, other.NotRecorded) && Equals(NotHit, other.NotHit) && Roots.SequenceEqual(other.Roots);

    public override int GetHashCode() => HashCode.Combine(State, Header, Roots.Count);
}

/// <summary>The mapping from the Observation State Store (latest recorded values, bindings, held) + the statement of the Focus → Values (Watch). Pure functions.</summary>
/// <remarks>
/// The record holds which nodes are from Watch Expressions. The Bound entries of the binding report (kind <see cref="ObservationConfigurationKind.WatchExpression"/>) add the current intent: what is editable, rejected expressions, how the hit differs from the current set (<see cref="ShownWatchExpressions"/>), and the rows before a hit.
/// The order is the Watch group (results of Watch Expressions. Declaration order) → the Locals group (all of them. Variables made into expressions are not dropped either). The values at the right of lines (<see cref="CodeProjection"/>) use the same order. Trace Log shows only the record (<see cref="OrderRoots"/>).
/// </remarks>
internal static class ValuesProjection
{
    /// <param name="isLiveRunRunning">Whether the live run with the same run id is alive (whether Inspect is possible. Not whether the run on the Recording side is alive).</param>
    /// <param name="isRecording">Whether a Recording is being viewed. A project of a Recording has no intent (binding), so the reason there is no value cannot be told by whether there is a Tracepoint.</param>
    /// <param name="focusHit">The hit of the Focus. If the window has a hit of this statement at that position, shows the values of that hit, not the latest recorded value.</param>
    /// <param name="window">The window of the project of the Focus (to look up the previous and next hits. Without it, there are none).</param>
    public static ValuesView Build(
        RunState? run, RunProjectState? project, int? statementId, bool isLiveRunRunning, bool isRecording = false,
        ValuesHitPosition? focusHit = null, TraceTickHistory? window = null)
    {
        if (run is null || project is null || statementId is not { } id)
        {
            return ValuesView.NoStatementView;
        }

        if ((uint)id >= (uint)project.InstrumentationMap.StatementMappings.Count)
        {
            // It is not that nothing is selected; the selected statement is not in the Map. Do not say "Select a statement".
            return new ValuesView(ValuesState.StatementNotInMap, null, []);
        }

        id = ShownStatementOfStart(project, id, focusHit, window);

        var latest = project.LatestRecordedValueOf(id);
        var picked = focusHit is { } position && window is not null ? HitAt(window, id, position) : null;
        // The answer as of the tick being viewed. If the value was not captured the last time it ran, do not substitute a value captured before (while the hit of the Focus is selected, the values of that hit).
        var status = project.LatestValueStatusOfStart(id);
        if (picked is null && status != LatestTraceStatus.Recorded)
        {
            // If the tick sought to is outside the recorded range of this project, the values have been cleared (never make the values of an earlier tick look like the current ones).
            if (project.DisplayGap == ProjectDisplayGap.OutsideRecordedRange)
            {
                return new ValuesView(ValuesState.OutsideRecordedRange, null, []);
            }

            // "Unknown" (the record was discarded before the retention boundary) is a blank in the facts, so show it before dividing by whether there is intent.
            if (status == LatestTraceStatus.Unknown)
            {
                return new ValuesView(ValuesState.Unknown, null, []);
            }

            if (latest is not null)
            {
                var lastRecorded = new ValuesHitPosition(latest.TickSeq, latest.Hit.Seq);
                return new ValuesView(ValuesState.NotRecorded, null, [])
                {
                    NotRecorded = new ValuesNotRecorded(
                        run.RunId, project.BuildId, id, project.LastHitSeqOfStart(id), latest.TickSeq,
                        window is not null && HitAt(window, id, lastRecorded) is not null ? lastRecorded : null),
                };
            }

            if (isRecording)
            {
                return new ValuesView(ValuesState.NotInRecording, null, []);
            }

            // Reaching here means "no value has ever been captured yet". LIVE divides the reason by whether there is a Tracepoint.
            if (!HasBoundEntry(project.ObservationConfigurationStatus.Bindings, ObservationConfigurationKind.Tracepoint, id))
            {
                return new ValuesView(ValuesState.NoTracepoint, null, []);
            }

            var notHitStatement = project.InstrumentationMap.StatementMappings[id];
            var notHitFile = (uint)notHitStatement.FileId < (uint)project.InstrumentationMap.FileMappings.Count
                ? project.InstrumentationMap.FileMappings[notHitStatement.FileId].FileRelativePath
                : string.Empty;
            return new ValuesView(ValuesState.NoHit, null, BeforeHitRoots(project, id))
            {
                NotHit = new ValuesStatement(run.RunId, project.BuildId, id, notHitFile, notHitStatement.Span.StartLine),
            };
        }

        var map = project.InstrumentationMap;
        var statement = map.StatementMappings[id];
        var file = (uint)statement.FileId < (uint)map.FileMappings.Count ? map.FileMappings[statement.FileId] : null;
        var method = file is not null && (uint)statement.MethodId < (uint)file.MethodMappings.Count
            ? MethodDisplayName.Shorten(file.MethodMappings[statement.MethodId].MethodName, MethodDisplayName.SharedPrefixLength(file.MethodMappings))
            : string.Empty;
        HeldMarker? held = project.Held.TryGetValue(id, out var heldStatement) ? HeldMarker.Of(heldStatement) : null;

        // The waited mark decays by the same formula as Code (closeness to the tick being drawn). 0 = outside the window, so it is not shown.
        WaitedMarker? waited = null;
        if (project.Waited.TryGetValue(id, out var waitedStatement))
        {
            var intensity = HeatIntensity.FromAge(run.TickSeq, waitedStatement.TickSeq);
            waited = intensity > 0 ? new WaitedMarker(waitedStatement.WaitMs, waitedStatement.At, intensity) : null;
        }

        // The hit of the Focus if there is one; otherwise the last hit up to the tick of the Focus (the last one within that tick).
        var shownTick = picked is null ? latest!.TickSeq : focusHit!.Value.TickSeq;
        var shown = picked ?? latest!.Hit;
        var (previous, next) = window is null ? (null, null) : Neighbors(window, id, shownTick, picked is null ? null : focusHit!.Value.HitSeq);
        var header = new ValuesHeader(
            run.RunId, project.BuildId, id, file?.FileRelativePath ?? string.Empty, statement.Span.StartLine, method,
            shownTick, shown.At, shown.ThreadId, isLiveRunRunning, held, waited) { PreviousHit = previous, NextHit = next };

        var roots = RootsOf(shown, project, id, withIntent: !isRecording);
        if (shown.LocalsNotRecorded)
        {
            roots = WithLocalNamesOnly(roots, project, id);
        }

        return new ValuesView(ValuesState.Recorded, header, roots)
        {
            LocalsNotRecorded = shown.LocalsNotRecorded,
        };
    }

    /// <summary>
    /// The Locals group of a hit that did not capture Locals: lists only the names of the Map, as for a statement not hit yet, and shows no values (the group heading states the reason).
    /// The rows remain value rows so that names can be made into expressions (`Add to watch`).
    /// </summary>
    private static IReadOnlyList<ValueNode> WithLocalNamesOnly(IReadOnlyList<ValueNode> roots, RunProjectState project, int statementId)
    {
        var names = LocalNamesBeforeHit(project, statementId);
        if (names.Count == 0)
        {
            return roots;
        }

        var all = new List<ValueNode>(roots.Count + names.Count);
        all.AddRange(roots);
        foreach (var name in names)
        {
            all.Add(new ValueNode(NameOnly(name), ValueOrigin.Local, name) { IsBeforeHit = true });
        }

        return all;
    }

    /// <summary>
    /// The roots of a hit: the expression group (<see cref="ShownWatchExpressions"/>) → the variable group. An expression that remains only in the record is not editable (the intent has nothing to remove).
    /// </summary>
    private static IReadOnlyList<ValueNode> RootsOf(TraceHitEntry hit, RunProjectState project, int statementId, bool withIntent)
    {
        var expressions = ShownWatchExpressions.Of(hit, project, statementId, withIntent);
        var roots = new List<ValueNode>(expressions.Count + hit.Locals.Count);
        foreach (var expression in expressions)
        {
            roots.Add(new ValueNode(
                expression.Recorded ?? NameOnly(expression.Expression), ValueOrigin.WatchExpression, expression.Expression, Feedback: expression.Rejected, IsEditable: expression.IsEditable)
            {
                IsBeforeHit = expression.Gap == WatchGap.NotRecorded,
                WatchGap = expression.Gap,
            });
        }

        AddLocals(roots, hit);
        return roots;
    }

    /// <summary>
    /// Among the statements at the start of the statement of the Focus (such as get and init of a record), the one whose values are shown: if the hit of the Focus is a hit of a statement at the start, that statement;
    /// otherwise the last recorded statement (the one with the newer tick. If the same, the statement of the Focus). If the start has only one, the statement of the Focus.
    /// </summary>
    private static int ShownStatementOfStart(RunProjectState project, int statementId, ValuesHitPosition? focusHit, TraceTickHistory? window)
    {
        var members = project.StatementStarts.Of(statementId);
        if (members.Length <= 1)
        {
            return statementId;
        }

        if (focusHit is { } position && window is not null)
        {
            foreach (var record in window.Records)
            {
                if (record.TickSeq == position.TickSeq && record.FindEvent(position.HitSeq) is TraceHitEntry hit
                    && project.StatementStarts.AreSameStart(statementId, hit.StatementId))
                {
                    return hit.StatementId;
                }
            }
        }

        var shown = statementId;
        var shownTick = project.LatestRecordedValueOf(statementId)?.TickSeq;
        foreach (var member in members)
        {
            if (project.LatestRecordedValueOf(member)?.TickSeq is { } tick && (shownTick is null || tick > shownTick))
            {
                (shown, shownTick) = (member, tick);
            }
        }

        return shown;
    }

    /// <summary>The hit at the position in the window. Null if there is no record, there is no hit with the number, or it is a hit of another statement.</summary>
    private static TraceHitEntry? HitAt(TraceTickHistory window, int statementId, ValuesHitPosition position)
    {
        foreach (var record in window.Records)
        {
            if (record.TickSeq == position.TickSeq)
            {
                return record.FindEvent(position.HitSeq) is TraceHitEntry hit && hit.StatementId == statementId ? hit : null;
            }
        }

        return null;
    }

    /// <summary>
    /// The hits of the same statement before and after the shown hit (within the window. In number order). Does not follow the filter.
    /// </summary>
    /// <param name="hitSeq">The number of the shown hit. Null is "the last hit of this statement within the tick" (the default of Watch).</param>
    internal static (ValuesHitPosition? Previous, ValuesHitPosition? Next) Neighbors(TraceTickHistory window, int statementId, ulong tickSeq, ulong? hitSeq)
    {
        ValuesHitPosition? previous = null;
        var shown = hitSeq ?? 0;
        var isShownKnown = hitSeq is not null;
        foreach (var record in window.Records)
        {
            var events = record.Events;
            if (record.TickSeq == tickSeq && !isShownKnown)
            {
                isShownKnown = true;
                for (var i = events.Count - 1; i >= 0; i--)
                {
                    if (events[i] is TraceHitEntry && events[i].StatementId == statementId)
                    {
                        shown = events[i].Seq;
                        break;
                    }
                }
            }

            for (var i = 0; i < events.Count; i++)
            {
                if (events[i] is not TraceHitEntry || events[i].StatementId != statementId)
                {
                    continue;
                }

                var seq = events[i].Seq;
                if (record.TickSeq < tickSeq || (record.TickSeq == tickSeq && seq < shown))
                {
                    previous = new ValuesHitPosition(record.TickSeq, seq);
                }
                else if (record.TickSeq > tickSeq || seq > shown)
                {
                    return (previous, new ValuesHitPosition(record.TickSeq, seq));
                }
            }
        }

        return (previous, null);
    }

    /// <summary>
    /// The order of the roots of a hit's values: the expression group (evaluation results of Watch Expressions. Record order = the order placed) → the variable group (Locals (arrival order) → `this` → variables whose summary is only a type name).
    /// An expression is not put under a variable even if it starts with the variable's name, but listed as an expression in the expression group. This is the order of Trace Log.
    /// </summary>
    /// <remarks>The record holds the origin (<see cref="TraceHitEntry.WatchExpressions"/> or <see cref="TraceHitEntry.Locals"/>). The current intent is not looked at, so changing the intent does not change how recorded hits look.</remarks>
    internal static IReadOnlyList<ValueNode> OrderRoots(TraceHitEntry hit)
    {
        var watchExpressions = hit.WatchExpressions;
        var roots = new List<ValueNode>(watchExpressions.Count + hit.Locals.Count);
        for (var i = 0; i < watchExpressions.Count; i++)
        {
            roots.Add(new ValueNode(watchExpressions[i], ValueOrigin.WatchExpression, watchExpressions[i].Name));
        }

        AddLocals(roots, hit);
        return roots;
    }

    // All Locals, without dropping variables made into expressions. Variables → `this` → values whose summary is only a type name (arrival order within each set), placing readable values first.
    private static void AddLocals(List<ValueNode> roots, TraceHitEntry hit)
    {
        var locals = hit.Locals;
        for (var group = 0; group < 3; group++)
        {
            for (var i = 0; i < locals.Count; i++)
            {
                if (LocalGroupOf(locals[i]) == group)
                {
                    roots.Add(new ValueNode(locals[i], ValueOrigin.Local, locals[i].Name));
                }
            }
        }
    }

    /// <summary>
    /// The roots of a statement not hit yet: the expression group (the expressions of the statement in the current set. An expression whose compile was rejected is a mark node) → the Locals group (the names of the Map).
    /// There are no values yet, so every row has only a name and cannot be opened (<see cref="ValueNode.IsBeforeHit"/>).
    /// </summary>
    private static IReadOnlyList<ValueNode> BeforeHitRoots(RunProjectState project, int statementId)
    {
        var roots = new List<ValueNode>();
        var status = project.ObservationConfigurationStatus;
        if (status.Bindings.ByKind.TryGetValue(ObservationConfigurationKind.WatchExpression, out var report))
        {
            foreach (var entry in report.Entries)
            {
                if (entry.StatementId != statementId || entry.Status != ObservationConfigurationEntryBindingStatus.Bound || entry.Expression is not { } expression)
                {
                    continue;
                }

                var feedback = status.CompilationFeedback.ResultOf(statementId, expression) is { Status: not TraceValueExpressionCompilationStatus.Accepted } rejected ? rejected : null;
                roots.Add(new ValueNode(NameOnly(expression), ValueOrigin.WatchExpression, expression, Feedback: feedback, IsEditable: true) { IsBeforeHit = feedback is null });
            }
        }

        foreach (var name in LocalNamesBeforeHit(project, statementId))
        {
            roots.Add(new ValueNode(NameOnly(name), ValueOrigin.Local, name) { IsBeforeHit = true });
        }

        return roots;
    }

    /// <summary>
    /// The order of the Locals names of a statement not hit yet (the names of the Map). The popover for choosing expressions (`Watch…`) shows the same order. Empty if the statement is not in the Map.
    /// As in the order after a hit, `this` goes to the end (there are no summaries yet, so values that are only a type name cannot be separated).
    /// </summary>
    internal static IReadOnlyList<string> LocalNamesBeforeHit(RunProjectState project, int statementId)
    {
        var statements = project.InstrumentationMap.StatementMappings;
        if ((uint)statementId >= (uint)statements.Count)
        {
            return [];
        }

        var locals = statements[statementId].Locals;
        var names = new List<string>(locals.Count);
        foreach (var isThis in (ReadOnlySpan<bool>)[false, true])
        {
            foreach (var local in locals)
            {
                if ((local.Name == "this") == isThis)
                {
                    names.Add(local.Name);
                }
            }
        }

        return names;
    }

    private static VariableNode NameOnly(string name) => new(name, string.Empty, string.Empty, VariableKind.Unspecified, []);

    private static int LocalGroupOf(VariableNode variable) =>
        variable.Name == "this" ? 1 : TypeNameText.IsTypeNameOnly(variable) ? 2 : 0;

    internal static bool HasBoundEntry(ProjectBindings bindings, ObservationConfigurationKind kind, int statementId)
    {
        if (!bindings.ByKind.TryGetValue(kind, out var report))
        {
            return false;
        }

        foreach (var entry in report.Entries)
        {
            if (entry.StatementId == statementId && entry.Status == ObservationConfigurationEntryBindingStatus.Bound)
            {
                return true;
            }
        }

        return false;
    }
}
