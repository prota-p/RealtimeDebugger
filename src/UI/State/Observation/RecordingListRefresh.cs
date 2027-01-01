using System.Threading;
using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Public.Recording;

namespace RealtimeDebugger.UI.State.Observation;

/// <summary>
/// Copy of the Recording list, and rereading it. Rereads overlap (from Freeze, opening the list, and the refresh button, once per browser tab), so they are numbered in the order requested, and
/// if the result of a later reread is already placed, the old result is discarded (a new list is never overwritten with an old one).
/// A failure is not thrown; only the failure of the latest request goes to <see cref="Failed"/> (a lamp) and the log. It disappears once the next reread succeeds.
/// </summary>
internal sealed class RecordingListRefresh(ILogger log)
{
    // Guards: the sequence numbers (number requested, number of the placed result), the failure state, and replacing the list. Replacement is also done inside so that an old result does not overwrite later.
    private readonly Lock _gate = new();
    private long _requested;
    private long _applied;
    private bool _failed;
    private RecordingList _current = RecordingList.Empty;
    private bool _hasListed;

    /// <summary>The current list (replacement of an immutable value).</summary>
    public RecordingList Current => Volatile.Read(ref _current);

    /// <summary>Some reread has placed a list (until then, <see cref="Current"/> is empty because nothing was read).</summary>
    public bool HasListed => Volatile.Read(ref _hasListed);

    /// <summary>The last requested reread failed (the list may be old).</summary>
    public bool Failed
    {
        get
        {
            lock (_gate)
            {
                return _failed;
            }
        }
    }

    /// <summary>A reread that the debugger's notification started could not run to its end: the list may be old (the same lamp as a failed read; the next successful reread clears it).</summary>
    [Governance.MarkSink]
    public void ReportRereadFailed()
    {
        lock (_gate)
        {
            _failed = true;
        }
    }

    /// <summary>Reads the list again. true if the result (success or failure) was placed (the caller notifies the change). false for an overtaken old result. Cancellation throws.</summary>
    public async Task<bool> RefreshAsync(Func<CancellationToken, Task<RecordingList>> read, CancellationToken cancellationToken)
    {
        long sequence;
        lock (_gate)
        {
            sequence = ++_requested;
        }

        var (list, failure) = await ReadAsync(read, cancellationToken).ConfigureAwait(false);

        lock (_gate)
        {
            if (sequence <= _applied)
            {
                return false;
            }

            _applied = sequence;
            _failed = failure is not null;
            if (list is not null)
            {
                Volatile.Write(ref _current, list);
                Volatile.Write(ref _hasListed, true);
            }
        }

        if (failure is not null)
        {
            log.LogWarning(failure, "Recording list could not be refreshed; the list may be stale.");
        }

        return true;
    }

    /// <summary>Reads the list. A failure is returned as a value, not thrown, and the caller writes it to the state (Failed) (the screen shows it in a notice bar). Cancellation throws.</summary>
    private static async Task<(RecordingList? List, Exception? Failure)> ReadAsync(
        Func<CancellationToken, Task<RecordingList>> read, CancellationToken cancellationToken)
    {
        try
        {
            return (await read(cancellationToken).ConfigureAwait(false), null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (null, ex);
        }
    }
}
