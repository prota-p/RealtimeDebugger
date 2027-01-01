using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.UI.State.Focus;

namespace RealtimeDebugger.Tests.Unit.UI.State;

/// <summary>
/// The transition rules of the node of the Focus and the hit of the Focus. Only one of them can be held; both come off when the place changes, and only the hit when the tick changes.
/// </summary>
public sealed class FocusStateNodeAndHitTests
{
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OtherRunId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>Selecting a hit makes the place its statement (the method is dropped), and pins the tick to the tick of the hit. The node of the Focus comes off. Selecting the same hit again does not notify.</summary>
    [Fact]
    public void SelectHit_ShouldPlaceTheStatement_PinTheTick_AndDropTheNode()
    {
        var focus = CreateFocus();
        focus.SelectExecutionNode(RunId, BuildId, fileIndex: 0, methodIndex: 2, statementId: null, nodeId: 5);
        var notifications = 0;
        focus.Changed += () => notifications++;

        focus.SelectHit(RunId, BuildId, fileIndex: 1, statementId: 7, tickSeq: 140, hitSeq: 3);
        focus.SelectHit(RunId, BuildId, fileIndex: 1, statementId: 7, tickSeq: 140, hitSeq: 3);

        Assert.Equal(1, notifications);
        Assert.Equal((1, (int?)null, 7), (focus.FileIndex!.Value, focus.MethodIndex, focus.StatementId!.Value));
        Assert.Equal((true, (ulong?)140, (ulong?)3, (long?)null), (focus.IsPinned, focus.TickSeq, focus.HitSeq, focus.ExecutionNodeId));

        // Another hit of the same statement (another number in the same tick) can be selected too.
        focus.SelectHit(RunId, BuildId, fileIndex: 1, statementId: 7, tickSeq: 140, hitSeq: 4);
        Assert.Equal((2, (ulong?)4), (notifications, focus.HitSeq));
    }

    /// <summary>
    /// Selecting a node makes the place the code of the node (the method for a method node, the head statement of the loop for an iteration node), and the position in time does not change (latest stays latest, pinned stays on the same tick). The hit of the Focus comes off.
    /// </summary>
    [Fact]
    public void SelectExecutionNode_ShouldPlaceTheCode_KeepTheTimePosition_AndDropTheHit()
    {
        var focus = CreateFocus();

        focus.SelectExecutionNode(RunId, BuildId, fileIndex: 0, methodIndex: 2, statementId: null, nodeId: 5);

        Assert.Equal((0, (int?)2, (int?)null), (focus.FileIndex!.Value, focus.MethodIndex, focus.StatementId));
        Assert.Equal(((long?)5, false, (ulong?)null), (focus.ExecutionNodeId, focus.IsPinned, focus.TickSeq));

        focus.SelectHit(RunId, BuildId, fileIndex: 0, statementId: 4, tickSeq: 140, hitSeq: 3);
        var notifications = 0;
        focus.Changed += () => notifications++;

        focus.SelectExecutionNode(RunId, BuildId, fileIndex: 0, methodIndex: null, statementId: 9, nodeId: 6);
        focus.SelectExecutionNode(RunId, BuildId, fileIndex: 0, methodIndex: null, statementId: 9, nodeId: 6);

        Assert.Equal(1, notifications);
        Assert.Equal(((int?)null, (int?)9), (focus.MethodIndex, focus.StatementId));
        Assert.Equal(((long?)6, (ulong?)null, (ulong?)140), (focus.ExecutionNodeId, focus.HitSeq, focus.TickSeq));
    }

