using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Services;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Support;

/// <summary>
/// A test helper that does fixing at acceptance of an Inspect query (CreateInspectionInput) → compilation → evaluation in one call.
/// Equivalent to a synchronous version of the production InspectEvaluationService without admission / dispatch / sending the response.
/// </summary>
internal static class InspectQueryExecutor
{
    public static TraceValueInspectionResult Inspect(
        ProjectRuntimeState projectState,
        int statementId,
        string expression,
        TraceValueExpressionCompiler expressionCompiler,
        TraceValueInspectionService inspectionService,
        TraceValueExtent? extent = null)
    {
        var input = projectState.CreateInspectionInput(statementId);
        var compilationResult = expressionCompiler.Compile(statementId, expression, input.ScopeVariables);
        return input.Evaluate(compilationResult, expression, inspectionService, extent ?? TraceValueExtent.InspectDefault);
    }
}
