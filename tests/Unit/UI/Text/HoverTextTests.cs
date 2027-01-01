using System.Text.RegularExpressions;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.UI.Arrangement;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.State.View;
using RealtimeDebugger.UI.Text;

namespace RealtimeDebugger.Tests.Unit.UI.Text;

/// <summary>Hover sentences that state a fact of the behavior (unit tests): what placing from the gutter does, and how to return to the latest; and the mechanical part of the writing rule (final periods, banned words). That each element has its hover is covered by the tests of the panes.</summary>
public sealed class HoverTextTests
{
    private static readonly EnglishUiText Text = new();

    /// <summary>A wait placed from the gutter has a time limit, so the hover says its length (never that threads stop until it is removed).</summary>
    [Fact]
    public void GutterAdd_ShouldSayWhatAClickPlaces()
    {
        Assert.Equal(
            "Add a waitpoint: threads pause here for 500 ms each time they pass (a box opens to change the length). Added to the current observation set.",
            Text.GutterAddTooltip(ObservationConfigurationKind.WaitPoint));
        Assert.Equal(
            "Add a tracepoint: record values each time this statement runs. Added to the current observation set.",
            Text.GutterAddTooltip(ObservationConfigurationKind.Tracepoint));
    }

    /// <summary>The End key works only while the Timeline has keyboard focus, so hovers seen elsewhere do not name it.</summary>
    [Fact]
    public void ReturnToLatest_ShouldNotNameTheEndKey()
    {
        string[] hovers = [Text.TimelineLatestTooltip(isPinned: true, isRecording: false), Text.TimelineLatestTooltip(isPinned: true, isRecording: true), Text.TraceLogLatestTooltip(isPinned: true, isRecording: true), Text.TimePositionTooltip(isPinned: true, isRecording: false), Text.TimePositionTooltip(isPinned: true, isRecording: true)];

        Assert.All(hovers, hover => Assert.DoesNotContain("End", hover, StringComparison.Ordinal));
    }

    /// <summary>The click hint is on the last line, and only while a click does something.</summary>
    [Fact]
    public void StatusCounts_ShouldHintAtTheClick_OnlyWhenThereIsSomewhereToGo()
    {
        Assert.EndsWith("\nClick to go to the next one", Text.StatusConfigTooltip(canJump: true), StringComparison.Ordinal);
        Assert.DoesNotContain("Click", Text.StatusConfigTooltip(canJump: false), StringComparison.Ordinal);
        Assert.EndsWith("\nClick to go to the latest", Text.StatusNoticesTooltip(dropped: 3, canJump: true), StringComparison.Ordinal);
        Assert.DoesNotContain("Click", Text.StatusNoticesTooltip(dropped: 0, canJump: false), StringComparison.Ordinal);
    }

    /// <summary>With no successor there is nothing to choose, so the hover does not send the reader to the list.</summary>
    [Fact]
    public void RunFollowAmbiguous_ShouldOfferTheList_OnlyWithCandidates()
    {
        Assert.DoesNotContain("list", Text.RunFollowAmbiguousTooltip(0), StringComparison.Ordinal);
        Assert.EndsWith("Click to choose one from the list.", Text.RunFollowAmbiguousTooltip(2), StringComparison.Ordinal);
    }

    /// <summary>The state comes first and the click hint is the last line; a hint is there only while something is held.</summary>
    [Fact]
    public void StatusHeld_ShouldHintAtTheClick_OnlyWhenThereIsSomewhereToGo()
    {
        Assert.Equal(
            "Threads held at waitpoints (all runs): 2 with no time limit, 1 with a time limit\nClick to go to the next statement where threads are held without a time limit",
            Text.StatusHeldTooltip(infiniteThreads: 2, finiteThreads: 1));
        Assert.DoesNotContain("Click", Text.StatusHeldTooltip(infiniteThreads: 0, finiteThreads: 1), StringComparison.Ordinal);
    }

    /// <summary>The word "incomplete" is on the screen only when there is such a run, and then the hover says what it means.</summary>
    [Fact]
    public void StatusLoss_ShouldExplainIncompleteRuns_OnlyWhenThereAreSome()
    {
        Assert.Equal("Records lost since each run started", Text.StatusLossTooltip(incompleteRuns: 0));
        Assert.Contains("\nIncomplete runs", Text.StatusLossTooltip(incompleteRuns: 2), StringComparison.Ordinal);
    }

    /// <summary>One sentence has no final period, and with two or more every sentence has one.</summary>
    [Fact]
    public void Hovers_ShouldEndWithAPeriod_OnlyWithTwoOrMoreSentences()
    {
        Assert.All(Hovers(), hover =>
        {
            var sentences = SentenceEnd.Count(hover.Text);
            Assert.True(
                hover.Text.EndsWith('.') ? sentences >= 2 : sentences == 0,
                $"{hover.Name}: {hover.Text}");
        });
    }

