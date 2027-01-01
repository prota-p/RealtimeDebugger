using RealtimeDebugger.Instrumentation.Infrastructure.Logger;
using RealtimeDebugger.Instrumentation.Application;
using RealtimeDebugger.Instrumentation.Application.Control;
using RealtimeDebugger.Instrumentation.Application.Inspect;
using RealtimeDebugger.Instrumentation.Application.ObservationTick;
using RealtimeDebugger.Instrumentation.Application.Registration;
using RealtimeDebugger.Instrumentation.Config;
using RealtimeDebugger.Instrumentation.Domain.Models.ExecutionNodes;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints;
using RealtimeDebugger.Instrumentation.Domain.Services;
using RealtimeDebugger.Instrumentation.Infrastructure.Execution;
using RealtimeDebugger.Instrumentation.Infrastructure.Expressions;
using RealtimeDebugger.Instrumentation.Infrastructure.Messaging;
using RealtimeDebugger.Protocol.Transport;

namespace RealtimeDebugger.Tests.Fixtures.Instrumentation;

/// <summary>
/// Assembles the debuggee-side object graph (queue / buffer / emitter / channel / dispatch loop /
/// handler / orchestrator) with default dependencies for unit tests.
/// </summary>
internal static class DebuggeeRuntimeGraphFactory
{
    /// <summary>A channel that never establishes a connection. Used to verify the handler / orchestrator without a sending transport.</summary>
    public static WebSocketObservationChannel CreateUnconnectedChannel()
        => new(
            // A dummy URL that points to no real port, because it never connects (real ports are managed in one place, TestPorts in tests/Harness).
            new ObservationChannelOptions { ServerUrl = "ws://localhost:0/ws" },
            new ProtobufEnvelopeCodec(),
            InstrumentationLog.Disabled,
            TimeProvider.System);

    public static TraceValueExpressionCompiler CreateExpressionCompiler()
        => new(new ClrTypeNameResolver());

    public static TraceValueInspectionService CreateInspectionService()
        => new(new ClrTypeNameResolver());

    /// <summary>A deterministic RunIdentityProvider that does not touch the environment (env / entry assembly / process).</summary>
    public static RunIdentityProvider CreateRunIdentityProvider()
        => new(
            new ManualTimeProvider(),
            environmentVariableReader: static _ => null,
            entryAssemblyNameReader: static () => "TestEntryAssembly",
            currentProcessReader: static () => (Id: 4242, Name: "TestProcess"));

    public static ProjectRuntimeRegistrationService CreateRegistrationService(
        OutboundMessageQueue queue,
        ProjectRuntimeRepository projectRepository)
        => new(
            queue,
            projectRepository,
            CreateRunIdentityProvider(),
            InstrumentationLog.Disabled);

    public static DebuggeeControlMessageHandler CreateControlMessageHandler(
        ProjectRuntimeRepository projectRepository,
        TraceValueExpressionCompiler expressionCompiler,
        WaitPointGateController? waitPointGateController = null)
        => new(
            InstrumentationLog.Disabled,
            projectRepository,
            expressionCompiler,
            CreateInspectionService(),
            CreateUnconnectedChannel(),
            waitPointGateController ?? CreateGateController(new TraceEventBuffer()),
            () => 0);

    /// <summary>Assembles the gate. To make it put trace events into the same buffer as the emitter, pass the same buffer and list.</summary>
    public static WaitPointGateController CreateGateController(TraceEventBuffer traceEventBuffer, StoppedThreadRegistry? stoppedThreads = null)
        => new(traceEventBuffer, stoppedThreads ?? new StoppedThreadRegistry(), new WaitPointInspectEndpointRegistry());

