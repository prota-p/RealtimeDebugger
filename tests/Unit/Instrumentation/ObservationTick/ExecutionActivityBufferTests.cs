using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.ObservationTick;

public sealed class ExecutionActivityBufferTests
{
    [Fact]
    public void MarkExecuted_ShouldSetStatementBit()
    {
        var buffer = new ExecutionActivityBuffer(statementCount: 40);

        buffer.MarkExecuted(0);
        buffer.MarkExecuted(31);
        buffer.MarkExecuted(33);

        var snapshot = new int[buffer.WordCount];
        buffer.CopyAndClearTo(snapshot);
        Assert.Equal(int.MinValue | 1, snapshot[0]); // bit 0 and bit 31
        Assert.Equal(0b10, snapshot[1]); // bit 33 (bit 32 has not been executed)
    }

    [Fact]
    public void CopyAndClearTo_ShouldCopyThenClearExecutedBits()
    {
        var buffer = new ExecutionActivityBuffer(statementCount: 40);
        buffer.MarkExecuted(31);
        buffer.MarkExecuted(33);
        var snapshot = new int[buffer.WordCount];

        buffer.CopyAndClearTo(snapshot);

        Assert.Equal(int.MinValue, snapshot[0]);
        Assert.Equal(0b10, snapshot[1]);

        var second = new int[buffer.WordCount];
        buffer.CopyAndClearTo(second);
        Assert.All(second, word => Assert.Equal(0, word));
    }
}
