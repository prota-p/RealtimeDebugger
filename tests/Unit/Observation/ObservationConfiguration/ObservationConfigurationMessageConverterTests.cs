using RealtimeDebugger.Observation.Application.ObservationConfiguration;
using RealtimeDebugger.Observation.Application.Conversion;

namespace RealtimeDebugger.Tests.Unit.Observation.ObservationConfiguration;

/// <summary>Verifies the conversion from a bound configuration to the single message per process.</summary>
public sealed class ObservationConfigurationMessageConverterTests
{
    [Fact]
    public void Converter_ShouldBuildProcessSnapshotMessage_WithRevision()
    {
        var buildId = Guid.NewGuid();
        var payload = new ProjectObservationConfigurationPayload(
            buildId,
            [0b1010],
            [0b1000],
            [new WatchExpressionBinding(3, new("payload")), new WatchExpressionBinding(7, new("order"))],
            [new WaitPointBinding(3, TimeSpan.FromMilliseconds(250)), new WaitPointBinding(5, Timeout.InfiniteTimeSpan)]);

        var message = ObservationConfigurationMessageConverter.Convert(revision: 5, [payload]);

        Assert.Equal(5, message.Revision);
        var snapshot = Assert.Single(message.ProjectSnapshots);
        Assert.Equal(buildId, snapshot.BuildIdGuid);
        Assert.Equal([0b1010], snapshot.EnabledTracepointBits);
        Assert.Equal([0b1000], snapshot.LocalsNotRecordedBits);
        Assert.Collection(
            snapshot.WatchExpressions,
            entry =>
            {
                Assert.Equal(3, entry.StatementId);
                Assert.Equal("payload", entry.Expression);
            },
            entry =>
            {
                Assert.Equal(7, entry.StatementId);
                Assert.Equal("order", entry.Expression);
            });
        Assert.Equal(
            [(3, 250, false), (5, 0, true)],
            snapshot.WaitPoints.Select(entry => (entry.StatementId, entry.WaitMs, entry.Infinite)));
    }

    [Fact]
    public void Converter_ShouldBuildEmptyMessage_WhenNoProjectEntries()
    {
        var message = ObservationConfigurationMessageConverter.Convert(revision: 1, []);

        Assert.Empty(message.ProjectSnapshots);
    }
}
