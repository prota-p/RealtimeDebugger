using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Screenshots;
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

/// <summary>
/// The only source of prose displayed in the UI. Components never write string literals directly and always go through here.
/// Keys are canonical terminology (English), and the locale implementation decides the display names.
/// </summary>
internal interface IUiText
{
    string ApplicationTitle { get; }

    string PaneTitle(PaneSlot slot);

    /// <summary>Hover of a pane title, for a pane whose content cannot say by itself how to read it (null if none).</summary>
    string? PaneTitleTooltip(PaneSlot slot);

    string CollapsePane { get; }

    string ExpandPane { get; }

    /// <summary>The collapse button of a pane that collapses together with the panes beside it.</summary>
    string CollapsePaneRow { get; }

    string ExpandPaneRow { get; }

    string MaximizePane { get; }

    string RestorePane { get; }

    /// <summary>Notice bar of a pane: this pane could not be drawn because of a rendering exception (details in the log).</summary>
    string PaneRenderFailed { get; }

    /// <summary>Operation that rebuilds a pane that could not be drawn.</summary>
    string PaneRenderAgain { get; }

    /// <summary>Notice bar of Code: the part of the Focus Link that could not be opened, and what was opened instead.</summary>
    string FocusLinkMissed(FocusLinkPart part);

    /// <summary>Why the pin was released in LIVE (notice bar of Code; with the tick that was pinned).</summary>
    string PinReleased(FocusPinReleaseReason reason, ulong tickSeq);

    string NoRunsConnected { get; }

    string NoFileSelected { get; }

    /// <summary>The place the Focus is waiting for (the run does not have the project). If its name is known, states what opens it when it arrives.</summary>
    string PlaceWaiting(string? projectStableKey, string? fileRelativePath);

    /// <summary>Status bar: short display of the place being waited for.</summary>
    string StatusPlaceWaiting(string? projectStableKey, string? fileRelativePath);

    /// <summary>Why the lines of the selected file cannot be drawn. path is the path it tried to read (empty when the place cannot be resolved).</summary>
    string SourceUnavailable(SourceUnavailable reason, string path);

    /// <summary>Notice bar for what is missing in the current display of the project (the position sought to is outside its recorded range, the snapshot is inconsistent).</summary>
    string ProjectDisplayGap(ProjectDisplayGap gap);

    /// <summary>Notice bar of Code: the current tick is inside a range whose value recordings were discarded at the memory limit (the values of lines last executed in that range are unknown).</summary>
    string TraceUnknownRange(ulong fromTickSeq, ulong toTickSeq);

    /// <summary>Hover of inline values: all values, and the tick and time recorded.</summary>
    string InlineValuesTitle(string values, ulong tickSeq, DateTimeOffset at);

    string RunTerminated { get; }

    string NoMethodsInFile { get; }

    /// <summary>Real time (local time, down to milliseconds).</summary>
    string ClockTime(DateTimeOffset at);

    /// <summary>Pair of a tick and its real time ("tick · time").</summary>
    string TickAt(ulong tickSeq, DateTimeOffset at);

    /// <summary>States the thread number (thread ID of the runtime) with a name. Never shown as a bare number or in the form `t12`.</summary>
    string ThreadLabel(int threadId);

    /// <summary>Statement number (RTD's id). Not shown in the text on the screen; stated only in hovers.</summary>
    string StatementLabel(int statementId);

    /// <summary>Hover of the held mark (statement): the number of threads in infinite and finite waits, the limit of the finite wait, and the time it was held.</summary>
    string HeldTooltip(HeldMarker held);

    /// <summary>Hover of the held mark (group: run, project, file, method): the number of threads under it in infinite and finite waits.</summary>
    string HeldCountTooltip(HeldCount count);

    /// <summary>Hover of the waited marker: the length of the wait and the real time it started.</summary>
    string WaitedTooltip(int waitMs, DateTimeOffset at);

    /// <summary>Hover of a gutter glyph: the binding results of the rows of the current set. Never says "applied" (the judgment is as of sending).</summary>
    string BindingTooltip(IReadOnlyList<GutterEntry> entries);

    /// <summary>Hover of the unbound badge in Explorer.</summary>
    string UnboundTooltip(int count);

    /// <summary>Hover of a gutter slot without a mark: what a click places (what is placed appears in the Observation Set pane).</summary>
    string GutterAddTooltip(ObservationConfigurationKind kind);

    /// <summary>Added to the hover of a gutter mark: what a click does to the row (removes it; a value recording that is off is also removed).</summary>
    string GutterHint(ObservationConfigurationKind kind, GutterTone tone);
    /// <summary>Popover (not modal) to confirm before removing a value recording that has expressions: a sentence that states what is removed (the value recording and the number of expressions removed with it).</summary>
    string RemoveTracepointConfirm(int expressionCount);

    /// <summary>Notice bar of Code and mark on the project Scope Node in Explorer: the project has no `ProjectStableKey` and cannot be named from configuration (built without the `.rtd` marker).</summary>
    string ObservationConfigurationProjectKeyMissing { get; }

    /// <summary>Notice bar of Code: there is no material to draw the file (the source of that time is not in the Build Snapshot, and there is no root on the current disk either).</summary>
    string BuildSnapshotMissing { get; }

    /// <summary>Notice bar of Code: the state of the snapshot cannot be read (the state file in the Recording is absent or corrupted). Even if the source of that time is missing, it cannot be known.</summary>
    string BuildSnapshotStateUnknown { get; }

    /// <summary>Empty state of `Screen`: it was captured but cannot be read (the index is corrupted or too large, the image of the tick cannot be read).</summary>
    string ScreenshotUnreadable { get; }

    /// <summary>Empty state of `Screen` (LIVE): this debugger cannot capture the screen (with the reason).</summary>
    string ScreenshotUnavailable(ScreenshotCaptureAvailability availability);

    /// <summary>Notice bar of `Screen`: the index of the run has unreadable lines (the answer may differ by those lines).</summary>
    string ScreenshotUnreadableLines(int count);

    /// <summary>Hover of the mark on the project Scope Node in Explorer: the Map of the project is not bundled in the Recording, so no snapshot could be built.</summary>
    string RecordingProjectUnreadable(RecordingProjectReadIssue issue);

    /// <summary>Notice bar (of the requesting pane): a failed request (did not get through, the expression already exists; local to the pane).</summary>
    string RequestProblemText(RequestProblem problem);

    /// <summary>Notice bar: wording of one Notice. The kind is made into a sentence, and `Detail` is added as is, as diagnostic data.</summary>
    string NoticeText(Notice notice);

