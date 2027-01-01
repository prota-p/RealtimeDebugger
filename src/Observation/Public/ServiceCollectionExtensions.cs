using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Application;
using RealtimeDebugger.Observation.Application.Inspect;
using RealtimeDebugger.Observation.Application.Problems;
using RealtimeDebugger.Observation.Application.ObservationTick;
using RealtimeDebugger.Observation.Application.Registration;
using RealtimeDebugger.Observation.Application.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Application.Recording;
using RealtimeDebugger.Observation.Application.Screenshots;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Infrastructure;
using RealtimeDebugger.Observation.Infrastructure.Messaging;
using RealtimeDebugger.Observation.Infrastructure.ObservationConfiguration;
using RealtimeDebugger.Observation.Infrastructure.Recording;
using RealtimeDebugger.Observation.Infrastructure.Screenshots;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Observation.Infrastructure.Session;
using RealtimeDebugger.Protocol.Transport;

namespace RealtimeDebugger.Observation.Public;

/// <summary>Adds the service registrations of the RealtimeDebugger API.</summary>
/// <remarks>
/// Process tracking and event delivery are shared across all connections, so they are registered as singletons; NullLogger is supplied only when logging is not registered.
/// </remarks>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddRealtimeDebugger(
        this IServiceCollection services,
        Action<DebuggerHostOptions>? configure = null)
    {
        var options = new DebuggerHostOptions();
        // A delegate that builds options (not raising an event). A failure propagates as a failure to build DI.
        configure?.Invoke(options);

        return services.AddRealtimeDebugger(options);
    }

    /// <summary>Registers already built options as is. Avoids copying per property, which structurally prevents an added option from failing to propagate.</summary>
    public static IServiceCollection AddRealtimeDebugger(
        this IServiceCollection services,
        DebuggerHostOptions options)
    {
        if (options == null)
            throw new ArgumentNullException(nameof(options));

        services.AddSingleton(options);

        services.TryAddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.TryAddSingleton(typeof(ILogger<>), typeof(Logger<>));

        services.AddSingleton<ProcessRepository>();
        services.AddSingleton<NoticeStore>();
        services.AddSingleton<ObservationConfigurationRegistry>();
        services.AddSingleton<ProcessRegistrationService>();
        services.AddSingleton<ObservationConfigurationService>();
        services.AddSingleton<ObservationConfigurationPersistence>();
        services.AddSingleton<SessionRunManifestWriter>();
        services.AddSingleton<ExecutionActivitySessionWriter>();
        services.AddSingleton<TraceLogSessionWriter>();
        services.AddSingleton<ISessionFileWriter, AtomicSessionFileWriter>();
        services.AddSingleton<IScreenshotStore, FileScreenshotStore>();

        // The host (OS dependent) registers the port for how to capture. If it is not registered, there is just no capture and Observation still works,
        // so this uses GetService to "use it if present" instead of the default constructor resolution
        services.AddSingleton(sp => new ScreenshotCaptureWorker(
            sp.GetRequiredService<ILogger<ScreenshotCaptureWorker>>(),
            sp.GetRequiredService<DebuggerHostOptions>(),
            sp.GetRequiredService<ProcessRepository>(),
            sp.GetRequiredService<ObservationConfigurationRegistry>(),
            sp.GetRequiredService<IScreenshotStore>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetService<IScreenshotCapturer>(),
            sp.GetRequiredService<ISessionOutputGapReporter>()));
        services.AddSingleton(sp => new TopLevelWindowQuery(sp.GetService<IScreenshotCapturer>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ScreenshotQueryService>();
        services.AddSingleton<ScreenshotFreezeCopier>();
        services.AddSingleton<IBuildSnapshotFileStore, PhysicalBuildSnapshotFileStore>();
        services.AddSingleton<BuildSnapshotStore>();
        services.AddSingleton<FlightRecorderFreezeService>();
        services.AddSingleton<FlightRecorderQueryService>();
        services.AddSingleton<RecordingReadService>();
        services.AddSingleton<IRecordingStore, FileSystemRecordingStore>();
        services.AddSingleton<InspectRequestService>();
        services.AddSingleton<UnrecordedObservationReporter>();
        services.AddSingleton<ISessionOutputGapReporter>(sp => sp.GetRequiredService<UnrecordedObservationReporter>());
        services.AddSingleton<ObservationTickProcessor>();
        services.AddSingleton<ObservationTickPipeline>();
        services.AddSingleton<IEnvelopeCodec, ProtobufEnvelopeCodec>();
        services.AddSingleton<WebSocketMessageRouter>();
        services.AddSingleton<IObservationConfigurationMessageSender, WebSocketObservationConfigurationMessageSender>();
        services.AddSingleton<IInspectMessageSender, WebSocketInspectMessageSender>();
        services.AddSingleton<IObservationConfigurationFileStore, PhysicalObservationConfigurationFileStore>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<AccessTokenStore>();
        services.AddSingleton<KestrelWebSocketServer>();
        services.AddSingleton<DebuggerRuntimeOrchestrator>();
        services.AddSingleton<DebuggerHost>(sp =>
        {
            var runtimeOrchestrator = sp.GetRequiredService<DebuggerRuntimeOrchestrator>();
            var buildSnapshotStore = sp.GetRequiredService<BuildSnapshotStore>();
            var logger = sp.GetRequiredService<ILogger<DebuggerHost>>();
            return new DebuggerHost(runtimeOrchestrator, buildSnapshotStore, logger);
        });

        return services;
    }
}
