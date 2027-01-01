using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace RealtimeDebugger.Tests.Harness;

/// <summary>
/// Waits until a condition is met (the entry point for looking at state outside the process by polling).
/// </summary>
/// <remarks>
/// <see cref="TestTimeouts"/> decides the limit and the interval; the caller cannot pass them. Wait only for a fact that always eventually becomes true (a count, a state).
/// Passing the observation and the condition separately allows the last observed value to be shown when the condition is not met. Use the bool form only when the state is the condition itself (such as "exited").
/// </remarks>
internal static class TestWait
{
    /// <summary>Waits until the observed value meets the condition, and returns the value that met it.</summary>
    /// <param name="description">The fact being waited for. Appears on failure and in the record of slow waits.</param>
    public static Task<T> UntilAsync<T>(
        Func<T> observe,
        Func<T, bool> condition,
        string description,
        CancellationToken ct = default,
        [CallerFilePath] string callerFilePath = "",
        [CallerLineNumber] int callerLineNumber = 0)
        => UntilCoreAsync(() => ValueTask.FromResult(observe()), condition, description, reportLast: true, callerFilePath, callerLineNumber, ct);

    /// <inheritdoc cref="UntilAsync{T}(Func{T}, Func{T, bool}, string, CancellationToken, string, int)"/>
    public static Task<T> UntilAsync<T>(
        Func<Task<T>> observe,
        Func<T, bool> condition,
        string description,
        CancellationToken ct = default,
        [CallerFilePath] string callerFilePath = "",
        [CallerLineNumber] int callerLineNumber = 0)
        => UntilCoreAsync(() => new ValueTask<T>(observe()), condition, description, reportLast: true, callerFilePath, callerLineNumber, ct);

    /// <param name="description">The fact being waited for. Appears on failure and in the record of slow waits.</param>
    public static Task UntilAsync(
        Func<bool> condition,
        string description,
        CancellationToken ct = default,
        [CallerFilePath] string callerFilePath = "",
        [CallerLineNumber] int callerLineNumber = 0)
        => UntilCoreAsync(() => ValueTask.FromResult(condition()), static met => met, description, reportLast: false, callerFilePath, callerLineNumber, ct);

    /// <inheritdoc cref="UntilAsync(Func{bool}, string, CancellationToken, string, int)"/>
    public static Task UntilAsync(
        Func<Task<bool>> condition,
        string description,
        CancellationToken ct = default,
        [CallerFilePath] string callerFilePath = "",
        [CallerLineNumber] int callerLineNumber = 0)
        => UntilCoreAsync(() => new ValueTask<bool>(condition()), static met => met, description, reportLast: false, callerFilePath, callerLineNumber, ct);

    /// <summary>
    /// Waits until the observed value meets the condition. The limit (<see cref="TestTimeouts.Condition"/>) is counted again each time the progress changes.
    /// </summary>
    /// <remarks>
    /// Use only where the wait is for work outside RTD to finish (such as a browser loading files) and the progress of that work can be read.
    /// On a slow machine the length of the work does not fit in one limit, but if the progress stops, the wait is cut after one limit.
    /// What keeps progressing without ending is cut by <see cref="TestTimeouts.ProgressingCondition"/>.
    /// </remarks>
    /// <param name="progressOf">Takes the progress from the observed value (such as a count). If it differs from the value seen before, it counts as progress.</param>
    /// <param name="description">The fact being waited for. Appears on failure and in the record of slow waits.</param>
    public static Task<T> UntilWhileProgressingAsync<T>(
        Func<Task<T>> observe,
        Func<T, bool> condition,
        Func<T, string?> progressOf,
        string description,
        CancellationToken ct = default,
        [CallerFilePath] string callerFilePath = "",
        [CallerLineNumber] int callerLineNumber = 0)
        => UntilCoreAsync(() => new ValueTask<T>(observe()), condition, description, reportLast: true, callerFilePath, callerLineNumber, ct, progressOf);

    private static async Task<T> UntilCoreAsync<T>(
        Func<ValueTask<T>> observe,
        Func<T, bool> condition,
        string description,
        bool reportLast,
        string callerFilePath,
        int callerLineNumber,
        CancellationToken ct,
        Func<T, string?>? progressOf = null)
    {
        var startedAt = Stopwatch.GetTimestamp();
        var progressedAt = startedAt;
        string? lastProgress = null;
        T last;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            last = await observe().ConfigureAwait(false);
            if (condition(last))
            {
                SlowWaits.Report(description, Stopwatch.GetElapsedTime(startedAt), callerFilePath, callerLineNumber);
                return last;
            }

            if (progressOf is not null && progressOf(last) is var progress && progress != lastProgress)
            {
                lastProgress = progress;
                progressedAt = Stopwatch.GetTimestamp();
            }

            if (Stopwatch.GetElapsedTime(progressedAt) >= TestTimeouts.Condition
                || Stopwatch.GetElapsedTime(startedAt) >= TestTimeouts.ProgressingCondition)
            {
                break;
            }

            await Task.Delay(TestTimeouts.PollInterval, ct).ConfigureAwait(false);
        }

        var total = Stopwatch.GetElapsedTime(startedAt).TotalSeconds;
        var message = progressOf is null
            ? $"{description}: not met within {TestTimeouts.Condition.TotalSeconds:0}s."
            : Stopwatch.GetElapsedTime(progressedAt) >= TestTimeouts.Condition
                ? $"{description}: not met after {total:0}s; no progress for {TestTimeouts.Condition.TotalSeconds:0}s."
                : $"{description}: not met within {TestTimeouts.ProgressingCondition.TotalSeconds:0}s (still progressing).";
        throw new TimeoutException(reportLast ? $"{message} Last observed: {last?.ToString() ?? "(null)"}" : message);
    }
}