    /// <summary>Notice bar: how many active Notices there are besides the latest one (`+N`).</summary>
    string NoticeOthers(int others);

    /// <summary>Hover of the notice bar: all active Notices (with times).</summary>
    /// <param name="dropped">Number of old Notices dropped at the retention limit (not stated if 0).</param>
    string NoticeTooltip(IReadOnlyList<Notice> notices, long dropped);

    /// <summary>Notice bar of the Observation Set list: persistence failure. `message` is added as is, as diagnostic data.</summary>
    string PersistenceFailed(ObservationConfigurationPersistenceFailureKind kind, string message);

    /// <summary>Header of the Observation Set list: there is no output destination (`.rtd/`), and configuration is not persisted.</summary>
    string RtdRootUnavailable { get; }

    /// <summary>Always-on group of the Observation Set pane: the group heading (`Always`), and the accessible name of the mark of the `Screenshot` item.</summary>
    string AlwaysGroupLabel { get; }

    /// <summary>Hover of the `Always` heading (what being always-on means).</summary>
    string AlwaysGroupTooltip { get; }

    /// <summary>Observation Set list: guidance when the current set has no rows (the entry for placing is the gutter of Code).</summary>
    string SetEmpty { get; }

    string ScreenshotItemLabel { get; }

    /// <summary>Hovers of the marks: the judgment of a row of an Observation Set, said in plain words (the canonical `bound` / `unbound` are in `data-*`).</summary>
    string BindingStatusLabel(ObservationConfigurationEntryBindingStatus status);

    /// <summary>Observation Set list: hover of the camera mark of a `Screenshot` (whether it is being captured; it is not matched to a build, so it does not share the words of a row).</summary>
    string ScreenshotStatusLabel(ObservationConfigurationEntryBindingStatus status);

    /// <summary>Observation Set list: why there is no judgment (hover of the mark).</summary>
    string UnjudgedLabel(ObservationConfigurationUnjudged unjudged);

    /// <summary>Observation Set list: text added to a `Screenshot` of a project not in the focused run (the reason cannot be known by looking at Screen, so only this row also states it in text).</summary>
    string ScreenshotNotInRun { get; }

    /// <summary>Observation Set list: "in effect in M of N builds", added to the judgment when the focused run has multiple builds with the same Key.</summary>
    string BindingBuildSpread(ObservationConfigurationBuildSpread spread);

    /// <summary>Observation Set list: compile result of a Watch Expression. Acceptance or the kind of failure is made into a sentence, and `ErrorSummary` is added as is, as diagnostic data.</summary>
    string CompilationFeedbackText(TraceValueExpressionCompilationResult result);

    /// <summary>Confirmation popover: the remove button.</summary>
    string ObservationConfigurationRemove { get; }

    /// <summary>Confirmation popover (not modal; removes everything placed on a statement): a sentence that states what is removed, before removing rows that have expressions.</summary>
    string RemoveAllFromStatementConfirm(int expressionCount);

    /// <summary>Confirmation popover (`Delete set` of an Observation Set): wording before removing a set that has rows (states the number of rows).</summary>
    string SetRemoveConfirm(string setName, int rowCount);

    /// <summary>Observation Set pane: the number of rows shown in the header and in the `▾` list.</summary>
    string SetContents(int rowCount);

    /// <summary>Observation Set list: hover of the set name input (what editing does, and that the id does not change).</summary>
    string SetNameTooltip { get; }

    /// <summary>Observation Set pane: hover of the header (the current set). What is in operation is the rows of this set, and T / W of the gutter and Watch Expressions added in Values also go here.</summary>
    string CurrentSetTooltip { get; }

    string SetCreatePlaceholder { get; }

    /// <summary>Observation Set list: hover of the `+` that creates a set.</summary>
    string SetCreate { get; }

    /// <summary>Observation Set pane: the length added to the wait slot of a row (the amount is stated in text).</summary>
    string RowWaitLength(TimeSpan wait);

    string ConfirmCancel { get; }
    /// <summary>Observation Set pane: hover of the `▾` in the header, and the name (accessible) of the dialog with the list for switching the current set.</summary>
    string SetChooseTooltip { get; }

    string SetChooseLabel { get; }

    /// <summary>Hover of one row in the list for switching the current set (the id, the number of problems, and that switching releases the waits of the current set). Only the current set has the number of problems.</summary>
    string SetChoiceTooltip(string setId, bool isCurrent, int? problems);

    /// <summary>Observation Set pane: hover of the header badge with the number of rows not in effect (the number of problems in the rows of the current set).</summary>
    string SetProblemsTooltip(int problems);

    /// <summary>Observation Set pane: guidance of the set note input (also serves as the faint text when there is no note).</summary>
    string SetNotePlaceholder { get; }

    /// <summary>Menu of operations: name of the popover (accessible).</summary>
    string OperationMenuLabel { get; }

    /// <summary>Menu of operations: name of an item (the same name for any object in any pane; the section heading or the pressed mark states what the operation is on).</summary>
    string OperationLabel(Operations.OperationKind kind);

    /// <summary>Menu of operations: name of the object in the section heading (also for a statement without a position). Not used for a statement with a position, which shows "file name:line".</summary>
    string OperationTargetName(Operations.OperationTarget target);

    /// <summary>Menu of operations: hover of the `⋯` on a row.</summary>
    string OperationMoreTooltip { get; }

    /// <summary>Popover for adding an expression: guidance of the input.</summary>
    string OperationExpressionPlaceholder { get; }

    /// <summary>Guidance of the note input (the in-place input of an Observation Set row, the popover for adding a note).</summary>
    string RowNotePlaceholder { get; }

    /// <summary>Observation Set pane: accessible name of the mark at the head of a row note.</summary>
    string RowNoteLabel { get; }

    /// <summary>Observation Set pane: hover of the camera in the heading of the always-on group (adds the `Screenshot` of the focused project; edits it if it exists; the reason it cannot be pressed if there is no focused project).</summary>
    string ScreenshotAddTooltip(string? projectStableKey, bool exists);

    /// <summary>Observation Set list: guidance when the always-on group has no `Screenshot` (how to add one; with no focused project, what to select first).</summary>
    string ScreenshotsEmpty(string? projectStableKey);

    /// <summary>Observation Set list: placeholder of the title fragment of a `window` target.</summary>
    string ScreenshotWindowPlaceholder { get; }

    /// <summary>Observation Set list: hover of the input of a `window` target (that it is a partial match, and where the candidates come from).</summary>
    string ScreenshotWindowTooltip { get; }

