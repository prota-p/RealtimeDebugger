using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Public.FocusLinks;
using RealtimeDebugger.UI.State.Focus;

namespace RealtimeDebugger.Tests.Unit.UI.State;

/// <summary>The transition rules of the Focus. Panes are linked only through here, so this locks them in as a contract.</summary>
public sealed class FocusStateTests
{
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>When the file changes, the statement would be one of another file, so the selection is not carried over.</summary>
    [Fact]
    public void SelectFile_ShouldDropStatement()
    {
        var focus = CreateFocus();
        focus.SelectFile(RunId, BuildId, fileIndex: 0);
        focus.SelectStatement(statementId: 7);

        focus.SelectFile(RunId, BuildId, fileIndex: 1);

        Assert.Null(focus.StatementId);
        Assert.Equal(1, focus.FileIndex);
    }

    /// <summary>Only selecting the same place again must not make all panes redraw.</summary>
    [Fact]
    public void SelectFile_ShouldNotNotify_WhenUnchanged()
    {
        var focus = CreateFocus();
        focus.SelectFile(RunId, BuildId, fileIndex: 0);

        var notifications = 0;
        focus.Changed += () => notifications++;
        focus.SelectFile(RunId, BuildId, fileIndex: 0);

        Assert.Equal(0, notifications);
    }

    /// <summary>A jump to a held statement changes run / file / statement together. The method is not looked up from the statement (that is the job of the Projection).</summary>
    [Fact]
    public void JumpToStatement_ShouldSetRunFileAndStatement_AndDropMethod()
    {
        var otherRun = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var focus = CreateFocus();
        focus.SelectMethod(RunId, BuildId, fileIndex: 0, methodIndex: 2);

        var notifications = 0;
        focus.Changed += () => notifications++;
        focus.JumpToStatement(otherRun, BuildId, fileIndex: 4, statementId: 11);

        Assert.Equal(1, notifications);
        Assert.Equal(otherRun, focus.RunId);
        Assert.Equal(4, focus.FileIndex);
        Assert.Null(focus.MethodIndex);
        Assert.Equal(11, focus.StatementId);
    }

    [Fact]
    public void SelectStatement_ShouldNotify_WhenChanged()
    {
        var focus = CreateFocus();

        var notifications = 0;
        focus.Changed += () => notifications++;
        focus.SelectStatement(statementId: 3);

        Assert.Equal(1, notifications);
        Assert.Equal(3, focus.StatementId);
    }

    /// <summary>
    /// A plain `Changed?.Invoke()` only calls the multicast delegate once, so if one subscriber throws an exception,
    /// the notification does not reach the subscribers after it. The failure of one pane would leave the remaining panes not updated.
    /// </summary>
    [Fact]
    public void Changed_ShouldReachRemainingSubscribers_WhenOneThrows()
    {
        var focus = CreateFocus();
        var reached = false;

        focus.Changed += () => throw new InvalidOperationException("pane render failed");
        focus.Changed += () => reached = true;

        focus.SelectStatement(statementId: 3);

        Assert.True(reached);
    }

    /// <summary>Selecting a method makes the file follow too, and drops the statement (it would be another statement). Selecting the same method again does not notify.</summary>
    [Fact]
    public void SelectMethod_ShouldFollowFile_AndDropStatement()
    {
        var focus = CreateFocus();
        focus.SelectFile(RunId, BuildId, fileIndex: 0);
        focus.SelectStatement(statementId: 7);

        var notifications = 0;
        focus.Changed += () => notifications++;
        focus.SelectMethod(RunId, BuildId, fileIndex: 2, methodIndex: 4);
        focus.SelectMethod(RunId, BuildId, fileIndex: 2, methodIndex: 4);

        Assert.Equal(1, notifications);
        Assert.Equal(2, focus.FileIndex);
        Assert.Equal(4, focus.MethodIndex);
        Assert.Null(focus.StatementId);
    }

    /// <summary>Selecting another file drops the method too (when the outer is selected again, the inner is dropped).</summary>
    [Fact]
    public void SelectFile_ShouldDropMethod()
    {
        var focus = CreateFocus();
        focus.SelectMethod(RunId, BuildId, fileIndex: 0, methodIndex: 1);

        focus.SelectFile(RunId, BuildId, fileIndex: 1);

        Assert.Null(focus.MethodIndex);
    }

