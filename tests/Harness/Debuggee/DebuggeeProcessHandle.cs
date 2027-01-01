using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace RealtimeDebugger.Tests.Harness.Debuggee;

internal sealed class DebuggeeProcessHandle : IAsyncDisposable
{
    private const string DebugeeStdOutName = "DebugeeStdOut";
    private const string DebugeeStdErrName = "DebugeeStdErr";

    private readonly Process _proc;
    private readonly Task _stdoutReaderTask;
    private readonly Task _stderrReaderTask;
    private readonly StreamWriter _stdin;

    private readonly Lock _gate = new();
    private readonly StringBuilder _stdoutBuffer = new();
    private readonly StringBuilder _stderrBuffer = new();
    private readonly List<string> _stdoutHistory = [];
    private readonly List<string> _stderrHistory = [];

    // Hold the waiters, so that their conditions can be checked against each new line.
    private readonly List<Waiter> _waiters = [];

    // The destination of diagnostics. The readers cannot look up the context, so decide it here, where the object is created in the context of the test.
    private readonly DiagnosticsBuffer _diagnostics = IntegrationDiagnostics.Current;

    public DebuggeeProcessHandle(Process proc)
    {
        _proc = proc;
        _stdin = proc.StandardInput;

        _stdoutReaderTask = StartReader(proc.StandardOutput, isStdErr: false, $"rtd-debuggee-stdout-{proc.Id}");
        _stderrReaderTask = StartReader(proc.StandardError, isStdErr: true, $"rtd-debuggee-stderr-{proc.Id}");
    }

    public int? ExitCode => _proc.HasExited ? _proc.ExitCode : null;
    public int ProcessId => _proc.Id;

    public event Action<string>? StdOutReceived;
    public event Action<string>? StdErrReceived;

    public ValueTask SendLineAsync(string line)
        => new(_stdin.WriteLineAsync(line));

    public void CloseInput() => _stdin.Close();

    public async Task WaitForExitAsync(CancellationToken ct = default)
    {
        await _proc.WaitForExitAsync(ct).ConfigureAwait(false);
        await WaitForReadersAsync().ConfigureAwait(false);
    }

    public Task<(string StdOut, string StdErr)> CaptureAsync()
    {
        lock (_gate)
        {
            return Task.FromResult((_stdoutBuffer.ToString(), _stderrBuffer.ToString()));
        }
    }

