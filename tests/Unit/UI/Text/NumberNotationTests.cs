using RealtimeDebugger.UI.Arrangement;
using RealtimeDebugger.UI.State.View;
using RealtimeDebugger.UI.Text;

namespace RealtimeDebugger.Tests.Unit.UI.Text;

/// <summary>
/// How numbers are written on the screen (unit tests): numbers are shown together with a name, unit, column heading, or file name. `#` is used only for iteration numbers.
/// RTD ids (statement numbers) are shown only in the hover, with a name.
/// </summary>
public sealed class NumberNotationTests
{
    private static readonly EnglishUiText Text = new();
    private static readonly DateTimeOffset At = new(2026, 9, 6, 12, 0, 1, 500, TimeSpan.Zero);

    /// <summary>A line number without a file name is `L16`. An iteration node is the line of the loop head and the iteration number (`#` is the iteration number).</summary>
    [Fact]
    public void Line_ShouldCarryTheL_AndTheIterationShouldCarryTheSharp()
    {
        Assert.Equal("L16", Text.TraceLogLine(16));
        Assert.Equal("L35 #3", Text.TraceLogIteration(35, 3));
    }

    /// <summary>The tick and the thread are told with the word (not a bare number or the form `t12`).</summary>
    [Fact]
    public void TickAndThread_ShouldBeNamed()
    {
        Assert.Equal($"tick 3077 · {Text.ClockTime(At)}", Text.TickAt(3077, At));
        Assert.Equal("thread 12", Text.ThreadLabel(12));
        Assert.Equal(Text.TickAt(3077, At), Text.ScreenshotFrameLabel(3077, At));
    }

    /// <summary>The ruler of the Timeline stays as numbers (the width does not change), and the pane heading tells how to read the ruler (tick and elapsed time) just once.</summary>
    [Fact]
    public void TimelineRuler_ShouldStayBare_AndThePaneTitleShouldNameIt()
    {
        Assert.Equal("600 · 01:00", Text.TimelineRulerLabel(600, TimeSpan.FromSeconds(60)));
        Assert.Equal("Timeline (tick · elapsed)", Text.PaneTitle(PaneSlot.Timeline));
    }

    /// <summary>A statement number is an RTD id. It is told with a name in the hover, and the column heading is `Stmt` (not written `#`).</summary>
    [Fact]
    public void StatementId_ShouldBeNamed_NotSharped()
    {
        Assert.Equal("statement 8", Text.StatementLabel(8));
        Assert.Equal("Run · statement 8", Text.ValuesLocationTooltip("Run", 8));
        Assert.Equal("Stmt", Text.TraceLogColumnName(TraceLogColumn.StatementId));
    }
}