    /// <summary>Switching the run takes the build / file as carried over by the caller, and drops the method / statement.</summary>
    [Fact]
    public void SelectRun_ShouldTakeCarriedBuildAndFile_AndDropInnerFocus()
    {
        var otherRun = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var focus = CreateFocus();
        focus.SelectMethod(RunId, BuildId, fileIndex: 0, methodIndex: 1);
        focus.SelectStatement(9);

        focus.SelectRun(otherRun, BuildId, fileIndex: 0);

        Assert.Equal(otherRun, focus.RunId);
        Assert.Equal(BuildId, focus.BuildId);
        Assert.Equal(0, focus.FileIndex);
        Assert.Null(focus.MethodIndex);
        Assert.Null(focus.StatementId);
    }

    /// <summary>
    /// A jump with a tick (something that has a time was selected) pins to that tick regardless of the read source. A jump without a tick (only a place was selected) does not change the position in time.
    /// </summary>
    [Fact]
    public void JumpToStatement_ShouldPinToTheTick_InAnyMode_AndKeepTheTimePosition_WithoutATick()
    {
        var focus = CreateFocus();
        focus.JumpToStatement(RunId, BuildId, fileIndex: 0, statementId: 1);
        Assert.False(focus.IsPinned);

        focus.JumpToStatement(RunId, BuildId, fileIndex: 0, statementId: 1, tickSeq: 140);
        Assert.Equal((FocusMode.Live, 140UL), (focus.Mode, focus.TickSeq));

        // Selecting only a place does not release the pin.
        focus.JumpToStatement(RunId, BuildId, fileIndex: 0, statementId: 2);
        Assert.Equal(140UL, focus.TickSeq);

        focus.EnterRecording("rec-1", RunId, BuildId, fileIndex: 0, null, null, tickSeq: 200);
        var notifications = 0;
        focus.Changed += () => notifications++;

        focus.JumpToStatement(RunId, BuildId, fileIndex: 0, statementId: 1, tickSeq: 140);
        Assert.Equal(140UL, focus.TickSeq);
        Assert.Equal(1, focus.StatementId);

        // The same place and the same tick do not notify. The same place with a different tick goes through as a seek.
        focus.JumpToStatement(RunId, BuildId, fileIndex: 0, statementId: 1, tickSeq: 140);
        focus.JumpToStatement(RunId, BuildId, fileIndex: 0, statementId: 1, tickSeq: 150);

        Assert.Equal(2, notifications);
        Assert.Equal(150UL, focus.TickSeq);
    }

    /// <summary>In a Recording too, the tick space changes when the run changes, so the tick of the row is placed as that of the new run (not a carry-over).</summary>
    [Fact]
    public void JumpToStatement_ShouldPlaceTickOfTheTargetRun_WhenRunChangesInsideRecording()
    {
        var otherRun = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var focus = CreateFocus();
        focus.EnterRecording("rec-1", RunId, BuildId, fileIndex: 0, null, null, tickSeq: 200);

        focus.JumpToStatement(otherRun, BuildId, fileIndex: 1, statementId: 2, tickSeq: 20);

        Assert.Equal(otherRun, focus.RunId);
        Assert.Equal(20UL, focus.TickSeq);
    }

    /// <summary>Entering a Recording = changing the mode, the id, and the place at once. The tick can start from null (the end; the Seek Policy decides).</summary>
    [Fact]
    public void EnterRecording_ShouldSetModeRecordingIdAndPlace()
    {
        var focus = CreateFocus();
        focus.SelectFile(RunId, BuildId, fileIndex: 0);

        var notifications = 0;
        focus.Changed += () => notifications++;
        focus.EnterRecording("rec-1", RunId, BuildId, fileIndex: 2, methodIndex: 1, statementId: 7, tickSeq: null);

        Assert.Equal(1, notifications);
        Assert.Equal(FocusMode.Recording, focus.Mode);
        Assert.Equal("rec-1", focus.RecordingId);
        Assert.Null(focus.TickSeq);
        Assert.Equal((RunId, BuildId, 2, 1, 7), (focus.RunId!.Value, focus.BuildId!.Value, focus.FileIndex!.Value, focus.MethodIndex!.Value, focus.StatementId!.Value));
    }

    /// <summary>A seek pins to that tick regardless of the read source (in LIVE too). The same tick does not notify.</summary>
    [Fact]
    public void SeekTo_ShouldPinTheTick_InAnyMode()
    {
        var focus = CreateFocus();
        var notifications = 0;
        focus.Changed += () => notifications++;

        focus.SeekTo(100);
        focus.SeekTo(100);
        Assert.Equal(1, notifications);
        Assert.Equal((FocusMode.Live, true, 100UL), (focus.Mode, focus.IsPinned, focus.TickSeq));

        focus.EnterRecording("rec-1", RunId, null, null, null, null, tickSeq: 50);
        focus.SeekTo(100);
        focus.SeekTo(100);

        Assert.Equal(3, notifications);
        Assert.Equal(100UL, focus.TickSeq);
    }

