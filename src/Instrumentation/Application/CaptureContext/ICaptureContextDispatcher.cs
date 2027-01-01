using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using System;
using System.Threading.Tasks;

namespace RealtimeDebugger.Instrumentation.Application.CaptureContext;

/// <summary>Result of requesting that an evaluation callback be started on the execution context of a Capture Context.</summary>
/// <remarks>Completed means that the callback started and completed. CancelledBeforeStart means that it did not start by the start timeout and will never run afterwards (it does not represent the interruption of a started callback).</remarks>
internal enum CaptureContextDispatchResult
{
    Completed = 0,
    CancelledBeforeStart = 1
}

/// <summary>Application port that requests a Capture Context to start an evaluation. The implementation is in Infrastructure (<c>SynchronizationContext.Post</c> etc.).</summary>
/// <remarks>
/// The timeout applies only "before the evaluation starts"; a started callback is not interrupted, and its completion is awaited.
/// If the request itself (Post etc.) fails with a synchronous exception, the exception propagates as is, and the caller decides the response policy (turning it into an Error).
/// </remarks>
internal interface ICaptureContextDispatcher
{
    Task<CaptureContextDispatchResult> DispatchAsync(
        CaptureContextToken captureContext,
        Action evaluation,
        TimeSpan startTimeout);
}
