using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Application.ObservationConfiguration;
using RealtimeDebugger.Observation.Application.Inspect;
using RealtimeDebugger.Observation.Application.Problems;
using RealtimeDebugger.Observation.Application.Registration;
using RealtimeDebugger.Observation.Application.Screenshots;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Infrastructure;
using RealtimeDebugger.Observation.Infrastructure.Screenshots;
using RealtimeDebugger.Observation.Infrastructure.Session;
using RealtimeDebugger.Observation.Application.ObservationTick;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Infrastructure.Messaging;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Protocol.Transport;

namespace RealtimeDebugger.Tests.Fixtures.Observation;

/// <summary>Assembles the Observation-side application services with default dependencies for unit tests.</summary>
internal static class ObservationServiceFactory
{
    /// <summary>The physical IO of `Screenshot` (real files). The read side of Recording requires it even in tests without capture.</summary>
    public static IScreenshotStore CreateScreenshotStore() => new FileScreenshotStore();

    /// <summary>A worker that does not capture (no port for how to capture is registered). Tests of Freeze use it only to satisfy the dependency.</summary>
    public static ScreenshotCaptureWorker CreateScreenshotCaptureWorker()
        => new(
            NullLogger<ScreenshotCaptureWorker>.Instance,
            new DebuggerHostOptions(),
            new ProcessRepository(),
            new ObservationConfigurationRegistry(),
            CreateScreenshotStore(),
            TimeProvider.System);

    public static ScreenshotFreezeCopier CreateScreenshotFreezeCopier() => new(CreateScreenshotStore());

    /// <summary>
    /// A router without sessions. SendToAsync gives peer absent = false, so the contract for an absent peer
    /// can be checked without a sending transport.
    /// </summary>
    public static WebSocketMessageRouter CreateSessionlessRouter()
        => new(NullLogger<WebSocketMessageRouter>.Instance, new ProtobufEnvelopeCodec());

    /// <summary>A fake configuration sender that always accepts the send (returns true). Returns no response.</summary>
    public static IObservationConfigurationMessageSender CreateAcceptingObservationConfigurationSender()
        => new AcceptingObservationConfigurationMessageSender();

    private sealed class AcceptingObservationConfigurationMessageSender : IObservationConfigurationMessageSender
    {
        public Task<bool> SendAsync(
            Guid clientId,
            RealtimeDebugger.Protocol.Messages.IProtocolMessage message,
            CancellationToken cancellationToken = default)
            => Task.FromResult(true);
    }

    /// <summary>A fake Inspect sender that always accepts the send (returns true). Returns no response.</summary>
    public static IInspectMessageSender CreateAcceptingInspectSender()
        => new DelegatingInspectMessageSender(static (_, _, _) => Task.FromResult(true));

    /// <summary>A fake Inspect sender whose send result is controlled by a delegate (for reproducing peer absent = false).</summary>
    public static IInspectMessageSender CreateInspectSender(
        Func<Guid, RealtimeDebugger.Protocol.Messages.IProtocolMessage, CancellationToken, Task<bool>> send)
        => new DelegatingInspectMessageSender(send);

    private sealed class DelegatingInspectMessageSender(
        Func<Guid, RealtimeDebugger.Protocol.Messages.IProtocolMessage, CancellationToken, Task<bool>> send)
        : IInspectMessageSender
    {
        public Task<bool> SendAsync(
            Guid clientId,
            RealtimeDebugger.Protocol.Messages.IProtocolMessage message,
            CancellationToken cancellationToken = default)
            => send(clientId, message, cancellationToken);
    }

    /// <summary>The entry point for registration.</summary>
    public static ProcessRegistrationService CreateProcessRegistrationService(
        ProcessRepository repository,
        BuildSnapshotStore buildSnapshotStore,
        DebuggerHostOptions options,
        NoticeStore? notices = null,
        TimeProvider? timeProvider = null,
        ILogger<ProcessRegistrationService>? logger = null)
    {
        notices ??= CreateNoticeStore();
        return new(
            logger ?? NullLogger<ProcessRegistrationService>.Instance,
            repository,
            buildSnapshotStore,
            options,
            notices,
            CreateUnrecordedObservationReporter(notices),
            timeProvider ?? TimeProvider.System);
    }

    /// <summary>The storage location of Notices (default retention count, real time). Tests that verify issuing create their own and pass it to the service.</summary>
    public static NoticeStore CreateNoticeStore(DebuggerHostOptions? options = null, TimeProvider? timeProvider = null)
        => new(NullLogger<NoticeStore>.Instance, options ?? new DebuggerHostOptions(), timeProvider ?? TimeProvider.System);

    public static ObservationConfigurationService CreateObservationConfigurationService(
        ProcessRepository repository,
        out ObservationConfigurationRegistry registry,
        IObservationConfigurationMessageSender? messageSender = null,
        NoticeStore? notices = null)
    {
        registry = new ObservationConfigurationRegistry();
        return new ObservationConfigurationService(
            NullLogger<ObservationConfigurationService>.Instance,
            repository,
            messageSender ?? CreateAcceptingObservationConfigurationSender(),
            registry,
            notices ?? CreateNoticeStore());
    }

    public static InspectRequestService CreateInspectRequestService(
        ProcessRepository repository,
        Func<string> createRequestId,
        IInspectMessageSender? messageSender = null)
        => new(
            NullLogger<InspectRequestService>.Instance,
            repository,
            messageSender ?? CreateAcceptingInspectSender(),
            createRequestId);

    /// <summary>The queue of ticks. Tests that verify the marks of failure pass their own storage location of Notices and their own logger.</summary>
    public static ObservationTickPipeline CreateObservationTickPipeline(
        ProcessRepository repository,
        NoticeStore? notices = null,
        ILogger<ObservationTickPipeline>? logger = null)
    {
        var store = notices ?? CreateNoticeStore();
        return new(
            logger ?? NullLogger<ObservationTickPipeline>.Instance,
            CreateObservationTickProcessor(repository, store),
            repository,
            CreateUnrecordedObservationReporter(store, repository),
            store);
    }

    /// <summary>The processing of ticks. Tests that verify the Notice for observations that could not be put into the record of the run pass their own storage location of Notices (run-info is not written: no session is started).</summary>
    public static ObservationTickProcessor CreateObservationTickProcessor(
        ProcessRepository repository,
        NoticeStore? notices = null,
        DebuggerHostOptions? options = null,
        ObservationConfigurationRegistry? acceptedObservationConfiguration = null)
    {
        var store = notices ?? CreateNoticeStore();
        return new(
            NullLogger<ObservationTickProcessor>.Instance,
            repository,
            CreateUnrecordedObservationReporter(store),
            store,
            acceptedObservationConfiguration ?? new ObservationConfigurationRegistry(),
            options ?? new DebuggerHostOptions());
    }

    public static UnrecordedObservationReporter CreateUnrecordedObservationReporter(NoticeStore? notices = null, ProcessRepository? repository = null)
        => new(
            NullLogger<UnrecordedObservationReporter>.Instance,
            notices ?? CreateNoticeStore(),
            new SessionRunManifestWriter(
                NullLogger<SessionRunManifestWriter>.Instance,
                new DebuggerHostOptions(),
                new AtomicSessionFileWriter(),
                TimeProvider.System),
            repository ?? new ProcessRepository());
}
