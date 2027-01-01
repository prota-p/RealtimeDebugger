using RealtimeDebugger.Instrumentation.Infrastructure.Logger;
using RealtimeDebugger.Instrumentation.Application.CaptureContext;
using RealtimeDebugger.Instrumentation.Application.Control;
using RealtimeDebugger.Instrumentation.Application.Inspect;
using RealtimeDebugger.Instrumentation.Application.Registration;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Services;
using RealtimeDebugger.Instrumentation.Infrastructure;
using RealtimeDebugger.Instrumentation.Infrastructure.Execution;
using RealtimeDebugger.Instrumentation.Infrastructure.Messaging;
using RealtimeDebugger.Instrumentation.Public;
using RealtimeDebugger.Instrumentation.Public.Instrumentation;
using RealtimeDebugger.Protocol.Messages;
using System;
using System.Runtime.CompilerServices;
using ExecutionNode = RealtimeDebugger.Instrumentation.Domain.Models.ExecutionNodes.ExecutionNode;

namespace RealtimeDebugger.Instrumentation.Application;

/// <summary>Core of Instrumentation, and the only thing <see cref="InstrumentationFacade"/> goes through. Starts and wires the services and dispatches to each specialized service.</summary>
/// <remarks>
/// Marking during execution is done synchronously and lightly, and sending outside is delegated to the Observation Channel, to limit the impact on the execution path.
/// </remarks>
internal sealed class DebuggeeRuntimeOrchestrator(
    InstrumentationLog logger,
    WebSocketObservationChannel observationChannel,
    ObservationDispatchLoop observationDispatchLoop,
    ProjectRuntimeRepository projectRuntimeRepository,
    TraceEventBuffer traceEventBuffer,
    ProjectRuntimeRegistrationService registrationService,
    DebuggeeControlMessageHandler controlMessageHandler,
    WaitPointGateController waitPointGateController,
    InspectEvaluationService inspectEvaluationService,
    TraceValueInspectionService traceValueInspectionService,
    ICaptureContextAccessor captureContextAccessor)
{
    private readonly InstrumentationLog _log = logger;
    private readonly WebSocketObservationChannel _observationChannel = observationChannel;
    private readonly ObservationDispatchLoop _observationDispatchLoop = observationDispatchLoop;
    private readonly ProjectRuntimeRepository _projectRuntimeRepository = projectRuntimeRepository;
    private readonly TraceEventBuffer _traceEventBuffer = traceEventBuffer;
    private readonly ProjectRuntimeRegistrationService _registrationService = registrationService;
    private readonly DebuggeeControlMessageHandler _controlMessageHandler = controlMessageHandler;
    private readonly WaitPointGateController _waitPointGateController = waitPointGateController;
    private readonly InspectEvaluationService _inspectEvaluationService = inspectEvaluationService;
    private readonly TraceValueInspectionService _traceValueInspectionService = traceValueInspectionService;
    private readonly ICaptureContextAccessor _captureContextAccessor = captureContextAccessor;
    // Protects: _isInitialized, the first Initialize (handler wiring, dispatch loop start), and the serialization of project registration.
    // Does not protect: the internal state of each service after registration (each synchronizes itself).
    private readonly object _initializationGate = new object();
    private bool _isInitialized;

    // No logging, because this is the hot path (called on every execution of every instrumented statement).
    // Observing execution facts is the responsibility of the stream (ObservationTick / TraceHit), not of logs.
    // Instrumented code reentered from observation processing (capture / Inspect) leaves no Execution Activity,
    // and no WaitPoint is applied either (prevents Inspect itself from being held at a WaitPoint inside an instrumented getter)
    public StatementObservationDecision RecordStatementObservation(int statementId, ProjectRuntimeInstanceBase projectRuntimeInstance)
    {
        if (ObservationSuppression.IsSuppressed)
        {
            return default;
        }

        var runtimeState = projectRuntimeInstance.RuntimeState;
        return new StatementObservationDecision(
            runtimeState.RecordStatementExecution(statementId),
            runtimeState.GetWaitPointMilliseconds(statementId));
    }

    // This is the hot path, but only statements with a WaitPoint configured reach it (the facade prunes the rest by checking the decision for 0).
    // Waits on the current set of gates, without using the decision from the time of Emit (never starts a wait on a cleared configuration; see WaitPointGateController for details)
    public void ApplyWaitPoint(int statementId, ProjectRuntimeInstanceBase projectRuntimeInstance)
        => _waitPointGateController.Wait(projectRuntimeInstance.RuntimeState, statementId);

    public void RecordTraceValues(int statementId, ProjectRuntimeInstanceBase projectRuntimeInstance, object?[] variables)
    {
        if (ObservationSuppression.IsSuppressed)
        {
            return;
        }

        // Cover the whole capture with a suppression scope, so that reentrancy from instrumented ToString / getters
        // called by the capture (summary formatting, Watch Expression evaluation) does not pollute TraceHit / Latest Trace Value Snapshot
        using var suppression = ObservationSuppression.Enter();

        var projectState = projectRuntimeInstance.RuntimeState;
        var captureContext = _captureContextAccessor.CaptureCurrent();
        var traceHit = projectState.CaptureTraceValues(statementId, variables, captureContext, _traceValueInspectionService);
        if (traceHit == null)
        {
            return;
        }

        _traceEventBuffer.Append(TraceEventRecord.Hit(traceHit.Value.WithExecutionNode(projectState.ResolveHitNode(statementId, ExecutionNodeContext.Current))));
    }

    /// <summary>Creates an Execution Node, makes it the current node of this thread, and returns the node before entering. null when none was created. The parent is the node of the current iteration of the node before entering (that node itself if outside any loop).</summary>
    /// <remarks>Only the entries of methods with a Tracepoint or WaitPoint reach here (the facade prunes the rest by the mark). For why it never throws and why the swap comes last, see inspect-and-waitpoint.md「Execution Node の実行時の構造」.</remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public ExecutionNode? EnterExecutionNode(int entryStatementId, ProjectRuntimeInstanceBase projectRuntimeInstance)
        => EnterExecutionNode(entryStatementId, projectRuntimeInstance, ofIterator: false);

    private static ExecutionNode? EnterExecutionNode(int entryStatementId, ProjectRuntimeInstanceBase projectRuntimeInstance, bool ofIterator)
    {
        if (ObservationSuppression.IsSuppressed)
        {
            return null;
        }

        try
        {
            var previous = ExecutionNodeContext.CurrentOrRoot;
            ExecutionNodeContext.Current = new ExecutionNode(previous.ParentForChild(ofIterator), projectRuntimeInstance.RuntimeState, entryStatementId, Environment.CurrentManagedThreadId);
            return previous;
        }
        catch
        {
            projectRuntimeInstance.TryGetRuntimeState()?.RecordInternalLoss();
            return null;
        }
    }

    /// <summary>Creates the node of a state machine and remembers it in a field of the state machine (on later resumptions the facade swaps in the node from the field).</summary>
    public ExecutionNode? EnterExecutionNodeOfStateMachine(ref ExecutionNode? ownNode, int entryStatementId, ProjectRuntimeInstanceBase projectRuntimeInstance)
        => EnterExecutionNodeOfStateMachine(ref ownNode, entryStatementId, projectRuntimeInstance, ofIterator: false);

    /// <summary>Creates the node of an iterator (including async iterators) and remembers it in a field of the state machine. When created inside the head statement of a loop, its parent is the outside of that loop.</summary>
    public ExecutionNode? EnterExecutionNodeOfIterator(ref ExecutionNode? ownNode, int entryStatementId, ProjectRuntimeInstanceBase projectRuntimeInstance)
        => EnterExecutionNodeOfStateMachine(ref ownNode, entryStatementId, projectRuntimeInstance, ofIterator: true);

    private static ExecutionNode? EnterExecutionNodeOfStateMachine(ref ExecutionNode? ownNode, int entryStatementId, ProjectRuntimeInstanceBase projectRuntimeInstance, bool ofIterator)
    {
        var token = EnterExecutionNode(entryStatementId, projectRuntimeInstance, ofIterator);
        if (token != null)
        {
            ownNode = ExecutionNodeContext.Current;
        }

        return token;
    }

    public void RegisterProjectRuntimeInstance(ProjectRuntimeInstanceBase projectRuntimeInstance)
    {
        lock (_initializationGate)
        {
            if (!_isInitialized)
            {
                Initialize();
            }

            var projectState = projectRuntimeInstance.TryGetRuntimeState() ?? CreateRuntimeState(projectRuntimeInstance);
            projectState = _projectRuntimeRepository.Register(projectState);
            projectRuntimeInstance.BindRuntimeState(projectState);

            // Do not enqueue if not connected (when the connection is established, the dispatch loop announces the whole repository again).
            // The order is repository registration → IsConnected check, so even a race with the connection being established falls to "announced by both (duplicate, harmless)" and nothing is missed
            if (_observationChannel.IsConnected)
            {
                _registrationService.EnqueueProjectRegistration(projectState);
            }

            _log.Information($"ProjectRuntimeInstance added: {projectRuntimeInstance.GetType().Name}");
        }
    }

    private static ProjectRuntimeState CreateRuntimeState(ProjectRuntimeInstanceBase projectRuntimeInstance)
    {
        var embeddedBuild = InstrumentationMapResourceLoader.ReadEmbeddedBuild(projectRuntimeInstance.RuntimeAssembly);
        return new ProjectRuntimeState(
            InstrumentationMapResourceLoader.ExpandMap(embeddedBuild),
            embeddedBuild,
            projectRuntimeInstance.GetStaticType);
    }

    private void Initialize()
    {
        _log.Information("Initializing Debuggee runtime...");

        // These handlers complete synchronously (applying is immediate, Inspect evaluation is fire-and-forget) and do not wait, so ct is not used.
        _observationChannel.RegisterAsyncHandler<ObservationConfigurationMessage>((message, _) => _controlMessageHandler.HandleAsync(message));
        _observationChannel.RegisterAsyncHandler<InspectRequestMessage>((message, _) => _inspectEvaluationService.HandleAsync(message));
        _observationChannel.Disconnected += OnObservationChannelDisconnected;

        // Registration messages are not enqueued here. The dispatch loop announces them when a connection is established (both the first and reconnects) (run id contract)
        _observationDispatchLoop.Start();
        _isInitialized = true;
    }

    /// <summary>Fail-open on Debugger disconnect. Releases every waiter and drops the WaitPoint configuration to empty (never starts a new wait while disconnected).</summary>
    /// <remarks>
    /// The receive loop has already stopped when this fires, so it does not run concurrently with applying configuration (single-writer).
    /// The configuration comes back after reconnect, reapplied from the observation configuration registry on the debugger side. Releasing the gates alone already prevents waits
    /// (Wait looks at the current set of gates), but the Domain side is emptied too, so that the decision and the actual state see the same thing.
    /// </remarks>
    internal void OnObservationChannelDisconnected()
    {
        _waitPointGateController.ReleaseAll();
        foreach (var projectState in _projectRuntimeRepository.GetAll())
        {
            projectState.ApplyWaitPointSnapshot(Array.Empty<WaitPointRuntimeEntry>());
        }

        _log.Information("Observation channel disconnected: released all WaitPoint waiters (fail-open)");
    }
}
