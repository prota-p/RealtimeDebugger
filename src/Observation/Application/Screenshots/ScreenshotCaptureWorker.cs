using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Application.Eventing;
using RealtimeDebugger.Observation.Application.ObservationTick;
using RealtimeDebugger.Observation.Application.Problems;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ObservationTick;
using RealtimeDebugger.Observation.Public.Screenshots;

namespace RealtimeDebugger.Observation.Application.Screenshots;

/// <summary>Dedicated worker that captures the screen of runs that have an intent (`Screenshot` entry), and writes to the session rolling files only for ticks with a change.</summary>
/// <remarks>
/// **Never creates a rendezvous with the observation thread** (observation-store.md「観測事実の保持と取り出し > 各モジュールが保持するデータと量」). Data flows one way, observation → worker, and
/// the readers of what the worker writes (images, index, <see cref="ScreenshotCoverage"/>) are the UI and AI, not the observation thread.
/// Capturing one screenshot takes about 24 ms, so the path the observation thread touches (<see cref="OnObservationTick"/>) has
/// only one assignment to a dictionary. **Intents are received in the same form** (<see cref="OnObservationConfigurationChanged"/> is only a reference assignment, and
/// does not drag the thread of the side that changed the configuration into the time capturing takes).
/// The cycle uses the injected <see cref="TimeProvider"/>, and if work does not finish within the cycle, the next is skipped (no queue builds up = no delay accumulates).
/// </remarks>
internal sealed class ScreenshotCaptureWorker : IObservationTickCallback, IDisposable
{
    private static readonly IReadOnlyDictionary<ScreenshotCoverageKey, ScreenshotCoverage> NoCoverage =
        new Dictionary<ScreenshotCoverageKey, ScreenshotCoverage>();

    // Capture cycle. The same as the tick interval. Called every cycle even if the tick has not advanced: changes while the frame pool of the capture method is full are lost, so
    // unless it keeps being called, only an old screen is left in hand when the target stops.
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    private readonly ILogger<ScreenshotCaptureWorker> _log;
    private readonly DebuggerHostOptions _options;
    private readonly ProcessRepository _processes;
    private readonly ObservationConfigurationRegistry _acceptedObservationConfigurations;
    private readonly IScreenshotCapturer? _capturer;
    private readonly ISessionOutputGapReporter? _gapReporter;
    private readonly IScreenshotStore _store;
    private readonly TimeProvider _timeProvider;

    // Protects: transitions of starting, stopping, and disposing the worker thread.
    // Does not protect: capture state per run (_runs; only for the worker thread). run → latest tick (_latestTickByRun; ConcurrentDictionary synchronizes it).
    private readonly Lock _lifecycleGate = new();

    /// <summary>The only shared state that the observation thread writes and the worker thread reads. The value is only one tick number.</summary>
    private readonly ConcurrentDictionary<Guid, ulong> _latestTickByRun = new();

    /// <summary>Capture state per run. **Owned solely by the worker thread** (only this thread creates and disposes it).</summary>
    private readonly Dictionary<Guid, RunCapture> _runs = [];

    /// <summary>The current intents. The thread that changed the configuration places the reference, and the worker thread reads it every cycle (an immutable value, so no exclusion is needed).</summary>
    private volatile AcceptedObservationConfiguration _accepted = AcceptedObservationConfiguration.Empty;

    /// <summary>Current value of `Screenshot Coverage`. Published by replacing an immutable dictionary, and readers take no lock (the same form as `Held`).</summary>
    private volatile IReadOnlyDictionary<ScreenshotCoverageKey, ScreenshotCoverage> _coverage = NoCoverage;

    /// <summary>Immutable snapshots of the index that the live read port looks at (per run). Also published by replacement.</summary>
    /// <remarks>
    /// Kept so that the read port does not have to reread the file (the thumbnail track of the UI reads the visible range frequently).
    /// Only runs whose rows changed are replaced, so the cost per cycle is proportional to the number of rows of the changed runs (window limit = 3,000 rows).
    /// </remarks>
    private volatile IReadOnlyDictionary<Guid, RunScreenshotIndex> _indexes = new Dictionary<Guid, RunScreenshotIndex>();

    private Thread? _thread;
    private CancellationTokenSource? _stopping;
    private string? _sessionDirectory;

    // The worker stopped with an exception (nothing is captured from then on). The worker thread writes it, and the read port reads it as volatile.
    private volatile bool _failed;

