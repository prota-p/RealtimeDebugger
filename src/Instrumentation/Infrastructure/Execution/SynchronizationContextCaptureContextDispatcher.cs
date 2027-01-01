using RealtimeDebugger.Instrumentation.Application.CaptureContext;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace RealtimeDebugger.Instrumentation.Infrastructure.Execution;

/// <summary><see cref="ICaptureContextDispatcher"/> implementation that requests the start of an evaluation on the <see cref="SynchronizationContext"/> of the Capture Context with <c>Post</c>.</summary>
/// <remarks>
/// <see cref="CaptureContextCallbackExecution"/> (the state machine common to dispatch targets) handles the callback state and the start timeout.
/// Synchronous exceptions of <c>Post</c> itself (such as a disposed context) propagate as is, and the Application side decides how to respond.
/// </remarks>
internal sealed class SynchronizationContextCaptureContextDispatcher(TimeProvider timeProvider) : ICaptureContextDispatcher
{
    private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

    public async Task<CaptureContextDispatchResult> DispatchAsync(
        CaptureContextToken captureContext,
        Action evaluation,
        TimeSpan startTimeout)
    {
        if (evaluation == null)
        {
            throw new ArgumentNullException(nameof(evaluation));
        }

        if (!(captureContext.Handle is SynchronizationContext context))
        {
            throw new InvalidOperationException("Capture context token does not hold a SynchronizationContext.");
        }

        var execution = new CaptureContextCallbackExecution(evaluation, _timeProvider);
        context.Post(static state => ((CaptureContextCallbackExecution)state!).RunIfNotCancelled(), execution);
        return await execution.AwaitStartOrCompletionAsync(startTimeout).ConfigureAwait(false);
    }
}
