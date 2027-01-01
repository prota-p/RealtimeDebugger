using RealtimeDebugger.Observation.Domain.Models.Trace;

namespace RealtimeDebugger.Tests.Unit.Observation.Support;

/// <summary>Builds the held list in the same form as the receiver does (per statement, in thread order, the start is that of the earliest thread).</summary>
internal static class HeldLists
{
    public static readonly IReadOnlyDictionary<int, HeldStatement> Empty = new Dictionary<int, HeldStatement>();

    public static (int StatementId, HeldThread Thread) Thread(
        int statementId, int threadId, DateTimeOffset since, ulong startSeq = 1, long nodeId = 0, int? limitMs = null)
        => (statementId, new HeldThread(threadId, nodeId, since, limitMs, startSeq));

    public static IReadOnlyDictionary<int, HeldStatement> Of(params (int StatementId, HeldThread Thread)[] threads)
        => threads.GroupBy(entry => entry.StatementId).ToDictionary(
            group => group.Key,
            group => new HeldStatement(
                group.Key,
                [.. group.Select(entry => entry.Thread).OrderBy(thread => thread.ThreadId)],
                group.Min(entry => entry.Thread.Since)));
}
