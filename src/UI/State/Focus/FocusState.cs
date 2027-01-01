using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Public.FocusLinks;
using RealtimeDebugger.UI.Eventing;

namespace RealtimeDebugger.UI.State.Focus;

/// <summary>
/// "What is being viewed now". All panes subscribe to this, and panes do not communicate with each other directly.
/// User operations never change facts; they can change only this Focus or the configuration files.
/// </summary>
/// <remarks>
/// <para>
/// One per Viewpoint (circuit). Never make it static or a global singleton
/// (the premise for making "each window looks at a different place" work later with multiple windows; ui-internals.md「マルチウィンドウへの拡張方針」).
/// </para>
/// <para>
/// The narrowing axis is run → project(build) → file → method → statement. Reselecting an outer one drops the inner ones
/// (because there is no point in keeping a statement of another file selected). Only the renderer touches it; it is not read from the observation thread.
/// </para>
/// <para>
/// Where the Focus reads (<see cref="Mode"/>; LIVE / Recording) decides only "which record to read"; the position in time (<see cref="TickSeq"/>) is, regardless of that,
/// Latest (null; LIVE = the latest tick, Recording = the end of the record) or Pinned (that tick). The Seek Policy fits a pinned tick into the readable range
/// and has its snapshot placed. The position in time is held only by this one component (the end position).
/// </para>
/// </remarks>
internal sealed class FocusState(ILogger<FocusState> logger)
{
    private readonly ILogger<FocusState> _log = logger;

    public event Action? Changed;

    public FocusMode Mode { get; private set; } = FocusMode.Live;

    /// <summary>The id of the Recording being viewed in Recording mode. null in LIVE.</summary>
    public string? RecordingId { get; private set; }

    /// <summary>The pinned focused tick. null is Latest (LIVE = the latest tick, Recording = the end of the record).</summary>
    public ulong? TickSeq { get; private set; }

    /// <summary>Whether the position in time is Pinned (not Latest).</summary>
    public bool IsPinned => TickSeq is not null;

    /// <summary>
    /// The fact that the pin was released in LIVE (null if none). Not part of the Focus but a one-time announcement; a pane shows it only while <see cref="FocusPinRelease.ReleasedAt"/> and
    /// the current Focus (excluding the tick) are the same (the same form as <see cref="LinkMiss"/>).
    /// </summary>
    public FocusPinRelease? PinRelease { get; private set; }

    public Guid? RunId { get; private set; }

    public Guid? BuildId { get; private set; }

    public int? FileIndex { get; private set; }

    /// <summary>The focused method (method index within the file). The selection in the Methods list.</summary>
    public int? MethodIndex { get; private set; }

    public int? StatementId { get; private set; }

    /// <summary>
    /// Name of the focused project. Held redundantly with <see cref="BuildId"/> and used to look for a project of the same name when that build is not in the focused run.
    /// It is either "absent" or "matching the identity"; the Focus Place Policy sets it. null for a project without a key.
    /// </summary>
    public string? ProjectStableKey { get; private set; }

    /// <summary>Name of the focused file (relative path separated by `/`). Held redundantly with <see cref="FileIndex"/>.</summary>
    public string? FileRelativePath { get; private set; }

    /// <summary>
    /// The focused node (number of the Execution Node). A position in the Execution Tree; only one of node or hit can be held. Selecting it makes the place the code of the node (the method, or the head statement of the loop),
    /// and it is released if the place moves from there. It has no time, so it does not change the tick.
    /// </summary>
    public long? ExecutionNodeId { get; private set; }

    /// <summary>
    /// The focused hit (number of the trace event within the run). Selecting it makes the place its statement and pins the tick to the tick of the hit.
    /// It does not hold the time itself, so it is released if the tick or the place moves.
    /// </summary>
    public ulong? HitSeq { get; private set; }

    /// <summary>
    /// The part that could not be opened when the tab was started with a Focus Link (null if none). Not part of the Focus but a one-time announcement;
    /// a pane shows it only while <see cref="FocusLinkMiss.OpenedAt"/> and the current Focus are the same (it has served its purpose once the Focus moves; the tick is not looked at).
    /// </summary>
    public FocusLinkMiss? LinkMiss { get; private set; }

    /// <summary>Announces the part of the Focus Link that could not be opened (once, when raising the Focus from the URL has finished).</summary>
    public void ReportLinkMiss(FocusLinkMiss miss)
    {
        LinkMiss = miss;
        NotifyChanged();
    }

    private readonly SortedSet<FocusPolicyKind> _failingPolicies = [];
    private readonly long[] _policyFailures = new long[Enum.GetValues<FocusPolicyKind>().Length];

