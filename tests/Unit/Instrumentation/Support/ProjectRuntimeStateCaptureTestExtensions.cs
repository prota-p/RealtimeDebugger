using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Services;
using RealtimeDebugger.Instrumentation.Infrastructure.Expressions;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Support;

/// <summary>A short entry point for taking values in tests (in production, the orchestrator calls it, passing the service that copies the values of expressions).</summary>
internal static class ProjectRuntimeStateCaptureTestExtensions
{
    private static readonly TraceValueInspectionService InspectionService = new(new ClrTypeNameResolver());

    public static TraceHitRecord? CaptureTraceValues(
        this ProjectRuntimeState projectState, int statementId, object?[] variables, CaptureContextToken captureContext) =>
        projectState.CaptureTraceValues(statementId, variables, captureContext, InspectionService);
}
