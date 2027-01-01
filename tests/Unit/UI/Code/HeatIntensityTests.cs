using RealtimeDebugger.UI.Projections;

namespace RealtimeDebugger.Tests.Unit.UI.Code;

/// <summary>The boundaries of the decay. Catching "the exact moment it disappears" during execution is difficult, so they are made by hand and fixed.</summary>
public sealed class HeatIntensityTests
{
    [Theory]
    [InlineData(0UL, 10)]  // Hit in the same tick = the strongest
    [InlineData(1UL, 9)]
    [InlineData(9UL, 1)]   // The last tick in which it is shown
    [InlineData(10UL, 0)]  // Disappears here
    [InlineData(99UL, 0)]
    public void FromAge_ShouldFade_UntilItDisappears(ulong age, int expected)
    {
        const ulong currentTickSeq = 1000;

        Assert.Equal(expected, HeatIntensity.FromAge(currentTickSeq, currentTickSeq - age));
    }

    /// <summary>Does not exceed the number of levels even when the last hit is newer than the current tick (a hit that arrived before the tick was updated).</summary>
    [Fact]
    public void FromAge_ShouldClampToMaximum_WhenLastHitIsAheadOfCurrentTick()
    {
        Assert.Equal(HeatIntensity.Levels, HeatIntensity.FromAge(currentTickSeq: 10, lastHitSeq: 11));
    }

    /// <summary>Last hit 0 in the store is the sentinel for "not executed". It is not interpreted as an age even when the tick is young.</summary>
    [Fact]
    public void FromLastHit_ShouldStayCold_ForUnexecutedStatement()
    {
        Assert.Equal(0, HeatIntensity.FromLastHit(currentTickSeq: 3, lastHitSeq: 0));
        Assert.Equal(HeatIntensity.Levels, HeatIntensity.FromLastHit(currentTickSeq: 3, lastHitSeq: 3));
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(11, null)]
    [InlineData(1, "--heat: var(--heat-1); --heat-edge: var(--heat-edge-1);")]
    [InlineData(10, "--heat: var(--heat-10); --heat-edge: var(--heat-edge-10);")]
    public void HeatStyle_ShouldReferenceThemeTokens_OrNothingWhenCold(int intensity, string? expected)
    {
        Assert.Equal(expected, HeatStyle.For(intensity));
    }
}