    public void Kill(bool entireTree = true)
    {
        try { if (!_proc.HasExited) _proc.Kill(entireTree); } catch { /* ignore */ }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!_proc.HasExited)
            {
                try { _stdin.Close(); } catch { /* ignore */ }
            }
        }
        catch { /* ignore */ }

        // The reads cannot be cut from outside, so end the process first to make it close the pipes
        try
        {
            if (!_proc.HasExited)
            {
                _proc.Kill(entireProcessTree: true);
                await _proc.WaitForExitAsync();
            }
        }
        catch { /* ignore */ }

        await WaitForReadersAsync();

        _proc.Dispose();
    }

    /// <summary>Waits until a line containing the string appears in the standard output (returns immediately if it is already there). The limit is <see cref="TestTimeouts.Condition"/>.</summary>
    public async Task<string> WaitForOutputContainsAsync(
        string substring,
        CancellationToken ct = default,
        [CallerFilePath] string callerFilePath = "",
        [CallerLineNumber] int callerLineNumber = 0)
    {
        var description = $"stdout line containing \"{substring}\"";
        var startedAt = Stopwatch.GetTimestamp();

        try
        {
            var line = await WaitCoreAsync(s => s.Contains(substring, StringComparison.OrdinalIgnoreCase), ct).ConfigureAwait(false);
            SlowWaits.Report(description, Stopwatch.GetElapsedTime(startedAt), callerFilePath, callerLineNumber);
            return line;
        }
        catch (TimeoutException)
        {
            string? last;
            lock (_gate)
            {
                last = _stdoutHistory.Count > 0 ? _stdoutHistory[^1] : null;
            }

            throw new TimeoutException(
                $"{description}: not met within {TestTimeouts.Condition.TotalSeconds:0}s. Last observed: {last ?? "(no output)"}");
        }
    }

    /// <summary>
    /// Reads on a dedicated thread until the lines run out (the pipe closes). The return value signals the end of reading.
    /// </summary>
    /// <remarks>
    /// When reading with <see cref="StreamReader.ReadLineAsync()"/>, thread pool threads stay blocked in the read for as long as the debuggee runs
    /// (2 per debuggee), because the pipe of a process's standard output supports only synchronous reads.
    /// On a machine with few CPUs, that alone fills up the pool, and the continuations of tests are delayed by seconds.
    /// </remarks>
    private Task StartReader(StreamReader reader, bool isStdErr, string threadName)
    {
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        new Thread(() =>
        {
            try
            {
                while (reader.ReadLine() is { } line)
                {
                    OnLineArrived(line, isStdErr);
                }
            }
            catch (ObjectDisposedException) { /* process exiting */ }
            catch (IOException) { /* broken pipe (the other side exited) */ }
            catch (Exception ex)
            {
                // An exception that escapes from the dedicated thread takes down the whole test process. Stop reading and leave the reason in the diagnostics
                _diagnostics.Write(DebugeeStdErrName, $"(harness) reading stopped: {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                finished.TrySetResult();
            }
        })
        { IsBackground = true, Name = threadName }.Start();

        return finished.Task;
    }

    /// <summary>
    /// Waits for both readers to finish. The pipes close when the debuggee exits, but not if a child process of the debuggee remains holding them, so there is a limit.
    /// </summary>
    private async Task WaitForReadersAsync()
    {
        try
        {
            await Task.WhenAll(_stdoutReaderTask, _stderrReaderTask).WaitAsync(TestTimeouts.Condition).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _diagnostics.Write(DebugeeStdErrName,
                $"(harness) output pipes of PID {_proc.Id} did not close within {TestTimeouts.Condition.TotalSeconds:0}s after exit; reading abandoned");
        }
    }

    private void OnLineArrived(string line, bool isStdErr)
    {
        List<Waiter>? toComplete = null;

        lock (_gate)
        {
            if (isStdErr)
            {
                _stderrHistory.Add(line);
                _stderrBuffer.AppendLine(line);
            }
            else
            {
                _stdoutHistory.Add(line);
                _stdoutBuffer.AppendLine(line);
            }

            // The destination is the diagnostics buffer (not shown on a successful run, dumped only on failure; see IntegrationDiagnostics)
            _diagnostics.Write(isStdErr ? DebugeeStdErrName : DebugeeStdOutName, line);

            if (isStdErr) StdErrReceived?.Invoke(line);
            else StdOutReceived?.Invoke(line);

            foreach (var w in _waiters.ToArray())
            {
                if (isStdErr) continue;
                if (w.Predicate(line))
                {
                    (toComplete ??= []).Add(w);
                    _waiters.Remove(w);
                }
            }
        }

        // Signal completion outside the lock, to avoid reentrancy of the continuations.
        if (toComplete is not null)
        {
            foreach (var w in toComplete)
            {
                w.TrySetResult(line);
            }
        }
    }

    private Task<string> WaitCoreAsync(Predicate<string> predicate, CancellationToken ct)
    {
        // Check the history first, so that a wait started late misses nothing.
        lock (_gate)
        {
            foreach (var ln in _stdoutHistory)
            {
                if (predicate(ln))
                {
                    return Task.FromResult(ln);
                }
            }

            var waiter = new Waiter(predicate);
            _waiters.Add(waiter);
            return waiter.WaitAsync(ct);
        }
    }

    private sealed class Waiter(Predicate<string> predicate)
    {
        private readonly TaskCompletionSource<string> _tcs =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Predicate<string> Predicate { get; } = predicate;

        public void TrySetResult(string line) => _tcs.TrySetResult(line);

        public async Task<string> WaitAsync(CancellationToken ct)
        {
            using var timeoutCts = new CancellationTokenSource(TestTimeouts.Condition);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);

            try
            {
                using (linked.Token.Register(() => _tcs.TrySetCanceled(linked.Token)))
                {
                    return await _tcs.Task.ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested)
            {
                throw new TimeoutException("Waiting for output timed out.");
            }
        }
    }
}
