using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Inspect;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Observation.Public.TraceValueExpressions;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.Arrangement;
using RealtimeDebugger.UI.State.View;
using RealtimeDebugger.UI.State.Problems;

namespace RealtimeDebugger.UI.Text;

/// <summary>English display strings. The values are gathered in this class, and no storage format is decided until a second language becomes real.</summary>
internal sealed class EnglishUiText : IUiText
{
    public string ApplicationTitle => "Realtime Debugger";

    public string PaneTitle(PaneSlot slot) => slot switch
    {
        PaneSlot.Toolbar => "Toolbar",
        PaneSlot.Timeline => "Timeline (tick · elapsed)",
        PaneSlot.Explorer => "Explorer",
        PaneSlot.Methods => "Methods",
        PaneSlot.Code => "Code",
        PaneSlot.Values => "Values",
        PaneSlot.Screen => "Screen",
        PaneSlot.ObservationSets => "Observation Sets",
        PaneSlot.TraceLog => "Trace Log",
        PaneSlot.StatusBar => "Status",
        _ => throw new ArgumentOutOfRangeException(nameof(slot), slot, null),
    };

    // Clicking the title itself does nothing, so the hint says where to click.
    public string? PaneTitleTooltip(PaneSlot slot) => slot == PaneSlot.Timeline
        ? $"Top: how much code ran in each tick ({TickSpan(1)}). Bottom: when the selected place ran.\nClick in the tracks to pin the time there."
        : null;

