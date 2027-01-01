using RealtimeDebugger.Instrumentation.Infrastructure.Logger;
using RealtimeDebugger.Instrumentation.Application.CaptureContext;
using RealtimeDebugger.Instrumentation.Application.Conversion;
using RealtimeDebugger.Instrumentation.Config;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Services;
using RealtimeDebugger.Instrumentation.Infrastructure.Execution;
using RealtimeDebugger.Protocol.Messages;
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using DomainExtent = RealtimeDebugger.Instrumentation.Domain.Models.TraceValues.TraceValueExtent;

namespace RealtimeDebugger.Instrumentation.Application.Inspect;

/// <summary>The evaluation itself of one admitted request. Expression compilation is done on the worker, and only the evaluation is requested of the Capture Context.</summary>
/// <remarks>
/// Acceptance, admission, and sending the response are the responsibility of <see cref="InspectEvaluationService"/>; this type knows only
/// "the one-time evaluation of the fixed query target and settling the response message".
/// Converts all exceptions to a response message and never leaks an exception to the caller.
/// </remarks>
internal sealed class InspectRequestEvaluator(
    InstrumentationLog logger,
    TraceValueExpressionCompiler traceValueExpressionCompiler,
    TraceValueInspectionService traceValueInspectionService,
    ICaptureContextDispatcher captureContextDispatcher,
    InspectEvaluationOptions options)
{
    private readonly InstrumentationLog _log = logger;
    private readonly TraceValueExpressionCompiler _traceValueExpressionCompiler = traceValueExpressionCompiler;
    private readonly TraceValueInspectionService _traceValueInspectionService = traceValueInspectionService;
    private readonly ICaptureContextDispatcher _captureContextDispatcher = captureContextDispatcher;
    private readonly InspectEvaluationOptions _options = options;

    public async Task<InspectResponseMessage> EvaluateAsync(InspectRequestMessage message, TraceValueInspectionInput input)
    {
        try
        {
            var expression = message.Expression ?? string.Empty;
            var extent = TraceValueExtentMessageConverter.ForInspect(message.Extent);
            // The debugger checks the range before sending. This only guarantees that it never runs past the limit even if an out-of-range number arrives.
            var steps = message.HasSteps
                ? Math.Max(1, Math.Min(message.Steps, TraceValueStepBudget.MaxLimit))
                : TraceValueStepBudget.DefaultLimit;
            var compilationResult = _traceValueExpressionCompiler.Compile(
                input.StatementId,
                expression,
                input.ScopeVariables,
                steps);

            // A rejected expression and a missing entry (CacheMiss) are settled on the worker without dispatching.
            // This achieves both the order "compilation rejection comes before CacheMiss" and avoiding needless occupation of the context
            if (!compilationResult.IsAccepted || !input.HasEntry || !input.Entry!.CaptureContext.HasContext)
            {
                var suppressed = EvaluateSuppressed(input, compilationResult, expression, extent, out var suppressedNanos);
                return InspectResponseMessageConverter.Convert(message, suppressed, suppressedNanos);
            }

            var result = default(TraceValueInspectionResult);
            var elapsedNanos = 0L;
            void Evaluate() => result = EvaluateSuppressed(input, compilationResult, expression, extent, out elapsedNanos);

            // The start limit is counted from here (after expression compilation). The difference from the time the request was received (the log in InspectEvaluationService) is
            // the compilation time, and the difference from the abort log below is the time until the limit actually expired
            _log.Debug($"Dispatching inspect evaluation to capture context: RequestId={message.RequestId}, StartTimeoutMs={_options.EvaluationStartTimeoutMs}");

            CaptureContextDispatchResult dispatchResult;
            try
            {
                dispatchResult = await _captureContextDispatcher.DispatchAsync(
                    input.Entry.CaptureContext,
                    Evaluate,
                    TimeSpan.FromMilliseconds(_options.EvaluationStartTimeoutMs)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Synchronous failure of the dispatch request itself (context already disposed, etc.). Respond with an Error that carries the reason,
                // without rounding it to EvaluationTimedOut, which gives the impression that a retry would fix it
                return InspectFailureResponseFactory.DispatchFailed(message, ex);
            }

            if (dispatchResult == CaptureContextDispatchResult.CancelledBeforeStart)
            {
                _log.Debug($"Inspect evaluation cancelled before start (start timeout): RequestId={message.RequestId}");
                return InspectFailureResponseFactory.EvaluationStartTimedOut(message, _options.EvaluationStartTimeoutMs);
            }

            return InspectResponseMessageConverter.Convert(message, result, elapsedNanos);
        }
        catch (Exception ex)
        {
            return InspectFailureResponseFactory.EvaluationFailed(message, ex);
        }
    }

    /// <summary>Performs the evaluation, which can actually call user code, under Observation Suppression on the executing thread. Never leaks exceptions from the callback.</summary>
    private TraceValueInspectionResult EvaluateSuppressed(
        TraceValueInspectionInput input,
        Domain.Models.TraceValueExpressions.TraceValueExpressionCompilationResult compilationResult,
        string expression,
        DomainExtent extent,
        out long elapsedNanos)
    {
        using var suppression = ObservationSuppression.Enter();

        // Excludes the compilation and the time spent waiting for the execution context (a guide to the weight of a hit if this were made a Watch Expression)
        var startedAt = Stopwatch.GetTimestamp();
        try
        {
            return input.Evaluate(compilationResult, expression, _traceValueInspectionService, extent);
        }
        catch (Exception ex)
        {
            return TraceValueInspectionResult.Error($"Inspect failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            elapsedNanos = (long)((Stopwatch.GetTimestamp() - startedAt) * (1e9 / Stopwatch.Frequency));
        }
    }
}
