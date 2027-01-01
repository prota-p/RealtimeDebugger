using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Application.Problems;
using RealtimeDebugger.Observation.Application.ObservationTick;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Observation.Public.ObservationTick;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Unit.Observation.Support;
using RealtimeDebugger.Tests.Unit.Support;

namespace RealtimeDebugger.Tests.Unit.Observation.ObservationTick;

/// <summary>
/// Failures of the tick queue are not silent. A failure of the handling after a disconnect (marking the end of the run) becomes a Notice to the run as an internal inconsistency.
/// When the processing loop stops, no tick is recorded from then on, so the registered runs and the runs that send ticks later are marked.
/// </summary>
public sealed class ObservationTickPipelineFailureTests
{
    private static readonly Guid ClientId = Guid.Parse("c1c1c1c1-0000-4000-8000-000000000011");
    private static readonly Guid LaterClientId = Guid.Parse("c1c1c1c1-0000-4000-8000-000000000012");
    private static readonly Guid Build = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000011");
    private static readonly Guid LaterBuild = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000012");
    private static readonly long At = DateTimeOffset.Parse("2026-11-24T12:00:00+00:00").ToUnixTimeMilliseconds();

    [Fact]
    public async Task DisconnectionHandlingThatFails_ShouldLeaveAnInternalInconsistencyNotice_ForTheRunItWasEnding()
    {
        var ct = TestContext.Current.CancellationToken;
        var repository = new ProcessRepository();
        var process = Register(repository, ClientId, Build);
        var notices = ObservationServiceFactory.CreateNoticeStore();
        var pipeline = ObservationServiceFactory.CreateObservationTickPipeline(repository, notices);
        pipeline.Start();

        // It fails after finishing the unregistration (the destination run is looked up before the handling removes the mapping to the connection).
        pipeline.EnqueueDisconnected(ClientId, () =>
        {
            repository.Unregister(ClientId);
            throw new InvalidOperationException("Simulated failure.");
        });
        await pipeline.StopAsync(ct);

        var notice = Assert.Single(notices.GetNotices());
        Assert.Equal(NoticeKind.InternalInconsistency, notice.Kind);
        Assert.Equal(process.RunId, notice.RunId);
    }

    [Fact]
    public async Task DisconnectionHandlingThatFails_AfterTheQueueClosed_ShouldLeaveTheSameNotice()
    {
        var ct = TestContext.Current.CancellationToken;
        var repository = new ProcessRepository();
        var process = Register(repository, ClientId, Build);
        var notices = ObservationServiceFactory.CreateNoticeStore();
        var pipeline = ObservationServiceFactory.CreateObservationTickPipeline(repository, notices);
        var callback = new BlockingCallback();
        pipeline.SetObservationTickCallback(callback);
        pipeline.Start();

        // Blocks the processing inside the callback and fills the queue, so that the handling after the disconnect waits for space. If the queue is closed meanwhile, the handling runs right there.
        await pipeline.EnqueueAsync(ClientId, Tick(1, Build), ct);
        await callback.Entered.WaitAsync(ct);
        for (var i = 0; i < 1024; i++)
        {
            await pipeline.EnqueueAsync(ClientId, Tick((ulong)(i + 2), Build), ct);
        }

        pipeline.EnqueueDisconnected(ClientId, () => throw new InvalidOperationException("Simulated failure."));
        using var stopCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stopCancellation.Cancel();
        await pipeline.StopAsync(stopCancellation.Token);
        await WaitUntilAsync(() => notices.GetNotices().Count > 0);
        callback.Release();

        var notice = Assert.Single(notices.GetNotices());
        Assert.Equal(NoticeKind.InternalInconsistency, notice.Kind);
        Assert.Equal(process.RunId, notice.RunId);
    }

    [Fact]
    public async Task ProcessingLoopThatStops_ShouldMarkRegisteredRuns_AndRunsThatSendTicksLater()
    {
        var ct = TestContext.Current.CancellationToken;
        var repository = new ProcessRepository();
        var process = Register(repository, ClientId, Build);
        // The logs of the two catches that receive failures (the disconnect handling, each item) throw in succession, the exception escapes the loop, and the loop stops.
        var pipeline = ObservationServiceFactory.CreateObservationTickPipeline(
            repository, logger: new FailingLogger<ObservationTickPipeline>(LogLevel.Error, failures: 2));
        pipeline.Start();

        pipeline.EnqueueDisconnected(ClientId, () => throw new InvalidOperationException("Simulated failure."));
        await WaitUntilAsync(() => process.Unrecorded.Count > 0);

        // A tick of a run that registered after the stop is discarded without being kept waiting, and becomes a mark on that run.
        var later = Register(repository, LaterClientId, LaterBuild);
        await pipeline.EnqueueAsync(LaterClientId, Tick(1, LaterBuild), ct).AsTask().WaitAsync(UnitTimeouts.Hang, ct);
        await pipeline.StopAsync(ct);

        Assert.Equal(UnrecordedObservationReason.TickProcessingFailed, Assert.Single(process.Unrecorded).Reason);
        Assert.Equal(UnrecordedObservationReason.TickProcessingFailed, Assert.Single(later.Unrecorded).Reason);
    }

    private static ObservedProcess Register(ProcessRepository repository, Guid clientId, Guid buildId)
        => new ObservedProcessBuilder()
            .WithWebSocketClientId(clientId)
            .WithProject(buildId, statementCount: 32, projectStableKey: $"src/{buildId:N}")
            .RegisterTo(repository);

    private static ObservationTickMessage Tick(ulong tickSeq, Guid buildId)
    {
        var message = new ObservationTickMessage { TickSeq = tickSeq, TimestampUnixMs = At + (long)tickSeq };
        var snapshot = new ProjectExecutionActivitySnapshot { BuildIdGuid = buildId };
        snapshot.ExecutedBits.Add(0b1);
        message.ExecutionActivitySnapshots.Add(snapshot);
        return message;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var hang = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        hang.CancelAfter(UnitTimeouts.Hang);
        while (!condition())
        {
            hang.Token.ThrowIfCancellationRequested();
            await Task.Yield();
        }
    }

    private sealed class BlockingCallback : IObservationTickCallback
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim _release = new(initialState: false);

        public Task Entered => _entered.Task;

        public void OnObservationTick(ObservationTickUpdate observationTickUpdate)
        {
            _entered.TrySetResult();
            _release.Wait();
        }

        public void Release() => _release.Set();
    }
}