    /// <summary>Dialog for choosing the `Screenshot` target: the name (accessible), and the line at the top (which project to capture).</summary>
    string ScreenshotDialogTitle { get; }

    string ScreenshotDialogHeading(string projectStableKey);

    /// <summary>Dialog for choosing the `Screenshot` target: one phrase per kind on what is captured.</summary>
    string ScreenshotKindDescription(ScreenshotTargetKind kind);

    /// <summary>Dialog for choosing the `Screenshot` target: the process name attached to the current `window` specification (carried over even when a title fragment is typed and confirmed).</summary>
    string ScreenshotProcessNote(string processName);

    /// <summary>Dialog for choosing the `Screenshot` target: no window matches the typed title fragment now.</summary>
    string ScreenshotNoWindows { get; }

    /// <summary>Dialog for choosing the `Screenshot` target: hover of the mark on the window that matches the current specification.</summary>
    string ScreenshotCurrentWindowTooltip { get; }

    /// <summary>Preview in the dialog for choosing the `Screenshot` target: there is no candidate (no window chosen yet for `window`).</summary>
    string ScreenshotPickWindow { get; }

    /// <summary>Preview in the dialog for choosing the `Screenshot` target: there is nothing to capture for `process` (the focused run has no process of the project).</summary>
    string ScreenshotPreviewNoProcess { get; }

    /// <summary>Preview in the dialog for choosing the `Screenshot` target: why it could not be captured (not used when it was captured).</summary>
    string ScreenshotPreviewStatus(ScreenshotPreviewStatus status);

    /// <summary>Dialog for choosing the `Screenshot` target: text and hover of the button that settles on the candidate.</summary>
    string ScreenshotUseLabel { get; }

    string ScreenshotUseTooltip { get; }

    /// <summary>Dialog for choosing the `Screenshot` target: description of the kind `none` (do not capture).</summary>
    string ScreenshotNoneDescription { get; }

    /// <summary>Dialog for choosing the `Screenshot` target: text of the preview while `none` is chosen.</summary>
    string ScreenshotNonePreview { get; }

    /// <summary>Dialog for choosing the `Screenshot` target: hover of `Use` while `none` is chosen (removes the existing `Screenshot`).</summary>
    string ScreenshotNoneUseTooltip { get; }

    /// <summary>Observation Set list: hover of a `Screenshot` row (pressing it opens the dialog for choosing the target again).</summary>
    string ScreenshotEditTooltip { get; }

    string AboutOpen { get; }

    string AboutClose { get; }

    /// <summary>The license of RealtimeDebugger itself.</summary>
    string AboutLicense { get; }

    /// <summary>Guidance to the notices of the third-party components bundled in the tool (THIRD-PARTY-NOTICES.txt, written by the pack).</summary>
    string AboutNoticesFileHint { get; }

    string StatusNoFocus { get; }

    string StatusCurrentSet(string setName);

    /// <summary>Status bar: hover of the current set (what is in operation, where to switch it).</summary>
    string StatusCurrentSetTooltip { get; }

    /// <summary>Values: button that moves to the previous hit of the same statement.</summary>
    string ValuesPreviousHit { get; }

    /// <summary>Values: hover of the button that moves to the previous hit (what happens when pressed).</summary>
    string ValuesPreviousHitTooltip { get; }

    /// <summary>Values: button that moves to the next hit of the same statement.</summary>
    string ValuesNextHit { get; }

    /// <summary>Values: hover of the button that moves to the next hit (what happens when pressed).</summary>
    string ValuesNextHitTooltip { get; }

    string StatusRuns(int running, int total);

    /// <summary>Hover of runs in the status bar (what the two numbers are).</summary>
    string StatusRunsTooltip { get; }

    /// <summary>Hover of the held mark in the status bar: the number of threads held in infinite waits and waiting in finite waits, and what happens when pressed.</summary>
    string StatusHeldTooltip(int infiniteThreads, int finiteThreads);

    /// <summary>Waited badge in the Values header: the length of the most recent wait.</summary>
    string StatusWaited(int waitMs);

    string StatusLoss(long count, int incompleteRuns);

    /// <summary>Hover of loss in the status bar (what is counted, and from when; what an incomplete run is, only if there is one).</summary>
    string StatusLossTooltip(int incompleteRuns);

    /// <summary>Status bar: number of state-type problems in configuration (Unbound + Invalid + compile rejection + persistence failure).</summary>
    string StatusConfig(int count);

    /// <summary>Hover of config in the status bar.</summary>
    /// <param name="canJump">Whether a click goes to a statement (some problems have no statement to go to).</param>
    string StatusConfigTooltip(bool canJump);

    /// <summary>Status bar: number of active Notices.</summary>
    string StatusNotices(int count);

    /// <summary>Hover of notices in the status bar: what they are, and that old Notices were dropped at the retention limit (not stated if 0).</summary>
    /// <param name="canJump">Whether a click goes to the destination of the latest one.</param>
    string StatusNoticesTooltip(long dropped, bool canJump);

    /// <summary>Lamp in the status bar: Focus rules (invisible panes) failed at their last evaluation (shown only while failing).</summary>
    string StatusPoliciesFailed(int count);

    /// <summary>Title of that lamp: which rules are not in effect, that they are evaluated again at the next change, and that details are in the log.</summary>
    string StatusPoliciesFailedTitle(IReadOnlyCollection<FocusPolicyKind> policies);

    /// <summary>Usage in the status bar: the % and name of the highest amount (`–` if no run has usage).</summary>
    string StatusUsage(UsageStatusItem item);

    /// <summary>Hover of the usage item: what the number is, what happens beyond 100%, and that pressing shows the breakdown.</summary>
    string StatusUsageTooltip { get; }

    /// <summary>Seek-back time in the status bar (only while shortened by memory).</summary>
    string StatusUsageBack(double seconds);

    string StatusUsageBackTooltip { get; }

    /// <summary>Name of the usage popover (accessible), and the title per run and the length being looked at.</summary>
    string UsageLabel { get; }

    string UsageTitle(string runLabel);

    string UsageWindow(double seconds);

    /// <summary>The line under the title (what the numbers are).</summary>
    string UsageSubtitle { get; }

    /// <summary>The popover when no run has usage.</summary>
    string UsageEmpty { get; }

    /// <summary>Heading of a group, and the phrase to its right (what happens when exceeded).</summary>
    string UsageGroupName(UsageGroup group);

    string UsageGroupNote(UsageGroup group);

    /// <summary>Name of a row in the group where loss occurs (`Events per tick`, `Data per tick`).</summary>
    string UsageMeterName(UsageKind kind);

