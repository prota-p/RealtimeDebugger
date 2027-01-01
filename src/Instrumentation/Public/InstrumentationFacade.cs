using RealtimeDebugger.Instrumentation.Public.Instrumentation;
using RealtimeDebugger.Instrumentation.Application;
using RealtimeDebugger.Instrumentation.Composition;
using RealtimeDebugger.Instrumentation.Config;
using RealtimeDebugger.Instrumentation.Domain.Models.ExecutionNodes;
using System;
using System.Runtime.CompilerServices;
using RealtimeDebugger.Instrumentation.Infrastructure.Execution;

namespace RealtimeDebugger.Instrumentation.Public;

/// <summary>Public entry point called from instrumented code.</summary>
/// <remarks>
/// A static API to keep the code inserted on the calling side minimal; internally, the lifecycle of the tracer is lazily initialized.
/// </remarks>
public static class InstrumentationFacade
{
    // Double-checked locking for lazy initialization. volatile so that the direct read outside the gate (the start of EnsureInitialized)
    // can observe the complete state of the initialized instance.
    // Reads on the Emit hot paths cost one acquire load, which is not a problem by measurement.
    private static volatile DebuggeeRuntimeOrchestrator? _appService;
    private static volatile DebuggeeRuntimeGraph? _runtimeGraph;

    // Protects: the one-time initialization of _appService / _runtimeGraph and the ProcessExit subscription. Does not protect: the internal state of each service after initialization.
    private static readonly object _initializationGate = new object();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static StatementObservationDecision Emit(int statementId, ProjectRuntimeInstanceBase projectRuntimeInstance)
        => _appService!.RecordStatementObservation(statementId, projectRuntimeInstance);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void EmitTraceValues(int statementId, ProjectRuntimeInstanceBase projectRuntimeInstance, object?[] variables)
        => _appService!.RecordTraceValues(statementId, projectRuntimeInstance, variables);

    /// <summary>Application point of a WaitPoint. Called from generated code after the Trace Value capture and before the original statement executes.</summary>
    /// <remarks>No WaitPoint (Wait value 0 of the decision) is the normal path, so it is cut off here before reaching the release gate.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ApplyWaitPoint(int statementId, ProjectRuntimeInstanceBase projectRuntimeInstance, StatementObservationDecision decision)
    {
        if (decision.WaitMilliseconds == 0)
        {
            return;
        }

        _appService!.ApplyWaitPoint(statementId, projectRuntimeInstance);
    }

    /// <summary>Entry of the Execution Node wrapper. Called from generated code at the entry of every method. The return value is what is passed to the exit (<see cref="ExitExecutionNode"/>).</summary>
    /// <remarks>A method with neither a Tracepoint nor a WaitPoint is the normal path, so only the check of the mark is done here (the return value is null). When a node was created, returns the node before entering.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ExecutionNode? EnterExecutionNode(int entryStatementId, ProjectRuntimeInstanceBase projectRuntimeInstance)
    {
        var entries = projectRuntimeInstance.ExecutionNodeEntries;
#pragma warning disable RTD1504 // Hot path at the entry of every method. Looks up the read-only marks directly, without going through the aggregate
        if (entries == null || !entries.IsEntry(entryStatementId))
#pragma warning restore RTD1504
        {
            return null;
        }

        // This is the entry of a user's method, so never throw, even at the boundary before and after initialization
        return _appService?.EnterExecutionNode(entryStatementId, projectRuntimeInstance);
    }

    /// <summary>Entry of the wrapper of a state machine (async, iterator). Called from generated code on every resume. <paramref name="ownNode"/> is a field of the state machine (null = no node yet).</summary>
    /// <remarks>If there is a node, only swaps the current node. If not, makes the same check as the synchronous entry and remembers the created node in the field.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ExecutionNode? EnterExecutionNodeOfStateMachine(ref ExecutionNode? ownNode, int entryStatementId, ProjectRuntimeInstanceBase projectRuntimeInstance)
        => EnterStateMachine(ref ownNode, entryStatementId, projectRuntimeInstance, ofIterator: false);

