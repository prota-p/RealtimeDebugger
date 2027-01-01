using Bunit;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.UI.Components.Shared;
using RealtimeDebugger.UI.Components.Timeline;
using static RealtimeDebugger.Tests.Unit.UI.Timeline.TimelinePaneHarness;

namespace RealtimeDebugger.Tests.Unit.UI.Timeline;

/// <summary>Time keys that arrive from outside the Timeline (the screen-wide ← →).</summary>
public sealed class TimelinePaneKeysTests
{
    /// <summary>← → work even when the Timeline does not have key focus (from the screen-wide keys to the same behavior as on the Timeline surface).</summary>
    [Theory]
    [InlineData(false, false, 959UL)]
    [InlineData(true, false, 961UL)]
    [InlineData(false, true, 950UL)]
    public async Task TimelinePane_ShouldSeekByTheScreenWideTimeKeys(bool forward, bool coarse, ulong expectedTick)
    {
        using var context = CreateContext(out var store, out var focus);
        var (opened, source) = OpenedRecording(from: 1, to: 960);
        store.OpenedRecording = opened;
        source.ActivityTickHistorySource = (_, _, _, from, to) => Activity(from, to, retainedFrom: 0, Diff(5, 0b01));
        opened.FindRun(RunId)!.AdvanceTick(960, DateTimeOffset.UnixEpoch);
        focus.EnterRecording(RecordingId, RunId, BuildId, fileIndex: 0, null, null, tickSeq: 960);
        var cut = context.Render<TimelinePane>();

        await cut.InvokeAsync(() => cut.FindComponent<ShortcutKeys>().Instance.OnTimeStepKeyAsync(forward, coarse));

        cut.WaitForAssertion(() => Assert.Equal(expectedTick, focus.TickSeq), UnitTimeouts.Hang);
    }
}
