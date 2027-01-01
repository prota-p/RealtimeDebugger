using System;
using RealtimeDebugger.Instrumentation.Domain.Models.ExecutionNodes;

namespace RealtimeDebugger.Instrumentation.Infrastructure.Execution;

/// <summary>The "current Execution Node" per thread. The wrapper swaps it at the entry and restores the previous node at the exit. A hit reads this value.</summary>
/// <remarks>For why it is not AsyncLocal, see inspect-and-waitpoint.md「Execution Node の実行時の構造」.</remarks>
internal static class ExecutionNodeContext
{
    [ThreadStatic]
    private static ExecutionNode? _current;

    /// <summary>The node executing on this thread. No node is null or <see cref="ExecutionNode.Root"/> (null on a thread that has not gone through a wrapper yet).</summary>
    public static ExecutionNode? Current
    {
        get => _current;
        set => _current = value;
    }

    /// <summary>The node executing on this thread. No node is <see cref="ExecutionNode.Root"/>.</summary>
    public static ExecutionNode CurrentOrRoot => _current ?? ExecutionNode.Root;
}
