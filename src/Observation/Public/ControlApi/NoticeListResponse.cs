using RealtimeDebugger.Observation.Public.Notices;

namespace RealtimeDebugger.Observation.Public.ControlApi;

/// <summary>Response of `GET /api/notices`. Ascending order of Sequence. `?after=&lt;sequence&gt;` returns only those after that number (incremental fetch).</summary>
/// <param name="Notices">The most recent Notices, a fixed number kept for the lifetime of the debugger (100 by default). Not cleared when a run ends (not included in Recordings).</param>
[Governance.ExternalShape]
public sealed record NoticeListResponse(IReadOnlyList<Notice> Notices);