    /// <summary>"Return to latest" returns only the position in time to the latest (the place and the read source stay; no notice is shown). Does nothing while viewing the latest.</summary>
    [Fact]
    public void ReturnToLatest_ShouldLeaveThePin_WithoutANotice()
    {
        var focus = CreateFocus();
        focus.JumpToStatement(RunId, BuildId, fileIndex: 0, statementId: 1, tickSeq: 140);
        var notifications = 0;
        focus.Changed += () => notifications++;

        focus.ReturnToLatest();
        focus.ReturnToLatest();

        Assert.Equal(1, notifications);
        Assert.False(focus.IsPinned);
        Assert.Null(focus.PinRelease);
        Assert.Equal((RunId, 1), (focus.RunId!.Value, focus.StatementId!.Value));
    }

    /// <summary>
    /// The pin was released in LIVE = returns to the latest, and puts the reason and the pinned tick in a one-time notice together with the "place when it was released". Does nothing while viewing the latest.
    /// </summary>
    [Fact]
    public void ReleasePin_ShouldReturnToLatest_AndLeaveANotice()
    {
        var focus = CreateFocus();
        focus.ReleasePin(FocusPinReleaseReason.WindowPassed);
        Assert.Null(focus.PinRelease);

        focus.JumpToStatement(RunId, BuildId, fileIndex: 0, statementId: 1, tickSeq: 140);
        focus.ReleasePin(FocusPinReleaseReason.WindowPassed);

        Assert.False(focus.IsPinned);
        Assert.Equal(
            new FocusPinRelease(FocusPinReleaseReason.WindowPassed, 140, new FocusSnapshot(null, RunId, BuildId, 0, null, 1, null)),
            focus.PinRelease);
    }

    /// <summary>In LIVE too, changing the run changes the tick space, so the pinned tick is not carried over (starts over from the latest).</summary>
    [Fact]
    public void SelectRun_ShouldReturnToLatest_WhenRunChangesWhilePinnedInLive()
    {
        var otherRun = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var focus = CreateFocus();
        focus.JumpToStatement(RunId, BuildId, fileIndex: 0, statementId: 1, tickSeq: 140);

        focus.SelectFile(RunId, BuildId, fileIndex: 1);
        Assert.Equal(140UL, focus.TickSeq);

        focus.SelectRun(otherRun, null, null);
        Assert.False(focus.IsPinned);
    }

    /// <summary>Changing the run inside a Recording changes the tick space too, so the tick of the previous run is not carried over (starts over from the end).</summary>
    [Fact]
    public void SelectRun_ShouldDropTick_WhenRunChangesInsideRecording()
    {
        var otherRun = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var focus = CreateFocus();
        focus.EnterRecording("rec-1", RunId, BuildId, fileIndex: 0, null, null, tickSeq: 120);

        focus.SelectFile(RunId, BuildId, fileIndex: 1);
        Assert.Equal(120UL, focus.TickSeq);

        focus.SelectRun(otherRun, null, null);
        Assert.Null(focus.TickSeq);
        Assert.Equal(FocusMode.Recording, focus.Mode);
    }

    /// <summary>Returning to LIVE = returns the mode and the tick to the latest, and takes the place as carried over by the caller. The Focus does not hold the memory of the opened Recording.</summary>
    [Fact]
    public void ReturnToLive_ShouldClearRecordingAndTick()
    {
        var focus = CreateFocus();
        focus.EnterRecording("rec-1", RunId, BuildId, fileIndex: 0, null, statementId: 3, tickSeq: 120);

        focus.ReturnToLive(RunId, BuildId, fileIndex: 0, methodIndex: null, statementId: 3);

        Assert.Equal(FocusMode.Live, focus.Mode);
        Assert.Null(focus.RecordingId);
        Assert.Null(focus.TickSeq);
        Assert.Equal(3, focus.StatementId);

        // When returning to the same run, the caller can carry over the pinned tick.
        focus.ReturnToLive(RunId, BuildId, fileIndex: 0, methodIndex: null, statementId: 3, tickSeq: 120);
        Assert.Equal((FocusMode.Live, 120UL), (focus.Mode, focus.TickSeq));
    }

    private static FocusState CreateFocus() => new(NullLogger<FocusState>.Instance);
}