    // The nominal length, as on the ruler of the Timeline.
    private static string TickSpan(int ticks) =>
        (ticks * TimelineProjection.MillisecondsPerTick / 1_000.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " s";

    public string CollapsePane => "Collapse";

    public string CollapsePaneRow => "Collapse row";

    public string PaneRenderFailed => "This pane failed to render (see the log). Other panes keep working.";

    public string PaneRenderAgain => "Render again";

    public string FocusLinkMissed(FocusLinkPart part) => part switch
    {
        FocusLinkPart.Recording => "The link's recording could not be opened (missing or unreadable); showing live instead.",
        FocusLinkPart.RecordingLimitReached => "The link's recording could not be opened: too many recordings are loaded. Close one in Recordings and open the link again.",
        FocusLinkPart.Run => "The link's run was not found; opened what was available instead.",
        FocusLinkPart.File => "The link's file is not in this project; opened the project only.",
        FocusLinkPart.Method => "The link's method is not in this file; opened the file only.",
        FocusLinkPart.Statement => "The link's statement is not in this file; opened the file only.",
        FocusLinkPart.Node => "The link's execution node is no longer in the window (or does not match the place); opened the place only.",
        FocusLinkPart.Hit => "The link's hit was not found at that tick; opened the statement and the tick only.",
        FocusLinkPart.Tick => "The link's tick can no longer be shown (it left the live window, or the run ended); showing the latest instead.",
        _ => "The link could not be opened (see the log).",
    };

    public string PinReleased(FocusPinReleaseReason reason, ulong tickSeq) => reason switch
    {
        FocusPinReleaseReason.RunEnded => $"The run ended, so tick {tickSeq} can no longer be shown; showing the latest instead. Freeze before a run ends to keep its past.",
        _ => $"Tick {tickSeq} left the live window; showing the latest instead. Freeze to keep a moment longer than the window.",
    };

    public string ExpandPane => "Expand";

    public string ExpandPaneRow => "Expand row";

    public string MaximizePane => "Maximize";

    public string RestorePane => "Restore";

    public string NoRunsConnected => "No runs connected";

    public string NoFileSelected => "Select a file";

    public string PlaceWaiting(string? projectStableKey, string? fileRelativePath) => (projectStableKey, fileRelativePath) switch
    {
        ({ } project, { } file) => $"{project} is not in this run yet. {file} opens when it loads.",
        ({ } project, null) => $"{project} is not in this run yet.",
        _ => "The selected project is not in this run.",
    };

    public string StatusPlaceWaiting(string? projectStableKey, string? fileRelativePath) => (projectStableKey, fileRelativePath) switch
    {
        ({ } project, { } file) => $"waiting: {project} · {file}",
        ({ } project, null) => $"waiting: {project}",
        _ => "waiting: project not in this run",
    };

    public string SourceUnavailable(SourceUnavailable reason, string path) => reason switch
    {
        Projections.SourceUnavailable.NotFound => $"Source file not found: {path}",
        Projections.SourceUnavailable.Unreadable => $"Cannot read the source file (see the debugger log): {path}",
        Projections.SourceUnavailable.Empty => "This file is empty",
        _ => "Cannot locate this source file: RTD internal inconsistency",
    };

    public string ProjectDisplayGap(ProjectDisplayGap gap) => gap switch
    {
        State.Observation.ProjectDisplayGap.OutsideRecordedRange => "This tick is outside the recorded range of this project: no heat or values are shown",
        _ => "Some statements may look not hit: RTD internal inconsistency",
    };

    public string TraceUnknownRange(ulong fromTickSeq, ulong toTickSeq)
        => $"Values recorded in ticks {fromTickSeq}–{toTickSeq} were dropped by the memory limit: lines last hit there show no value";

    public string InlineValuesTitle(string values, ulong tickSeq, DateTimeOffset at) => $"{values}\n{TickAt(tickSeq, at)}";

    public string RunTerminated => "terminated";

    public string NoMethodsInFile => "No methods in this file";

    public string ClockTime(DateTimeOffset at) => at.ToLocalTime().ToString("HH:mm:ss.fff");

    public string TickAt(ulong tickSeq, DateTimeOffset at) => $"tick {tickSeq} · {ClockTime(at)}";

    public string ThreadLabel(int threadId) => $"thread {threadId}";

    public string StatementLabel(int statementId) => $"statement {statementId}";

    public string HeldTooltip(HeldMarker held) =>
        HeldLines(held.Threads, held.LimitMs) + $"\nsince {held.Since.ToLocalTime():HH:mm:ss}";

    public string HeldCountTooltip(HeldCount count) => HeldLines(count, limitMs: null);

    // Infinite and finite are not mixed, one line each (infinite first, the same order as the marks).
    private static string HeldLines(HeldCount count, int? limitMs)
    {
        var infinite = count.Infinite > 0 ? $"held: {count.Infinite} thread(s), no time limit" : null;
        var finite = count.Finite > 0 ? $"held: {count.Finite} thread(s), with a time limit" + (limitMs is { } limit ? $" (up to {limit} ms)" : string.Empty) : null;
        return infinite is null ? finite ?? string.Empty : finite is null ? infinite : infinite + "\n" + finite;
    }

    public string WaitedTooltip(int waitMs, DateTimeOffset at) => $"waited: {waitMs} ms at {ClockTime(at)}";

    public string BindingTooltip(IReadOnlyList<GutterEntry> entries) =>
        string.Join("\n", entries.Select(entry =>
            $"{(entry.Expression is null ? string.Empty : entry.Expression + ": ")}{BindingStatusLabel(entry.Status)}{(entry.Reason is null ? string.Empty : " - " + entry.Reason)}"));

    public string UnboundTooltip(int count) => $"{count} observation setting{(count == 1 ? "" : "s")} not matched to the running build, or invalid";

    public string GutterAddTooltip(ObservationConfigurationKind kind) => kind switch
    {
        ObservationConfigurationKind.Tracepoint => "Add a tracepoint: record values each time this statement runs. Added to the current observation set.",
        ObservationConfigurationKind.WaitPoint => $"Add a waitpoint: threads pause here for {RowWaitLength(RowEdits.InitialWait)} each time they pass (a box opens to change the length). Added to the current observation set.",
        _ => string.Empty,
    };

    public string GutterHint(ObservationConfigurationKind kind, GutterTone tone) => (kind, tone) switch
    {
        (ObservationConfigurationKind.WaitPoint, _) => "Click to remove the waitpoint (held threads resume)",
        (_, GutterTone.Off) => "The tracepoint is off (turn it on from the right-click menu)\nClick to remove it",
        _ => "Click to remove the tracepoint (its watch expressions go with it)",
    };

    public string RemoveTracepointConfirm(int expressionCount) =>
        $"Remove tracepoint and {WatchExpressions(expressionCount)}?";

    public string ObservationConfigurationProjectKeyMissing => "This project has no stable key, so it cannot be configured. Build it under a directory that contains .rtd.";

    public string RequestProblemText(RequestProblem problem) => problem switch
    {
        RequestProblem.WatchExpressionDuplicate => "This expression is already watched on this statement.",
        RequestProblem.WatchExpressionNotSavable => "This expression was not added: a value row can only add a path of members and indexes. Type the expression to watch it.",
        _ => "The observation configuration request did not reach the debugger.",
    };

    public string BuildSnapshotMissing => "No source for this file: the build snapshot does not include it, and there is no project root to read from.";

    public string BuildSnapshotStateUnknown => "The state of this build snapshot could not be read; some build-time source files may be missing.";

    public string ScreenshotUnreadable => "Screens were captured around this tick, but they could not be read.";

    public string ScreenshotUnavailable(ScreenshotCaptureAvailability availability) => availability switch
    {
        ScreenshotCaptureAvailability.NoOutput => "Screens cannot be captured: there is no .rtd folder to keep them in.",
        ScreenshotCaptureAvailability.Stopped => "Screen capture stopped after a failure. Restart the debugger to capture again.",
        _ => "Screens cannot be captured in this environment.",
    };

    public string ScreenshotUnreadableLines(int count) => count == 1
        ? "1 line of this run's screenshot index could not be read; screens around it may be missing."
        : $"{count} lines of this run's screenshot index could not be read; screens around them may be missing.";

    public string RecordingProjectUnreadable(RecordingProjectReadIssue issue) => issue.NotFrozen is null
        ? "This project was not restored: " + ReadIssueReason(issue)
        : "This project is not in this recording: " + ReadIssueReason(issue);

    private static string ReadIssueReason(RecordingProjectReadIssue issue) => issue.NotFrozen switch
    {
        RecordingNotFrozenReason.TooLarge => "it was too large to freeze",
        RecordingNotFrozenReason.Other => "it could not be frozen (see the debugger log)",
        _ => ReadStatusReason(issue),
    };

    private static string ReadStatusReason(RecordingProjectReadIssue issue) => issue.Status switch
    {
        RecordingProjectReadStatus.FilesMissing => "its files are missing",
        RecordingProjectReadStatus.TooLarge => "it is too large to restore",
        RecordingProjectReadStatus.Broken => "its files are broken",
        RecordingProjectReadStatus.PathOutside => "its folder points outside the recording",
        _ => issue.MapState == RecordingMapState.Broken
            ? "the instrumentation map in the recording is broken"
            : "the recording carries no instrumentation map for it",
    };

    public string TraceLogRecordingNotRead(IReadOnlyList<RecordingProjectReadIssue> issues, RecordingNodeReadIssue? nodeIssue)
    {
        var parts = issues
            .Select(issue => issue.IsUnreadable
                ? $"{issue.ProjectName}: {ReadIssueReason(issue)}"
                : $"{issue.ProjectName}: {issue.UnreadableLines} unreadable line(s)")
            .ToList();
        if (nodeIssue is not null)
        {
            parts.Add("execution nodes: " + NodeReadIssueReason(nodeIssue));
        }

        // Even if the nodes cannot be read, the trace events are shown. "Absence does not mean it did not run" applies only to projects.
        return "Parts of this recording could not be read: " + string.Join("; ", parts) + "."
            + (issues.Count > 0 ? " Absence here may not mean it did not run." : string.Empty)
            + (nodeIssue is not null ? " Events are shown, but the calls they belong to may be unknown." : string.Empty);
    }

    private static string NodeReadIssueReason(RecordingNodeReadIssue issue) => issue.Status switch
    {
        RecordingExecutionNodesReadStatus.TooLarge => "the file is too large to read",
        RecordingExecutionNodesReadStatus.Broken => "the file is broken",
        RecordingExecutionNodesReadStatus.OtherRun => "the file belongs to another run",
        RecordingExecutionNodesReadStatus.PathOutside => "the run folder points outside the recording",
        _ => $"{issue.UnreadableLines} unreadable line(s)",
    };

    public string RecordingNotFrozenTitle(IReadOnlyList<RecordingNotFrozenRow> projects) =>
        "Not in this recording: "
        + string.Join("; ", projects.Select(project => $"{project.ProjectName} ({project.RunLabel}): " + project.Reason switch
        {
            RecordingNotFrozenReason.TooLarge => "too large to freeze",
            RecordingNotFrozenReason.Empty => "nothing was recorded",
            _ => "could not be frozen (see the debugger log)",
        }));

    public string RecordingUnreadable(UnreadableRecordingReason reason) => reason switch
    {
        UnreadableRecordingReason.OldFormat => "Cannot open: recorded by an older version",
        UnreadableRecordingReason.Broken => "Cannot open: the recording index is broken",
        UnreadableRecordingReason.Writing => "Being written (Freeze in progress)",
        _ => "Cannot open: the recording index is missing or unreadable",
    };

    public string NoticeText(Notice notice)
    {
        var subject = notice.Kind switch
        {
            NoticeKind.ObservationConfigurationRejected => notice.EntryId is { } entryId ? $"Observation configuration rejected ({entryId})" : "Observation configuration rejected",
            NoticeKind.RegistrationRejected => "Registration rejected",
            NoticeKind.ObservationNotRecorded => "Observation not recorded",
            NoticeKind.InternalInconsistency => "Internal inconsistency in RTD (part of the observation was dropped; see the log)",
            _ => notice.Kind.ToString(),
        };

        return string.IsNullOrEmpty(notice.Detail) ? subject : subject + ": " + notice.Detail;
    }

    public string NoticeOthers(int others) => $"+{others} more";

    public string NoticeTooltip(IReadOnlyList<Notice> notices, long dropped) =>
        string.Join("\n", notices.Select(notice => $"{notice.At.ToLocalTime():HH:mm:ss} {NoticeText(notice)}")
            .Concat(dropped > 0 ? [NoticesDroppedText(dropped)] : []));

    private static string NoticesDroppedText(long dropped) =>
        $"{dropped} older notice(s) were dropped by the retention limit and are not shown (any of them may have been about this)";

    public string PersistenceFailed(ObservationConfigurationPersistenceFailureKind kind, string message) => kind switch
    {
        ObservationConfigurationPersistenceFailureKind.Load => "The observation configuration file could not be loaded; started with none: " + message,
        _ => "The observation configuration could not be saved to its file: " + message,
    };

    public string RtdRootUnavailable => "No .rtd directory: the observation configuration is not persisted.";

    public string AlwaysGroupLabel => "Always";

    public string AlwaysGroupTooltip => "Captured whichever observation set is current";

    public string SetEmpty => "This set is empty. Click the gutter next to a line in Code to place a tracepoint or a waitpoint.";

    public string ScreenshotItemLabel => "Screenshot";

    public string BindingStatusLabel(ObservationConfigurationEntryBindingStatus status) => status switch
    {
        ObservationConfigurationEntryBindingStatus.Bound => "matched to the running build",
        ObservationConfigurationEntryBindingStatus.Unbound => "not matched to the running build",
        ObservationConfigurationEntryBindingStatus.Invalid => "invalid",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    public string ScreenshotStatusLabel(ObservationConfigurationEntryBindingStatus status) =>
        status == ObservationConfigurationEntryBindingStatus.Bound ? "capturing" : "not capturing";

    public string UnjudgedLabel(ObservationConfigurationUnjudged unjudged) => unjudged switch
    {
        ObservationConfigurationUnjudged.NotSent => "not sent (the tracepoint is off and there is no waitpoint)",
        ObservationConfigurationUnjudged.NotInRun => "not in this run (the project is not running in the selected run)",
        ObservationConfigurationUnjudged.Pending => "waiting for the result",
        _ => throw new ArgumentOutOfRangeException(nameof(unjudged), unjudged, null),
    };

    public string ScreenshotNotInRun => "not in this run";

    public string BindingBuildSpread(ObservationConfigurationBuildSpread spread) => $" (in effect in {spread.Effective} of {spread.Total} builds)";

    public string CompilationFeedbackText(TraceValueExpressionCompilationResult result) => result.Status switch
    {
        TraceValueExpressionCompilationStatus.Accepted => "accepted",
        TraceValueExpressionCompilationStatus.ParseError => "parse error: " + result.ErrorSummary,
        TraceValueExpressionCompilationStatus.UnknownVariable => "unknown variable: " + result.ErrorSummary,
        TraceValueExpressionCompilationStatus.TypeUnresolved => "type unresolved: " + result.ErrorSummary,
        _ => "error: " + result.ErrorSummary,
    };

    public string ObservationConfigurationRemove => "Remove";

    public string RemoveAllFromStatementConfirm(int expressionCount) =>
        $"Remove everything on this statement, including {WatchExpressions(expressionCount)}?";

    private static string WatchExpressions(int count) => $"{count} watch expression{(count == 1 ? "" : "s")}";

    public string SetRemoveConfirm(string setName, int rowCount) =>
        $"Remove the set '{setName}' with {SetContents(rowCount)}? This cannot be undone.";

    public string SetContents(int rowCount) => $"{rowCount} row{(rowCount == 1 ? "" : "s")}";

    public string SetNameTooltip => "Rename the observation set (its id does not change)";

    public string CurrentSetTooltip => "The current observation set: only its rows are observed. Marks in the gutter and watch expressions added in Values go here. Switch it with ▾.";

    public string SetCreatePlaceholder => "name of a new set";

    public string SetCreate => "Create a new observation set";

    public string RowWaitLength(TimeSpan wait) => wait == Timeout.InfiniteTimeSpan ? "∞" : $"{(long)wait.TotalMilliseconds} ms";

    public string ConfirmCancel => "Cancel";

    public string SetChooseTooltip => "Switch the current observation set (only its rows are observed)";

    public string SetChooseLabel => "Observation sets";

    public string SetChoiceTooltip(string setId, bool isCurrent, int? problems) => isCurrent
        ? problems is > 0 and var count ? $"id: {setId} (current)\n{SetProblemsTooltip(count)}" : $"id: {setId} (current)"
        : $"id: {setId}\nClick to make it the current observation set (threads held only by the one current now are released)";

    public string SetProblemsTooltip(int problems) => $"{problems} problem(s): not matched to the running build, invalid, or rejected watch expressions";

    public string SetNotePlaceholder => "Describe this route (what to follow, in what order)";

    public string OperationMenuLabel => "Actions";

    public string OperationLabel(Operations.OperationKind kind) => kind switch
    {
        Operations.OperationKind.ShowInCode => "Show in Code",
        Operations.OperationKind.FilterTraceLogHere => "Filter Trace Log here",
        Operations.OperationKind.AddTracepoint => "Add tracepoint",
        Operations.OperationKind.Watch => "Watch…",
        Operations.OperationKind.AddWaitpoint => "Add waitpoint",
        Operations.OperationKind.AddNote => "Add note…",
        Operations.OperationKind.WaitLength => "Length…",
        Operations.OperationKind.EditNote => "Edit note…",
        Operations.OperationKind.EditExpression => "Edit…",
        Operations.OperationKind.ExpressionExtent => "Extent…",
        Operations.OperationKind.SkipLocals => "Skip locals",
        Operations.OperationKind.RecordLocals => "Record locals",
        Operations.OperationKind.TurnTracepointOff => "Turn off",
        Operations.OperationKind.TurnTracepointOn => "Turn on",
        Operations.OperationKind.CopyLocation => "Copy location",
        Operations.OperationKind.CopyExpression => "Copy",
        Operations.OperationKind.RemoveTracepoint
            or Operations.OperationKind.RemoveWaitpoint
            or Operations.OperationKind.RemoveExpression => "Remove",
        Operations.OperationKind.RemoveNote => "Remove note",
        Operations.OperationKind.RemoveAllFromStatement => "Remove all from this statement",
        Operations.OperationKind.SwitchToSet => "Switch to this set",
        Operations.OperationKind.RenameSet => "Rename…",
        Operations.OperationKind.EditSetNote => "Edit note…",
        Operations.OperationKind.DeleteSet => "Delete set",
        Operations.OperationKind.AddScreenshot => "Add screenshot…",
        Operations.OperationKind.ScreenshotTarget => "Target…",
        Operations.OperationKind.RemoveScreenshot => "Remove",
        Operations.OperationKind.CopyPath => "Copy path",
        Operations.OperationKind.CopyName => "Copy name",
        Operations.OperationKind.ViewText => "View text…",
        Operations.OperationKind.InspectLastElements => $"Inspect last {Projections.SequenceQueryExpressions.LastElements} elements",
        Operations.OperationKind.InspectCount => "Inspect count",
        Operations.OperationKind.AddValueToWatch => "Add to watch",
        Operations.OperationKind.CopyValue => "Copy value",
        Operations.OperationKind.CopyValueExpression => "Copy expression",
        Operations.OperationKind.CopyRow => "Copy row",
        _ => kind.ToString(),
    };

    public string OperationTargetName(Operations.OperationTarget target) => target switch
    {
        Operations.TracepointOperationTarget => "Tracepoint",
        Operations.WaitpointOperationTarget => "Waitpoint",
        Operations.NoteOperationTarget => "Note",
        Operations.ExpressionOperationTarget => "Watch expression",
        Operations.ObservationSetOperationTarget => "Observation set",
        Operations.ScreenshotOperationTarget => "Screenshot",
        Operations.ProjectPlaceOperationTarget => "Project",
        Operations.FilePlaceOperationTarget => "File",
        Operations.MethodPlaceOperationTarget => "Method",
        Operations.ValueOperationTarget => "Value",
        Operations.EventOperationTarget { Kind: Operations.EventOperationKind.Wait } => "Wait",
        Operations.EventOperationTarget => "Hit",
        _ => "Statement",
    };

    public string OperationMoreTooltip => "Open the menu of actions (same as right-click)";

    public string OperationExpressionPlaceholder => "expression (e.g. order.Total)";

    public string ExtentElementsLabel => "Elements";

    public string ExtentDepthLabel => "Depth";

    public string ExtentCharsLabel => "Chars";

    public string ExtentElementsTooltip => $"How many elements of the sequence to record at each hit, from the head (0–{Number(TraceValueExtent.MaxElements)}). Empty records none (the summary and count only).";

    public string ExtentDepthTooltip => $"How many levels of members to record at each hit (0–{TraceValueExtent.MaxDepth}). Empty records none.";

    public string ExtentCharsTooltip => $"How many characters of each text and summary to record (1–{Number(TraceValueExtent.MaxChars)}). Empty uses the default.";

    public string ExtentSummaryOnly => "Summary only";

    public string ExtentSummaryOnlyTooltip => "Record only the summary at each hit (clears all three)";

    public string ExtentApplyHint => "Enter applies to the current set. Recorded from the next hit.";

    public string RowNotePlaceholder => "What to look at here";

    public string RowNoteLabel => "Note";

    public string ScreenshotAddTooltip(string? projectStableKey, bool exists) => (projectStableKey, exists) switch
    {
        (null, _) => "Select a file of a project to add a screenshot of it",
        (_, true) => $"Edit the screenshot of {projectStableKey}",
        _ => $"Add a screenshot of {projectStableKey} (captured whichever observation set is current)",
    };

    public string ScreenshotsEmpty(string? projectStableKey) => projectStableKey is null
        ? "No screenshots. To capture the screen of an app, select a file of its project in Explorer, then click the camera."
        : $"No screenshots. Click the camera to capture the screen of {projectStableKey}.";

    public string ScreenshotWindowPlaceholder => "part of the window title";

    public string ScreenshotWindowTooltip => "Matched against window titles (partial, case-insensitive). Pick one of the current windows or type your own. A browser tab cannot be picked on its own: open the app in its own browser window.";

    public string ScreenshotDialogTitle => "Screenshot";

    public string ScreenshotDialogHeading(string projectStableKey) => $"Capture {projectStableKey}";

    public string ScreenshotKindDescription(ScreenshotTargetKind kind) => kind switch
    {
        ScreenshotTargetKind.Process => "the main window of the debuggee process",
        ScreenshotTargetKind.Window => "a window chosen by its title (any process)",
        ScreenshotTargetKind.Desktop => "the whole screen",
        _ => string.Empty,
    };

    public string ScreenshotProcessNote(string processName) => $"only in {processName} (pick a window below to change)";

    public string ScreenshotNoWindows => "No current window matches. Press Enter to use the text as it is.";

    public string ScreenshotCurrentWindowTooltip => "Matches the current setting";

    public string ScreenshotEditTooltip => "Click to choose what to capture";

    public string ScreenshotPickWindow => "Pick a window to see it here";

    public string ScreenshotPreviewNoProcess => "The focused run has no process of this project to capture";

    public string ScreenshotPreviewStatus(ScreenshotPreviewStatus status) => status switch
    {
        Observation.Public.Screenshots.ScreenshotPreviewStatus.NoWindow => "No window matches now",
        Observation.Public.Screenshots.ScreenshotPreviewStatus.Minimized => "The window is minimized",
        Observation.Public.Screenshots.ScreenshotPreviewStatus.NoFrame => "The window did not draw in time",
        Observation.Public.Screenshots.ScreenshotPreviewStatus.Unavailable => "Capturing is not available here",
        _ => string.Empty,
    };

    public string ScreenshotUseLabel => "Use";

    public string ScreenshotUseTooltip => "Capture this (double-click a window to use it at once)";

    public string ScreenshotNoneDescription => "do not capture this project";

    public string ScreenshotNonePreview => "Nothing is captured";

    public string ScreenshotNoneUseTooltip => "Stop capturing this project (removes its screenshot)";
    public string AboutOpen => "About";

    public string AboutClose => "Close";

    public string AboutLicense => "Licensed under the Apache License 2.0.";

    public string AboutNoticesFileHint => "Notices of the bundled third-party components: THIRD-PARTY-NOTICES.txt next to the tool's files.";

    public string StatusNoFocus => "No focus";

    public string StatusCurrentSet(string setName) => $"set: {setName}";

    public string ValuesPreviousHit => "Prev hit";

    public string ValuesPreviousHitTooltip => "Show the previous hit of this statement. Time is pinned to that hit's tick.";

    public string ValuesNextHit => "Next hit";

    public string ValuesNextHitTooltip => "Show the next hit of this statement. Time is pinned to that hit's tick.";

    public string StatusCurrentSetTooltip => "The current observation set: only its rows are observed. Marks in the gutter and watch expressions added in Values go here. Switch it with ▾ in Observation Sets.";

    public string StatusRuns(int running, int total) => $"runs {running}/{total}";

    public string StatusRunsTooltip => "Runs still going / all runs. A run is one start of your app.";

    public string StatusHeldTooltip(int infiniteThreads, int finiteThreads) =>
        $"Threads held at waitpoints (all runs): {infiniteThreads} with no time limit, {finiteThreads} with a time limit"
        + (infiniteThreads > 0 ? "\nClick to go to the next statement where threads are held without a time limit" : string.Empty);

    public string StatusWaited(int waitMs) => $"waited {waitMs} ms";

    public string StatusLoss(long count, int incompleteRuns) =>
        incompleteRuns == 0 ? $"loss {count}" : $"loss {count} · {incompleteRuns} incomplete run(s)";

    public string StatusLossTooltip(int incompleteRuns) => incompleteRuns == 0
        ? "Records lost since each run started"
        : "Records lost since each run started.\nIncomplete runs also miss records that cannot be counted, or were cut off without an end notice. The reasons are at the top of their Trace Log.";

    public string StatusConfig(int count) => $"config {count}";

    public string StatusConfigTooltip(bool canJump) =>
        "Problems of the observation configuration: not matched to the running build, invalid, rejected, or not loaded or saved"
        + (canJump ? "\nClick to go to the next one" : string.Empty);

    public string StatusNotices(int count) => $"notices {count}";

    public string StatusNoticesTooltip(long dropped, bool canJump) =>
        "Messages from the debugger that still apply"
        + (dropped > 0 ? "\n" + NoticesDroppedText(dropped) : string.Empty)
        + (canJump ? "\nClick to go to the latest" : string.Empty);

    public string StatusPoliciesFailed(int count) => count == 1 ? "1 rule failing" : $"{count} rules failing";

    public string StatusUsage(UsageStatusItem item) =>
        item is { Percent: { } percent, Kind: { } kind } ? $"usage {UsagePercent(percent)} {UsageKindName(kind)}" : "usage –";

    public string StatusUsageTooltip =>
        "Observation usage: how close tracepoints and watch expressions come to the limits (live runs, last 3 s). The highest one is shown.\n" +
        "hits and data over 100% mean hits are lost; cycle over 100% means ticks arrive late.\nClick for details.";

    public string StatusUsageBack(double seconds) => $"back {Clock(seconds)}";

    public string StatusUsageBackTooltip =>
        "How far back the screen and the Control API can go. The memory for recorded values is full, so the oldest records are dropped first.";

    public string UsageLabel => "Observation usage";

    public string UsageTitle(string runLabel) => $"{UsageLabel} · {runLabel}";

    public string UsageWindow(double seconds) => $"last {seconds.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} s";

    public string UsageSubtitle => "What tracepoints and watch expressions cost right now.";

    public string UsageEmpty => "No live run reports usage yet.";

    public string UsageGroupName(UsageGroup group) => group switch
    {
        UsageGroup.Room => "Room before loss",
        UsageGroup.Slowdown => "Slowdown",
        UsageGroup.SeekBack => "Seek back",
        _ => "Heaviest tracepoints",
    };

    public string UsageGroupNote(UsageGroup group) => group switch
    {
        UsageGroup.Room => "over 100% = hits are lost",
        UsageGroup.Slowdown => "nothing is lost here",
        UsageGroup.SeekBack => "oldest records drop first",
        _ => string.Empty,
    };

    public string UsageMeterName(UsageKind kind) => kind == UsageKind.Hits ? "Events per tick" : "Data per tick";

    public string UsageMeterTooltip(UsageKind kind) => kind == UsageKind.Hits
        ? "Hits and waits the app tried to record in its busiest tick, against the events one tick can hold. Events over the limit are lost."
        : "Size of the busiest tick before trimming, against the size one tick can carry. Hits over the limit are lost.";

    public string UsagePercent(int percent) => $"{percent}%";

    public string UsageAmount(UsageMeter meter, UsageKind kind) =>
        kind == UsageKind.Hits ? $"{Number(meter.Used)} / {Number(meter.Limit)}" : Bytes(meter.Used, meter.Limit);

    public string UsageNone => "–";

    public string UsageBusiestThread => "Busiest app thread";

    public string UsageBusiestThreadValue(UsageThreadLine thread) => $"{thread.Percent}% of its time capturing values (thread {thread.ThreadId})";

    public string UsageBusiestThreadTooltip =>
        "Time the busiest app thread spent capturing values for tracepoints, against the time watched. That thread runs slower by this much.";

    public string UsageSendCycle => "Send cycle";

    public string UsageSendCycleValue(UsageCycleLine cycle) => $"{Milliseconds(cycle.UsedMicros)} of {Milliseconds(cycle.LimitMicros)} ms";

    public string UsageSendCycleTooltip =>
        "The longest time the app took to build and send one tick, against the cycle length. Over the cycle, ticks arrive late (nothing is lost).";

    public string UsageScreen => "Screen";

    public string UsageScreenTooltip => "How far back the screen and the Control API can go (records in memory)";

    public string UsageFiles => "Files";

    public string UsageFilesTooltip => "How far back the session trace-log files go (what AI reads)";

    public string UsageScreenSpan(UsageSeekBackLine line) => line.State switch
    {
        UsageScreenState.MemoryFull => $"{Clock(line.Seconds)} · memory full",
        UsageScreenState.Full => Clock(line.WindowSeconds),
        _ when line.AtMostSeconds is { } atMost => $"{Clock(line.Seconds)} now · about {Clock(atMost)} at most",
        _ => $"{Clock(line.Seconds)} now",
    };

    public string UsageMemory(long used, long limit) => $"memory {Bytes(used, limit)}";

    public string UsageFilesSpan(UsageFilesLine files) => $"{Clock(files.Seconds)} kept · up to {Clock(files.WindowSeconds)}";

    public string UsageFilesShortenedBySize => "shorter: heavy data split the files";

    public string UsageHitsColumn => "hits";

    public string UsageDataColumn => "data";

    public string UsageTimeColumn => "time";

    public string UsageStatementTooltip(UsageStatementRow row) =>
        row.Place is { } place ? $"statement {row.StatementId} · {place.FullMethodName}" : $"statement {row.StatementId} (not found in the code of this build)";

    public string UsageUnknownPlace => "unknown place";

    public string UsageDuration(long micros) =>
        micros < 1_000 ? $"{micros} µs"
        : micros < 100_000 ? $"{Milliseconds(micros)} ms"
        : $"{(micros / 1_000_000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} s";

    public string UsageTimeTooltip(UsageStatementRow row) =>
        $"time capturing values: {UsageDuration(row.CaptureMicros)} in total, longest hit {UsageDuration(row.LongestCaptureMicros)}";

    public string UsageDetailToggle => "Show or hide the share of each watch expression and of Locals";

    public string UsageLocals => "Locals";

    public string HeatTooltip => $"How recently this code ran (color) and how much of it ran in the last {TickSpan(HeatIntensity.Levels)} (length)";

    private static string UsageKindName(UsageKind kind) => kind switch
    {
        UsageKind.Hits => "hits",
        UsageKind.Data => "data",
        _ => "cycle",
    };

    // minutes:seconds (counted in minutes even beyond an hour).
    private static string Clock(double seconds)
    {
        var whole = (long)Math.Max(0, Math.Floor(seconds));
        return $"{whole / 60}:{whole % 60:00}";
    }

    private static string Milliseconds(long micros) =>
        (micros / 1_000.0).ToString(micros < 10_000 ? "0.#" : "0", System.Globalization.CultureInfo.InvariantCulture);

    // States the used value and the limit in one unit that suits the limit (`13.4 / 16 MB`).
    private static string Bytes(long used, long limit)
    {
        var (unit, scale) = limit >= 1L << 30 ? ("GB", 1L << 30) : limit >= 1L << 20 ? ("MB", 1L << 20) : limit >= 1L << 10 ? ("KB", 1L << 10) : ("B", 1L);
        string Scaled(long value) => (value / (double)scale).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        return $"{Scaled(used)} / {Scaled(limit)} {unit}";
    }

    public string StatusPoliciesFailedTitle(IReadOnlyCollection<FocusPolicyKind> policies) =>
        string.Join("\n", policies.Select(policy => policy switch
        {
            FocusPolicyKind.RunFollow => "Run follow failed: the focus may not move to the restarted run.",
            FocusPolicyKind.Seek => "Seek failed: the panes may still show another tick.",
            FocusPolicyKind.FocusUrl => "URL sync failed: the address bar may not match what you are looking at.",
            FocusPolicyKind.FocusNode => "Node selection failed: the selected node or hit may be too old to be kept.",
            FocusPolicyKind.FocusPlace => "Place tracking failed: the selected file may not follow a restarted or rebuilt project.",
            _ => policy.ToString(),
        })) + "\nIt is retried on the next change; this clears when it succeeds. See the log for details.";

    public string RunFollowAmbiguous(int candidates) => candidates == 0 ? "no successor" : $"{candidates} candidates";

    public string RunFollowAmbiguousTooltip(int candidates) => candidates == 0
        ? "This run ended, and no newer run of the same app is going. The view moves to the next one when it starts."
        : "This run ended, and the run to follow could not be decided: more than one newer run of the same app is going.\nClick to choose one from the list.";

    public string RunRecordGapTitle(
        IReadOnlyList<UnrecordedObservation> unrecorded, RunEnd? end, IReadOnlyList<RecordingProjectReadIssue> readIssues, RecordingNodeReadIssue? nodeReadIssue)
    {
        var sentences = new List<string>(3);
        var notRecorded = TraceLogRunNotRecorded(unrecorded, end);
        if (notRecorded.Length > 0)
        {
            sentences.Add(notRecorded);
        }

        if (readIssues.Count > 0 || nodeReadIssue is not null)
        {
            sentences.Add(TraceLogRecordingNotRead(readIssues, nodeReadIssue));
        }

        sentences.Add("Details are at the top of the Trace Log.");
        return string.Join("\n", sentences);
    }

    public string RunDisplayLagLabel => "behind";

    public string RunDisplayLagTitle(RunDisplayLag lag) => lag == RunDisplayLag.NotCatchingUp
        ? "The display is not keeping up with the records (see the log). Heat and latest values of this run may be stale."
        : "The display missed an update; it catches up on the next tick. Heat and latest values of this run may be stale until then.";

    public string Freeze => "Freeze";

    public string FreezeSaving => "Saving…";

    public string CapturingMark(int runs) => $"capturing {runs}";

    public string CapturingMarkTooltip => "The screen is being captured now (the number is how many runs). Capture goes on with this page closed.\nClick to see what is captured, and to change or remove it.";

    public string CapturingListLabel => "Screens being captured";

    public string CapturingListHeading => "Capturing the screen now";

    public string CapturingListNote => "Remove deletes the project's screenshot setting, so capture stops for all its runs.";

    public string CapturingTarget => "Target…";

    public string CapturingTargetTooltip => "Choose again what to capture";

    public string CapturingRemove => "Remove";

    public string CapturingRemoveTooltip(string projectStableKey) => $"Stop capturing: remove the screenshot of {projectStableKey}";

    public string FreezeTooltip => "Save the records kept so far as a recording (it is not opened; it is added to the Recording list). The app keeps running, and what you are looking at does not change.";

    public string TimePositionLatest(bool isRecording) => isRecording ? "End of recording" : "Latest";

    public string TimePositionPinned(ulong tickSeq) => $"◆ tick {tickSeq}";

    public string TimePositionClock(DateTimeOffset at) => $"· {ClockTime(at)}";

    public string TimePositionBehind(TimeSpan behind, bool isRecording) => $"· {behind.TotalSeconds:0.0} s {(isRecording ? "before end" : "ago")}";

    public string TimePositionWindowLeft(TimeSpan left) => $"window left {(int)left.TotalMinutes}:{left.Seconds:00}";

    public string TimePositionTooltip(bool isPinned, bool isRecording) =>
        !isPinned ? (isRecording ? "Showing the end of the recording" : $"Showing the latest tick (one tick is {TickSpan(1)})")
        : isRecording ? "Time is pinned to this tick of the recording. The button beside it returns to the end of the recording."
        : $"Time is pinned to this tick (one tick is {TickSpan(1)}) while the run keeps going. The tick stays readable until it is too old to be kept (the time left assumes activity on every tick); Freeze keeps it longer. Press Latest to return to the latest tick.";

    public string TimelineLatest(bool isRecording) => isRecording ? "End" : "Latest";

    public string TimelineLatestTooltip(bool isPinned, bool isRecording) => (isPinned, isRecording) switch
    {
        (true, false) => "Return to the latest tick",
        (false, false) => "Already showing the latest tick",
        (true, true) => "Return to the end of the recording",
        (false, true) => "Already showing the end of the recording",
    };

    public string TimelineRunEnded => "This run has ended, so its past can no longer be read here. Open a recording to look at its past.";

    public string FreezeUnavailable => "No .rtd directory: recordings cannot be written";

    public string FreezeFailed => "The freeze request did not complete";

    public string StopDebugger => "Stop";

    public string StopDebuggerMenuItem => "Stop debugger…";

    public string ToolbarMenu => "Open the menu of rarely used actions, such as stopping the debugger";

    public string StopDebuggerTooltip => "Stop observing every connected app (you are asked first). Closing this tab does not stop the debugger: it keeps running for apps, recordings and the Control API.";

    public string StopDebuggerConfirm => "Stop the debugger? Observation ends for every connected app (the apps keep running), and this page stops updating. Settings and recordings are kept.";

    public string StopDebuggerRequested => "The debugger is stopping. You can close this tab.";

    public string StopDebuggerUnavailable => "This host does not stop on request";

    public string QuickJumpOpen => "Go to file or method…";

    public string QuickJumpShortcut => "Ctrl+P";

    public string QuickJumpTooltip => "Go to a file or method of the selected run by typing part of its name (Ctrl+P)";

    public string QuickJumpTitle => "Go to a file or method";

    public string QuickJumpPlaceholder => "Type part of a file path or method name";

    public string QuickJumpNoMatch => "No file or method matches.";

    public string QuickJumpNoRun => "No run is selected, so there is nothing to go to.";

    public string ModeLive => "LIVE";

    public string ModeRecording(string? frozenAt) => frozenAt is null ? "Recording" : $"Recording · {frozenAt}";

    public string RecordingsNew(int count) => $"{count} new";

    public string RecordingsNewTooltip(int count) =>
        $"{count} recording{(count == 1 ? " was" : "s were")} saved since you last opened this list";

    public string RecordingNew => "new";

    public string RecordingNewTooltip => "Saved since you last opened this list";

    public string ModeLiveTooltip => "Read the live run (the app as it runs now)";

    public string ModeRecordingTooltip => "Open the list of recordings to read one";

    public string RecordingFrozenAt(DateTimeOffset localFrozenAt, bool isToday) =>
        localFrozenAt.ToString(isToday ? "HH:mm:ss" : "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    public string ToolbarGroupData => "Data";

    public string ToolbarGroupDataTooltip => "What you are reading: the live run or a recording";

    public string ToolbarGroupTime => "Time";

    public string ToolbarGroupTimeTooltip => "The moment you are looking at";

    public string ToolbarGroupPanes => "Panes";

    public string ToolbarGroupPanesTooltip => "How the panes are arranged";

    public string ArrangementLabel(string arrangementName) => arrangementName switch
    {
        "code" => "Code",
        "trace" => "Trace",
        _ => arrangementName,
    };

    public string ArrangementTooltip(string arrangementName) => arrangementName switch
    {
        "code" => "Put Code in the middle, with Explorer and Methods on the left",
        "trace" => "Put the Trace Log in the middle, with Observation Sets on the left",
        _ => arrangementName,
    };

    public string RecordingsTitle => "Recordings";

    public string RecordingsClose => "Close the list of recordings";

    public string RecordingsUnreadableGroup(int count) => count == 1 ? "1 recording can't be opened" : $"{count} recordings can't be opened";

    public string RecordingsRefresh => "Refresh";

    public string RecordingsRefreshTooltip => "Read the list of recordings again";

    public string RecordingsEmpty => "No recordings yet. Freeze to keep the current flight recorder window.";

    public string RecordingsUnavailable => "No .rtd directory: recordings are not available.";

    public string RecordingEnterTooltip => "Read this recording";

    public string RecordingClose => "Close";

    public string RecordingCloseTooltip => "Close this recording (its files are kept)";

    public string RecordingListStale => "The recording list could not be refreshed, so it may be out of date (see the log). It updates on the next successful refresh.";

    public string RecordingOpenFailed =>"The recording could not be opened (missing or unreadable).";

    public string RecordingOpenLimitReached(int limit) => $"The recording could not be opened: the limit of {limit} open recordings was reached. Close one to open another.";

    public string RecordingLimitReached(int limit) => $"All {limit} recording slots are in use. Close a recording to open another.";

    public string RecordingUsage(int count, int limit) => $"Open {count} / {limit}";

    public string RecordingRunSummary(string label, TimeSpan? duration, ulong tickCount) => duration is { } length
        ? $"{label} · {(length.TotalHours >= 1 ? $"{(int)length.TotalHours}:{length.Minutes:00}:{length.Seconds:00}" : $"{length.Minutes}:{length.Seconds:00}")}"
        : $"{label} · {RecordingRunTicks(tickCount)}";

    public string RecordingSelect => "Select to delete";

    public string RecordingSelectAll => "Select all recordings that can be deleted";

    public string RecordingsDelete(int count) => count == 0 ? "Delete…" : $"Delete {count}…";

    public string RecordingsDeleteTooltip => "Delete the selected recordings from disk (asks first)";

    public string RecordingCannotDeleteOpened => "Opened in this window. Close it to delete it";

    public string RecordingCannotDeleteWriting => "Still being written";

    public string RecordingsDeleteConfirm(int count, string? newest, string? oldest, int unreadable)
    {
        var what = count == 1 ? "Delete 1 recording" : $"Delete {count} recordings";
        var when = (newest, oldest) switch
        {
            (null, _) => string.Empty,
            (_, null) => $" ({newest})",
            _ => $" ({oldest} – {newest})",
        };
        var broken = unreadable == 0 ? string.Empty : $" {unreadable} of them can't be opened.";
        return $"{what}{when} from disk?{broken} This can't be undone.";
    }

    public string RecordingsDeleteConfirmButton => "Delete";

    public string RecordingsDeleteFailed(int notDeleted, int requested) =>
        $"{notDeleted} of {requested} recording{(requested == 1 ? string.Empty : "s")} could not be deleted (opened in a window, being written, or files in use; see the log).";

    public string RecordingRunTicks(ulong tickCount) => $"{tickCount} tick{(tickCount == 1 ? string.Empty : "s")}";

    public string RecordingPreviewFirst => "First screen of the recording";

    public string RecordingPreviewLast => "Last screen of the recording";

    public string RecordingHasScreenshots => "Includes screenshots of the screen";

    public string RecordingPreviewOtherRuns(int runs) => $"+{runs} run{(runs == 1 ? string.Empty : "s")} with screenshots";

    public string ValuesNoStatement => "Select a statement";

    public string ValuesNoTracepoint => "No tracepoint on this statement. Add one to record values.";

    public string ValuesNoHit => "Not hit yet";

    public string ValuesNoHitUpToTick => "Not hit up to this tick";

    public string ValuesUnknown => "Unknown: the last hit falls in ticks whose values were dropped by the memory limit.";

    public string ValuesNotRecorded(ulong lastRunTickSeq) => $"Ran at tick {lastRunTickSeq} · no values captured";

    public string ValuesLastRecordedHit(ulong lastRecordedTickSeq) => $"tick {lastRecordedTickSeq}";

    public string ValuesLastRecordedHitTooltip(ulong lastRecordedTickSeq, bool isInWindow) => isInWindow
        ? $"Go to the last hit of this statement that captured values (pins the time to tick {lastRecordedTickSeq})"
        : $"The last hit of this statement that captured values is at tick {lastRecordedTickSeq}, too old to be kept";

    public string ValuesNotInRecording => "This recording has no value of this statement up to this tick.";

    public string ValuesStatementNotInMap => "This statement is not in the build's instrumentation map.";

    public string WatchDraftTooltip(string currentSetName) => $"Add the written expression as a watch expression on this statement in the observation set '{currentSetName}' without inspecting it. It is recorded from the next hit.";

    public string WaitLengthLabel => "Wait length";

    public string WaitInfiniteTooltip => "Wait until resumed (no time limit)";

    public string WaitMillisecondsTooltip => "Wait this many milliseconds, then go on. Press Enter to apply.";

    public string InlineValuesName => "Inline values";

    public string ViewOptionsLabel => "View options";

    public string ViewOptionsTooltip => "Open the view options of this pane";

    public string ViewOptionColumnsName => "Columns";

    public string TraceLogAutoFitPlaceWidth => "Auto-fit place width";

    public string TraceLogAutoFitPlaceWidthTooltip => "Fit the Place column to the rows again, instead of the width set by dragging";

    public string ValuesLocationTooltip(string? method, int statementId) => method is null
        ? StatementLabel(statementId)
        : $"{method} · {StatementLabel(statementId)}";

    public string InlineValuesOn => "On";

    public string InlineValuesOff => "Off";

    public string InlineValuesChoiceTooltip(bool on) => on
        ? "Show the latest recorded values at the end of each line"
        : "Hide the values at the end of each line";

    public string NoWatch => "no watch";

    public string NoWatchPickTooltip => "No watch expressions on this statement\nClick to choose some";

    public string WatchPopoverLabel => "Watch";

    public string WatchRemoveExpressionTooltip => "Remove this watch expression";

    public string ValuesWatchGroup => "Watch";

    public string ValuesWatchGroupTooltip => "Watch expressions, recorded at each hit";

    public string ValuesLocalsGroup => "Locals";

    public string ValuesLocalsGroupTooltip => "Local variables, recorded at each hit";

    public string ValuesInspectGroup => "Inspect";

    public string ValuesInspectGroupTooltip => "Values read now from the running app";

    public string ValuesWatchEmpty => "No watch expressions. Add one from a Locals row.";

    public string ValuesBeforeHitValue => "—";

    public string ValuesWatchGapNote(WatchGap gap) => gap switch
    {
        WatchGap.NotRecorded => "not recorded in this hit",
        _ => "no longer watched",
    };

    public string WatchGapTooltip(WatchGap gap) => gap switch
    {
        WatchGap.NotRecorded => "In the current observation set, but this hit was recorded without it. It is recorded from the next hit of this statement.",
        _ => "Recorded at this hit. The current observation set does not record it now, so later hits do not have it.",
    };

    public string ValuesLocalsNotRecorded => "not recorded";

    public string TraceLogLocalsNotRecorded => "Locals not recorded";

    public string ValuesLocalsNotRecordedTooltip =>
        "This tracepoint skipped locals when it ran, so their values were not recorded. Use Record locals on the tracepoint to record them again.";

    public string InspectExpressionPlaceholder => "Expression to inspect (e.g. order.Items[0].Name)";

    public string InspectSubmit => "Inspect";

    public string InspectSubmitTooltip => "Read the expression now from the running app (not a recorded value)";

    public string InspectPending => "evaluating...";

    public string InspectReadMark => "read now (not a recorded value)";

    public string ValuesNonPublicMembers => "Non-Public members";

    public string InspectEvaluatedAt(DateTimeOffset evaluatedAt) => $"live value evaluated at {ClockTime(evaluatedAt)} (not a recorded value)";

    public string InspectElapsed(long micros) => $"· {UsageDuration(micros)}";

    public string InspectElapsedTooltip =>
        "Time the app took to evaluate the expression and copy the value. Compiling the expression and waiting for the thread are not included.";

    public string InspectGetterFailedAfterHit =>
        "This was read after the hit, and the object is no longer usable (for example, its request has finished). "
        + "To capture it at the hit, choose Add to watch from this row's menu. To read it live, hold the thread with a waitpoint first.";

    public string ValuesLiveBoundary => "Read members now";

    public string ValuesLiveBoundaryTooltip =>
        "Values above this row were recorded at the hit. Opening it reads the object kept from the hit as it is now, so values below may differ from the hit.";

    public string ValuesReread => "Read again";

    public string ValuesRereadTooltip => "Read the members again as they are now (values read earlier below this row are dropped). Closing and reopening the row also reads them again.";

    public string ValuesRawView => "Raw view";

    public string ValuesRawViewTooltip => "Members of the collection object itself (such as Count and Capacity). Opening it reads them now.";

    public string ValuesSequenceStatus(SequenceStatusRow row) => row.State switch
    {
        { Status: SequenceStatus.NotTaken } => "Not enumerated",
        { Count: { } count } => $"{Number(row.Shown)} of {Number(count)} elements{(row.IsRecorded ? " recorded" : string.Empty)}",
        _ => row.IsRecorded ? $"{Number(row.Shown)} elements recorded, more exist" : $"{Number(row.Shown)} elements, more exist",
    };

    public string WatchExpressionExtentTooltip(WatchExpression watchExpression) => $"Records more than the summary at each hit: {ExtentText(watchExpression)}. Change it with Extent….";

    // Only the numbers that are not the default, with the same names as the configuration fields (`elements 10, depth 1`).
    private static string ExtentText(WatchExpression watchExpression)
    {
        var normalized = watchExpression.Normalized();
        var parts = new List<string>(3);
        if (normalized.Elements is { } elements)
        {
            parts.Add($"elements {Number(elements)}");
        }

        if (normalized.Depth is { } depth)
        {
            parts.Add($"depth {Number(depth)}");
        }

        if (normalized.Chars is { } chars)
        {
            parts.Add($"chars {Number(chars)}");
        }

        return string.Join(", ", parts);
    }

    public string ValuesRecordedSequenceTooltip =>
        "Recorded at the hit, as many elements as the watch expression's extent says. To record more, change the extent (Extent…). To see the sequence as it is now, open Read members now under it in Values.";

    public string ValuesSequenceThrew(string detail) => $"Enumeration threw: {detail}";

    public string ValuesNotEnumeratedTooltip =>
        "This sequence has no count, so it is not enumerated by itself. Enumerating runs the sequence's code (an iterator or a query) in the app, from the start each time.";

    public string ValuesSequenceAtMaxTooltip =>
        $"Showing the most elements that can be read at once ({Number(TraceValueExtent.MaxElements)}). To see a later element, inspect an index expression (for example, items[1500]).";

    public string ValuesSequenceCountTooltip => $"Number of elements to read from the start (1 to {Number(TraceValueExtent.MaxElements)}). Enter also reads.";

    public string ValuesReadElements => "Read";

    public string ValuesReadElementsTooltip => "Read the sequence again from the start with this many elements (the elements are read as they are now)";

    public string TextViewTitle => "Text";

    public string TextViewLength(int shown, int? total, bool isCut) => (total, isCut) switch
    {
        ({ } length, true) => $"{Number(shown)} of {Number(length)} chars",
        (null, true) => $"{Number(shown)} chars, truncated",
        _ => $"{Number(shown)} chars",
    };

    public string TextViewReading => "reading the full text...";

    public string TextViewCannotRead => "The rest cannot be read now (the run has ended, or no expression points to this value).";

    public string TextViewClose => "Close";

    private static string Number(long value) => value.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);

    public string WatchPromote => "Watch";

    public string InspectRunEnded =>"This run has ended. Live evaluation is not available; recorded values stay.";

    public string InspectSelectedExpression => "Selected expression";

    public string InspectStatus(InspectResponseStatus status, string errorSummary, TraceValueExpressionCompilationStatus? compilation) => status switch
    {
        InspectResponseStatus.CacheMiss => "Nothing to evaluate: no tracepoint on this statement, or it was removed. Retry after the next hit.",
        InspectResponseStatus.EvaluationBusy => "The debuggee is busy evaluating. Retry.",
        InspectResponseStatus.EvaluationTimedOut => "Evaluation did not start in time (the capturing thread may be blocked). Retry.",
        InspectResponseStatus.RunNotFound => "The run is gone. Live evaluation is not available.",
        InspectResponseStatus.Disconnected => "The debuggee disconnected before answering. Live evaluation is not available.",
        InspectResponseStatus.ProjectNotFound or InspectResponseStatus.ProjectRuntimeNotFound => "The project is not available in the debuggee.",
        InspectResponseStatus.Error => compilation switch
        {
            TraceValueExpressionCompilationStatus.ParseError => $"Expression could not be parsed: {errorSummary}",
            TraceValueExpressionCompilationStatus.UnknownVariable => $"Unknown variable: {errorSummary}",
            TraceValueExpressionCompilationStatus.TypeUnresolved => $"Type could not be resolved: {errorSummary}",
            _ => $"Evaluation failed: {errorSummary}",
        },
        _ => $"Unexpected response: {status}",
    };

    public string TimelineNoRun => "No runs connected";

    public string TimelineNoTicks => "No ticks yet";

    // Beyond 60 minutes, only add digits to mm:ss (3 parts of hours, minutes, and seconds would change the width of the ruler labels).
    public string TimelineRulerLabel(ulong tickSeq, TimeSpan elapsed) =>
        $"{tickSeq} · {(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}";

    // In LIVE the real app screen is running, so the screen is not shown; only whether it is being captured is stated.
    public string ScreenshotCapturing(string? targetTitle) => targetTitle is null
        ? "Capturing. Not shown while live — the app itself is on screen."
        : $"Capturing \"{targetTitle}\". Not shown while live — the app itself is on screen.";

    public string ScreenshotMinimized(string? targetTitle) => targetTitle is null
        ? "The target window is minimized. Capture resumes when it is restored."
        : $"\"{targetTitle}\" is minimized. Capture resumes when it is restored.";

    public string ScreenshotNoWindow => "No window matches the target right now.";

    public string ScreenshotInvalid => "This run captures nothing: the screenshot entries conflict, or the target is the process and the debugger could not confirm which process this run is (use a window target).";

    public string ScreenshotNoIntent => "No screenshot is set for this run. Add one from Observation Sets.";

    public string ScreenshotNoRun => "No runs connected";

    public string ScreenshotNotCovered => "No screen was being captured around this tick.";

    public string ScreenshotBeforeFirst => "No screen is kept from before this tick.";

    public string ScreenshotNotIncluded => "This recording has no screens in it.";

    public string ScreenshotFrameLabel(ulong tickSeq, DateTimeOffset at) => TickAt(tickSeq, at);

    public string ScreenshotImageAlt => "Captured screen";

    public string TraceLogNoRun => "No runs connected";

    public string TraceLogEmpty => "No trace records yet. Set a tracepoint to start recording.";

    public string TraceLogRunEnded => "This run has ended. Its trace log lives in the recordings.";

    public string TraceLogHeadNotice => "Older records are outside the flight recorder window. See the session trace-log files.";

    public string TraceLogRunNotRecorded(IReadOnlyList<UnrecordedObservation> unrecorded, RunEnd? end)
    {
        // What is missing only in the session files is not missing from the record on this screen, so it is stated separately (never mixed into "the record is not complete").
        var missing = unrecorded.Where(mark => mark.Reason != UnrecordedObservationReason.NotWrittenToSession).Select(UnrecordedText).Concat(DisconnectedText(end)).ToList();
        var notInSession = unrecorded.Where(mark => mark.Reason == UnrecordedObservationReason.NotWrittenToSession).Select(UnrecordedText).ToList();
        var sentences = new List<string>(2);
        if (missing.Count > 0)
        {
            sentences.Add("This run's record is incomplete: " + string.Join("; ", missing) + ". Absence here may not mean it did not run.");
        }

        if (notInSession.Count > 0)
        {
            sentences.Add("Some of this run is not in the session files an AI reads: " + string.Join("; ", notInSession) + ".");
        }

        return string.Join(" ", sentences);
    }

    private static IEnumerable<string> DisconnectedText(RunEnd? end)
    {
        if (end is not { Kind: RunEndKind.Disconnected })
        {
            yield break;
        }

        yield return end.LastReceivedTickSeq is { } tick
            ? $"the run disconnected without an end notice, so anything after tick {tick} is unknown"
            : "the run disconnected without an end notice before any tick arrived";
    }

    private static string UnrecordedText(UnrecordedObservation unrecorded)
    {
        var reason = unrecorded.Reason switch
        {
            UnrecordedObservationReason.ProjectRejected => "a project whose registration was rejected is not recorded",
            UnrecordedObservationReason.ProjectNotRegistered => "observations of an unregistered build are not recorded",
            UnrecordedObservationReason.InvalidTick => "broken ticks were dropped",
            UnrecordedObservationReason.InvalidRecord => "broken records (such as an unreadable BuildId, or a statement outside the instrumentation map) were dropped",
            UnrecordedObservationReason.TicksNotReceived => "ticks the debuggee sent did not arrive",
            UnrecordedObservationReason.UnknownMessage => "messages the debugger cannot read were dropped",
            UnrecordedObservationReason.NotWrittenToSession => "this screen has it, but it was not written to the session files",
            _ => "tick processing failed",
        };
        var build = unrecorded.ProjectName ?? (unrecorded.BuildId is { } buildId ? buildId.ToString("N")[..8] : null);
        var subject = build is null ? reason : $"{reason} ({build})";
        return unrecorded.FirstTickSeq is { } tick ? $"{subject} from tick {tick}" : subject;
    }

    public string TraceLogPlaceTooltip(string location) =>
        $"{location}\nClick here to go to this statement without changing time. Click the rest of the row to pin time to this record.";

    public string TraceLogLatest(bool isRecording) => isRecording ? "↓ End" : "↓ Latest";

    public string TraceLogLatestTooltip(bool isPinned, bool isRecording) => (isPinned, isRecording) switch
    {
        (true, false) => "Unpin the time and go to the latest (newest rows are at the bottom)",
        (false, false) => "Go to the latest (newest rows are at the bottom)",
        (true, true) => "Unpin the time and go to the end of the recording (newest rows are at the bottom)",
        (false, true) => "Go to the end of the recording (newest rows are at the bottom)",
    };

    public string TraceLogTreeBehind => "Updating…";

    public string TraceLogTreeBehindTooltip =>
        "The tree is behind the latest records: very many records are retained, and rebuilding the tree takes a while. The Time order shows new rows at once.";

    public string TraceLogOrderTree => "Tree";

    public string TraceLogOrderTime => "Time";

    public string TraceLogOrderTooltip(TraceLogOrder order) => order == TraceLogOrder.Tree
        ? "Group events by method call and loop iteration"
        : "List events in the order they happened";

    public string TraceLogCrumbOrder => "Order";

    public string TraceLogCrumbSet => "Observation set";

    public string TraceLogCrumbOrderTooltip => "How the events are arranged";

    public string TraceLogCrumbSetTooltip => "Show all events, or only those of the statements in the current observation set";

    public string TraceLogCrumbPlaceTooltip => "Show all events, or only those of the selected project, file, method or statement";

    public string TraceLogCrumbPlace => "Place";

    public string TraceLogCrumbAll => "all";

    public string TraceLogCrumbAllSetTooltip => "Show events of all statements, in the observation set or not";

    public string TraceLogCrumbAllPlaceTooltip => "Show events of every place";

    public string TraceLogCrumbTooltip => "Narrow the log down to this";

    public string TraceLogLine(int line) => $"L{line}";

    public string TraceLogColumnName(TraceLogColumn column) => column switch
    {
        TraceLogColumn.Time => "Time",
        TraceLogColumn.Tick => "Tick",
        TraceLogColumn.Thread => "Thread",
        TraceLogColumn.Project => "Project",
        TraceLogColumn.Place => "Place",
        TraceLogColumn.Method => "Method",
        TraceLogColumn.StatementId => "Stmt",
        TraceLogColumn.Values => "Values",
        _ => column.ToString(),
    };

    public string TraceLogColumnTooltip(TraceLogColumn column) => column switch
    {
        TraceLogColumn.Time => "Clock time when the event happened",
        TraceLogColumn.Tick => $"Tick number (one tick is {TickSpan(1)})",
        TraceLogColumn.Thread => "Thread that ran the code (managed thread ID)",
        TraceLogColumn.Project => "Project the code belongs to",
        TraceLogColumn.Place => "Where it happened: file and line, method call or loop iteration",
        TraceLogColumn.Method => "Method the statement is in",
        TraceLogColumn.StatementId => "Statement number",
        TraceLogColumn.Values => "Values recorded at the hit (for a wait or a loss, what happened)",
        _ => string.Empty,
    };

    public string TraceLogColumnChoiceTooltip(TraceLogColumn column, bool isShown) =>
        $"{TraceLogColumnTooltip(column)}\nClick to {(isShown ? "hide" : "show")} this column";

    public string TraceLogExpressionsTooltip => "Watch expressions recorded at this hit";

    public string? TraceLogKindTooltip(TraceLogRow row) => row switch
    {
        { Kind: TraceLogRowKind.Hit } => "Tracepoint hit",
        { Wait: { } wait } => wait.IsInfinite ? "Wait until released" : "Wait with a time limit",
        { Kind: TraceLogRowKind.MethodNode } => "Method call",
        { Kind: TraceLogRowKind.IterationNode } => "Loop iteration",
        _ => null,
    };

    public string TraceLogPlaceWidthTooltip(bool isFixed) => isFixed
        ? "Drag to resize; Auto-fit place width in View options fits the width to the rows again"
        : "Drag to fix the width (it fits the rows when you open, close or switch)";

    public string TraceLogIteration(int line, long iteration) => $"L{line} #{iteration}";

    public string TraceLogNodeEventCount(int count) => count == 1 ? "1 event" : $"{count} events";

    public string TraceLogNodeHeadlineTooltip(int line) => $"The first values recorded in this call (L{line}), not the values when the method was called. Open the node to see every hit.";

    public string TraceLogOrphanNodeTooltip => "The parent of this node was not recorded, so it is shown as a root";

    public string TraceLogLoopUnanalyzedTooltip => "The loops of this method could not be analyzed, so its iterations are not separated";

    public string TraceLogFold(TraceLogFold fold) => fold.IsIteration
        ? $"… {fold.Count} more iterations (#{fold.From}–#{fold.To}). Click to show all."
        : $"… {fold.Count} more calls. Click to show all.";

    public string TraceLogWaitStart(int? limitMs) => limitMs is { } limit ? $"wait start (up to {limit} ms)" : "wait start";

    public string TraceLogWaitEnd(WaitEndReason reason, int waitedMs) => reason switch
    {
        WaitEndReason.Resume => $"wait end (resume): waited {waitedMs} ms",
        WaitEndReason.Shutdown => $"wait end (shutdown): waited {waitedMs} ms",
        WaitEndReason.Disconnect => $"wait end (disconnect): waited {waitedMs} ms",
        _ => $"wait end: waited {waitedMs} ms",
    };

    public string TraceLogSetSwitch(string setName) => $"switched to {setName}";

    public string TraceLogLost(ObservationLossOrigin origin, ObservationLossKind kind, long count) => origin switch
    {
        ObservationLossOrigin.Debugger => kind switch
        {
            ObservationLossKind.TraceEvent => $"lost {count} trace event(s): the debugger could not process them",
            ObservationLossKind.ExecutionActivity => "lost execution activity: the debugger could not process it",
            ObservationLossKind.ExecutionNode => $"lost {count} execution node(s): too many in this run (trace hits are kept)",
            _ => $"lost {count} record(s): the debugger could not process them",
        },
        _ => kind switch
        {
            ObservationLossKind.TraceEvent => $"lost {count} trace event(s): too many in one tick",
            ObservationLossKind.Internal => $"lost {count} observation(s): RTD internal inconsistency (see the debuggee log)",
            _ => $"lost {count} record(s)",
        },
    };

    public string? SourceNotice(SourceAuthority authority, SourceDrift drift) => (authority, drift) switch
    {
        (SourceAuthority.Disk, SourceDrift.Modified or SourceDrift.Unreadable) => "Showing the file on disk, which differs from this build. Heat may be misplaced.",
        (SourceAuthority.Disk, SourceDrift.Unverifiable) => "Showing the file on disk, not the build-time source (the build snapshot does not include it). It cannot be checked against this build.",
        (SourceAuthority.Disk, _) => "Showing the file on disk, not the build-time source (the build snapshot does not include it). It matches this build.",
        (SourceAuthority.Snapshot, SourceDrift.Modified or SourceDrift.Unreadable) => "The working copy differs from this build.",
        (SourceAuthority.Snapshot, SourceDrift.Unverifiable) => "Whether the working copy matches this build is unknown (the build has no hash for this file).",
        _ => null,
    };

}
