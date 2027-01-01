// The fake runtime for the tests that apply the IL engine. Has the same namespaces, types, and method shapes as the real Instrumentation, and
// only records the StatementIds it is called with and the values (the real one initializes the tracer and goes to connect, so unit tests do not use it).
namespace RealtimeDebugger.Instrumentation.Public
{
    using RealtimeDebugger.Instrumentation.Domain.Models.ExecutionNodes;
    using RealtimeDebugger.Instrumentation.Public.Instrumentation;

    public readonly struct StatementObservationDecision
    {
        internal StatementObservationDecision(bool shouldCaptureTraceValues) => ShouldCaptureTraceValues = shouldCaptureTraceValues;

        public bool ShouldCaptureTraceValues { get; }
    }

    public static class InstrumentationFacade
    {
        public static readonly System.Collections.Generic.List<string> Log = new();

        public static int Registrations;

        public static bool CaptureValues = true;

        // Add records under a lock. The continuation of an await runs on another thread and overlaps the "exit" record of the thread that went into the wait.
        // Lock on the log itself (so that the reading side = the test tooling can take the same lock and make a copy)
        private static void Record(System.Collections.Generic.List<string> log, string line)
        {
            lock (log)
            {
                log.Add(line);
            }
        }

        // The same as the real Observation Suppression: a probe reentered from formatting a value (ToString calls an instrumented getter) leaves nothing
        [System.ThreadStatic]
        private static bool s_suppressed;

        public static StatementObservationDecision Emit(int statementId, ProjectRuntimeInstanceBase projectRuntimeInstance)
        {
            if (s_suppressed)
            {
                return default;
            }

            Record(Log, $"emit {statementId}");
            return new StatementObservationDecision(CaptureValues);
        }

        public static void EmitTraceValues(int statementId, ProjectRuntimeInstanceBase projectRuntimeInstance, object?[] variables)
        {
            if (s_suppressed)
            {
                return;
            }

            s_suppressed = true;
            try
            {
                Record(Log, $"values {statementId} [{string.Join(", ", System.Linq.Enumerable.Select(variables, value => value?.ToString() ?? "null"))}]");
            }
            finally
            {
                s_suppressed = false;
            }
        }

        public static void ApplyWaitPoint(int statementId, ProjectRuntimeInstanceBase projectRuntimeInstance, StatementObservationDecision decision)
        {
            if (s_suppressed)
            {
                return;
            }

            Record(Log, $"wait {statementId}");
        }

        // The entry statements that create a node (the real one derives them from the Tracepoint configuration). When empty, the wrappers pass through
        public static readonly System.Collections.Generic.HashSet<int> NodeEntries = new();

        // The log of the wrappers ("enter entry-statement node-number parent-number" / "exit node-number"). Kept separate from the log of the probes (Log)
        public static readonly System.Collections.Generic.List<string> NodeLog = new();

        [System.ThreadStatic]
        private static ExecutionNode? s_currentNode;

        private static readonly ExecutionNode s_root = new ExecutionNode(0);

        private static long s_lastNode;

        public static long CurrentNode => s_currentNode?.Id ?? 0;

        public static ExecutionNode? EnterExecutionNode(int entryStatementId, ProjectRuntimeInstanceBase projectRuntimeInstance)
        {
            if (s_suppressed || !NodeEntries.Contains(entryStatementId))
            {
                return null;
            }

            return Enter(entryStatementId, ofIterator: false);
        }

        private static ExecutionNode Enter(int entryStatementId, bool ofIterator)
        {
            var parent = s_currentNode ?? s_root;
            s_currentNode = new ExecutionNode(System.Threading.Interlocked.Increment(ref s_lastNode));
            Record(NodeLog, $"enter {entryStatementId} {s_currentNode.Id} {parent.Id}");
            if (parent.Id != 0)
            {
                Record(ChildLog, $"{entryStatementId} in {parent.CurrentLoop}{(parent.AtHead ? " head" : "")}{(ofIterator ? " iterator" : "")}");
            }

            return parent;
        }

        // The entry of an iterator. The same as the entry of a state machine, with "iterator" added to the record of the child node
        public static ExecutionNode? EnterExecutionNodeOfIterator(ref ExecutionNode? ownNode, int entryStatementId, ProjectRuntimeInstanceBase projectRuntimeInstance)
            => EnterStateMachine(ref ownNode, entryStatementId, ofIterator: true);