    public ScreenshotCaptureWorker(
        ILogger<ScreenshotCaptureWorker> logger,
        DebuggerHostOptions options,
        ProcessRepository processes,
        ObservationConfigurationRegistry acceptedObservationConfigurations,
        IScreenshotStore store,
        TimeProvider timeProvider,
        IScreenshotCapturer? capturer = null,
        ISessionOutputGapReporter? gapReporter = null)
    {
        _log = logger;
        _options = options;
        _processes = processes;
        _acceptedObservationConfigurations = acceptedObservationConfigurations;
        _store = store;
        _timeProvider = timeProvider;
        _capturer = capturer;
        _gapReporter = gapReporter;
    }

    /// <summary>Current value of the capture state per run × Project × entry. The UI store copies it.</summary>
    public IReadOnlyDictionary<ScreenshotCoverageKey, ScreenshotCoverage> Coverage => _coverage;

    /// <summary>The index (rows) and the folder of the images per run. The live read port looks at it.</summary>
    internal IReadOnlyDictionary<Guid, RunScreenshotIndex> Indexes => _indexes;

    /// <summary>Raised when the capture state changes. Readers copy the current value (the same manner as `Held`).</summary>
    public event Action<ScreenshotCoverageChanged>? CoverageChanged;

    /// <summary>Raised when whether it can capture (a lamp) changes (when the worker stopped with an exception). Readers reread <see cref="Availability"/>.</summary>
    public event Action? AvailabilityChanged;

    /// <summary>Whether this debugger can capture the screen. It cannot if there is no capture implementation, there is no output folder, or the worker stopped (capture does not start even if there is an intent).</summary>
    public ScreenshotCaptureAvailability Availability
        => _failed ? ScreenshotCaptureAvailability.Stopped
            : _capturer == null ? ScreenshotCaptureAvailability.NotSupported
            : RtdRootState.Resolve(_options).DirectoryPath == null ? ScreenshotCaptureAvailability.NoOutput
            : ScreenshotCaptureAvailability.Available;

    public void Start()
    {
        lock (_lifecycleGate)
        {
            if (_thread != null)
            {
                throw new InvalidOperationException("Screenshot capture worker is already started.");
            }

            if (!TryBegin())
            {
                return;
            }

            _stopping = new CancellationTokenSource();

            // One dedicated thread. To fix the owner of capturing (WinRT / D3D11) to one thread,
            // never make this an async loop, which could move across threads
            _thread = new Thread(() => Loop(_stopping.Token))
            {
                IsBackground = true,
                Name = "rtd-screenshot-capture",
            };
            _thread.Start();
            _log.LogInformation("Screenshot capture started: {SessionDirectory}", _sessionDirectory);
        }
    }

    /// <summary>If capture can start, settles the session directory and returns true.</summary>
    /// <remarks>
    /// false (no capture) if the port for capturing is not registered (other than Windows) or there is no `.rtd` root.
    /// Whether there is an intent is not a criterion: intents can be added and removed while running, so the worker always runs and follows them every cycle.
    /// Tests call this and <see cref="RunOnce"/> directly, and advance one cycle at a time without starting the thread.
    /// </remarks>
    internal bool TryBegin()
    {
        if (_capturer == null)
        {
            return false;
        }

        var rtdRoot = RtdRootState.Resolve(_options);
        if (rtdRoot.DirectoryPath == null)
        {
            _log.LogInformation("Screenshot capture is disabled: no .rtd root.");
            return false;
        }

        // At startup, pick up the already restored intents from the registry (ObservationConfigurationChanged carries them from then on)
        _accepted = _acceptedObservationConfigurations.Current.Accepted;
        _sessionDirectory = SessionFileLayout.BuildSessionDirectory(rtdRoot.DirectoryPath);
        return true;
    }

    /// <summary>
    /// The only path the observation thread executes. **Never take a lock here** (taking the same lock that the body of capturing holds would make
    /// observation wait for the 24 ms of capturing). It does only the assignment run → latest tick, with no capturing and no IO.
    /// </summary>
    public void OnObservationTick(ObservationTickUpdate observationTickUpdate)
        => RecordLatestTick(observationTickUpdate.RunId, observationTickUpdate.TickSeq);

    /// <summary>The very value the observation thread leaves behind. Tests call this directly to play the role of the observation thread.</summary>
    internal void RecordLatestTick(Guid runId, ulong tickSeq) => _latestTickByRun[runId] = tickSeq;

    /// <summary>The intents changed. Only one assignment, like the entry point for ticks; it takes effect in the next cycle (a delay of ≤ 1 cycle does not affect the semantics of capturing).</summary>
    public void OnObservationConfigurationChanged(ObservationConfigurationSnapshot snapshot) => _accepted = snapshot.Accepted;