    /// <summary>Entry of the wrapper of an iterator (including async iterators). The same as <see cref="EnterExecutionNodeOfStateMachine"/>; only how the parent is decided when creating a node differs.</summary>
    /// <remarks>When a node is created inside the head statement of a loop, the parent is the outside of that loop (because the head statement advances the same iterator on every iteration).</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ExecutionNode? EnterExecutionNodeOfIterator(ref ExecutionNode? ownNode, int entryStatementId, ProjectRuntimeInstanceBase projectRuntimeInstance)
        => EnterStateMachine(ref ownNode, entryStatementId, projectRuntimeInstance, ofIterator: true);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ExecutionNode? EnterStateMachine(ref ExecutionNode? ownNode, int entryStatementId, ProjectRuntimeInstanceBase projectRuntimeInstance, bool ofIterator)
    {
        var own = ownNode;
        if (own != null)
        {
            var previous = ExecutionNodeContext.CurrentOrRoot;
            ExecutionNodeContext.Current = own;
            return previous;
        }

        var entries = projectRuntimeInstance.ExecutionNodeEntries;
#pragma warning disable RTD1504 // Hot path at the entry of every method. Looks up the read-only marks directly, without going through the aggregate
        if (entries == null || !entries.IsEntry(entryStatementId))
#pragma warning restore RTD1504
        {
            return null;
        }

        return ofIterator
            ? _appService?.EnterExecutionNodeOfIterator(ref ownNode, entryStatementId, projectRuntimeInstance)
            : _appService?.EnterExecutionNodeOfStateMachine(ref ownNode, entryStatementId, projectRuntimeInstance);
    }

    /// <summary>Entry of the wrapper of a method that has loops. In addition to <see cref="EnterExecutionNode"/>, returns the created node in <paramref name="ownNode"/> (null if not created).</summary>
    /// <remarks>Generated code holds <paramref name="ownNode"/> in a local and passes it to <see cref="AdvanceLoop"/> at the loop head.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ExecutionNode? EnterExecutionNodeWithOwnNode(int entryStatementId, ProjectRuntimeInstanceBase projectRuntimeInstance, out ExecutionNode? ownNode)
    {
        var token = EnterExecutionNode(entryStatementId, projectRuntimeInstance);
        ownNode = token != null ? ExecutionNodeContext.Current : null;
        return token;
    }

    /// <summary>Resume of a runtime async method. Called from generated code after a suspension marker and at the start of an exception handler. <paramref name="ownNode"/> is the local of its own node.</summary>
    /// <remarks>Works the same as the resume entry of a state machine: if there is a node, swaps the current node; if not, creates and remembers one by the same check as the synchronous entry (a Tracepoint placed later on a running call takes effect from the next resume).</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ExecutionNode? ResumeExecutionNode(ref ExecutionNode? ownNode, int entryStatementId, ProjectRuntimeInstanceBase projectRuntimeInstance)
        => EnterStateMachine(ref ownNode, entryStatementId, projectRuntimeInstance, ofIterator: false);

    /// <summary>Passed a loop head. Only calls that have a node call this, from generated code before the head statement (generated code does not call it if there is no node).</summary>
    /// <param name="slot">Position of the loop within the method.</param>
    /// <param name="loopCount">Number of loops in the method.</param>
    /// <param name="descendantCount">Number of inner loops (they follow immediately after <paramref name="slot"/>).</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void AdvanceLoop(ExecutionNode ownNode, int slot, int loopCount, int descendantCount)
        => ownNode.AdvanceLoop(slot, loopCount, descendantCount);

    /// <summary>Remembers the current loop in the node. Only calls that have a node, of methods that have loops, call this, from generated code before a statement.</summary>
    /// <param name="loopId">The loop that directly encloses the statement (loop number in the Instrumentation Map). -1 outside loops.</param>
    /// <remarks>To make the current iteration node the parent of the nodes of methods called from within this node.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SetCurrentLoop(ExecutionNode ownNode, int loopId) => ownNode.SetCurrentLoop(loopId);

    /// <summary>Remembers the current loop in the node, as at the head statement of the loop. Called from generated code before the head statement, in place of <see cref="SetCurrentLoop"/>.</summary>
    /// <param name="loopId">The loop whose head is that statement (loop number in the Instrumentation Map).</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SetCurrentLoopAtHead(ExecutionNode ownNode, int loopId) => ownNode.SetCurrentLoopAtHead(loopId);

    /// <summary>Exit of the Execution Node wrapper. Generated code calls it from finally, only when the entry created a node (the return value is not null).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ExitExecutionNode(ExecutionNode token) => ExecutionNodeContext.Current = token;

    public static void RegisterProjectRuntimeInstance(ProjectRuntimeInstanceBase projectRuntimeInstance)
    {
        EnsureInitialized();
        _appService!.RegisterProjectRuntimeInstance(projectRuntimeInstance);
    }

    private static void EnsureInitialized()
    {
        if (_appService != null) return;

        lock (_initializationGate)
        {
            if (_appService == null)
            {
                _runtimeGraph = InstrumentationCompositionRoot.Build();
                _appService = _runtimeGraph.Orchestrator;

                AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
            }
        }
    }

    private static void OnProcessExit(object? sender, EventArgs e)
    {
        var runtimeGraph = _runtimeGraph;
        if (runtimeGraph == null)
        {
            return;
        }

        try
        {
            runtimeGraph.DisposeAsync().AsTask().Wait(InstrumentationTimeouts.ProcessExitFlush);
        }
        catch
        {
            // Shutdown processing is best-effort and never blocks the exit of the host process.
        }
    }
}
