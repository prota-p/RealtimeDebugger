using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Trace;

public sealed class TracepointRegistryTests
{
    [Fact]
    public void ApplySnapshot_ShouldEnableBitsFromSnapshot()
    {
        var registry = new TracepointRegistry(statementCount: 40);

        registry.ApplySnapshot([int.MinValue | 0b101, 0b10], []);

        Assert.True(registry.IsEnabled(0));
        Assert.False(registry.IsEnabled(1));
        Assert.True(registry.IsEnabled(2));
        Assert.True(registry.IsEnabled(31));
        Assert.True(registry.IsEnabled(33));
    }

    [Fact]
    public void ApplySnapshot_ShouldClearPreviouslyEnabledBits()
    {
        var registry = new TracepointRegistry(statementCount: 40);

        registry.ApplySnapshot([0b101], []);
        registry.ApplySnapshot([0b10], []);

        Assert.False(registry.IsEnabled(0));
        Assert.True(registry.IsEnabled(1));
        Assert.False(registry.IsEnabled(2));
    }

    [Fact]
    public void IsEnabled_ShouldReturnFalseForUnknownStatementId()
    {
        var registry = new TracepointRegistry(statementCount: 3);

        registry.ApplySnapshot([0b1111], []);

        Assert.False(registry.IsEnabled(-1));
        Assert.True(registry.IsEnabled(0));
        Assert.True(registry.IsEnabled(1));
        Assert.True(registry.IsEnabled(2));
        Assert.False(registry.IsEnabled(3));
        Assert.False(registry.IsEnabled(100));
    }

    [Fact]
    public void ApplySnapshot_ShouldReturnStatementsWhoseEnabledStateChanged()
    {
        var registry = new TracepointRegistry(statementCount: 40);

        var first = registry.ApplySnapshot([0b101], []);
        var second = registry.ApplySnapshot([0b110], []);

        Assert.Equal([0, 2], first);
        Assert.Equal([0, 1], second);
    }

    [Fact]
    public void TryGetEnabledEpoch_ShouldReturnFalse_WhenDisabledOrOutOfRange()
    {
        var registry = new TracepointRegistry(statementCount: 8);
        registry.ApplySnapshot([0b1], []);

        Assert.True(registry.TryGetEnabledEpoch(0, out _));
        Assert.False(registry.TryGetEnabledEpoch(1, out _));
        Assert.False(registry.TryGetEnabledEpoch(-1, out _));
        Assert.False(registry.TryGetEnabledEpoch(100, out _));
    }

    [Fact]
    public void ApplySnapshot_ShouldAdvanceEpoch_WhenEnabledStateTransitions()
    {
        var registry = new TracepointRegistry(statementCount: 8);
        registry.ApplySnapshot([0b1], []);
        registry.TryGetEnabledEpoch(0, out var firstEpoch);

        registry.ApplySnapshot([0], []);
        registry.ApplySnapshot([0b1], []);

        // The epoch advances at every transition disabled ⇄ enabled, so an entry after re-enabling can be told apart from an entry of the old generation
        Assert.True(registry.TryGetEnabledEpoch(0, out var reenabledEpoch));
        Assert.NotEqual(firstEpoch, reenabledEpoch);
    }

    [Fact]
    public void ApplySnapshot_ShouldKeepEpoch_WhenStatementStaysEnabled()
    {
        var registry = new TracepointRegistry(statementCount: 8);
        registry.ApplySnapshot([0b01], []);
        registry.TryGetEnabledEpoch(0, out var initialEpoch);

        // Statement 0 stays enabled, and only the unrelated statement 1 is enabled
        registry.ApplySnapshot([0b11], []);

        Assert.True(registry.TryGetEnabledEpoch(0, out var epochAfterUnrelatedChange));
        Assert.Equal(initialEpoch, epochAfterUnrelatedChange);
    }

    [Fact]
    public void TryGetEnabled_ShouldReportRecordsLocals_FromTheSameSnapshot()
    {
        var registry = new TracepointRegistry(statementCount: 8);

        registry.ApplySnapshot([0b11], [0b10]);

        Assert.True(registry.TryGetEnabled(0, out _, out var recordsLocals0));
        Assert.True(recordsLocals0);
        Assert.True(registry.TryGetEnabled(1, out _, out var recordsLocals1));
        Assert.False(recordsLocals1);
    }

    [Fact]
    public void ApplySnapshot_ShouldKeepEpoch_WhenOnlyRecordsLocalsChanges()
    {
        var registry = new TracepointRegistry(statementCount: 8);
        registry.ApplySnapshot([0b1], []);
        registry.TryGetEnabledEpoch(0, out var initialEpoch);

        // Changing only whether Locals are taken does not change the generation of the value array Inspect reads
        var changed = registry.ApplySnapshot([0b1], [0b1]);

        Assert.Empty(changed);
        Assert.True(registry.TryGetEnabledEpoch(0, out var epochAfter));
        Assert.Equal(initialEpoch, epochAfter);
    }
}
