using RealtimeDebugger.Governance;
using RealtimeDebugger.Protocol.Messages.Encoding;

namespace RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;

/// <summary>Implementation part of ProjectRuntimeState. Accumulates the execution flag of each statement and collects them every tick with CopyAndClear.</summary>
[DomainRole(DomainRole.AggregatePart)]
internal sealed class ExecutionActivityBuffer
{
    private readonly StatementFlagBuffer _flags;

    public ExecutionActivityBuffer(int statementCount)
    {
        _flags = new StatementFlagBuffer(statementCount);
    }

    public int WordCount => _flags.WordCount;

    /// <summary>Sets the execution mark. If statementId is outside the Map, does not set it and returns false.</summary>
    public bool MarkExecuted(int statementId) => _flags.AtomicSet(statementId);

    public void CopyAndClearTo(int[] destination) => _flags.CopyAndClearTo(destination);
}
