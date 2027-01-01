using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Instrumentation.Infrastructure.Expressions;
using RealtimeDebugger.Tests.Fixtures.Instrumentation;
using RealtimeDebugger.Instrumentation.Config;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Services;
using RealtimeDebugger.Tests.Unit.Instrumentation.Support;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.ObservationTick;

/// <summary>
/// The snapshot housekeeping of ObservationDispatchLoop: releases disabled entries and entries with a mismatched activation epoch
/// at a low frequency, without depending on the connection state of the channel.
/// </summary>
public sealed class ObservationDispatchLoopHousekeepingTests
{
    [Fact]
    public async Task Housekeeping_ShouldClearStaleEntry_EvenWhenChannelIsNotConnected()
    {
        var ct = TestContext.Current.CancellationToken;
        var projectRepository = new ProjectRuntimeRepository();
        var projectState = projectRepository.Register(
            ProjectRuntimeStateFactory.Create(statementCount: 8, statementId: 3, ("value", typeof(string))));
        var cache = ProjectRuntimeStateInternals.GetSnapshotCache(projectState);
        var inspectionService = new TraceValueInspectionService(new ClrTypeNameResolver());

        // Make a stale entry: after the capture, advance the epoch by disable → enable, and write the old entry back as a late publish
        projectState.ApplyTracepointSnapshot([0b1000]);
        projectState.CaptureTraceValues(3, ["stale"], CaptureContextToken.None);
        Assert.True(cache.TryGetEntry(3, out var staleEntry));
        projectState.ApplyTracepointSnapshot([0]);
        projectState.ApplyTracepointSnapshot([0b1000]);
        cache.Publish(3, staleEntry);

        // The cycle of the loop is driven by a fake TimeProvider. Time is advanced with the creation of a timer (= the loop entered its next wait)
        // as the synchronization point, so it does not depend on real time.
        var timeProvider = new ManualTimeProvider();
        var dispatchLoop = DebuggeeRuntimeGraphFactory.CreateDispatchLoop(
            projectRepository,
            new ObservationDispatchOptions
            {
                ExecutionActivityFlushIntervalMs = 10,
                SnapshotHousekeepingIntervalMs = 30
            },
            timeProvider);

        await using (dispatchLoop)
        {
            dispatchLoop.Start();

            // Cycle 1 runs immediately (housekeeping is still before its interval). After that, time advances by the flush interval,
            // and housekeeping removes the stale entry in the cycle after 30ms have elapsed.
            for (var timerIndex = 1; timerIndex <= 4; timerIndex++)
            {
                await timeProvider.WaitForTimerAsync(timerIndex, ct);
                timeProvider.Advance(TimeSpan.FromMilliseconds(10));
            }

            await timeProvider.WaitForTimerAsync(5, ct);
        }

        Assert.False(cache.TryGetEntry(3, out _));
    }
}
