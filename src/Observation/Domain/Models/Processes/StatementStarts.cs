using RealtimeDebugger.Governance;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Observation.Domain.Models.Processes;

/// <summary>Index of the "Statement Starts" of one build. Statement Start = the set of statements in the same file with the same start position (line, column).</summary>
/// <remarks>
/// When the compiler makes several methods from one declaration, there are several statements that start at the same place (the get and init of a positional record,
/// or the primary ctor and copy ctor on the name). To a person this is one Statement Start: placing on it applies to all, and it is painted if any of them runs (observation.md「Tracepoint の制御」).
/// Applying configuration, painting, selecting, labels, and the Values pane read Statement Starts only from here.
/// </remarks>
[DomainRole(DomainRole.ValueObject)]
public sealed class StatementStarts
{
    // Indexed by statementId. Only statements that share a Statement Start with others have all statements of the Statement Start (in ascending order of statementId). null for a Statement Start with only one.
    private readonly int[]?[] _shared;

    // Identity sequence ([0, 1, 2, ...]) for returning a Statement Start with only one statement without allocation.
    private readonly int[] _identity;

    private StatementStarts(int[]?[] shared)
    {
        _shared = shared;
        _identity = new int[shared.Length];
        for (var id = 0; id < _identity.Length; id++)
        {
            _identity[id] = id;
        }
    }

    public static StatementStarts Build(ProjectInstrumentationMap map)
    {
        ArgumentNullException.ThrowIfNull(map);

        var statements = map.StatementMappings;
        var shared = new int[]?[statements.Count];
        var groups = new Dictionary<(int FileId, int Line, int Column), List<int>>();
        for (var id = 0; id < statements.Count; id++)
        {
            var statement = statements[id];
            var key = (statement.FileId, statement.Span.StartLine, statement.Span.StartColumn);
            if (!groups.TryGetValue(key, out var group))
            {
                groups[key] = group = [];
            }

            group.Add(id);
        }

        foreach (var group in groups.Values)
        {
            if (group.Count > 1)
            {
                var members = group.ToArray();
                foreach (var id in members)
                {
                    shared[id] = members;
                }
            }
        }

        return new StatementStarts(shared);
    }

    /// <summary>All statements of the Statement Start of the statement (in ascending order of statementId; only itself if the Statement Start has only one). Empty for an id outside the Map.</summary>
    public ReadOnlySpan<int> Of(int statementId)
    {
        if ((uint)statementId >= (uint)_shared.Length)
        {
            return [];
        }

        return _shared[statementId] is { } members ? members : new ReadOnlySpan<int>(_identity, statementId, 1);
    }

    /// <summary>Whether two statements have the same Statement Start (the same statement also has the same Statement Start).</summary>
    public bool AreSameStart(int statementId, int otherStatementId) =>
        statementId == otherStatementId
        || ((uint)statementId < (uint)_shared.Length && _shared[statementId] is { } members && Array.IndexOf(members, otherStatementId) >= 0);

    /// <summary>Representative of the Statement Start (the smallest statementId in it). Statements with the same Statement Start have the same representative.</summary>
    public int KeyOf(int statementId) =>
        (uint)statementId < (uint)_shared.Length && _shared[statementId] is { } members ? members[0] : statementId;
}