    string UsageMeterTooltip(UsageKind kind);

    string UsagePercent(int percent);

    /// <summary>Used value / limit of a row in the group where loss occurs.</summary>
    string UsageAmount(UsageMeter meter, UsageKind kind);

    /// <summary>An amount without a value (no tick with trace events, no hits).</summary>
    string UsageNone { get; }

    string UsageBusiestThread { get; }

    string UsageBusiestThreadValue(UsageThreadLine thread);

    string UsageBusiestThreadTooltip { get; }

    string UsageSendCycle { get; }

    string UsageSendCycleValue(UsageCycleLine cycle);

    string UsageSendCycleTooltip { get; }

    /// <summary>Names of the seek-back time rows (screen and files), and their hovers.</summary>
    string UsageScreen { get; }

    string UsageScreenTooltip { get; }

    string UsageFiles { get; }

    string UsageFilesTooltip { get; }

    /// <summary>Seek-back time on the screen (now, estimated, shortened by memory, the window is full).</summary>
    string UsageScreenSpan(UsageSeekBackLine line);

    string UsageMemory(long used, long limit);

    /// <summary>Seek-back time in the files, and the reason it was shortened by cutting on size.</summary>
    string UsageFilesSpan(UsageFilesLine files);

    string UsageFilesShortenedBySize { get; }

    /// <summary>Column headers of the list of heavy Tracepoints.</summary>
    string UsageHitsColumn { get; }

    string UsageDataColumn { get; }

    string UsageTimeColumn { get; }

    /// <summary>Hover of a heavy Tracepoint row (the statement and the full method name).</summary>
    string UsageStatementTooltip(UsageStatementRow row);

    /// <summary>Text for the place of a statement not in the Map.</summary>
    string UsageUnknownPlace { get; }

    /// <summary>Time of a row (total used to take values), and its hover.</summary>
    string UsageDuration(long micros);

    string UsageTimeTooltip(UsageStatementRow row);

    /// <summary>Hover of the `▸` on a row, and the name of Locals in the breakdown.</summary>
    string UsageDetailToggle { get; }

    string UsageLocals { get; }

    /// <summary>Hover of a heat bar (what its color and length mean).</summary>
    string HeatTooltip { get; }

    /// <summary>Mark for when the focused run ended and there were zero or multiple successor candidates, so it did not switch automatically.</summary>
    string RunFollowAmbiguous(int candidates);

    /// <summary>Hover of that mark (why it did not switch, and what happens or can be done next).</summary>
    string RunFollowAmbiguousTooltip(int candidates);

    /// <summary>Run row in Explorer: title of the mark that something is missing in the record: the list of reasons (the same sentences as the first row of Trace Log) and where the details are.</summary>
    string RunRecordGapTitle(IReadOnlyList<UnrecordedObservation> unrecorded, RunEnd? end, IReadOnlyList<RecordingProjectReadIssue> readIssues, RecordingNodeReadIssue? nodeReadIssue);

    /// <summary>Run row in Explorer: mark that the copy on the screen has not caught up with the Flight Recorder.</summary>
    string RunDisplayLagLabel { get; }

    /// <summary>Title of the mark that the copy on the screen has not caught up (waiting to be taken again, or not catching up).</summary>
    string RunDisplayLagTitle(RunDisplayLag lag);

    /// <summary>Toolbar: the Freeze button.</summary>
    string Freeze { get; }

    /// <summary>Toolbar: text of the button while Freeze is saving.</summary>
    string FreezeSaving { get; }

    /// <summary>Toolbar: text and hover of the capture mark (shown only while the screen of some run is being captured).</summary>
    string CapturingMark(int runs);

    string CapturingMarkTooltip { get; }

    /// <summary>List opened from the capture mark: the name (accessible), the heading, and the note on what the two operations change.</summary>
    string CapturingListLabel { get; }

    string CapturingListHeading { get; }

    string CapturingListNote { get; }

    /// <summary>List opened from the capture mark: the two operations of a row (the same as the menu of a `Screenshot` row) and their hovers.</summary>
    string CapturingTarget { get; }

    string CapturingTargetTooltip { get; }

    string CapturingRemove { get; }

    string CapturingRemoveTooltip(string projectStableKey);

    /// <summary>Toolbar: hover of Freeze (what happens; it is not a stop).</summary>
    string FreezeTooltip { get; }

    /// <summary>Toolbar: there is no output destination (`.rtd/`), so Freeze is not possible (state type; the button is disabled and the reason is in the hover).</summary>
    string FreezeUnavailable { get; }

    /// <summary>Toolbar: the Freeze request did not get through / did not complete (local to the pane; one phrase in the hover).</summary>
    string FreezeFailed { get; }

    /// <summary>The stop button in the confirmation dialog before stopping.</summary>
    string StopDebugger { get; }

    /// <summary>Toolbar menu: item that stops the debugger itself (the confirmation dialog follows).</summary>
    string StopDebuggerMenuItem { get; }

    /// <summary>Toolbar: hover and accessible name of the menu button (what the menu holds).</summary>
    string ToolbarMenu { get; }

    /// <summary>Toolbar: hover of the stop button (that the debugger itself remains even if the tab is closed).</summary>
    string StopDebuggerTooltip { get; }

    /// <summary>Toolbar: confirmation before stopping (what stops and what remains).</summary>
    string StopDebuggerConfirm { get; }

    /// <summary>Toolbar: after requesting the stop (the screen gets disconnected as it is).</summary>
    string StopDebuggerRequested { get; }

    /// <summary>Toolbar: the request was not accepted on a host that has no way to stop.</summary>
    string StopDebuggerUnavailable { get; }

    /// <summary>Toolbar: text of the search-box-shaped button that opens quick jump.</summary>
    string QuickJumpOpen { get; }

    /// <summary>Toolbar: the keyboard shortcut added to the quick jump button.</summary>
    string QuickJumpShortcut { get; }

    /// <summary>Toolbar: hover of the quick jump button (with the keyboard shortcut).</summary>
    string QuickJumpTooltip { get; }

    /// <summary>Title of the quick jump dialog (accessible name).</summary>
    string QuickJumpTitle { get; }

    string QuickJumpPlaceholder { get; }

    /// <summary>Quick jump: no file or method matches the input.</summary>
    string QuickJumpNoMatch { get; }

    /// <summary>Quick jump: there is no focused run, so there are no candidates.</summary>
    string QuickJumpNoRun { get; }

    /// <summary>Position in time in the toolbar while not pinned: the latest tick of a live run (it keeps advancing), or the end of a Recording (it does not move).</summary>
    string TimePositionLatest(bool isRecording);