    /// <summary>
    /// Focus rules (invisible panes) that failed in their last evaluation. Not part of the Focus but the state "that rule is not in effect now", shown by a lamp in the status bar.
    /// Invisible panes are outside the error boundary (notice bar) of the panes, so this catches failures for the whole window.
    /// </summary>
    public IReadOnlyCollection<FocusPolicyKind> FailingPolicies => _failingPolicies;

    /// <summary>
    /// Total number of failures of a rule. An evaluation can change the Focus and reenter itself (e.g. Seek fitting the tick into the range), so
    /// the outer evaluation uses this to check "whether there was a failure on the way" before reporting success (an inner failure is not erased by an outer success).
    /// </summary>
    public long PolicyFailures(FocusPolicyKind policy) => _policyFailures[(int)policy];

    /// <summary>The evaluation of a rule failed. The lamp is notified only when it changes (once even if failures continue).</summary>
    [Governance.MarkSink]
    public void ReportPolicyFailed(FocusPolicyKind policy)
    {
        _policyFailures[(int)policy]++;
        if (_failingPolicies.Add(policy))
        {
            NotifyChanged();
        }
    }

    /// <summary>The evaluation of a rule finished. If it had been failing, clears that and notifies (called every time, so does nothing if unchanged).</summary>
    public void ReportPolicySucceeded(FocusPolicyKind policy)
    {
        if (_failingPolicies.Remove(policy))
        {
            NotifyChanged();
        }
    }

    /// <summary>Switches the run. The caller decides what carries over and passes build / file (unselected if absent). method and statement are dropped.</summary>
    public void SelectRun(Guid runId, Guid? buildId, int? fileIndex)
    {
        if (RunId == runId && BuildId == buildId && FileIndex == fileIndex && MethodIndex is null && StatementId is null)
        {
            return;
        }

        DropNodeAndHit();
        DropTickIfRunChanges(runId);
        DropNameIfPlaceMoves(buildId, fileIndex);
        RunId = runId;
        BuildId = buildId;
        FileIndex = fileIndex;
        MethodIndex = null;
        StatementId = null;

        NotifyChanged();
    }

    /// <summary>
    /// Switches only the run (following the run, the heading in Explorer). The place is not rewritten (the Focus Place Policy resolves it in the destination run). The node, hit, and tick are numbers valid only within the run, so they are released.
    /// </summary>
    public void SwitchRun(Guid runId)
    {
        if (RunId == runId)
        {
            return;
        }

        DropNodeAndHit();
        TickSeq = null;
        RunId = runId;

        NotifyChanged();
    }

    /// <summary>Sets the name of the focused place (the Focus Place Policy looks it up in the Map and sets it; when restoring from a Focus Link, the name in the URL).</summary>
    public void NamePlace(string? projectStableKey, string? fileRelativePath)
    {
        if (ProjectStableKey == projectStableKey && FileRelativePath == fileRelativePath)
        {
            return;
        }

        ProjectStableKey = projectStableKey;
        FileRelativePath = fileRelativePath;
        NotifyChanged();
    }

    /// <summary>
    /// Binds the focused place to the project and file resolved in the focused run (called by the Focus Place Policy). If the identity changes, the method, statement, node, and hit are released
    /// (never silently bound to an index of another build).
    /// </summary>
    public void BindPlace(Guid buildId, int? fileIndex, string? projectStableKey, string? fileRelativePath)
    {
        if (BuildId == buildId && FileIndex == fileIndex)
        {
            NamePlace(projectStableKey, fileRelativePath);
            return;
        }

        DropNodeAndHit();
        BuildId = buildId;
        FileIndex = fileIndex;
        MethodIndex = null;
        StatementId = null;
        ProjectStableKey = projectStableKey;
        FileRelativePath = fileRelativePath;

        NotifyChanged();
    }

    /// <summary>Selects a project (the place goes only as deep as the project). file, method, and statement are dropped.</summary>
    public void SelectProject(Guid runId, Guid buildId) => SelectRun(runId, buildId, fileIndex: null);

    public void SelectFile(Guid runId, Guid buildId, int fileIndex)
    {
        if (RunId == runId && BuildId == buildId && FileIndex == fileIndex && MethodIndex is null && StatementId is null)
        {
            return;
        }

        DropNodeAndHit();
        DropTickIfRunChanges(runId);
        DropNameIfPlaceMoves(buildId, fileIndex);
        RunId = runId;
        BuildId = buildId;
        FileIndex = fileIndex;
        // If the file changes, the method / statement selected until then belong to another file, so drop them.
        MethodIndex = null;
        StatementId = null;

        NotifyChanged();
    }