    public void Dispose()
    {
        Thread? thread;
        lock (_lifecycleGate)
        {
            thread = _thread;
            _thread = null;
            _stopping?.Cancel();
        }

        // Wait until the cleanup of the worker thread (stopped rows + compaction) finishes, so as not to leave anything half-written
        thread?.Join(TimeSpan.FromSeconds(5));
        _stopping?.Dispose();
        _stopping = null;
    }

    private void Loop(CancellationToken cancellationToken)
    {
        var interval = PollInterval;

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var startedAt = _timeProvider.GetTimestamp();
                RunOnce();

                // If it did not finish within the cycle, go to the next without waiting (no queue builds up)
                var remaining = interval - _timeProvider.GetElapsedTime(startedAt);
                if (remaining > TimeSpan.Zero)
                {
                    cancellationToken.WaitHandle.WaitOne(remaining);
                }
            }
        }
        catch (Exception exception)
        {
            ReportWorkerFailed(exception);
            return;
        }

        CloseAll(CoverageStopReason.DebuggerStopped);
    }

    /// <summary>The worker stopped with an exception. Nothing is captured from then on. Closes the intervals as "failed", and makes the inability to capture a lamp (so that the state does not disappear and look like "no intent" although there is one).</summary>
    /// <remarks>Only the catch outside the loop of the worker thread calls this (tests call it directly).</remarks>
    [Governance.MarkSink]
    internal void ReportWorkerFailed(Exception exception)
    {
        _failed = true;
        CloseAll(CoverageStopReason.Failed);
        _log.LogError(exception, "Screenshot capture worker stopped unexpectedly.");
        SafeEventRaiser.Raise(_log, () => AvailabilityChanged?.Invoke(), "Screenshot capture availability callback failed");
    }

    /// <summary>One cycle. Goes over the live runs, cleans up runs that are gone, and captures from runs that have an intent.</summary>
    internal void RunOnce()
    {
        var accepted = _accepted;
        var live = _processes.GetAll().ToDictionary(process => process.RunId);

        foreach (var runId in _runs.Keys.Where(runId => !live.ContainsKey(runId)).ToList())
        {
            CloseRun(runId, CoverageStopReason.RunEnded);
        }

        // Rebuild the whole current value every cycle (added and removed intents and the capture state line up in one place). Replace and notify only when it changed
        var coverage = new Dictionary<ScreenshotCoverageKey, ScreenshotCoverage>();
        foreach (var (runId, process) in live)
        {
            try
            {
                CaptureRun(runId, process, accepted, coverage);
            }
            catch (Exception exception)
            {
                // Never stop the worker because of the failure of one run. Close the interval as "failed", and start over from resolving again in the next cycle
                ReportCaptureFailed(runId);
                _log.LogWarning(exception, "Screenshot capture failed for RunId={RunId}. Retrying on the next cycle.", runId);
            }
        }

        PublishCoverage(coverage);
    }

    private void CaptureRun(Guid runId, ObservedProcess process, AcceptedObservationConfiguration accepted, Dictionary<ScreenshotCoverageKey, ScreenshotCoverage> coverage)
    {
        var plan = ScreenshotCapturePlan.For(process, accepted);
        var tickSeq = _latestTickByRun.GetValueOrDefault(runId);
        var now = _timeProvider.GetUtcNow();

        foreach (var key in plan.Invalid)
        {
            coverage[key] = new ScreenshotCoverage(key, ScreenshotCoverageState.Invalid, string.Empty, tickSeq, now);
        }

        if (plan.Target == null)
        {
            // There is no target to capture (no intent, removed, or all Invalid). Past records are kept, so close only the interval without closing the writer and index
            CloseCapture(runId, CoverageStopReason.Disabled);
            return;
        }

        var run = EnsureRun(runId, process, plan, now);

        // If the target or size changed, close the previous interval (there is one capture per run, so a switch is expressed as stop → start)
        if (run.Target != plan.Target || run.Encoding != plan.Encoding)
        {
            StopCapture(run, tickSeq, now, CoverageStopReason.Disabled);
            run.Target = plan.Target;
            run.Encoding = plan.Encoding;
        }

        AdvanceCapture(run, tickSeq, now);

        var title = run.Capture?.TargetTitle ?? string.Empty;
        foreach (var key in plan.Bound)
        {
            coverage[key] = new ScreenshotCoverage(key, run.CoverageState, title, run.CoverageTickSeq, run.CoverageAt);
        }
    }

    /// <summary>One cycle of the capture itself (resolving the window, following the state, writing one screenshot).</summary>
    private void AdvanceCapture(RunCapture run, ulong tickSeq, DateTimeOffset now)
    {
        if (run.Capture == null)
        {
            // Unbound: the window has not been found. Try resolving again every cycle (right after startup there is no window yet)
            var capture = _capturer!.Open(run.Target!, run.Encoding);
            if (capture == null)
            {
                SetCoverage(run, ScreenshotCoverageState.Unbound, tickSeq, now, CoverageStopReason.Unbound);
                return;
            }

            // Only SetCoverage writes coverage rows (writing from two places would output started twice)
            run.Capture = capture;
            SetCoverage(run, ScreenshotCoverageState.Capturing, tickSeq, now, reason: null);
            return;
        }

        switch (run.Capture.State)
        {
            case ScreenshotCaptureState.TargetLost:
                run.Capture.Dispose();
                run.Capture = null;
                SetCoverage(run, ScreenshotCoverageState.Unbound, tickSeq, now, CoverageStopReason.Unbound);
                return;

            case ScreenshotCaptureState.TargetHidden:
                SetCoverage(run, ScreenshotCoverageState.Minimized, tickSeq, now, CoverageStopReason.Minimized);
                return;
        }

        // Call even if the tick has not advanced (unless the frame pool keeps being drained, only an old screen remains when the target stops)
        var image = run.Capture.TryTakeChanged();
        SetCoverage(run, ScreenshotCoverageState.Capturing, tickSeq, now, reason: null);
        if (image == null)
        {
            return;
        }

        run.Writer.WriteFrame(tickSeq, now, image);
        PublishIndex(run);
    }

    private RunCapture EnsureRun(Guid runId, ObservedProcess process, ScreenshotCapturePlan plan, DateTimeOffset now)
    {
        if (_runs.TryGetValue(runId, out var existing))
        {
            return existing;
        }

        var runDirectoryName = SessionFileLayout.BuildRunDirectoryName(process.RunStartedAt, runId);
        var writer = new RunScreenshotWriter(
            runId,
            _gapReporter,
            _store,
            _sessionDirectory!,
            runDirectoryName,
            _options.FlightRecorderRingTicks,
            _options.ScreenshotStorageLimitBytesPerRun);

        writer.WriteMeta(runId, process.ProcessId, ScreenshotEncodingOptions.Default, now);

        // Set it up as Unbound even before resolving the window (the UI must be able to show "there is an intent but it is still Unbound").
        // Do not write to the index: capture has not started, so the interval has not started either
        var run = new RunCapture(runId, process.ProcessName, writer, plan.Target) { Encoding = plan.Encoding, CoverageAt = now };
        _runs[runId] = run;
        return run;
    }

    /// <summary>The capture of one run failed with an exception. Closes the interval as "failed" (so that it is not read as "the user stopped it").</summary>
    [Governance.MarkSink]
    private void ReportCaptureFailed(Guid runId) => CloseCapture(runId, CoverageStopReason.Failed);

    /// <summary>Stops only the capture (keeps the writer and index). Used when the intent was removed or the capture failed with an exception.</summary>
    private void CloseCapture(Guid runId, CoverageStopReason reason)
    {
        if (!_runs.TryGetValue(runId, out var run))
        {
            return;
        }

        StopCapture(run, _latestTickByRun.GetValueOrDefault(runId), _timeProvider.GetUtcNow(), reason);
    }

    private void StopCapture(RunCapture run, ulong tickSeq, DateTimeOffset now, CoverageStopReason reason)
    {
        run.Capture?.Dispose();
        run.Capture = null;
        SetCoverage(run, ScreenshotCoverageState.Unbound, tickSeq, now, reason);
    }

    /// <summary>The run is gone, so closes both the capture and the record.</summary>
    private void CloseRun(Guid runId, CoverageStopReason reason)
    {
        if (!_runs.Remove(runId, out var run))
        {
            return;
        }

        var tickSeq = _latestTickByRun.GetValueOrDefault(runId);
        var now = _timeProvider.GetUtcNow();

        // Put an end mark on the interval. Without it, as-of would have no upper limit and would return a screen from while the run was alive for a tick after the run is gone
        StopCapture(run, tickSeq, now, reason);

        run.Writer.Close();
        var remaining = new Dictionary<Guid, RunScreenshotIndex>(_indexes);
        remaining.Remove(runId);
        _indexes = remaining;
        _latestTickByRun.TryRemove(runId, out _);
    }

    /// <summary>Closes the captures and records of all runs. <paramref name="reason"/> is the reason for closing the intervals (the debugger stopping or the worker failing).</summary>
    internal void CloseAll(CoverageStopReason reason)
    {
        foreach (var runId in _runs.Keys.ToList())
        {
            CloseRun(runId, reason);
        }

        PublishCoverage(new Dictionary<ScreenshotCoverageKey, ScreenshotCoverage>());
    }

    /// <summary>Writes a coverage row to the index only when the capture state changed (not every cycle). The current value is published together at the end of the cycle.</summary>
    /// <remarks>The tick / real time also advance only on a transition. Advancing them every cycle would make the current value different every time, and would wake subscribers every 100 ms although nothing changed.</remarks>
    private void SetCoverage(RunCapture run, ScreenshotCoverageState state, ulong tickSeq, DateTimeOffset now, CoverageStopReason? reason)
    {
        if (run.CoverageState == state)
        {
            return;
        }

        run.CoverageTickSeq = tickSeq;
        run.CoverageAt = now;

        if (run.CoverageState == ScreenshotCoverageState.Capturing && reason is { } stopReason)
        {
            run.Writer.WriteCoverageStopped(tickSeq, now, run.Target!.Kind, stopReason);
            _log.LogInformation("Screen capture stopped: {ProcessName} (RunId={RunId}, target={Target}, reason={Reason})", run.ProcessName, run.RunId, run.Target.Kind, stopReason);
        }
        else if (state == ScreenshotCoverageState.Capturing && run.Capture != null)
        {
            run.Writer.WriteCoverageStarted(tickSeq, now, run.Target!.Kind, run.Capture.TargetTitle);

            // The terminal is what is left to whoever runs the debugger without its UI. The window title is not logged: it can carry file names and the like.
            _log.LogInformation("Screen capture started: {ProcessName} (RunId={RunId}, target={Target})", run.ProcessName, run.RunId, run.Target.Kind);
        }

        run.CoverageState = state;
        PublishIndex(run);
    }

    /// <summary>Replaces the current value, and notifies only for the keys that changed.</summary>
    private void PublishCoverage(IReadOnlyDictionary<ScreenshotCoverageKey, ScreenshotCoverage> next)
    {
        var current = _coverage;
        var changed = new List<ScreenshotCoverageChanged>();

        foreach (var (key, coverage) in next)
        {
            if (!current.TryGetValue(key, out var previous) || previous != coverage)
            {
                changed.Add(new ScreenshotCoverageChanged(key, coverage));
            }
        }

        foreach (var key in current.Keys)
        {
            if (!next.ContainsKey(key))
            {
                changed.Add(new ScreenshotCoverageChanged(key, null));
            }
        }

        if (changed.Count == 0)
        {
            return;
        }

        _coverage = next;
        foreach (var change in changed)
        {
            SafeEventRaiser.Raise(_log, () => CoverageChanged?.Invoke(change),
                "Screenshot coverage callback failed for RunId={RunId}, ProjectStableKey={ProjectStableKey}",
                change.Key.RunId, change.Key.ProjectStableKey);
        }
    }

    /// <summary>Replaces the index of a run whose rows changed (called only from the worker thread).</summary>
    private void PublishIndex(RunCapture run)
    {
        var next = new Dictionary<Guid, RunScreenshotIndex>(_indexes)
        {
            [run.RunId] = new RunScreenshotIndex(run.Writer.Snapshot(), run.Writer.ScreenshotsDirectory),
        };
        _indexes = next;
    }

    /// <summary>Capture state of one run. Owned solely by the worker thread, so it is held as mutable.</summary>
    private sealed class RunCapture(Guid runId, string processName, RunScreenshotWriter writer, ScreenshotTarget? target)
    {
        public Guid RunId { get; } = runId;

        /// <summary>The name the run declares, for the log line a person reads.</summary>
        public string ProcessName { get; } = processName;

        public RunScreenshotWriter Writer { get; } = writer;

        /// <summary>Target being captured now (the result of folding the intents). If it changes, the interval is closed and reopened.</summary>
        public ScreenshotTarget? Target { get; set; } = target;

        /// <summary>Current parameters of downscaling and encoding. If they change, the interval is closed and reopened.</summary>
        public ScreenshotEncodingOptions Encoding { get; set; } = ScreenshotEncodingOptions.Default;

        public IScreenshotCapture? Capture { get; set; }

        public ScreenshotCoverageState CoverageState { get; set; } = ScreenshotCoverageState.Unbound;

        /// <summary>Latest tick when it entered this state, carried in the current value. Advances only on a transition (<see cref="SetCoverage"/>), even one that writes no row.</summary>
        public ulong CoverageTickSeq { get; set; }

        public DateTimeOffset CoverageAt { get; set; }
    }
}
