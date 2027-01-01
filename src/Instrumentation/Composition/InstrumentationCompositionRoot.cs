using RealtimeDebugger.Instrumentation.Infrastructure.Logger;
using RealtimeDebugger.Instrumentation.Infrastructure.Messaging;
using RealtimeDebugger.Instrumentation.Application;
using RealtimeDebugger.Instrumentation.Application.Control;
using RealtimeDebugger.Instrumentation.Application.Inspect;
using RealtimeDebugger.Instrumentation.Application.ObservationTick;
using RealtimeDebugger.Instrumentation.Application.Registration;
using RealtimeDebugger.Instrumentation.Config;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Services;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Infrastructure.Execution;
using RealtimeDebugger.Instrumentation.Infrastructure.Expressions;
using System;
using RealtimeDebugger.Protocol.Transport;
using RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints;

namespace RealtimeDebugger.Instrumentation.Composition;

/// <summary>Assembles the parts of Instrumentation.</summary>
/// <remarks>
/// There is one of each part, created in dependency order. Assembled by hand so as not to bring a DI container into the user's app.
/// </remarks>
internal static class InstrumentationCompositionRoot
{
    public static DebuggeeRuntimeGraph Build()
    {
        var timeProvider = TimeProvider.System;
        // There is a log destination only when an environment variable points to one (used by RTD developers). Otherwise nothing is written
        var logSink = InstrumentationLogSinkFactory.FromEnvironment(timeProvider);
        InstrumentationLog LogFor<T>() => logSink == null ? InstrumentationLog.Disabled : new InstrumentationLog(typeof(T).FullName!, logSink);

        // The truth for the defaults is the property initializers of the Config classes. They are not specified again here (only the connection target can be overridden by an environment variable).
        var channelOptions = ObservationChannelOptions.FromEnvironment();
        var dispatchOptions = new ObservationDispatchOptions();
        var inspectOptions = new InspectEvaluationOptions();

        var projectRepository = new ProjectRuntimeRepository();
        var queue = new OutboundMessageQueue();
        var traceEventBuffer = new TraceEventBuffer();
        var stoppedThreads = new StoppedThreadRegistry();
        var typeNameResolver = new ClrTypeNameResolver();
        var expressionCompiler = new TraceValueExpressionCompiler(typeNameResolver);
        var inspectionService = new TraceValueInspectionService(typeNameResolver);

        var channel = new WebSocketObservationChannel(
            channelOptions, new ProtobufEnvelopeCodec(), LogFor<WebSocketObservationChannel>(), timeProvider);

        var registrationService = new ProjectRuntimeRegistrationService(
            queue, projectRepository, new RunIdentityProvider(timeProvider), LogFor<ProjectRuntimeRegistrationService>());
        var emitter = new RuntimeObservationEmitter(
            projectRepository, traceEventBuffer, stoppedThreads, queue, timeProvider, LogFor<RuntimeObservationEmitter>());
        var dispatchLoop = new ObservationDispatchLoop(
            queue, emitter, channel, projectRepository, registrationService, dispatchOptions, timeProvider, LogFor<ObservationDispatchLoop>());

        // Latest Inspect while waiting: goes to the Wait-only endpoint if the originating thread is waiting at a gate, and normally to the SynchronizationContext
        var inspectEndpointRegistry = new WaitPointInspectEndpointRegistry();
        var captureContextDispatcher = new WaitPointAwareCaptureContextDispatcher(
            inspectEndpointRegistry, new SynchronizationContextCaptureContextDispatcher(timeProvider), timeProvider);
        var gateController = new WaitPointGateController(traceEventBuffer, stoppedThreads, inspectEndpointRegistry);

        var controlMessageHandler = new DebuggeeControlMessageHandler(
            LogFor<DebuggeeControlMessageHandler>(), projectRepository, expressionCompiler, inspectionService, channel, gateController, () => emitter.LastIssuedTickSeq);
        var inspectEvaluationService = new InspectEvaluationService(
            LogFor<InspectEvaluationService>(),
            projectRepository,
            new InspectRequestEvaluator(
                LogFor<InspectRequestEvaluator>(), expressionCompiler, inspectionService, captureContextDispatcher, inspectOptions),
            channel,
            inspectOptions);

        var orchestrator = new DebuggeeRuntimeOrchestrator(
            LogFor<DebuggeeRuntimeOrchestrator>(),
            channel,
            dispatchLoop,
            projectRepository,
            traceEventBuffer,
            registrationService,
            controlMessageHandler,
            gateController,
            inspectEvaluationService,
            inspectionService,
            new SynchronizationContextCaptureContextAccessor());

        return new DebuggeeRuntimeGraph(orchestrator, dispatchLoop, channel, gateController);
    }
}
