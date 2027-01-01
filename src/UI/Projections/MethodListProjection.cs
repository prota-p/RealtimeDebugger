using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.UI.Projections;

/// <summary>One row of the Methods list. MethodIndex is the method index within the file (the order of the Map).</summary>
/// <remarks>Name is the display form without the prefix shared within the file, FullName is the fully qualified name of the Map (for hover). Held is the number of threads held in the method.</remarks>
public sealed record MethodRow(int MethodIndex, string Name, string FullName, HeatSummary Heat, bool IsSelected, HeldCount Held = default);

/// <summary>The mapping from the Observation State Store + the file of the Focus → the Methods list.</summary>
/// <remarks>The order is that of the Map's `MethodMappings` (= the order of appearance in the source). Never reordered by hits.</remarks>
internal static class MethodListProjection
{
    public static IReadOnlyList<MethodRow> Build(RunProjectState project, ulong currentTickSeq, int fileIndex, int? selectedMethodIndex)
    {
        var fileMappings = project.InstrumentationMap.FileMappings;
        if ((uint)fileIndex >= (uint)fileMappings.Count)
        {
            return [];
        }

        var methods = fileMappings[fileIndex].MethodMappings;
        var sharedPrefixLength = MethodDisplayName.SharedPrefixLength(methods);
        var rows = new List<MethodRow>(methods.Count);
        for (var methodIndex = 0; methodIndex < methods.Count; methodIndex++)
        {
            var fullName = methods[methodIndex].MethodName;
            rows.Add(new MethodRow(
                methodIndex,
                MethodDisplayName.Shorten(fullName, sharedPrefixLength),
                fullName,
                HeatRollup.OfStatements(project, currentTickSeq, project.Index.StatementsOfMethod(fileIndex, methodIndex)),
                methodIndex == selectedMethodIndex,
                HeldRollup.CountInMethod(project, fileIndex, methodIndex)));
        }

        return rows;
    }
}