    string TimePositionPinned(ulong tickSeq);

    /// <summary>Toolbar: clock time of the pinned tick (together with `TimePositionPinned`, the canonical form of a time, `117 · 14:26:25.061`; hidden when narrow).</summary>
    string TimePositionClock(DateTimeOffset at);

    /// <summary>Added to the position in time: the distance from the latest tick of where the Focus reads (only when known).</summary>
    string TimePositionBehind(TimeSpan behind, bool isRecording);

    /// <summary>Added to the position in time: what remains until the tick pinned in LIVE leaves the window.</summary>
    string TimePositionWindowLeft(TimeSpan left);

    /// <summary>Hover of the position in time (what it is now, and how to return).</summary>
    string TimePositionTooltip(bool isPinned, bool isRecording);

    /// <summary>The button that releases the pin and returns to the newest of where the Focus reads (toolbar and the right end of the Timeline): the latest tick of a live run, or the end of a Recording.</summary>
    string TimelineLatest(bool isRecording);

    string TimelineLatestTooltip(bool isPinned, bool isRecording);

    /// <summary>Hover of the Timeline: LIVE of an ended run cannot be pressed because the window cannot be read.</summary>
    string TimelineRunEnded { get; }

    /// <summary>Switch in the toolbar for where to read: the LIVE segment.</summary>
    string ModeLive { get; }

    /// <summary>Switch in the toolbar for where to read: the Recording segment. With the freeze time of the record being viewed (or, if none, last viewed). null if none was viewed.</summary>
    string ModeRecording(string? frozenAt);

    /// <summary>Recording segment and a row of the list: Recordings saved since the list was last opened in this window (the count on the segment, the word on a row, and their hovers).</summary>
    string RecordingsNew(int count);

    string RecordingsNewTooltip(int count);

    string RecordingNew { get; }

    string RecordingNewTooltip { get; }

    /// <summary>Toolbar: hover of the LIVE segment (pressing it returns to LIVE).</summary>
    string ModeLiveTooltip { get; }

    /// <summary>Toolbar: hover of the Recording segment (pressing it opens the Recordings list).</summary>
    string ModeRecordingTooltip { get; }

    /// <summary>Freeze time of a Recording (the same text in the toolbar segment and the first column of the list). Only the time if it is today.</summary>
    string RecordingFrozenAt(DateTimeOffset localFrozenAt, bool isToday);

    /// <summary>Name of a toolbar group: what to read (where to read, Freeze).</summary>
    string ToolbarGroupData { get; }

    string ToolbarGroupDataTooltip { get; }

    /// <summary>Name of a toolbar group: when to look at (position in time, Latest).</summary>
    string ToolbarGroupTime { get; }

    string ToolbarGroupTimeTooltip { get; }

    /// <summary>Name of a toolbar group: how to arrange (switching the arrangement, the menu).</summary>
    string ToolbarGroupPanes { get; }

    string ToolbarGroupPanesTooltip { get; }

    /// <summary>Toolbar: label of the arrangement switch (from the arrangement name).</summary>
    string ArrangementLabel(string arrangementName);

    /// <summary>Toolbar: hover of the arrangement switch (what the arrangement puts at the center).</summary>
    string ArrangementTooltip(string arrangementName);

    /// <summary>Title of the Recordings list (dialog).</summary>
    string RecordingsTitle { get; }

    /// <summary>Button that closes the Recordings list (dialog).</summary>
    string RecordingsClose { get; }

    /// <summary>Recordings list: one row that groups the records that cannot be opened (pressing it expands them).</summary>
    string RecordingsUnreadableGroup(int count);

    string RecordingsRefresh { get; }

    string RecordingsRefreshTooltip { get; }

    string RecordingsEmpty { get; }

    /// <summary>Recordings: there is no output destination (`.rtd/`), so there is neither a list nor Freeze.</summary>
    string RecordingsUnavailable { get; }

    /// <summary>Recordings: hover of a row (pressing the row enters it; loading is in the background).</summary>
    string RecordingEnterTooltip { get; }

    /// <summary>Recordings: the close button (only on loaded rows; unloads it).</summary>
    string RecordingClose { get; }

    /// <summary>Recordings: hover of the close button (it does not delete).</summary>
    string RecordingCloseTooltip { get; }

    /// <summary>Notice bar of Recordings: the list could not be reread (it may be old; state type; disappears once the next reread succeeds).</summary>
    string RecordingListStale { get; }

    /// <summary>Notice bar of Recordings: could not be opened (absent or corrupted; local to the pane).</summary>
    string RecordingOpenFailed { get; }

    /// <summary>Notice bar of Recordings: could not be opened (the number loaded was at the limit; local to the pane; the always-shown count has the current number, so it is not put in the sentence).</summary>
    string RecordingOpenLimitReached(int limit);

    /// <summary>Notice bar of Recordings: the number loaded has reached the limit (state type; only while reached).</summary>
    string RecordingLimitReached(int limit);

    /// <summary>Recordings: the number loaded and the limit (always shown).</summary>
    string RecordingUsage(int count, int limit);

    /// <summary>Recordings: the list, shown in the title of a row, of projects that Freeze did not put in (run, name, reason; also those that are empty = had no record in the window).</summary>
    string RecordingNotFrozenTitle(IReadOnlyList<RecordingNotFrozenRow> projects);

    /// <summary>Recordings: one run in a row (display name and length of the record: the real time, or the number of ticks for a Recording whose index does not carry the times).</summary>
    string RecordingRunSummary(string label, TimeSpan? duration, ulong tickCount);

    /// <summary>Recordings: deleting. The checkbox of a row and of the bar, the button (with the number chosen), why a row cannot be chosen, the confirmation, and the notice bar for those not deleted.</summary>
    string RecordingSelect { get; }

    string RecordingSelectAll { get; }

    string RecordingsDelete(int count);

    string RecordingsDeleteTooltip { get; }

    string RecordingCannotDeleteOpened { get; }

    string RecordingCannotDeleteWriting { get; }

    /// <param name="newest">Text of the freeze time of the newest one chosen (null if none of the chosen can be read).</param>
    /// <param name="oldest">Text of the freeze time of the oldest one chosen (null if only one has a time).</param>
    /// <param name="unreadable">How many of them cannot be opened (their time is unknown).</param>
    string RecordingsDeleteConfirm(int count, string? newest, string? oldest, int unreadable);

    string RecordingsDeleteConfirmButton { get; }

    string RecordingsDeleteFailed(int notDeleted, int requested);

