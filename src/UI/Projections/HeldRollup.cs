using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.UI.Projections;

/// <summary>Rolls up the number of held threads to file / method / project (the total under each). The calculation side of the requirement that they can be traced even when collapsed (ui/overview.md「held（WaitPoint で停止中）の表示」).</summary>
/// <remarks>There are at most a few held entries, so it is enough to scan the dictionary and look up the membership in the Map (never scans all statements).</remarks>
internal static class HeldRollup
{
    public static HeldCount CountInProject(RunProjectState project) => Count(project, static _ => true);

    public static HeldCount CountInFile(RunProjectState project, int fileIndex) =>
        Count(project, statement => statement.FileId == fileIndex);

    public static HeldCount CountInMethod(RunProjectState project, int fileIndex, int methodIndex) =>
        Count(project, statement => statement.FileId == fileIndex && statement.MethodId == methodIndex);

    private static HeldCount Count(RunProjectState project, Func<StatementMapping, bool> belongs)
    {
        var statements = project.InstrumentationMap.StatementMappings;
        var count = HeldCount.None;
        foreach (var (statementId, held) in project.Held)
        {
            if ((uint)statementId < (uint)statements.Count && belongs(statements[statementId]))
            {
                count += HeldCount.Of(held);
            }
        }

        return count;
    }
}