    /// <summary>Selecting another place takes the node and the hit off (they would no longer match the code). Only selecting the same statement again does not.</summary>
    [Fact]
    public void SelectingAnotherPlace_ShouldDropTheNodeAndTheHit_ButNotReselectingTheSamePlace()
    {
        var focus = CreateFocus();

        focus.SelectHit(RunId, BuildId, fileIndex: 0, statementId: 7, tickSeq: 140, hitSeq: 3);
        focus.SelectStatement(7);
        focus.JumpToStatement(RunId, BuildId, fileIndex: 0, statementId: 7);
        Assert.Equal((ulong?)3, focus.HitSeq);

        focus.SelectStatement(8);
        Assert.Equal(((ulong?)null, (ulong?)140), (focus.HitSeq, focus.TickSeq));

        focus.SelectHit(RunId, BuildId, fileIndex: 0, statementId: 7, tickSeq: 140, hitSeq: 3);
        focus.JumpToStatement(RunId, BuildId, fileIndex: 0, statementId: 8);
        Assert.Null(focus.HitSeq);

        // An iteration node (place = head statement). Stays when the same statement is selected again, and comes off when another statement, file, or method is selected.
        focus.SelectExecutionNode(RunId, BuildId, fileIndex: 0, methodIndex: null, statementId: 9, nodeId: 6);
        focus.SelectStatement(9);
        Assert.Equal((long?)6, focus.ExecutionNodeId);
        focus.SelectStatement(10);
        Assert.Null(focus.ExecutionNodeId);

        focus.SelectExecutionNode(RunId, BuildId, fileIndex: 0, methodIndex: 2, statementId: null, nodeId: 5);
        focus.SelectMethod(RunId, BuildId, fileIndex: 0, methodIndex: 2);
        Assert.Equal((long?)5, focus.ExecutionNodeId);
        focus.SelectMethod(RunId, BuildId, fileIndex: 0, methodIndex: 3);
        Assert.Null(focus.ExecutionNodeId);

        focus.SelectExecutionNode(RunId, BuildId, fileIndex: 0, methodIndex: 2, statementId: null, nodeId: 5);
        focus.SelectFile(RunId, BuildId, fileIndex: 1);
        Assert.Null(focus.ExecutionNodeId);

        focus.SelectExecutionNode(RunId, BuildId, fileIndex: 0, methodIndex: null, statementId: 9, nodeId: 6);
        focus.JumpToStatement(RunId, BuildId, fileIndex: 0, statementId: 10, tickSeq: 150);
        Assert.Null(focus.ExecutionNodeId);
    }

    /// <summary>On a seek, a return to the latest, or a release of the pin, the hit of the Focus comes off (a hit belongs to one tick). The place stays.</summary>
    [Fact]
    public void TimeTransitions_ShouldDropTheHit_AndKeepThePlace()
    {
        var focus = CreateFocus();

        focus.SelectHit(RunId, BuildId, fileIndex: 0, statementId: 7, tickSeq: 140, hitSeq: 3);
        focus.SeekTo(150);
        Assert.Equal(((ulong?)null, (ulong?)150, (int?)7), (focus.HitSeq, focus.TickSeq, focus.StatementId));

        focus.SelectHit(RunId, BuildId, fileIndex: 0, statementId: 7, tickSeq: 140, hitSeq: 3);
        focus.JumpToStatement(RunId, BuildId, fileIndex: 0, statementId: 7, tickSeq: 150);
        Assert.Equal(((ulong?)null, (ulong?)150), (focus.HitSeq, focus.TickSeq));

        focus.SelectHit(RunId, BuildId, fileIndex: 0, statementId: 7, tickSeq: 140, hitSeq: 3);
        focus.ReturnToLatest();
        Assert.Equal(((ulong?)null, false, (int?)7), (focus.HitSeq, focus.IsPinned, focus.StatementId));

        focus.SelectHit(RunId, BuildId, fileIndex: 0, statementId: 7, tickSeq: 140, hitSeq: 3);
        focus.ReleasePin(FocusPinReleaseReason.WindowPassed);
        Assert.Equal(((ulong?)null, false, (int?)7), (focus.HitSeq, focus.IsPinned, focus.StatementId));
    }

    /// <summary>On a seek, a return to the latest, or a release of the pin, the node of the Focus stays (a node has no time). The "place when it was released" in the notice of the released pin has the node.</summary>
    [Fact]
    public void TimeTransitions_ShouldKeepTheNode()
    {
        var focus = CreateFocus();
        focus.SelectExecutionNode(RunId, BuildId, fileIndex: 0, methodIndex: 2, statementId: null, nodeId: 5);

        focus.SeekTo(140);
        Assert.Equal((long?)5, focus.ExecutionNodeId);
        focus.ReturnToLatest();
        Assert.Equal((long?)5, focus.ExecutionNodeId);

        focus.SeekTo(140);
        focus.ReleasePin(FocusPinReleaseReason.WindowPassed);
        Assert.Equal((long?)5, focus.ExecutionNodeId);
        Assert.Equal((long?)5, focus.PinRelease!.ReleasedAt.ExecutionNodeId);
    }

