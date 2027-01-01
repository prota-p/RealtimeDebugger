using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;

namespace RealtimeDebugger.Tests.Unit.Observation.ObservationConfiguration;

/// <summary>How the id of a set created on the screen is decided: lowercase the name and fold everything other than `a-z0-9` into `-`. If nothing is left, number from `set-1`; on a collision, append from `-2`.</summary>
public sealed class ObservationSetIdTests
{
    private static readonly Func<string, bool> NothingTaken = _ => false;

    [Theory]
    [InlineData("Order flow", "order-flow")]
    [InlineData("  AI probe #2!  ", "ai-probe-2")]
    [InlineData("checkout--retry", "checkout-retry")]
    [InlineData("-Login-", "login")]
    public void IdFromName_ShouldSlugifyTheName(string name, string expected)
    {
        Assert.Equal(expected, ObservationSet.IdFromName(name, NothingTaken));
    }

    [Theory]
    [InlineData("注文の流れ")]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(null)]
    public void IdFromName_ShouldNumberFromSetOne_WhenNothingAsciiIsLeft(string? name)
    {
        Assert.Equal("set-1", ObservationSet.IdFromName(name, NothingTaken));
    }

    [Fact]
    public void IdFromName_ShouldAppendASuffixFromTwo_WhenTheIdIsTaken()
    {
        HashSet<string> taken = ["order-flow", "order-flow-2"];

        Assert.Equal("order-flow-3", ObservationSet.IdFromName("Order flow", taken.Contains));
    }

    [Fact]
    public void IdFromName_ShouldSkipTakenNumbers_ForSetN()
    {
        HashSet<string> taken = ["set-1", "set-2", "set-4"];

        Assert.Equal("set-3", ObservationSet.IdFromName("注文", taken.Contains));
    }
}