    /// <summary>Selects a method. If the file changes, that follows too, and statement is dropped (because it is another statement if the method changes).</summary>
    public void SelectMethod(Guid runId, Guid buildId, int fileIndex, int methodIndex)
    {
        if (RunId == runId && BuildId == buildId && FileIndex == fileIndex && MethodIndex == methodIndex)
        {
            return;
        }

        DropNodeAndHit();
        DropTickIfRunChanges(runId);
        DropNameIfPlaceMoves(buildId, fileIndex);
        RunId = runId;
        BuildId = buildId;
        FileIndex = fileIndex;
        MethodIndex = methodIndex;
        StatementId = null;

        NotifyChanged();
    }

    public void SelectStatement(int statementId)
    {
        if (StatementId == statementId)
        {
            return;
        }

        DropNodeAndHit();
        StatementId = statementId;
        NotifyChanged();
    }

    /// <summary>
    /// Jumps to a statement in another run / file (e.g. clicking the held count). method is dropped (looking it up in reverse from the statement is the job of the Projection).
    /// <paramref name="tickSeq"/> means "also move to the tick where the fact was" (something with a time was selected = becomes Pinned). If null, the position in time does not change (only a place was selected).
    /// </summary>
    public void JumpToStatement(Guid runId, Guid buildId, int fileIndex, int statementId, ulong? tickSeq = null)
    {
        var seekTo = tickSeq;
        if (RunId == runId && BuildId == buildId && FileIndex == fileIndex && MethodIndex is null && StatementId == statementId
            && (seekTo is null || TickSeq == seekTo))
        {
            return;
        }

        // If the place is the same and only the tick changes, the node stays (the hit is released together with the tick).
        if (RunId != runId || BuildId != buildId || FileIndex != fileIndex || MethodIndex is not null || StatementId != statementId)
        {
            ExecutionNodeId = null;
        }

        HitSeq = null;
        DropTickIfRunChanges(runId);
        DropNameIfPlaceMoves(buildId, fileIndex);
        RunId = runId;
        BuildId = buildId;
        FileIndex = fileIndex;
        MethodIndex = null;
        StatementId = statementId;
        if (seekTo is { } tick)
        {
            TickSeq = tick;
        }

        NotifyChanged();
    }

    /// <summary>
    /// Selects a hit. The place becomes its statement, and the tick is pinned to the tick of the hit (the time of the hit is the focused tick itself). The focused node is released.
    /// </summary>
    /// <param name="hitSeq">Number of the hit (number of the trace event within the run).</param>
    public void SelectHit(Guid runId, Guid buildId, int fileIndex, int statementId, ulong tickSeq, ulong hitSeq)
    {
        ArgumentOutOfRangeException.ThrowIfZero(hitSeq);
        if (RunId == runId && BuildId == buildId && FileIndex == fileIndex && MethodIndex is null && StatementId == statementId
            && TickSeq == tickSeq && HitSeq == hitSeq)
        {
            return;
        }

        DropNameIfPlaceMoves(buildId, fileIndex);
        RunId = runId;
        BuildId = buildId;
        FileIndex = fileIndex;
        MethodIndex = null;
        StatementId = statementId;
        TickSeq = tickSeq;
        ExecutionNodeId = null;
        HitSeq = hitSeq;

        NotifyChanged();
    }

    /// <summary>
    /// Selects a node. The place becomes the code of the node (<paramref name="methodIndex"/> for a method node, <paramref name="statementId"/> of the head statement for an iteration node; pass only one of them).
    /// A node has no time, so the tick does not change (if Latest, it stays Latest). The focused hit is released.
    /// </summary>
    public void SelectExecutionNode(Guid runId, Guid buildId, int fileIndex, int? methodIndex, int? statementId, long nodeId)
    {
        if (RunId == runId && BuildId == buildId && FileIndex == fileIndex && MethodIndex == methodIndex && StatementId == statementId
            && ExecutionNodeId == nodeId && HitSeq is null)
        {
            return;
        }

        DropTickIfRunChanges(runId);
        DropNameIfPlaceMoves(buildId, fileIndex);
        RunId = runId;
        BuildId = buildId;
        FileIndex = fileIndex;
        MethodIndex = methodIndex;
        StatementId = statementId;
        ExecutionNodeId = nodeId;
        HitSeq = null;

        NotifyChanged();
    }

    /// <summary>Releases the focused node and hit (what they point to is gone from where the Focus reads; the place and tick do not change). Called by the Focus Node Policy.</summary>
    public void ReleaseNodeAndHit()
    {
        if (ExecutionNodeId is null && HitSeq is null)
        {
            return;
        }

        DropNodeAndHit();
        NotifyChanged();
    }

