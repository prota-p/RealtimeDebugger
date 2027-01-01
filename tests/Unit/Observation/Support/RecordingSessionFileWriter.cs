using RealtimeDebugger.Observation.Application.Session;

namespace RealtimeDebugger.Tests.Unit.Observation.Support;

/// <summary>Operations of the session output IO port. They name the allowed set of the fake, and the targets of fail and block instructions.</summary>
[Flags]
internal enum SessionFileOperation
{
    None = 0,
    InitializeDirectory = 1,
    Write = 2,
    Append = 4,
    Delete = 8,
}

/// <summary>A recording fake of <see cref="ISessionFileWriter"/>. Allows only the operations each writer uses.</summary>
/// <remarks>
/// A permissive fake that accepts anything could not detect wrong-operation regressions such as
/// "a writer that should not append did append". An operation that is not allowed fails immediately.
/// Operations of the target writers: TraceLog = Append + Delete, ExecutionActivity = Write, SessionRunManifest = InitializeDirectory + Write.
/// </remarks>
internal sealed class RecordingSessionFileWriter(SessionFileOperation allowedOperations) : ISessionFileWriter
{
    // Guards: the recorded operation sequences, and the state of fail and block instructions (accessed from the background flush thread of the writer and the test thread).
    private readonly Lock _recordGate = new();
    private readonly List<string> _initializedDirectories = [];
    private readonly List<(string FilePath, string Content)> _writes = [];
    private readonly List<(string FilePath, string Content)> _appends = [];
    private readonly List<string> _deletes = [];

    private SessionFileOperation _failNextOperation;
    private string? _failNextAppendPathPart;
    private SessionFileOperation _blockNextOperation;
    private TaskCompletionSource? _blockGate;
    private TaskCompletionSource? _blockedWriterArrived;

    public IReadOnlyList<string> InitializedDirectories
    {
        get { lock (_recordGate) { return [.. _initializedDirectories]; } }
    }

    public IReadOnlyList<(string FilePath, string Content)> Writes
    {
        get { lock (_recordGate) { return [.. _writes]; } }
    }

    public IReadOnlyList<(string FilePath, string Content)> Appends
    {
        get { lock (_recordGate) { return [.. _appends]; } }
    }

    public IReadOnlyList<string> Deletes
    {
        get { lock (_recordGate) { return [.. _deletes]; } }
    }

    /// <summary>Makes only the next one of the given operation fail (reproduces a transient IO failure).</summary>
    public void FailNext(SessionFileOperation operation)
    {
        EnsureAllowed(operation);
        lock (_recordGate)
        {
            _failNextOperation = operation;
        }
    }

    /// <summary>Makes only the next one append to a file whose path contains <paramref name="pathPart"/> fail (for writers that append to several files in one batch).</summary>
    public void FailNextAppendTo(string pathPart)
    {
        EnsureAllowed(SessionFileOperation.Append);
        lock (_recordGate)
        {
            _failNextAppendPathPart = pathPart;
        }
    }

    /// <summary>Blocks the next one of the given operation until <see cref="ReleaseBlocked"/> (reproduces a race during a write).</summary>
    public void BlockNext(SessionFileOperation operation)
    {
        EnsureAllowed(operation);
        lock (_recordGate)
        {
            _blockNextOperation = operation;
            _blockGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _blockedWriterArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public void ReleaseBlocked()
    {
        lock (_recordGate)
        {
            _blockGate?.SetResult();
            _blockGate = null;
            _blockNextOperation = SessionFileOperation.None;
        }
    }

    /// <summary>Waits until the writer reaches the operation instructed to block.</summary>
    public Task WaitForBlockedWriterAsync()
    {
        TaskCompletionSource arrived;
        lock (_recordGate)
        {
            arrived = _blockedWriterArrived
                ?? throw new InvalidOperationException($"{nameof(BlockNext)} must be called before waiting for the blocked writer.");
        }

        return arrived.Task.WaitAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Waits until the appends reach the given count (observing the completion of the background flush).</summary>
    public async Task WaitForAppendCountAsync(int expectedCount)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        while (true)
        {
            lock (_recordGate)
            {
                if (_appends.Count >= expectedCount)
                {
                    return;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
        }
    }

    public async Task InitializeSessionDirectoryAsync(string sessionDirectory, CancellationToken cancellationToken)
    {
        await EnterOperationAsync(SessionFileOperation.InitializeDirectory, sessionDirectory).ConfigureAwait(false);

        lock (_recordGate)
        {
            _initializedDirectories.Add(sessionDirectory);
        }
    }

    public async Task WriteFileAtomicAsync(string filePath, string content, CancellationToken cancellationToken)
    {
        await EnterOperationAsync(SessionFileOperation.Write, filePath).ConfigureAwait(false);

        lock (_recordGate)
        {
            _writes.Add((filePath, content));
        }
    }

    public async Task AppendFileAsync(string filePath, string content, CancellationToken cancellationToken)
    {
        await EnterOperationAsync(SessionFileOperation.Append, filePath).ConfigureAwait(false);

        lock (_recordGate)
        {
            _appends.Add((filePath, content));
        }
    }

    public async Task DeleteFileAsync(string filePath, CancellationToken cancellationToken)
    {
        await EnterOperationAsync(SessionFileOperation.Delete, filePath).ConfigureAwait(false);

        lock (_recordGate)
        {
            _deletes.Add(filePath);
        }
    }

    /// <summary>Goes through the allowed check → waiting on a block instruction → consuming a fail instruction, in this order. The caller does the recording.</summary>
    private async Task EnterOperationAsync(SessionFileOperation operation, string target)
    {
        EnsureAllowed(operation);

        Task? blockGateTask = null;
        lock (_recordGate)
        {
            if (_blockNextOperation == operation && _blockGate != null)
            {
                blockGateTask = _blockGate.Task;
                _blockedWriterArrived?.TrySetResult();
            }
        }

        if (blockGateTask != null)
        {
            await blockGateTask.ConfigureAwait(false);
        }

        lock (_recordGate)
        {
            if (_failNextOperation == operation)
            {
                _failNextOperation = SessionFileOperation.None;
                throw new IOException($"Simulated {operation} failure: {target}");
            }

            if (operation == SessionFileOperation.Append && _failNextAppendPathPart is { } pathPart && target.Contains(pathPart, StringComparison.Ordinal))
            {
                _failNextAppendPathPart = null;
                throw new IOException($"Simulated {operation} failure: {target}");
            }
        }
    }

    private void EnsureAllowed(SessionFileOperation operation)
    {
        if (!allowedOperations.HasFlag(operation))
        {
            throw new InvalidOperationException(
                $"Unexpected session file operation {operation} (allowed: {allowedOperations}). "
                + "許可していない operation を呼んだ writer 側の退行か、テストの許可指定漏れ。");
        }
    }
}
