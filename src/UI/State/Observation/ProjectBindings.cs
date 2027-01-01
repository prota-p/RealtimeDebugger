using RealtimeDebugger.Observation.Public.ObservationConfiguration;

namespace RealtimeDebugger.UI.State.Observation;

/// <summary>One Binding Report (configuration kind × build), copied as plain values that can be handled outside the subscription window.</summary>
/// <remarks>A report is "the judgment at the time the send payload is materialized" and does not guarantee completed delivery or acceptance by the debuggee (keep the displayed term to binding).</remarks>
internal sealed record BindingReportSnapshot(
    ObservationConfigurationKind Kind,
    long Revision,
    string ProjectStableKey,
    Guid BuildId,
    IReadOnlyList<BindingEntrySnapshot> Entries);

/// <summary>Binding result of one row (an expression for Watch Expression) of the current set.</summary>
internal sealed record BindingEntrySnapshot(
    int StatementId,
    string? Expression,
    ObservationConfigurationEntryBindingStatus Status,
    string? Reason);

/// <summary>
/// Binding state of one project (build). The latest report per configuration kind, and the per-statement index drawn from them.
/// </summary>
/// <remarks>
/// Immutable. These are low-frequency facts that change only when configuration changes, so they are rebuilt and replaced whole every time a report arrives (treated the same as Held).
/// Both the lifetime and the source differ from those of the snapshot (last hits per tick), so they are not mixed.
/// </remarks>
internal sealed class ProjectBindings
{
    public static readonly ProjectBindings None = new(
        new Dictionary<ObservationConfigurationKind, BindingReportSnapshot>(),
        new Dictionary<int, IReadOnlyList<BindingEntrySnapshot>>(),
        unboundCount: 0);

    private ProjectBindings(
        IReadOnlyDictionary<ObservationConfigurationKind, BindingReportSnapshot> byKind,
        IReadOnlyDictionary<int, IReadOnlyList<BindingEntrySnapshot>> byStatement,
        int unboundCount)
    {
        ByKind = byKind;
        ByStatement = byStatement;
        UnboundCount = unboundCount;
    }

    /// <summary>Configuration kind → its latest report.</summary>
    public IReadOnlyDictionary<ObservationConfigurationKind, BindingReportSnapshot> ByKind { get; }

    /// <summary>statement → the entries that point to the statement (all kinds). An entry that points to a statement not in the Map (Unbound) does not appear here.</summary>
    public IReadOnlyDictionary<int, IReadOnlyList<BindingEntrySnapshot>> ByStatement { get; }

    /// <summary>Number of entries not bound to the build (Unbound + Invalid). Some of them cannot be shown in the gutter, so the number is shown in a badge on the Scope Node.</summary>
    public int UnboundCount { get; }

    /// <summary>The new state with the report of the kind replaced. Returns itself if the revision is an old one of the same kind.</summary>
    public ProjectBindings With(BindingReportSnapshot report, int statementCount)
    {
        if (ByKind.TryGetValue(report.Kind, out var current) && current.Revision >= report.Revision)
        {
            return this;
        }

        if (current is null && report.Entries.Count == 0)
        {
            // An empty report of an unknown kind (e.g. entries that disappeared before the subscription). There is nothing to remove.
            return this;
        }

        // An empty report = the entries of the kind are gone. Remove the whole kind, leaving neither marks nor index.
        var byKind = new Dictionary<ObservationConfigurationKind, BindingReportSnapshot>(ByKind);
        if (report.Entries.Count == 0)
        {
            byKind.Remove(report.Kind);
        }
        else
        {
            byKind[report.Kind] = report;
        }

        var byStatement = new Dictionary<int, List<BindingEntrySnapshot>>();
        var unbound = 0;
        foreach (var kindReport in byKind.Values)
        {
            foreach (var entry in kindReport.Entries)
            {
                if (entry.Status != ObservationConfigurationEntryBindingStatus.Bound)
                {
                    unbound++;
                }

                if ((uint)entry.StatementId < (uint)statementCount)
                {
                    if (!byStatement.TryGetValue(entry.StatementId, out var list))
                    {
                        byStatement[entry.StatementId] = list = [];
                    }

                    list.Add(entry);
                }
            }
        }

        return new ProjectBindings(
            byKind,
            byStatement.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<BindingEntrySnapshot>)pair.Value),
            unbound);
    }
}