    /// <summary>Assembles the service that accepts and evaluates Inspect, for unit tests. Replacing the sender / options / dispatcher allows verifying the observation of responses, admission, and dispatch while held.</summary>
    public static InspectEvaluationService CreateInspectEvaluationService(
        ProjectRuntimeRepository projectRepository,
        TraceValueInspectionService inspectionService,
        TraceValueExpressionCompiler expressionCompiler,
        IObservationMessageSender? responseSender = null,
        InspectEvaluationOptions? options = null,
        RealtimeDebugger.Instrumentation.Application.CaptureContext.ICaptureContextDispatcher? captureContextDispatcher = null)
    {
        var effectiveOptions = options ?? new InspectEvaluationOptions();
        return new(
            InstrumentationLog.Disabled,
            projectRepository,
            new InspectRequestEvaluator(
                InstrumentationLog.Disabled,
                expressionCompiler,
                inspectionService,
                captureContextDispatcher ?? new SynchronizationContextCaptureContextDispatcher(TimeProvider.System),
                effectiveOptions),
            responseSender ?? CreateUnconnectedChannel(),
            effectiveOptions);
    }

    /// <summary>Assembles only the dispatch loop, with an unconnected channel (for tests that verify the policy of the loop itself, such as housekeeping).</summary>
    public static ObservationDispatchLoop CreateDispatchLoop(
        ProjectRuntimeRepository projectRepository,
        ObservationDispatchOptions options,
        TimeProvider? timeProvider = null)
    {
        var effectiveTimeProvider = timeProvider ?? TimeProvider.System;
        var queue = new OutboundMessageQueue();
        var emitter = new RuntimeObservationEmitter(
            projectRepository,
            new TraceEventBuffer(),
            new StoppedThreadRegistry(),
            queue,
            effectiveTimeProvider,
            InstrumentationLog.Disabled);

        return new ObservationDispatchLoop(
            queue,
            emitter,
            CreateUnconnectedChannel(),
            projectRepository,
            CreateRegistrationService(queue, projectRepository),
            options,
            effectiveTimeProvider,
            InstrumentationLog.Disabled);
    }

    /// <param name="stoppedThreads">The held list shared by the gate and the emitter. When passing <paramref name="waitPointGateController"/>, pass the one given to that gate.</param>
    public static DebuggeeRuntimeOrchestrator CreateOrchestrator(
        ProjectRuntimeRepository projectRepository,
        TraceEventBuffer traceEventBuffer,
        WaitPointGateController? waitPointGateController = null,
        StoppedThreadRegistry? stoppedThreads = null)
    {
        var queue = new OutboundMessageQueue();
        var effectiveStoppedThreads = stoppedThreads ?? new StoppedThreadRegistry();
        var emitter = new RuntimeObservationEmitter(
            projectRepository,
            traceEventBuffer,
            effectiveStoppedThreads,
            queue,
            TimeProvider.System,
            InstrumentationLog.Disabled);
        var channel = CreateUnconnectedChannel();
        var registrationService = CreateRegistrationService(queue, projectRepository);
        var dispatchLoop = new ObservationDispatchLoop(
            queue,
            emitter,
            channel,
            projectRepository,
            registrationService,
            new ObservationDispatchOptions { ExecutionActivityFlushIntervalMs = 100 },
            TimeProvider.System,
            InstrumentationLog.Disabled);
        var gateController = waitPointGateController ?? CreateGateController(traceEventBuffer, effectiveStoppedThreads);
        var controlMessageHandler = new DebuggeeControlMessageHandler(
            InstrumentationLog.Disabled,
            projectRepository,
            CreateExpressionCompiler(),
            CreateInspectionService(),
            channel,
            gateController,
            () => emitter.LastIssuedTickSeq);
        var inspectEvaluationOptions = new InspectEvaluationOptions();
        var inspectEvaluationService = new InspectEvaluationService(
            InstrumentationLog.Disabled,
            projectRepository,
            new InspectRequestEvaluator(
                InstrumentationLog.Disabled,
                CreateExpressionCompiler(),
                new TraceValueInspectionService(new ClrTypeNameResolver()),
                new SynchronizationContextCaptureContextDispatcher(TimeProvider.System),
                inspectEvaluationOptions),
            channel,
            inspectEvaluationOptions);

        return new DebuggeeRuntimeOrchestrator(
            InstrumentationLog.Disabled,
            channel,
            dispatchLoop,
            projectRepository,
            traceEventBuffer,
            registrationService,
            controlMessageHandler,
            gateController,
            inspectEvaluationService,
            new TraceValueInspectionService(new ClrTypeNameResolver()),
            new SynchronizationContextCaptureContextAccessor());
    }
}