    /// <summary>
    /// Views a Recording (mode = Recording(id)). The caller decides the place (run / build / file / method / statement) by the carry-over rules and passes it. If tick is null, the end of the record.
    /// The caller also passes the node and hit if they carry over (a hit can be held only together with a tick).
    /// </summary>
    public void EnterRecording(
        string recordingId, Guid? runId, Guid? buildId, int? fileIndex, int? methodIndex, int? statementId, ulong? tickSeq, long? executionNodeId = null, ulong? hitSeq = null)
    {
        Mode = FocusMode.Recording;
        RecordingId = recordingId;
        TickSeq = tickSeq;
        DropNameIfPlaceMoves(buildId, fileIndex);
        RunId = runId;
        BuildId = buildId;
        FileIndex = fileIndex;
        MethodIndex = methodIndex;
        StatementId = statementId;
        PlaceNodeAndHit(executionNodeId, hitSeq);

        NotifyChanged();
    }

    /// <summary>Pins the focused tick to that tick (seek; regardless of where the Focus reads). The Seek Policy fits it into the readable range.</summary>
    public void SeekTo(ulong tickSeq)
    {
        if (TickSeq == tickSeq)
        {
            return;
        }

        // The position of a hit in the order has meaning only within its tick. A node has no time, so it stays.
        HitSeq = null;
        TickSeq = tickSeq;
        NotifyChanged();
    }

    /// <summary>Returns the position in time to Latest (a human operation; no announcement is shown).</summary>
    public void ReturnToLatest()
    {
        if (TickSeq is null)
        {
            return;
        }

        HitSeq = null;
        TickSeq = null;
        NotifyChanged();
    }

    /// <summary>
    /// The pin was released in LIVE (the pinned tick left the window, or the run ended while pinned). Returns to Latest and puts the reason in a one-time announcement (called by the Seek Policy).
    /// </summary>
    public void ReleasePin(FocusPinReleaseReason reason)
    {
        if (TickSeq is not { } tickSeq)
        {
            return;
        }

        HitSeq = null;
        TickSeq = null;
        PinRelease = new FocusPinRelease(
            reason, tickSeq, new FocusSnapshot(null, RunId, BuildId, FileIndex, MethodIndex, StatementId, null) { ExecutionNodeId = ExecutionNodeId });
        NotifyChanged();
    }

    /// <summary>
    /// Returns to LIVE. The caller decides the place by the carry-over rules and passes it. <paramref name="tickSeq"/> is the pinned tick to carry over when returning to the same run (Latest if null).
    /// The Opened Recording is not closed (the toolbar switch goes back to it). The caller also passes the node and hit if they carry over.
    /// </summary>
    public void ReturnToLive(
        Guid? runId, Guid? buildId, int? fileIndex, int? methodIndex, int? statementId, ulong? tickSeq = null, long? executionNodeId = null, ulong? hitSeq = null)
    {
        Mode = FocusMode.Live;
        RecordingId = null;
        TickSeq = tickSeq;
        DropNameIfPlaceMoves(buildId, fileIndex);
        RunId = runId;
        BuildId = buildId;
        FileIndex = fileIndex;
        MethodIndex = methodIndex;
        StatementId = statementId;
        PlaceNodeAndHit(executionNodeId, hitSeq);

        NotifyChanged();
    }

    // Only one of node or hit can be held, and a hit only when there are a pinned tick and a statement.
    private void PlaceNodeAndHit(long? executionNodeId, ulong? hitSeq)
    {
        HitSeq = TickSeq is not null && StatementId is not null ? hitSeq : null;
        ExecutionNodeId = HitSeq is null && RunId is not null ? executionNodeId : null;
    }

    // Reselecting the place makes it no longer match the code of the node and hit (the entries that select them set the place together).
    private void DropNodeAndHit()
    {
        ExecutionNodeId = null;
        HitSeq = null;
    }

    // If the identity (build or file) moves, clear the name (the Focus Place Policy sets it again).
    private void DropNameIfPlaceMoves(Guid? buildId, int? fileIndex)
    {
        if (BuildId != buildId || FileIndex != fileIndex)
        {
            ProjectStableKey = null;
            FileRelativePath = null;
        }
    }

    // Changing the run also changes the tick space (independent per run). Do not carry over the tick of the previous run; start over from Latest (null).
    private void DropTickIfRunChanges(Guid runId)
    {
        if (RunId != runId)
        {
            TickSeq = null;
        }
    }

    private void NotifyChanged() =>
        StateChangeNotifier.Notify(
            _log, Changed,
            "FocusState subscriber failed: Mode={Mode}, RecordingId={RecordingId}, TickSeq={TickSeq}, RunId={RunId}, BuildId={BuildId}, FileIndex={FileIndex}, MethodIndex={MethodIndex}, StatementId={StatementId}, ExecutionNodeId={ExecutionNodeId}, HitSeq={HitSeq}, ProjectStableKey={ProjectStableKey}, FileRelativePath={FileRelativePath}",
            Mode, RecordingId, TickSeq, RunId, BuildId, FileIndex, MethodIndex, StatementId, ExecutionNodeId, HitSeq, ProjectStableKey, FileRelativePath);
}
