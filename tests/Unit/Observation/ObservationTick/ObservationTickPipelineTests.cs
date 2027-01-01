using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Observation.Application.ObservationTick;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.ObservationTick;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Unit.Observation.Support;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Observation.Domain.Models.Trace;

namespace RealtimeDebugger.Tests.Unit.Observation.ObservationTick;

public sealed class ObservationTickPipelineTests
{
    /// <summary>The connection (client id) represents the process that sent a tick. The same value is used for registration and enqueue.</summary>
    private static readonly Guid ClientId = Guid.Parse("c1c1c1c1-0000-4000-8000-000000000001");

    /// <summary>The wall-clock time of a hit (UNIX microseconds). 0 is "a broken record without a time", so a valid hit must always have it.</summary>
    private const long HitTimeMicros = 1_787_968_800_000_000;

    [Fact]
    public async Task EnqueueAsync_ShouldInvokeCallbackInTickOrder()
    {
        var (_, pipeline, callback, buildId) = CreateStartedPipeline();

        await pipeline.EnqueueAsync(ClientId, CreateObservationTickMessage(buildId, tickSeq: 1, statementId: 0), TestContext.Current.CancellationToken);
        await pipeline.EnqueueAsync(ClientId, CreateObservationTickMessage(buildId, tickSeq: 2, statementId: 1), TestContext.Current.CancellationToken);

        await callback.WaitForUpdatesAsync(2);
        await pipeline.StopAsync(TestContext.Current.CancellationToken);

        Assert.Collection(callback.Updates,
            update => Assert.Equal<ulong>(1, update.TickSeq),
            update => Assert.Equal<ulong>(2, update.TickSeq));
    }