    /// <summary>One thing has one name, and words that exist only inside the product are not used.</summary>
    [Fact]
    public void Hovers_ShouldNotUseBannedWords() =>
        Assert.All(Hovers(), hover => Assert.False(BannedWords.IsMatch(hover.Text), $"{hover.Name}: {hover.Text}"));

    private static readonly Regex SentenceEnd = new(@"\.(?=\s|$)");

    private static readonly Regex BannedWords = new(
        @"\b(flight recorder|wait point|current set|watch path|(un)?bound|debuggee|payload|materialize|revision|projection|instrumentation map)\b",
        RegexOptions.IgnoreCase);

    // Every property named `...Tooltip` by reflection, so a new one is checked without being listed. Hovers with another name or with arguments are listed by hand.
    private static IEnumerable<(string Name, string Text)> Hovers()
    {
        foreach (var property in typeof(IUiText).GetProperties().Where(property => property.Name.EndsWith("Tooltip", StringComparison.Ordinal)))
        {
            yield return (property.Name, (string)property.GetValue(Text)!);
        }

        (string Name, string Text)[] listed =
        [
            (nameof(Text.CollapsePane), Text.CollapsePane),
            (nameof(Text.CollapsePaneRow), Text.CollapsePaneRow),
            (nameof(Text.ExpandPane), Text.ExpandPane),
            (nameof(Text.ExpandPaneRow), Text.ExpandPaneRow),
            (nameof(Text.MaximizePane), Text.MaximizePane),
            (nameof(Text.RestorePane), Text.RestorePane),
            (nameof(Text.SetCreate), Text.SetCreate),
            (nameof(Text.ToolbarMenu), Text.ToolbarMenu),
            (nameof(Text.RecordingsClose), Text.RecordingsClose),
            (nameof(Text.FreezeUnavailable), Text.FreezeUnavailable),
            (nameof(Text.FreezeFailed), Text.FreezeFailed),
            (nameof(Text.StopDebuggerRequested), Text.StopDebuggerRequested),
            (nameof(Text.StopDebuggerUnavailable), Text.StopDebuggerUnavailable),
            (nameof(Text.TimelineRunEnded), Text.TimelineRunEnded),
            (nameof(Text.UsageDetailToggle), Text.UsageDetailToggle),
            (nameof(Text.InspectReadMark), Text.InspectReadMark),
            (nameof(Text.InspectGetterFailedAfterHit), Text.InspectGetterFailedAfterHit),
            (nameof(Text.InspectEvaluatedAt), Text.InspectEvaluatedAt(DateTimeOffset.UnixEpoch)),
            (nameof(Text.PaneTitleTooltip), Text.PaneTitleTooltip(PaneSlot.Timeline)!),
            (nameof(Text.UnboundTooltip), Text.UnboundTooltip(1)),
            (nameof(Text.SetProblemsTooltip), Text.SetProblemsTooltip(1)),
            (nameof(Text.SetChoiceTooltip), Text.SetChoiceTooltip("probe", isCurrent: true, problems: 1)),
            (nameof(Text.SetChoiceTooltip), Text.SetChoiceTooltip("probe", isCurrent: false, problems: null)),
            (nameof(Text.ScreenshotAddTooltip), Text.ScreenshotAddTooltip(null, exists: false)),
            (nameof(Text.ScreenshotAddTooltip), Text.ScreenshotAddTooltip("src/App", exists: false)),
            (nameof(Text.ScreenshotAddTooltip), Text.ScreenshotAddTooltip("src/App", exists: true)),
            (nameof(Text.WaitedTooltip), Text.WaitedTooltip(300, DateTimeOffset.UnixEpoch)),
            (nameof(Text.HeldCountTooltip), Text.HeldCountTooltip(new HeldCount(1, 1))),
            (nameof(Text.StatusHeldTooltip), Text.StatusHeldTooltip(1, 1)),
            (nameof(Text.StatusLossTooltip), Text.StatusLossTooltip(0)),
            (nameof(Text.StatusLossTooltip), Text.StatusLossTooltip(1)),
            (nameof(Text.StatusConfigTooltip), Text.StatusConfigTooltip(canJump: true)),
            (nameof(Text.StatusNoticesTooltip), Text.StatusNoticesTooltip(dropped: 1, canJump: true)),
            (nameof(Text.RunFollowAmbiguousTooltip), Text.RunFollowAmbiguousTooltip(0)),
            (nameof(Text.RunFollowAmbiguousTooltip), Text.RunFollowAmbiguousTooltip(2)),
            (nameof(Text.TimePositionTooltip), Text.TimePositionTooltip(isPinned: false, isRecording: false)),
            (nameof(Text.TimePositionTooltip), Text.TimePositionTooltip(isPinned: false, isRecording: true)),
            (nameof(Text.TimePositionTooltip), Text.TimePositionTooltip(isPinned: true, isRecording: false)),
            (nameof(Text.TimePositionTooltip), Text.TimePositionTooltip(isPinned: true, isRecording: true)),
            (nameof(Text.TimelineLatestTooltip), Text.TimelineLatestTooltip(isPinned: false, isRecording: false)),
            (nameof(Text.TimelineLatestTooltip), Text.TimelineLatestTooltip(isPinned: true, isRecording: false)),
            (nameof(Text.TimelineLatestTooltip), Text.TimelineLatestTooltip(isPinned: false, isRecording: true)),
            (nameof(Text.TimelineLatestTooltip), Text.TimelineLatestTooltip(isPinned: true, isRecording: true)),
            (nameof(Text.InlineValuesChoiceTooltip), Text.InlineValuesChoiceTooltip(on: true)),
            (nameof(Text.InlineValuesChoiceTooltip), Text.InlineValuesChoiceTooltip(on: false)),
            (nameof(Text.ValuesLastRecordedHitTooltip), Text.ValuesLastRecordedHitTooltip(1, isInWindow: true)),
            (nameof(Text.ValuesLastRecordedHitTooltip), Text.ValuesLastRecordedHitTooltip(1, isInWindow: false)),
            (nameof(Text.WatchDraftTooltip), Text.WatchDraftTooltip("probe")),
            (nameof(Text.TraceLogLatestTooltip), Text.TraceLogLatestTooltip(isPinned: false, isRecording: false)),
            (nameof(Text.TraceLogLatestTooltip), Text.TraceLogLatestTooltip(isPinned: true, isRecording: false)),
            (nameof(Text.TraceLogLatestTooltip), Text.TraceLogLatestTooltip(isPinned: false, isRecording: true)),
            (nameof(Text.TraceLogLatestTooltip), Text.TraceLogLatestTooltip(isPinned: true, isRecording: true)),
            (nameof(Text.TraceLogPlaceWidthTooltip), Text.TraceLogPlaceWidthTooltip(isFixed: false)),
            (nameof(Text.TraceLogPlaceWidthTooltip), Text.TraceLogPlaceWidthTooltip(isFixed: true)),
            (nameof(Text.TraceLogNodeHeadlineTooltip), Text.TraceLogNodeHeadlineTooltip(10)),
            .. PaneArrangements.All.Select(arrangement => (nameof(Text.ArrangementTooltip), Text.ArrangementTooltip(arrangement.Name))),
            .. Enum.GetValues<ObservationConfigurationEntryBindingStatus>().SelectMany(status => new[]
            {
                (nameof(Text.BindingStatusLabel), Text.BindingStatusLabel(status)),
                (nameof(Text.ScreenshotStatusLabel), Text.ScreenshotStatusLabel(status)),
            }),
            .. Enum.GetValues<ObservationConfigurationUnjudged>().Select(unjudged => (nameof(Text.UnjudgedLabel), Text.UnjudgedLabel(unjudged))),
            .. new[] { ObservationConfigurationKind.Tracepoint, ObservationConfigurationKind.WaitPoint }.SelectMany(kind => new[]
            {
                (nameof(Text.GutterAddTooltip), Text.GutterAddTooltip(kind)),
                (nameof(Text.GutterHint), Text.GutterHint(kind, GutterTone.Own)),
                (nameof(Text.GutterHint), Text.GutterHint(kind, GutterTone.Off)),
            }),
            .. new[] { RunDisplayLag.Behind, RunDisplayLag.NotCatchingUp }.Select(lag => (nameof(Text.RunDisplayLagTitle), Text.RunDisplayLagTitle(lag))),
            .. Enum.GetValues<WatchGap>().Select(gap => (nameof(Text.WatchGapTooltip), Text.WatchGapTooltip(gap))),
            .. Enum.GetValues<UsageKind>().Select(kind => (nameof(Text.UsageMeterTooltip), Text.UsageMeterTooltip(kind))),
            .. Enum.GetValues<TraceLogOrder>().Select(order => (nameof(Text.TraceLogOrderTooltip), Text.TraceLogOrderTooltip(order))),
            .. Enum.GetValues<TraceLogColumn>().Select(column => (nameof(Text.TraceLogColumnChoiceTooltip), Text.TraceLogColumnChoiceTooltip(column, isShown: true))),
            .. Enum.GetValues<FocusPolicyKind>().Select(policy => (nameof(Text.StatusPoliciesFailedTitle), Text.StatusPoliciesFailedTitle([policy]))),
        ];
        foreach (var hover in listed)
        {
            yield return hover;
        }
    }
}