    /// <summary>When the run changes, both the node and the hit come off (the execution tree belongs to the run).</summary>
    [Fact]
    public void RunChange_ShouldDropTheNodeAndTheHit()
    {
        var focus = CreateFocus();

        focus.SelectExecutionNode(RunId, BuildId, fileIndex: 0, methodIndex: 2, statementId: null, nodeId: 5);
        focus.SelectRun(OtherRunId, BuildId, fileIndex: 0);
        Assert.Null(focus.ExecutionNodeId);

        focus.SelectHit(RunId, BuildId, fileIndex: 0, statementId: 7, tickSeq: 140, hitSeq: 3);
        focus.SelectRun(OtherRunId, BuildId, fileIndex: 0);
        Assert.Null(focus.HitSeq);

        focus.SelectHit(RunId, BuildId, fileIndex: 0, statementId: 7, tickSeq: 140, hitSeq: 3);
        focus.JumpToStatement(OtherRunId, BuildId, fileIndex: 0, statementId: 7);
        Assert.Equal(((ulong?)null, (long?)null), (focus.HitSeq, focus.ExecutionNodeId));
    }

    /// <summary>
    /// When crossing read sources, the node and the hit carried over by the caller are placed. The hit is placed only when there is a pinned tick and a statement, and the node and the hit are never held together (the hit is taken first). They come off if not passed.
    /// </summary>
    [Fact]
    public void EnterRecordingAndReturnToLive_ShouldPlaceTheCarriedNodeOrHit()
    {
        var focus = CreateFocus();

        focus.EnterRecording("rec-1", RunId, BuildId, fileIndex: 0, methodIndex: null, statementId: 7, tickSeq: 140, executionNodeId: null, hitSeq: 3);
        Assert.Equal(((ulong?)3, (long?)null), (focus.HitSeq, focus.ExecutionNodeId));

        focus.ReturnToLive(RunId, BuildId, fileIndex: 0, methodIndex: null, statementId: 7, tickSeq: null, executionNodeId: null, hitSeq: 3);
        Assert.Null(focus.HitSeq);

        focus.EnterRecording("rec-1", RunId, BuildId, fileIndex: 0, methodIndex: 2, statementId: null, tickSeq: 140, executionNodeId: null, hitSeq: 3);
        Assert.Null(focus.HitSeq);

        focus.EnterRecording("rec-1", RunId, BuildId, fileIndex: 0, methodIndex: null, statementId: 7, tickSeq: 140, executionNodeId: 5, hitSeq: 3);
        Assert.Equal(((ulong?)3, (long?)null), (focus.HitSeq, focus.ExecutionNodeId));

        focus.ReturnToLive(RunId, BuildId, fileIndex: 0, methodIndex: 2, statementId: null, tickSeq: null, executionNodeId: 5);
        Assert.Equal(((ulong?)null, (long?)5), (focus.HitSeq, focus.ExecutionNodeId));

        focus.EnterRecording("rec-1", RunId, BuildId, fileIndex: 0, methodIndex: 2, statementId: null, tickSeq: null);
        Assert.Equal(((ulong?)null, (long?)null), (focus.HitSeq, focus.ExecutionNodeId));
    }

    /// <summary>The entry point that takes off the node and the hit (called by the Focus Node Policy) does not change the place or the tick. Does not notify if there is nothing to take off.</summary>
    [Fact]
    public void ReleaseNodeAndHit_ShouldKeepThePlaceAndTheTick()
    {
        var focus = CreateFocus();
        focus.SelectHit(RunId, BuildId, fileIndex: 0, statementId: 7, tickSeq: 140, hitSeq: 3);
        var notifications = 0;
        focus.Changed += () => notifications++;

        focus.ReleaseNodeAndHit();
        focus.ReleaseNodeAndHit();

        Assert.Equal(1, notifications);
        Assert.Equal(((ulong?)null, (ulong?)140, (int?)7, (int?)0), (focus.HitSeq, focus.TickSeq, focus.StatementId, focus.FileIndex));

        focus.SelectExecutionNode(RunId, BuildId, fileIndex: 0, methodIndex: 2, statementId: null, nodeId: 5);
        focus.ReleaseNodeAndHit();

        Assert.Equal(((long?)null, (int?)2, (ulong?)140), (focus.ExecutionNodeId, focus.MethodIndex, focus.TickSeq));
    }

    private static FocusState CreateFocus() => new(NullLogger<FocusState>.Instance);
}
