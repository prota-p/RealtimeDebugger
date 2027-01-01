using RealtimeDebugger.Protocol.Messages.Encoding;

namespace RealtimeDebugger.Tests.Unit.Protocol;

/// <summary>Pins the static operations on the bit layout of statements (word count, encode, highest statementId) to the same layout as decode.</summary>
public sealed class StatementFlagBufferTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(32, 1)]
    [InlineData(33, 2)]
    [InlineData(-1, 0)]
    [InlineData(int.MaxValue, 67108864)]
    public void WordCountOf_ShouldRoundUpToWholeWords_WithoutOverflow(int statementCount, int expected)
    {
        Assert.Equal(expected, StatementFlagBuffer.WordCountOf(statementCount));
    }

    [Fact]
    public void EncodeSetBits_ShouldRoundTripThroughEnumerateSetBits()
    {
        int[] statementIds = [0, 5, 31, 32, 63, 99];

        var words = StatementFlagBuffer.EncodeSetBits(statementIds, statementCount: 100);

        Assert.Equal(StatementFlagBuffer.WordCountOf(100), words.Length);
        Assert.Equal(statementIds, StatementFlagBuffer.EnumerateSetBits(words, statementCount: 100));
    }

    [Fact]
    public void EncodeSetBits_ShouldMatchInstanceSet()
    {
        int[] statementIds = [1, 31, 40];
        var buffer = new StatementFlagBuffer(statementCount: 64);
        foreach (var statementId in statementIds)
        {
            buffer.Set(statementId);
        }

        Assert.Equal(buffer.ToArray(), StatementFlagBuffer.EncodeSetBits(statementIds, statementCount: 64));
    }

    [Fact]
    public void EncodeSetBits_ShouldIgnoreOutOfRangeStatementIds()
    {
        var words = StatementFlagBuffer.EncodeSetBits([-1, 3, 10, 64], statementCount: 10);

        Assert.Equal([3], StatementFlagBuffer.EnumerateSetBits(words, statementCount: 10));
    }

    [Fact]
    public void EncodeSetBits_ShouldReturnEmpty_WhenStatementCountIsZero()
    {
        Assert.Empty(StatementFlagBuffer.EncodeSetBits([], statementCount: 0));
    }

    [Theory]
    [InlineData(new int[0], -1)]
    [InlineData(new[] { 0, 0 }, -1)]
    [InlineData(new[] { 1 }, 0)]
    [InlineData(new[] { 1, 0 }, 0)]
    [InlineData(new[] { 0, 1 << 3 }, 35)]
    [InlineData(new[] { 0, int.MinValue }, 63)]
    [InlineData(new[] { -1, 1, 0 }, 32)]
    public void HighestSetStatementId_ShouldReturnHighestSetBit_OrMinusOne(int[] words, int expected)
    {
        Assert.Equal(expected, StatementFlagBuffer.HighestSetStatementId(words));
    }
}
