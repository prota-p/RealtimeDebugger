namespace RealtimeDebugger.Observation.Public.Recording;

/// <summary>Lease of an Opened Recording. A reader (a UI tab) holds one and returns it with <see cref="Dispose"/>. When the last lease is returned, Observation releases the loaded Recording.</summary>
/// <remarks>The same Recording opened by multiple readers is loaded once and shared by the number of leases. The read ports (3 Capture ports, the coordinate system) look up by recording id, so the lease carries only when to let go.</remarks>
public sealed class OpenedRecordingLease : IDisposable
{
    private Action<string>? _release;

    internal OpenedRecordingLease(RecordingSummary summary, Action<string> release)
    {
        Summary = summary;
        _release = release;
    }

    public string RecordingId => Summary.RecordingId;

    /// <summary>Copy of the index (recording-info.json).</summary>
    public RecordingSummary Summary { get; }

    /// <summary>Returns the lease (does nothing from the second time on).</summary>
    public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke(RecordingId);
}