    /// <summary>Recordings: hover of one run in a row (the number of ticks, which the row itself does not show when it shows the real time).</summary>
    string RecordingRunTicks(ulong tickCount);

    /// <summary>Recordings: accessible names of the first and the last screen of a row, the hover of the camera of a row whose images are not read, and the text for other runs that carry images too.</summary>
    string RecordingPreviewFirst { get; }

    string RecordingPreviewLast { get; }

    string RecordingHasScreenshots { get; }

    string RecordingPreviewOtherRuns(int runs);

    /// <summary>Values: when there is no focused statement.</summary>
    string ValuesNoStatement { get; }

    /// <summary>Values: when the statement has no Tracepoint (recording does not start).</summary>
    string ValuesNoTracepoint { get; }

    /// <summary>Values: when there is a Tracepoint but no hit yet.</summary>
    string ValuesNoHit { get; }

    /// <summary>Values: when there is no hit up to the pinned tick (does not say whether there are hits after it).</summary>
    string ValuesNoHitUpToTick { get; }

    /// <summary>Values: when the last hit is in a range whose value recordings were discarded at the memory limit, and its value does not remain.</summary>
    string ValuesUnknown { get; }

    /// <summary>The value was not taken at the last execution (a value taken earlier is not the value as of the tick being viewed, so it is not shown).</summary>
    string ValuesNotRecorded(ulong lastRunTickSeq);

    /// <summary>Text of the button that goes to the hit whose value was last taken (placed next to the value recording mark).</summary>
    string ValuesLastRecordedHit(ulong lastRecordedTickSeq);

    string ValuesLastRecordedHitTooltip(ulong lastRecordedTickSeq, bool isInWindow);

    string ValuesNotInRecording { get; }

    string ValuesStatementNotInMap { get; }

    /// <summary>Values: hover of `Watch` in the Inspect input (adds the written expression without Inspecting; to which set, and from when it is recorded).</summary>
    string WatchDraftTooltip(string currentSetName);

    /// <summary>Name of the length popover of W in the gutter (accessible).</summary>
    string WaitLengthLabel { get; }

    /// <summary>Length popover: hovers of `∞`, the milliseconds input, and `Remove`.</summary>
    string WaitInfiniteTooltip { get; }

    string WaitMillisecondsTooltip { get; }

    /// <summary>Code: labels of the segments for showing and not showing expression values to the right of lines.</summary>
    string InlineValuesOn { get; }

    string InlineValuesOff { get; }

    string InlineValuesChoiceTooltip(bool on);

    /// <summary>Hit rows of Trace Log and the right of lines in Code: it was hit but there is no expression (there is no value because no expression is placed).</summary>
    string NoWatch { get; }

    /// <summary>Hover when `no watch` can be pressed (pressing it opens the popover for choosing expressions of the statement).</summary>
    string NoWatchPickTooltip { get; }

    /// <summary>Heading and name (accessible) of the popover for choosing expressions (`Watch…`).</summary>
    string WatchPopoverLabel { get; }

    /// <summary>Popover for choosing expressions: hover of the remove button on the row of an expression that is not a single variable.</summary>
    string WatchRemoveExpressionTooltip { get; }

    /// <summary>Values: group headings (expressions, variables of the statement, free expressions of Inspect).</summary>
    string ValuesWatchGroup { get; }

    string ValuesWatchGroupTooltip { get; }

    string ValuesLocalsGroup { get; }

    string ValuesLocalsGroupTooltip { get; }

    string ValuesInspectGroup { get; }

    string ValuesInspectGroupTooltip { get; }

    /// <summary>Values: the line on how to add, shown in the Watch group when there are no expressions.</summary>
    string ValuesWatchEmpty { get; }

    /// <summary>Text in the value field of a name-only row of Values and of the values at the right of lines.</summary>
    string ValuesBeforeHitValue { get; }

    /// <summary>Values: note after the value of an expression that differs between the shown hit and the current set.</summary>
    string ValuesWatchGapNote(WatchGap gap);

    /// <summary>Hover of such an expression (Values, and the values at the right of lines).</summary>
    string WatchGapTooltip(WatchGap gap);

    /// <summary>Values: text and hover in the heading of the Locals group for a hit made with the setting that does not take Locals (one row of the opened value tree in Trace Log has the same text).</summary>
    string ValuesLocalsNotRecorded { get; }

    string ValuesLocalsNotRecordedTooltip { get; }

    /// <summary>Trace Log: the row in place of the Locals group row for a hit that did not take Locals.</summary>
    string TraceLogLocalsNotRecorded { get; }

    /// <summary>View options (Code): name of the switch for values shown to the right of lines (inline values). Kept distinct from the `Values` pane.</summary>
    string InlineValuesName { get; }

    /// <summary>Name (accessible) of the view options popover.</summary>
    string ViewOptionsLabel { get; }

    /// <summary>Hover of the `⋯` (view options) in the pane header.</summary>
    string ViewOptionsTooltip { get; }

    /// <summary>View options (Trace Log): name of the columns shown.</summary>
    string ViewOptionColumnsName { get; }

    /// <summary>View options (Trace Log): fits the width of Place to the contents again (shown only when the width is set by hand).</summary>
    string TraceLogAutoFitPlaceWidth { get; }

    string TraceLogAutoFitPlaceWidthTooltip { get; }

    /// <summary>Values: hover of the place in the header (`Program.cs:13`). The method and statementId.</summary>
    string ValuesLocationTooltip(string? method, int statementId);

    string InspectExpressionPlaceholder { get; }

    string InspectSubmit { get; }

    string InspectSubmitTooltip { get; }

    string InspectPending { get; }

    /// <summary>Inspect: accessible name of the mark on a value read now (the boundary row and the root of a free expression). Used when not read yet (after reading, the wording with the time it was read).</summary>
    string InspectReadMark { get; }

    /// <summary>Value tree: heading of the fold that groups non-public members (the same term as VS).</summary>
    string ValuesNonPublicMembers { get; }

    /// <summary>Inspect: hover of rows read later and of the mark on a value read now (evaluation time).</summary>
    string InspectEvaluatedAt(DateTimeOffset evaluatedAt);

    /// <summary>Inspect: the time the debuggee took to evaluate and copy, added next to the time it was read, and its hover.</summary>
    string InspectElapsed(long micros);

    string InspectElapsedTooltip { get; }

    /// <summary>Inspect: hover when a child read later was a getter exception (it is after the hit, so the object can no longer be used; how to take it at the hit).</summary>
    string InspectGetterFailedAfterHit { get; }

