using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Application.Eventing;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.Notices;

namespace RealtimeDebugger.Observation.Application.Problems;

/// <summary>The only storage location of Notices. Holds the latest N (<see cref="DebuggerHostOptions.NoticeRetentionCount"/>) for the lifetime of the debugger, and notifies through an event each time one is issued.</summary>
/// <remarks>
/// They are issued by the Application services that best understand their meaning (acceptance of configuration, registration, the reading side of Recordings). This holds only numbering, retention, and the read port.
/// Not cleaned up when a run ends (not bundled in a Recording).
/// </remarks>
internal sealed class NoticeStore(ILogger<NoticeStore> logger, DebuggerHostOptions options, TimeProvider timeProvider)
{
    private readonly ILogger _log = logger;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly int _capacity = options.NoticeRetentionCount;

    // Protects: consistency between the numbering and the retained queue (the latest N).
    // Does not protect: raising Reported (outside the gate; subscribers restore the order by Sequence).
    private readonly Lock _gate = new();
    private readonly Queue<Notice> _retained = new();
    private readonly HashSet<(string Site, Guid? RunId)> _reportedInconsistencies = [];
    private long _nextSequence = 1;

    /// <summary>A Notice was issued. Raised on the thread of the issuer.</summary>
    public event Action<Notice>? Reported;

    /// <summary>Returns the latest N in ascending order of Sequence. Can be narrowed to only those after <paramref name="afterSequence"/> (0 for all).</summary>
    public IReadOnlyList<Notice> GetNotices(long afterSequence = 0)
    {
        lock (_gate)
        {
            return afterSequence <= 0 ? [.. _retained] : [.. _retained.Where(notice => notice.Sequence > afterSequence)];
        }
    }

    /// <summary>
    /// Reports an internal inconsistency of RTD itself as <see cref="NoticeKind.InternalInconsistency"/>. For the same place (<paramref name="site"/>) and the same run, issues only the first time
    /// (it can happen on every tick, so do not fill up the ring). true if issued. The caller leaves a log every time.
    /// </summary>
    [Governance.LeavesMark]
    public bool ReportInternalInconsistency(string site, string detail, Guid? runId = null, Guid? buildId = null, string? projectStableKey = null)
    {
        lock (_gate)
        {
            if (!_reportedInconsistencies.Add((site, runId)))
            {
                return false;
            }
        }

        Report(NoticeKind.InternalInconsistency, runId: runId, buildId: buildId, projectStableKey: projectStableKey, detail: $"{site}: {detail}");
        return true;
    }

    /// <summary>Issues one Notice (numbering, adding the real time, retention, event).</summary>
    [Governance.MarkSink]
    public Notice Report(
        NoticeKind kind,
        Guid? runId = null,
        Guid? buildId = null,
        string? projectStableKey = null,
        int? statementId = null,
        string? entryId = null,
        string? recordingId = null,
        long? revision = null,
        string? detail = null)
    {
        Notice notice;
        lock (_gate)
        {
            notice = new Notice(_nextSequence++, _timeProvider.GetUtcNow(), kind, runId, buildId, projectStableKey, statementId, entryId, recordingId, revision, detail);
            _retained.Enqueue(notice);
            while (_retained.Count > _capacity)
            {
                _retained.Dequeue();
            }
        }

        SafeEventRaiser.Raise(
            _log,
            () => Reported?.Invoke(notice),
            "NoticeReported callback failed: Sequence={Sequence}, Kind={Kind}",
            notice.Sequence, notice.Kind);
        return notice;
    }
}
