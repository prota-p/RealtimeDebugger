using Bunit;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.UI.State.Observation;
using static RealtimeDebugger.Tests.Unit.UI.Toolbar.ToolbarPaneHarness;

namespace RealtimeDebugger.Tests.Unit.UI.Toolbar;

/// <summary>What the toolbar says about a Recording as where to read: the count of Recordings saved since the list was last opened, and the wording of the position in time (a Recording has an end, not a latest).</summary>
public sealed class ToolbarPaneRecordingReadingTests
{
    private const string RecordingId = "2026-09-09_120000";

    /// <summary>
    /// A Recording saved elsewhere (through the Control API, or from another window) is counted the same as one saved here: the count does not depend on who saved it.
    /// What was there when the pane started is the baseline, not new. Before the list has been read at all, nothing is a baseline:
    /// the first Recording of someone who had none is counted.
    /// </summary>
    [Fact]
    public void RecordingSegment_ShouldCountRecordingsThatAppearInALaterListing()
    {
        using var context = CreateContext(out _, out _, out var store);
        const string New = "[data-toolbar-action=recordings] [data-new-recordings]";
        store.RecordingList.Add(Recording("2026-09-09_090000", from: 1, to: 9));
        store.RecordingList.Add(Recording("2026-09-09_100000", from: 1, to: 9));
        var cut = Render(context);
        Assert.Empty(cut.FindAll(New));

        store.SaveRecording(Recording("2026-09-09_110000", from: 1, to: 9));
        store.SaveRecording(Recording("2026-09-09_120000", from: 1, to: 9));

        cut.WaitForAssertion(() => Assert.Equal("2 new", cut.Find(New).TextContent), UnitTimeouts.Hang);

        // One of them is deleted elsewhere: it is no longer counted.
        store.RecordingList.RemoveAll(recording => recording.RecordingId == "2026-09-09_110000");
        store.Raise(new ObservationChange(ObservationChangeKind.RecordingsListed, Guid.Empty));

        cut.WaitForAssertion(() => Assert.Equal("1 new", cut.Find(New).TextContent), UnitTimeouts.Hang);
    }

    [Fact]
    public void RecordingSegment_ShouldCountTheFirstRecording_OfSomeoneWhoHadNone()
    {
        using var context = CreateContext(out _, out _, out var store);
        const string New = "[data-toolbar-action=recordings] [data-new-recordings]";
        // The pane starts before the list has been read: an empty list here means "not read yet".
        store.HasListedRecordings = false;
        var cut = Render(context);
        store.HasListedRecordings = true;
        store.Raise(new ObservationChange(ObservationChangeKind.RecordingsListed, Guid.Empty));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(New)), UnitTimeouts.Hang);

        store.SaveRecording(Recording(RecordingId, from: 1, to: 9));

        cut.WaitForAssertion(() => Assert.Equal("1 new", cut.Find(New).TextContent), UnitTimeouts.Hang);
    }

    /// <summary>
    /// A Recording does not move, so its newest point is its end, not "the latest": the position in time says `End of recording`, the distance of a pinned tick is counted from the end,
    /// and the button that releases the pin says `End`. LIVE keeps `Latest`.
    /// </summary>
    [Fact]
    public void TimePosition_ShouldSayEndOfRecording_WhileReadingARecording()
    {
        using var context = CreateContext(out _, out var focus, out var store);
        var recording = Recording(RecordingId, from: 100, to: 300);
        store.RecordingList.Add(recording);
        store.OpenedRecording = Opened(recording);
        var cut = Render(context);
        Assert.Equal("Latest", cut.Find(".toolbar-time").TextContent.Trim());

        focus.EnterRecording(RecordingId, RecordingRunId, RecordingBuildId, fileIndex: 0, methodIndex: null, statementId: null, tickSeq: null);

        cut.WaitForAssertion(() => Assert.Equal("End of recording", cut.Find(".toolbar-time").TextContent.Trim()), UnitTimeouts.Hang);
        Assert.Equal("latest", cut.Find(".toolbar-time").GetAttribute("data-time-position"));
        Assert.Contains("end of the recording", cut.Find(".toolbar-time").GetAttribute("title")!, StringComparison.Ordinal);

        focus.SeekTo(200);

        cut.WaitForAssertion(() => Assert.Equal("End", cut.Find("[data-toolbar-action=latest]").TextContent), UnitTimeouts.Hang);
        Assert.Equal("Return to the end of the recording", cut.Find("[data-toolbar-action=latest]").GetAttribute("title"));
        Assert.Contains("returns to the end of the recording", cut.Find(".toolbar-time").GetAttribute("title")!, StringComparison.Ordinal);
        Assert.All(cut.FindAll(".toolbar-time-behind"), behind => Assert.EndsWith("s before end", behind.TextContent, StringComparison.Ordinal));
    }
}