    /// <summary>Inspect: live evaluation is not possible in an ended run.</summary>
    string InspectRunEnded { get; }

    /// <summary>Values: the boundary row under the recorded values, which leads to values read later (opening it Inspects).</summary>
    string ValuesLiveBoundary { get; }

    /// <summary>Values: hover of the boundary row (above are the values at the hit, below are the values read now).</summary>
    string ValuesLiveBoundaryTooltip { get; }

    /// <summary>Values: button on the boundary row that discards the values read below and reads the current values again.</summary>
    string ValuesReread { get; }

    string ValuesRereadTooltip { get; }

    /// <summary>Value tree: heading of the group for the members of the sequence itself (`Count`, `Capacity`) (the same term as VS).</summary>
    string ValuesRawView { get; }

    /// <summary>Value tree: hover of the `Raw view` group (opening it reads now).</summary>
    string ValuesRawViewTooltip { get; }

    /// <summary>Value tree: text of the status row of a sequence (`100 of 2,340 elements`, `100 elements, more exist`, `Not enumerated`; `recorded` is added for a recorded sequence).</summary>
    string ValuesSequenceStatus(SequenceStatusRow row);

    /// <summary>Value tree: hover of the status row of a recorded sequence (the number recorded is changed by the extent of the expression, and the current sequence is read at the boundary row).</summary>
    string ValuesRecordedSequenceTooltip { get; }

    /// <summary>Names of the inputs in the extent popover (`Extent…`).</summary>
    string ExtentElementsLabel { get; }

    string ExtentDepthLabel { get; }

    string ExtentCharsLabel { get; }

    /// <summary>Hover of the `Elements` input in the extent popover (what, the range, the meaning of empty).</summary>
    string ExtentElementsTooltip { get; }

    string ExtentDepthTooltip { get; }

    string ExtentCharsTooltip { get; }

    /// <summary>Button in the extent popover that empties all 3.</summary>
    string ExtentSummaryOnly { get; }

    string ExtentSummaryOnlyTooltip { get; }

    /// <summary>How to confirm in the extent popover (Enter; takes effect in the current set).</summary>
    string ExtentApplyHint { get; }

    /// <summary>Hover of the mark on a Watch Expression with a written extent (only the numbers that are not the default, with the same names as the configuration).</summary>
    string WatchExpressionExtentTooltip(WatchExpression watchExpression);

    /// <summary>Value tree: failure row when enumeration threw midway (the reason is diagnostic data from the debuggee).</summary>
    string ValuesSequenceThrew(string detail);

    /// <summary>Value tree: hover of the status row of a sequence not enumerated (enumeration runs the code of the sequence).</summary>
    string ValuesNotEnumeratedTooltip { get; }

    /// <summary>Value tree: hover of the status row when elements are shown up to the limit readable at once (the rest are pointed to with an index expression).</summary>
    string ValuesSequenceAtMaxTooltip { get; }

    /// <summary>Value tree: hover of the count input on the status row (how many to read from the head, the range).</summary>
    string ValuesSequenceCountTooltip { get; }

    /// <summary>Value tree: button on the status row that reads the sequence again with the number in the count input.</summary>
    string ValuesReadElements { get; }

    string ValuesReadElementsTooltip { get; }

    /// <summary>Full-text dialog of a value: heading (also used as the accessible name).</summary>
    string TextViewTitle { get; }

    /// <summary>Full-text dialog of a value: number of characters (`4,812 chars`, `65,536 of 120,000 chars`, and when it is cut and the original length is unknown).</summary>
    string TextViewLength(int shown, int? total, bool isCut);

    /// <summary>Full-text dialog of a value: while reading the full text.</summary>
    string TextViewReading { get; }

    /// <summary>Full-text dialog of a value: it is cut but cannot be read now (the run ended, it cannot be pointed to with an expression).</summary>
    string TextViewCannotRead { get; }

    string TextViewClose { get; }

    /// <summary>Values: button in the Inspect input that adds the written expression as a Watch Expression.</summary>
    string WatchPromote { get; }

    /// <summary>Inspect: expression of the selected node (label of the copy field).</summary>
    string InspectSelectedExpression { get; }

    /// <summary>Inspect: makes a response status other than success into a sentence, including whether it can be retried (observation-values.md「Inspect の評価モデル」).</summary>
    string InspectStatus(InspectResponseStatus status, string errorSummary, TraceValueExpressionCompilationStatus? compilation);

    string TimelineNoRun { get; }

    /// <summary>Timeline: when there is a run but not a single tick has arrived yet.</summary>
    string TimelineNoTicks { get; }

    /// <summary>Timeline: label of the ruler (the tick number, and the nominal elapsed time derived from the tick).</summary>
    string TimelineRulerLabel(ulong tickSeq, TimeSpan elapsed);

    /// <summary>`Screen`: capturing in LIVE (the screen is not shown, because the real app screen is running).</summary>
    /// <param name="targetTitle">Title of the resolved window. null if unresolved.</param>
    string ScreenshotCapturing(string? targetTitle);

    /// <summary>`Screen`: the target window is minimized in LIVE (resumes when restored).</summary>
    /// <param name="targetTitle">Title of the resolved window. null if unresolved.</param>
    string ScreenshotMinimized(string? targetTitle);

    /// <summary>`Screen`: no matching window has been found in LIVE.</summary>
    string ScreenshotNoWindow { get; }

    /// <summary>`Screen`: there are only entries that are not captured in LIVE (duplicate, target mismatch).</summary>
    string ScreenshotInvalid { get; }

    /// <summary>`Screen`: no project of this run has a `Screenshot` intent in LIVE.</summary>
    string ScreenshotNoIntent { get; }

    /// <summary>`Screen`: there is no focused run (no run is selected).</summary>
    string ScreenshotNoRun { get; }

    /// <summary>`Screen`: the tick is in a range where capture did not take place (minimized, no matching window, after the run ended).</summary>
    string ScreenshotNotCovered { get; }

    /// <summary>`Screen`: no screen at or before this tick remains (before the start of the window).</summary>
    string ScreenshotBeforeFirst { get; }

    /// <summary>`Screen`: the open Recording has no bundled screens.</summary>
    string ScreenshotNotIncluded { get; }

    /// <summary>`Screen`: the tick of the `Screenshot Frame` being drawn and the real time it was captured.</summary>
    string ScreenshotFrameLabel(ulong tickSeq, DateTimeOffset at);

    string ScreenshotImageAlt { get; }

    /// <summary>Trace Log: when there is no focused run.</summary>
    string TraceLogNoRun { get; }