        // The entry of a state machine. If there is a node, leaves "resume node-number node-before-entry" and swaps it in. If not, the same as the synchronous entry
        public static ExecutionNode? EnterExecutionNodeOfStateMachine(ref ExecutionNode? ownNode, int entryStatementId, ProjectRuntimeInstanceBase projectRuntimeInstance)
            => EnterStateMachine(ref ownNode, entryStatementId, ofIterator: false);

        private static ExecutionNode? EnterStateMachine(ref ExecutionNode? ownNode, int entryStatementId, bool ofIterator)
        {
            if (ownNode != null)
            {
                var previous = s_currentNode ?? s_root;
                s_currentNode = ownNode;
                Record(NodeLog, $"resume {ownNode.Id} {previous.Id}");
                return previous;
            }

            if (s_suppressed || !NodeEntries.Contains(entryStatementId))
            {
                return null;
            }

            var token = Enter(entryStatementId, ofIterator);
            ownNode = s_currentNode;
            return token;
        }

        // The entry of a method that has loops. Returns the created node to a local of the generated code
        public static ExecutionNode? EnterExecutionNodeWithOwnNode(int entryStatementId, ProjectRuntimeInstanceBase projectRuntimeInstance, out ExecutionNode? ownNode)
        {
            var token = EnterExecutionNode(entryStatementId, projectRuntimeInstance);
            ownNode = token != null ? s_currentNode : null;
            return token;
        }

        // The resumption of runtime async. As in the real one, works the same as the resumption entry of a state machine
        public static ExecutionNode? ResumeExecutionNode(ref ExecutionNode? ownNode, int entryStatementId, ProjectRuntimeInstanceBase projectRuntimeInstance)
            => EnterStateMachine(ref ownNode, entryStatementId, ofIterator: false);

        // The record of a loop head ("loop node-number slot-position/slot-count iteration-number [inner-count]"). As in the real one, resets the inner slots
        public static void AdvanceLoop(ExecutionNode ownNode, int slot, int loopCount, int descendantCount)
        {
            var loops = ownNode.Loops ??= new long[loopCount];
            loops[slot]++;
            for (var inner = slot + 1; inner <= slot + descendantCount; inner++)
            {
                loops[inner] = 0;
            }

            Record(NodeLog, $"loop {ownNode.Id} {slot}/{loopCount} {loops[slot]} [{descendantCount}]");
        }

        // The log of methods called from inside a node that became nodes ("entry-statement in current-loop-of-the-caller[ head][ iterator]"; -1 outside loops). Kept separate from the log of the wrappers
        public static readonly System.Collections.Generic.List<string> ChildLog = new();

        // Remembers the current loop in the node. As in the real one, does nothing if there are no slots yet (no head has been passed)
        public static void SetCurrentLoop(ExecutionNode ownNode, int loopId)
        {
            if (ownNode.Loops != null)
            {
                ownNode.CurrentLoop = loopId;
                ownNode.AtHead = false;
            }
        }

        // Called before the head statement. Remembers the current loop with the "head statement" mark
        public static void SetCurrentLoopAtHead(ExecutionNode ownNode, int loopId)
        {
            if (ownNode.Loops != null)
            {
                ownNode.CurrentLoop = loopId;
                ownNode.AtHead = true;
            }
        }

        public static void ExitExecutionNode(ExecutionNode token)
        {
            Record(NodeLog, $"exit {CurrentNode}");
            s_currentNode = token;
        }

        public static void RegisterProjectRuntimeInstance(ProjectRuntimeInstanceBase projectRuntimeInstance) => Registrations++;
    }
}

namespace RealtimeDebugger.Instrumentation.Domain.Models.ExecutionNodes
{
    // The real one is a type that does not show its contents. The fake assigns a number at birth and uses it in the log of the wrappers
    public sealed class ExecutionNode
    {
        internal ExecutionNode(long id) => Id = id;

        internal long Id { get; }

        internal long[]? Loops;

        internal int CurrentLoop = -1;

        internal bool AtHead;
    }
}

namespace RealtimeDebugger.Instrumentation.Public.Instrumentation
{
    public abstract class ProjectRuntimeInstanceBase
    {
        protected abstract System.Type? ResolveStaticType(int staticTypeId);
    }
}
