using RealtimeDebugger.Protocol.Messages;
using System;

namespace RealtimeDebugger.Instrumentation.Application.Conversion;

/// <summary>Creates, wording included, the Inspect failure responses that are settled by the judgment of Application.</summary>
/// <remarks>
/// The statuses handled here (ProjectRuntimeNotFound / EvaluationBusy / EvaluationTimedOut / Error for a failed dispatch) are
/// settled by Application before the Domain evaluation is reached, so they are not placed in the Domain enum and the Protocol status is used directly
/// (see the comment on <c>TraceValueInspectionStatus</c>).
/// The calling application service holds the decision of which one to return in which situation; this only assembles the response.
/// </remarks>
internal static class InspectFailureResponseFactory
{
    public static InspectResponseMessage ProjectRuntimeNotFound(InspectRequestMessage request)
        => InspectResponseMessageConverter.CreateFailure(
            request,
            InspectResponseStatus.ProjectRuntimeNotFound,
            $"Project runtime was not found. BuildId={request.BuildIdGuid}.");

    public static InspectResponseMessage EvaluationBusy(InspectRequestMessage request, int maxConcurrentEvaluations)
        => InspectResponseMessageConverter.CreateFailure(
            request,
            InspectResponseStatus.EvaluationBusy,
            $"Inspect evaluation slots are full (max {maxConcurrentEvaluations}). Retry later.");

    public static InspectResponseMessage EvaluationStartTimedOut(InspectRequestMessage request, int evaluationStartTimeoutMs)
        => InspectResponseMessageConverter.CreateFailure(
            request,
            InspectResponseStatus.EvaluationTimedOut,
            $"Capture context did not start the evaluation within {evaluationStartTimeoutMs}ms.");

    public static InspectResponseMessage DispatchFailed(InspectRequestMessage request, Exception exception)
        => InspectResponseMessageConverter.CreateFailure(
            request,
            InspectResponseStatus.Error,
            $"Failed to dispatch evaluation to the capture context: {exception.GetType().Name}: {exception.Message}");

    public static InspectResponseMessage EvaluationFailed(InspectRequestMessage request, Exception exception)
        => InspectResponseMessageConverter.CreateFailure(
            request,
            InspectResponseStatus.Error,
            $"Inspect failed: {exception.GetType().Name}: {exception.Message}");
}
