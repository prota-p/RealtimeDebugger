using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;

namespace RealtimeDebugger.Instrumentation.Application.CaptureContext;

/// <summary>Application port that obtains the ambient execution context of the capturing thread as a Capture Context token.</summary>
/// <remarks>The implementation is in Infrastructure (<c>SynchronizationContext.Current</c> etc.). Only the token (a VO) is passed to Domain; the mechanism is not brought in.</remarks>
internal interface ICaptureContextAccessor
{
    /// <summary>Obtains the Capture Context of the current thread. <see cref="CaptureContextToken.None"/> in environments where there is none.</summary>
    CaptureContextToken CaptureCurrent();
}
