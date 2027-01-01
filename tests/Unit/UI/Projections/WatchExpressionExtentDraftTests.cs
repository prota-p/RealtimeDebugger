using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.UI.Projections;

namespace RealtimeDebugger.Tests.Unit.UI.Projections;

/// <summary>The fields of the extent popover (`Extent…`): empty is the default, and the ranges are the same as in the configuration validation.</summary>
public sealed class WatchExpressionExtentDraftTests
{
    /// <summary>Turns the current extent into fields. A number equal to the default is empty (the field shows the default number faintly).</summary>
    [Fact]
    public void Of_ShouldLeaveDefaultsEmpty()
    {
        Assert.Equal(new WatchExpressionExtentDraft("10", "1", ""), WatchExpressionExtentDraft.Of(new WatchExpression("order.Lines", Depth: 1, Elements: 10, Chars: 256)));
        Assert.Equal(WatchExpressionExtentDraft.Empty, WatchExpressionExtentDraft.Of(new WatchExpression("order.Total")));
        Assert.Equal(WatchExpressionExtentDraft.Empty, WatchExpressionExtentDraft.Of(null));
    }

    /// <summary>If all three can be read, they become an extent (empty is null = the default; the digit separator `,` is allowed).</summary>
    [Fact]
    public void TryRead_ShouldReadTheThreeFields()
    {
        Assert.True(new WatchExpressionExtentDraft("1,000", " 3 ", "").TryRead(out var extent));
        Assert.Equal(new WatchExpressionExtent(Depth: 3, Elements: 1000, Chars: null), extent);

        Assert.True(WatchExpressionExtentDraft.Empty.TryRead(out var summaryOnly));
        Assert.Equal(WatchExpressionExtent.SummaryOnly, summaryOnly);
    }

    /// <summary>Out-of-range numbers and non-numeric text cannot be read (they do not take effect. The frame of the field turns red).</summary>
    [Theory]
    [InlineData("1001", "", "")]
    [InlineData("-1", "", "")]
    [InlineData("", "4", "")]
    [InlineData("", "", "0")]
    [InlineData("", "", "65537")]
    [InlineData("ten", "", "")]
    public void TryRead_ShouldRefuseValuesOutOfRange(string elements, string depth, string chars)
    {
        var draft = new WatchExpressionExtentDraft(elements, depth, chars);

        Assert.False(draft.TryRead(out _));
        Assert.False(draft.IsElementsValid && draft.IsDepthValid && draft.IsCharsValid);
    }
}