    /// <summary>Trace Log: when there is not a single record in the window (including no Tracepoint set).</summary>
    string TraceLogEmpty { get; }

    /// <summary>Trace Log: when the focused run ended and the window cannot be read (guides to Recordings).</summary>
    string TraceLogRunEnded { get; }

    /// <summary>Trace Log: guidance that what precedes the start of the window is missing (to the session files).</summary>
    string TraceLogHeadNotice { get; }

    /// <summary>Head of Trace Log: the record of this run is not complete (the reasons for observations that could not be put in the record, with the BuildId and the first tick if known; if disconnected without a signal, what follows the last received tick is unknown).</summary>
    string TraceLogRunNotRecorded(IReadOnlyList<UnrecordedObservation> unrecorded, RunEnd? end);

    /// <summary>Head of Trace Log: what could not be read in the Opened Recording (the reason and the number of unreadable lines per project, and the reason or the number of lines for the node record).</summary>
    string TraceLogRecordingNotRead(IReadOnlyList<RecordingProjectReadIssue> issues, RecordingNodeReadIssue? nodeIssue);

    /// <summary>Recordings list: why the index of a Recording cannot be read.</summary>
    string RecordingUnreadable(UnreadableRecordingReason reason);

    /// <summary>Trace Log: hover of the place part of a row (the full text of the place, and that pressing it leads somewhere different from the rest of the row).</summary>
    string TraceLogPlaceTooltip(string location);

    /// <summary>Trace Log: entry that returns to Latest (shown at the bottom right of the list only while away from the end or pinned).</summary>
    string TraceLogLatest(bool isRecording);

    /// <summary>Trace Log: hover of the entry that returns to Latest (while pinned, it also removes the pin).</summary>
    string TraceLogLatestTooltip(bool isPinned, bool isRecording);

    /// <summary>Trace Log: mark in the bar while the tree shown is older than the records (it is rebuilt off the renderer, and one rebuild takes long when very many records are retained).</summary>
    string TraceLogTreeBehind { get; }

    /// <summary>Trace Log: hover of the mark that the tree is behind (what is late, and how to see the newest rows at once).</summary>
    string TraceLogTreeBehindTooltip { get; }

    string TraceLogOrderTree { get; }

    string TraceLogOrderTime { get; }

    /// <summary>Trace Log: hover of an order choice (what the order groups or lists).</summary>
    string TraceLogOrderTooltip(TraceLogOrder order);

    /// <summary>Trace Log: heading of the order choice in the bar.</summary>
    string TraceLogCrumbOrder { get; }

    /// <summary>Trace Log: hovers of the three headings in the bar (what each group chooses or filters).</summary>
    string TraceLogCrumbOrderTooltip { get; }

    string TraceLogCrumbSetTooltip { get; }

    string TraceLogCrumbPlaceTooltip { get; }

    /// <summary>Trace Log: heading of the filter breadcrumb (the current set).</summary>
    string TraceLogCrumbSet { get; }

    /// <summary>Trace Log: heading of the filter breadcrumb (the place).</summary>
    string TraceLogCrumbPlace { get; }

    /// <summary>Trace Log: first level of the filter breadcrumb (no filter).</summary>
    string TraceLogCrumbAll { get; }

    /// <summary>Trace Log: hover of a level of the filter breadcrumb (pressing it filters down to that level).</summary>
    string TraceLogCrumbTooltip { get; }

    /// <summary>Trace Log: hovers of the first level (no filter) of the two breadcrumbs.</summary>
    string TraceLogCrumbAllSetTooltip { get; }

    string TraceLogCrumbAllPlaceTooltip { get; }

    /// <summary>Trace Log: wording of the statement level (line number).</summary>
    string TraceLogLine(int line);

    /// <summary>Trace Log: column headers, and the names of the column on/off switches in the view options.</summary>
    string TraceLogColumnName(TraceLogColumn column);

    /// <summary>Trace Log: hover of a column header (what the column holds).</summary>
    string TraceLogColumnTooltip(TraceLogColumn column);

    /// <summary>View options (Trace Log): hover of a column switch (what the column holds, and what a click does).</summary>
    string TraceLogColumnChoiceTooltip(TraceLogColumn column, bool isShown);

    /// <summary>Trace Log: hover of the expression mark at the head of the values of a hit row.</summary>
    string TraceLogExpressionsTooltip { get; }

    /// <summary>Trace Log: hover of the kind mark at the head of the Place column (null for a row without the mark).</summary>
    string? TraceLogKindTooltip(TraceLogRow row);

    /// <summary>Trace Log: hover of the handle for the width of the Place column (changes by whether it is fixed by hand).</summary>
    string TraceLogPlaceWidthTooltip(bool isFixed);

    /// <summary>Trace Log: wording of an iteration node (the line number of the loop head and the iteration number).</summary>
    string TraceLogIteration(int line, long iteration);

    /// <summary>Trace Log: number of trace events inside a closed node.</summary>
    string TraceLogNodeEventCount(int count);

    /// <summary>Hover of the headline value of a folded method node (not the value when called, but the value first recorded in that call; its line number).</summary>
    string TraceLogNodeHeadlineTooltip(int line);

    /// <summary>Trace Log: hover of the mark on a node whose parent has no record.</summary>
    string TraceLogOrphanNodeTooltip { get; }

    /// <summary>Trace Log: hover of the mark on the node of a method whose loops could not be analyzed.</summary>
    string TraceLogLoopUnanalyzedTooltip { get; }

    /// <summary>Trace Log: row of a folded sequence (the number of nodes gathered and the range of their numbers).</summary>
    string TraceLogFold(TraceLogFold fold);

    /// <summary>Trace Log: row for the start of a wait (the limit in milliseconds if finite).</summary>
    string TraceLogWaitStart(int? limitMs);

    /// <summary>Trace Log: row for the end of a wait (the reason it was left and the milliseconds waited).</summary>
    string TraceLogWaitEnd(WaitEndReason reason, int waitedMs);

    /// <summary>Trace Log: row where the current set switched (the name of the set switched to).</summary>
    string TraceLogSetSwitch(string setName);

    /// <summary>Trace Log: lost row (where it was discarded, the number, the kind).</summary>
    string TraceLogLost(ObservationLossOrigin origin, ObservationLossKind kind, long count);

    /// <summary>Notice bar of Code: wording for source authority × drift. null if no notice bar is needed (the snapshot is drawn and the working copy also matches).</summary>
    /// <remarks>When the current disk is drawn, it says "not the source at build time" even without drift (the file is not in the snapshot).</remarks>
    string? SourceNotice(SourceAuthority authority, SourceDrift drift);
}
