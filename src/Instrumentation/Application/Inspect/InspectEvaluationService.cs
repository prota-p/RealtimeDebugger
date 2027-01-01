using RealtimeDebugger.Instrumentation.Infrastructure.Logger;
using RealtimeDebugger.Instrumentation.Application.Conversion;
using RealtimeDebugger.Instrumentation.Config;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Infrastructure.Messaging;
using RealtimeDebugger.Protocol.Messages;
using System;
using System.Threading.Tasks;

namespace RealtimeDebugger.Instrumentation.Application.Inspect;

/// <summary>Application service that accepts InspectRequests, performs bounded admission, and sends the responses. The evaluation itself is <see cref="InspectRequestEvaluator"/>.</summary>
/// <remarks>
/// On the receive loop, only "fixing the query target (the linearization point) and the admission decision" run synchronously;
/// everything from expression compilation on is detached to a worker thread.
/// A request that cannot get an execution slot is not put in a wait queue; EvaluationBusy is returned immediately.
/// </remarks>
internal sealed class InspectEvaluationService(
    InstrumentationLog logger,
    ProjectRuntimeRepository projectRuntimeRepository,
    InspectRequestEvaluator evaluator,
    IObservationMessageSender responseSender,
    InspectEvaluationOptions options)
{
    private readonly InstrumentationLog _log = logger;
    private readonly ProjectRuntimeRepository _projectRuntimeRepository = projectRuntimeRepository;
    private readonly InspectRequestEvaluator _evaluator = evaluator;
    private readonly IObservationMessageSender _responseSender = responseSender;
    private readonly InspectEvaluationOptions _options = options;
    private readonly InspectEvaluationSlots _slots = new(options.MaxConcurrentEvaluations);

    public Task HandleAsync(InspectRequestMessage message)
    {
        if (message == null)
            throw new ArgumentNullException(nameof(message));

        _log.Debug($"Received InspectRequestMessage: RequestId={message.RequestId}, BuildId={message.BuildIdGuid}, StatementId={message.StatementId}, Expression={message.Expression}");

        var projectState = _projectRuntimeRepository.GetByBuildId(message.BuildIdGuid);
        if (projectState == null)
        {
            // Self-contained f&f: SendResponseAsync logs all its exceptions internally. The response is best-effort, and
            // its loss on shutdown is already accounted for by the debugger side abandoning pending requests (completed with an exception on disconnect), so it is not tracked.
            _ = SendResponseAsync(InspectFailureResponseFactory.ProjectRuntimeNotFound(message));
            return Task.CompletedTask;
        }

        // Linearization point: the entry fixed here is not swapped by later TraceHits / Tracepoint removal
        var input = projectState.CreateInspectionInput(message.StatementId);

        var lease = _slots.TryAcquire();
        if (lease == null)
        {
            // Self-contained f&f: not tracked, for the same reason as the ProjectRuntimeNotFound response above.
            _ = SendResponseAsync(InspectFailureResponseFactory.EvaluationBusy(message, _options.MaxConcurrentEvaluations));
            return Task.CompletedTask;
        }

        // The synchronous section ends here (fixing + admission). The evaluation is not awaited, so the receive loop can process later configuration messages during the evaluation.
        // Self-contained f&f: EvaluateAndRespondAsync returns the lease with catch-all + finally and never leaks exceptions. Concurrency is bounded by the slots (4 by default).
        // Even if shutdown leaves an evaluation hanging, the loss of the response is already accounted for by the debugger side abandoning pending requests, and it may vanish with the process, so it is not tracked.
        _ = EvaluateAndRespondAsync(message, input, lease);
        return Task.CompletedTask;
    }

    /// <summary>Evaluates on a worker thread and returns the execution slot after attempting to send the response. Never leaks exceptions from the fire-and-forget path.</summary>
    private async Task EvaluateAndRespondAsync(
        InspectRequestMessage message,
        TraceValueInspectionInput input,
        InspectEvaluationSlots.SlotLease lease)
    {
        try
        {
            var response = await Task.Run(() => _evaluator.EvaluateAsync(message, input)).ConfigureAwait(false);
            await SendResponseAsync(response).ConfigureAwait(false);
        }
#pragma warning disable RTD1801 // For a request that cannot be answered, the requesting debugger answers at its wait limit
        catch (Exception ex)
#pragma warning restore RTD1801
        {
            // EvaluateAsync converts all exceptions to an Error response, so this is not normally reached (the last line of defense)
            _log.Error(ex, $"Unexpected inspect processing failure: RequestId={message.RequestId}");
        }
        finally
        {
            lease.Dispose();
        }
    }

    private async Task SendResponseAsync(InspectResponseMessage response)
    {
        try
        {
            await _responseSender.SendAsync(response).ConfigureAwait(false);
        }
#pragma warning disable RTD1801 // For a request that cannot be answered, the requesting debugger answers at its wait limit
        catch (Exception ex)
#pragma warning restore RTD1801
        {
            // Even if the response cannot be returned, continuing observation on the debuggee side takes priority. The debugger side can abandon (cancel) the request.
            _log.Warning(ex, $"Failed to send InspectResponse: RequestId={response.RequestId}, Status={response.Status}");
        }
    }
}
