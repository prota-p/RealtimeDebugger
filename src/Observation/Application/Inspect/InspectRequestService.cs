using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Application.Conversion;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.Inspect;
using RealtimeDebugger.Protocol.Messages;
using System.Collections.Concurrent;

namespace RealtimeDebugger.Observation.Application.Inspect;

/// <summary>Handles sending one-off InspectRequests and correlating InspectResponses by request id. Also resolves what was named (run id + BuildId) here.</summary>
/// <param name="requestIdFactory">How request ids are generated. A seam for tests. Internally generated request ids cannot be observed from outside, so a fixed factory can be injected to verify the correlation with the response. The production constructor uses the Guid-based default</param>
/// <remarks>
/// Sending resolves the WebSocketClientId from ProcessRepository and sends through the send port.
/// Failed resolution (unknown run, unknown project) and an absent peer (right after a disconnection, or disconnected before the response) are returned as a status, not an exception (HTTP / UI use the same classification).
/// Pending requests are managed only minimally, per request id, and the timeout is left to the caller's CancellationToken.
/// </remarks>
internal sealed class InspectRequestService(
    ILogger<InspectRequestService> logger,
    ProcessRepository processRepository,
    IInspectMessageSender messageSender,
    Func<string> requestIdFactory)
{
    private readonly ILogger<InspectRequestService> _log = logger;
    private readonly ProcessRepository _processRepository = processRepository;
    private readonly IInspectMessageSender _messageSender = messageSender;
    private readonly Func<string> _requestIdFactory = requestIdFactory;
    private readonly ConcurrentDictionary<string, PendingInspectRequest> _pendingRequests = new();

    /// <summary>For production (DI uses this one). Generates request ids automatically with Guid.</summary>
    public InspectRequestService(
        ILogger<InspectRequestService> logger,
        ProcessRepository processRepository,
        IInspectMessageSender messageSender)
        : this(logger, processRepository, messageSender, static () => Guid.NewGuid().ToString("N"))
    {
    }

    public async Task<InspectResponse> RequestInspectAsync(
        Guid runId,
        Guid buildId,
        int statementId,
        string expression,
        Public.Inspect.TraceValueExtent? extent = null,
        int? steps = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        if (!Public.ControlApi.InspectCommandRequest.IsValidSteps(steps))
        {
            throw new ArgumentOutOfRangeException(nameof(steps), "The step limit is out of range.");
        }

        if (extent is { } given && !given.IsValid())
        {
            throw new ArgumentOutOfRangeException(nameof(extent), "Trace Value Extent is out of range.");
        }

        var process = _processRepository.GetByRunId(runId);
        if (process == null)
        {
            return InspectResolutionFailureFactory.RunNotFound(runId, buildId, statementId, expression);
        }

        var project = process.GetProject(buildId);
        if (project == null)
        {
            return InspectResolutionFailureFactory.ProjectNotFound(runId, buildId, statementId, expression);
        }

        var requestId = _requestIdFactory();
        var pendingResponse = new TaskCompletionSource<InspectResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new PendingInspectRequest(runId, buildId, project.ProjectStableKey.Length == 0 ? null : project.ProjectStableKey, statementId, expression, pendingResponse);
        if (!_pendingRequests.TryAdd(requestId, pending))
        {
            throw new InvalidOperationException($"Duplicate inspect request id. RequestId={requestId}.");
        }

        var message = InspectRequestMessageConverter.Convert(
            requestId,
            project.BuildId,
            statementId,
            expression,
            extent,
            steps);

        try
        {
            var accepted = await _messageSender.SendAsync(process.WebSocketClientId, message, cancellationToken).ConfigureAwait(false);
            if (!accepted)
            {
                // The peer is absent (it disconnected after the resolution). Do not make the caller wait until ct expires for a response that never comes.
                return InspectResolutionFailureFactory.Disconnected(runId, buildId, statementId, expression);
            }

            _log.LogDebug(
                "InspectRequest sent: RequestId={RequestId}, RunId={RunId}, BuildId={BuildId}, StatementId={StatementId}, Expression={Expression}",
                requestId,
                runId,
                buildId,
                statementId,
                expression);

            return await pendingResponse.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _pendingRequests.TryRemove(requestId, out _);
        }
    }

    public void HandleResponse(InspectResponseMessage message)
    {
        if (!_pendingRequests.TryRemove(message.RequestId, out var pending))
        {
            _log.LogDebug(
                "InspectResponse received for unknown or abandoned request: RequestId={RequestId}, Status={Status}",
                message.RequestId,
                message.Status);
            return;
        }

        pending.Response.TrySetResult(InspectResponseConverter.Convert(message, pending.RunId, pending.BuildId, pending.ProjectStableKey));
    }

    /// <summary>Completes the pending requests that belong to the given run with Disconnected, as abandonment caused by the disconnect.</summary>
    /// <remarks>
    /// Races with <see cref="HandleResponse"/> and cancellation by the caller are resolved by letting only the side that first succeeds in <see cref="ConcurrentDictionary{TKey,TValue}.TryRemove(TKey,out TValue)"/>
    /// of the entry complete it. Responses / completion attempts that arrive later are silently ignored as an "unknown or abandoned request".
    /// </remarks>
    public void AbandonPendingRequestsForRun(Guid runId)
    {
        var abandonedCount = 0;

        foreach (var (requestId, pending) in _pendingRequests)
        {
            if (pending.RunId != runId)
            {
                continue;
            }

            if (_pendingRequests.TryRemove(requestId, out var removed))
            {
                abandonedCount++;
                removed.Response.TrySetResult(
                    InspectResolutionFailureFactory.Disconnected(removed.RunId, removed.BuildId, removed.StatementId, removed.Expression));
            }
        }

        if (abandonedCount > 0)
        {
            _log.LogInformation(
                "Abandoned pending inspect requests for disconnected run. RunId={RunId}, Count={Count}",
                runId,
                abandonedCount);
        }
    }

    private sealed record PendingInspectRequest(
        Guid RunId,
        Guid BuildId,
        string? ProjectStableKey,
        int StatementId,
        string Expression,
        TaskCompletionSource<InspectResponse> Response);
}