    [Fact]
    public async Task EnqueueAsync_ShouldIncludeExecutionActivityAndTraceHitsInOneUpdate()
    {
        var (_, pipeline, callback, buildId) = CreateStartedPipeline();
        var message = CreateObservationTickMessage(buildId, tickSeq: 7, statementId: 2);
        var traceHitWithVariable = new TraceEvent
        {
            Hit = new TraceHitBody(),
            BuildIdGuid = buildId,
            StatementId = 4,
            ThreadId = 101,
            // UNIX microseconds of 2026-08-29T02:00:00.123456Z (checks that µs precision is kept up to the entry).
            TimestampUnixMicros = 1_787_968_800_123_456
        };
        traceHitWithVariable.Hit.Locals.Add(new RealtimeDebugger.Protocol.Messages.VariableNode
        {
            Name = "count",
            TypeName = "System.Int32",
            Summary = "42",
            Kind = RealtimeDebugger.Protocol.Messages.VariableKind.Primitive
        });
        message.TraceEvents.Add(traceHitWithVariable);
        message.TraceEvents.Add(new TraceEvent
        {
            Hit = new TraceHitBody(),
            BuildIdGuid = buildId,
            TimestampUnixMicros = HitTimeMicros,
            StatementId = 5,
            ThreadId = 102
        });

        await pipeline.EnqueueAsync(ClientId, message, TestContext.Current.CancellationToken);

        var update = await callback.WaitForSingleUpdateAsync();
        await pipeline.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1234, update.ProcessId);
        Assert.Equal<ulong>(7, update.TickSeq);
        var projectActivity = Assert.Single(update.ProjectActivities);
        Assert.Equal(buildId, projectActivity.BuildId);
        Assert.Equal(2, Assert.Single(projectActivity.StatementIds));
        Assert.Collection(update.TraceHits,
            traceHit =>
            {
                Assert.Equal(buildId, traceHit.BuildId);
                Assert.Equal(4, traceHit.StatementId);
                Assert.Equal(101, traceHit.ThreadId);
                Assert.Equal(DateTimeOffset.Parse("2026-08-29T02:00:00.123456+00:00"), traceHit.At);
                var variable = Assert.Single(traceHit.Locals);
                Assert.Equal("count", variable.Name);
                Assert.Equal("System.Int32", variable.TypeName);
                Assert.Equal("42", variable.Summary);
                Assert.Equal(RealtimeDebugger.Observation.Domain.Models.Trace.VariableKind.Primitive, variable.Kind);
                Assert.Empty(variable.Children);
            },
            traceHit =>
            {
                Assert.Equal(buildId, traceHit.BuildId);
                Assert.Equal(5, traceHit.StatementId);
                Assert.Equal(102, traceHit.ThreadId);
                Assert.Empty(traceHit.Locals);
            });
    }

    [Fact]
    public async Task EnqueueAsync_ShouldRecordActivityDiffIntoFlightRecorder()
    {
        var (repository, pipeline, callback, buildId) = CreateStartedPipeline();

        await pipeline.EnqueueAsync(ClientId, CreateObservationTickMessage(buildId, tickSeq: 5, statementId: 3), TestContext.Current.CancellationToken);
        await callback.WaitForSingleUpdateAsync();
        await pipeline.StopAsync(TestContext.Current.CancellationToken);

        // The Activity Diff has been added to the ring in the same tick processing as the accumulation (RecordActivityHit).
        var project = Assert.Single(Assert.Single(repository.GetAll()).Projects.Values);
        var diff = Assert.Single(project.FlightRecorder.Capture().Diffs);
        Assert.Equal<ulong>(5, diff.TickSeq);
        Assert.Equal([3], RealtimeDebugger.Protocol.Messages.Encoding.StatementFlagBuffer.EnumerateSetBits(diff.ExecutedBitWords, statementCount: 8));    }

    [Fact]
    public async Task EnqueueAsync_ShouldRecordTraceTickRecordIntoFlightRecorder_WithSameTickAsActivityDiff()
    {
        var (repository, pipeline, callback, buildId) = CreateStartedPipeline();
        var message = CreateObservationTickMessage(buildId, tickSeq: 7, statementId: 2);
        message.TraceEvents.Add(new TraceEvent { Hit = new TraceHitBody(),  TimestampUnixMicros = HitTimeMicros, BuildIdGuid = buildId, StatementId = 4, ThreadId = 101 });

        await pipeline.EnqueueAsync(ClientId, message, TestContext.Current.CancellationToken);
        await callback.WaitForSingleUpdateAsync();
        await pipeline.StopAsync(TestContext.Current.CancellationToken);

        // The Trace Tick Record has been added to the ring in the same tick processing and by the same writer as the Activity Diff.
        var project = Assert.Single(Assert.Single(repository.GetAll()).Projects.Values);
        var record = Assert.Single(project.FlightRecorder.Capture().TraceTickRecords);
        Assert.Equal<ulong>(7, record.TickSeq);
        Assert.Equal(4, Assert.Single(record.Hits()).StatementId);
        Assert.Equal<ulong>(7, Assert.Single(project.FlightRecorder.Capture().Diffs).TickSeq);
    }

    [Fact]
    public async Task EnqueueAsync_ShouldRouteTraceHitsToEachProject_ByBuildId()
    {
        var repository = new ProcessRepository();
        var firstBuildId = Guid.NewGuid();
        var secondBuildId = Guid.NewGuid();
        new ObservedProcessBuilder()
            .WithProcessId(1234)
            .WithWebSocketClientId(ClientId)
            .WithProject(CreateInstrumentationMap(firstBuildId))
            .WithProject(CreateInstrumentationMap(secondBuildId))
            .RegisterTo(repository);
        var pipeline = ObservationServiceFactory.CreateObservationTickPipeline(repository);
        var callback = new RecordingObservationTickCallback();
        pipeline.SetObservationTickCallback(callback);
        pipeline.Start();

        var message = CreateObservationTickMessage(firstBuildId, tickSeq: 7, statementId: 2);
        message.TraceEvents.Add(new TraceEvent { Hit = new TraceHitBody(),  TimestampUnixMicros = HitTimeMicros, BuildIdGuid = firstBuildId, StatementId = 4, ThreadId = 101 });
        message.TraceEvents.Add(new TraceEvent { Hit = new TraceHitBody(),  TimestampUnixMicros = HitTimeMicros, BuildIdGuid = secondBuildId, StatementId = 5, ThreadId = 102 });
        message.TraceEvents.Add(new TraceEvent { Hit = new TraceHitBody(),  TimestampUnixMicros = HitTimeMicros, BuildIdGuid = firstBuildId, StatementId = 6, ThreadId = 101 });

        await pipeline.EnqueueAsync(ClientId, message, TestContext.Current.CancellationToken);
        await callback.WaitForSingleUpdateAsync();
        await pipeline.StopAsync(TestContext.Current.CancellationToken);

        var projects = Assert.Single(repository.GetAll()).Projects;
        Assert.Equal(
            [4, 6],
            Assert.Single(projects[firstBuildId].FlightRecorder.Capture().TraceTickRecords).Hits().Select(hit => hit.StatementId));
        Assert.Equal(
            [5],
            Assert.Single(projects[secondBuildId].FlightRecorder.Capture().TraceTickRecords).Hits().Select(hit => hit.StatementId));
    }

    [Fact]
    public async Task StopAsync_ShouldDrainQueuedObservationTicksBeforeStopping()
    {
        var (_, pipeline, callback, buildId) = CreateStartedPipeline();

        await pipeline.EnqueueAsync(ClientId, CreateObservationTickMessage(buildId, tickSeq: 1, statementId: 0), TestContext.Current.CancellationToken);
        await pipeline.EnqueueAsync(ClientId, CreateObservationTickMessage(buildId, tickSeq: 2, statementId: 1), TestContext.Current.CancellationToken);
        await pipeline.EnqueueAsync(ClientId, CreateObservationTickMessage(buildId, tickSeq: 3, statementId: 2), TestContext.Current.CancellationToken);

        await pipeline.StopAsync(TestContext.Current.CancellationToken);

        Assert.Collection(callback.Updates,
            update => Assert.Equal<ulong>(1, update.TickSeq),
            update => Assert.Equal<ulong>(2, update.TickSeq),
            update => Assert.Equal<ulong>(3, update.TickSeq));
    }

    [Fact]
    public async Task EnqueueAsync_ShouldReleaseBackpressureWait_WhenCancelled()
    {
        var ct = TestContext.Current.CancellationToken;
        var repository = new ProcessRepository();
        var buildId = Guid.NewGuid();
        new ObservedProcessBuilder()
            .WithProcessId(1234)
            .WithWebSocketClientId(ClientId)
            .WithProject(CreateInstrumentationMap(buildId))
            .RegisterTo(repository);
        var pipeline = ObservationServiceFactory.CreateObservationTickPipeline(repository);
        var callback = new BlockingObservationTickCallback();
        pipeline.SetObservationTickCallback(callback);
        pipeline.Start();

        // Blocks the consumer loop inside the callback and fills the bounded channel (capacity 1024) to create a backpressure wait.
        await pipeline.EnqueueAsync(ClientId, CreateObservationTickMessage(buildId, tickSeq: 1, statementId: 0), ct);
        await callback.Entered.WaitAsync(ct);
        for (var i = 0; i < 1024; i++)
        {
            await pipeline.EnqueueAsync(ClientId, CreateObservationTickMessage(buildId, tickSeq: (ulong)(i + 2), statementId: 0), ct);
        }

        using var enqueueCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var blocked = pipeline.EnqueueAsync(ClientId, 
            CreateObservationTickMessage(buildId, tickSeq: 2000, statementId: 0),
            enqueueCancellation.Token).AsTask();
        Assert.False(blocked.IsCompleted);

        // Imitates the cancel of the broker lifetime ct that is passed to the receive handler.
        enqueueCancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => blocked);

        callback.Release();
        await pipeline.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task StopAsync_ShouldCutDrainWaitShort_WhenCancelled_AndCompleteWithoutThrowing()
    {
        var ct = TestContext.Current.CancellationToken;
        var repository = new ProcessRepository();
        var buildId = Guid.NewGuid();
        new ObservedProcessBuilder()
            .WithProcessId(1234)
            .WithWebSocketClientId(ClientId)
            .WithProject(CreateInstrumentationMap(buildId))
            .RegisterTo(repository);
        var pipeline = ObservationServiceFactory.CreateObservationTickPipeline(repository);
        var callback = new BlockingObservationTickCallback();
        pipeline.SetObservationTickCallback(callback);
        pipeline.Start();

        // Blocks the consumer loop inside the callback to create a situation where the drain does not finish.
        await pipeline.EnqueueAsync(ClientId, CreateObservationTickMessage(buildId, tickSeq: 1, statementId: 0), ct);
        await callback.Entered.WaitAsync(ct);

        // Even with ct already fired, StopAsync completes in finite time without throwing an OCE (ct aborts the wait for the drain).
        using var stopCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stopCancellation.Cancel();
        await pipeline.StopAsync(stopCancellation.Token);

        // The entrance is already closed. After the release, the loop processes the rest and ends by itself.
        callback.Release();
    }

    [Fact]
    public async Task EnqueueDisconnected_ShouldRunAfterTicksReceivedBeforeIt_AndKeepTheLoopAliveOnFailure()
    {
        var ct = TestContext.Current.CancellationToken;
        var (_, pipeline, callback, buildId) = CreateStartedPipeline();
        var handledAfterTicks = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        await pipeline.EnqueueAsync(ClientId, CreateObservationTickMessage(buildId, tickSeq: 1, statementId: 0), ct);
        await pipeline.EnqueueRunEndAsync(ClientId, new RunEndMessage { LastTickSeq = 1 }, ct);
        // The disconnect handling comes after the ticks and the end notice that arrived before it (if it ran first, the last tick would be discarded as "a connection whose run is unknown").
        pipeline.EnqueueDisconnected(ClientId, () => handledAfterTicks.TrySetResult(callback.Updates.Count));
        // One failure must not end the loop (if it ended, no tick of any run would be recorded from then on).
        pipeline.EnqueueDisconnected(ClientId, () => throw new InvalidOperationException("Simulated failure."));
        await pipeline.EnqueueAsync(ClientId, CreateObservationTickMessage(buildId, tickSeq: 2, statementId: 1), ct);

        Assert.Equal(1, await handledAfterTicks.Task.WaitAsync(ct));
        await callback.WaitForUpdatesAsync(2);
        await pipeline.StopAsync(ct);
    }

    private static (ProcessRepository Repository, ObservationTickPipeline Pipeline, RecordingObservationTickCallback Callback, Guid BuildId) CreateStartedPipeline()
    {
        var repository = new ProcessRepository();
        var buildId = Guid.NewGuid();
        new ObservedProcessBuilder()
            .WithProcessId(1234)
            .WithWebSocketClientId(ClientId)
            .WithProject(CreateInstrumentationMap(buildId))
            .RegisterTo(repository);

        var pipeline = ObservationServiceFactory.CreateObservationTickPipeline(repository);
        var callback = new RecordingObservationTickCallback();
        pipeline.SetObservationTickCallback(callback);
        pipeline.Start();

        return (repository, pipeline, callback, buildId);
    }

    private static ProjectInstrumentationMap CreateInstrumentationMap(Guid buildId)
    {
        return InstrumentationMapFactory.Map(
            buildId: buildId,
            projectName: "TestProject",
            files: [InstrumentationMapFactory.File("Test.cs", [InstrumentationMapFactory.Method("TestMethod")])],
            statements: [.. Enumerable.Range(0, 8).Select(_ => InstrumentationMapFactory.Statement())]);
    }

    private static ObservationTickMessage CreateObservationTickMessage(Guid buildId, ulong tickSeq, int statementId)
    {
        var message = new ObservationTickMessage
        {
            TickSeq = tickSeq,
            TimestampUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
        var snapshot = new ProjectExecutionActivitySnapshot
        {
            BuildIdGuid = buildId
        };
        snapshot.ExecutedBits.Add(1 << statementId);
        message.ExecutionActivitySnapshots.Add(snapshot);
        return message;
    }

    private sealed class RecordingObservationTickCallback : IObservationTickCallback
    {
        private readonly object _gate = new();
        private readonly List<RecordedObservationTickUpdate> _updates = new();
        private TaskCompletionSource _updateArrived = NewTaskCompletionSource();

        public IReadOnlyList<RecordedObservationTickUpdate> Updates
        {
            get
            {
                lock (_gate)
                {
                    return [.. _updates];
                }
            }
        }

        public void OnObservationTick(ObservationTickUpdate observationTickUpdate)
        {
            var projectActivities = observationTickUpdate.EnumerateProjectActivities()
                .Select(projectActivity => new RecordedProjectActivity(
                    projectActivity.BuildId,
                    [.. projectActivity.EnumerateStatements(fileIndex: 0).Select(statement => statement.StatementId)]))
                .ToArray();
            var traceHits = observationTickUpdate.Events.OfType<TraceHitEntry>().ToArray();
            var update = new RecordedObservationTickUpdate(
                observationTickUpdate.ProcessId,
                observationTickUpdate.TickSeq,
                projectActivities,
                traceHits);

            lock (_gate)
            {
                _updates.Add(update);
                _updateArrived.TrySetResult();
            }
        }

        public async Task<RecordedObservationTickUpdate> WaitForSingleUpdateAsync()
        {
            await WaitForUpdatesAsync(1);
            return Assert.Single(Updates);
        }

        public async Task WaitForUpdatesAsync(int count)
        {
            using var cts = new CancellationTokenSource(UnitTimeouts.Hang);
            while (true)
            {
                Task waitTask;
                lock (_gate)
                {
                    if (_updates.Count >= count)
                    {
                        return;
                    }

                    waitTask = _updateArrived.Task;
                }

                await waitTask.WaitAsync(cts.Token);

                lock (_gate)
                {
                    if (_updates.Count < count && _updateArrived.Task.IsCompleted)
                    {
                        _updateArrived = NewTaskCompletionSource();
                    }
                }
            }
        }

        private static TaskCompletionSource NewTaskCompletionSource()
        {
            return new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /// <summary>A callback that synchronously blocks the consumer loop at the first tick until Release, to fill the channel deterministically.</summary>
    private sealed class BlockingObservationTickCallback : IObservationTickCallback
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

    private sealed record RecordedObservationTickUpdate(
        int? ProcessId,
        ulong TickSeq,
        IReadOnlyList<RecordedProjectActivity> ProjectActivities,
        IReadOnlyList<TraceHitEntry> TraceHits);

    private sealed record RecordedProjectActivity(
        Guid BuildId,
        IReadOnlyList<int> StatementIds);
}
