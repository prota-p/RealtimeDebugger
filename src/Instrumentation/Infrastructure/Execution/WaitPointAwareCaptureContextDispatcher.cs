using RealtimeDebugger.Instrumentation.Application.CaptureContext;
using RealtimeDebugger.Instrumentation.Application.Control;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using System;
using System.Threading.Tasks;

namespace RealtimeDebugger.Instrumentation.Infrastructure.Execution;

/// <summary><see cref="ICaptureContextDispatcher"/> that requests the start of an evaluation on the endpoint dedicated to waits if the originating thread is held at a WaitPoint gate, and otherwise on the SynchronizationContext.</summary>
/// <remarks>
/// The dispatch side of Latest Inspect while held. The public request form (StatementId + expression) and
/// the latest sample semantics do not change; the endpoint is resolved internally from CapturingThreadId of the token.
/// If the endpoint is already closed (a race where the wait was released after the entry was fixed and before posting), it falls back to the normal dispatch
/// (the thread is running, so requesting the start of an evaluation on the SynchronizationContext works).
/// </remarks>
internal sealed class WaitPointAwareCaptureContextDispatcher : ICaptureContextDispatcher
{
    private readonly WaitPointInspectEndpointRegistry _inspectEndpointRegistry;
    private readonly SynchronizationContextCaptureContextDispatcher _synchronizationContextDispatcher;
    private readonly TimeProvider _timeProvider;

    public WaitPointAwareCaptureContextDispatcher(
        WaitPointInspectEndpointRegistry inspectEndpointRegistry,
        SynchronizationContextCaptureContextDispatcher synchronizationContextDispatcher,
        TimeProvider timeProvider)
    {
        _inspectEndpointRegistry = inspectEndpointRegistry ?? throw new ArgumentNullException(nameof(inspectEndpointRegistry));
        _synchronizationContextDispatcher = synchronizationContextDispatcher ?? throw new ArgumentNullException(nameof(synchronizationContextDispatcher));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<CaptureContextDispatchResult> DispatchAsync(
        CaptureContextToken captureContext,
        Action evaluation,
        TimeSpan startTimeout)
    {
        if (evaluation == null)
        {
            throw new ArgumentNullException(nameof(evaluation));
        }

        if (captureContext.CapturingThreadId != 0
            && _inspectEndpointRegistry.TryGet(captureContext.CapturingThreadId, out var endpoint))
        {
            var execution = new CaptureContextCallbackExecution(evaluation, _timeProvider);
            if (endpoint.TryPost(execution.RunIfNotCancelled))
            {
                return await execution.AwaitStartOrCompletionAsync(startTimeout).ConfigureAwait(false);
            }
        }

        return await _synchronizationContextDispatcher.DispatchAsync(captureContext, evaluation, startTimeout).ConfigureAwait(false);
    }
}
