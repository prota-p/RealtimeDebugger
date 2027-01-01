using RealtimeDebugger.Instrumentation.Application.CaptureContext;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using System.Threading;

namespace RealtimeDebugger.Instrumentation.Infrastructure.Execution;

/// <summary><see cref="ICaptureContextAccessor"/> implementation that gets the Capture Context from <see cref="SynchronizationContext.Current"/>.</summary>
/// <remarks>
/// On the main thread of Unity / WPF / WinForms, a non-null context is obtained, and the start of an Inspect evaluation can be requested there.
/// On a worker thread or a plain console, it is null (<see cref="CaptureContextToken.None"/>).
/// This is a best-effort hint of the ambient context, not proof of the owning thread (observation-values.md「Inspect の評価モデル（保証と非保証）」).
/// </remarks>
internal sealed class SynchronizationContextCaptureContextAccessor : ICaptureContextAccessor
{
    public CaptureContextToken CaptureCurrent()
        => new CaptureContextToken(SynchronizationContext.Current, System.Environment.CurrentManagedThreadId);
}
