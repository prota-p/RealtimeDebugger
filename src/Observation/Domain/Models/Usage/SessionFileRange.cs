using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.Usage;

/// <summary>From where the session's trace-log of a project now remains (material for `Observation Usage`; replaced every time the writer opens a file).</summary>
/// <param name="From">Time at which the oldest remaining file was started.</param>
/// <param name="WindowTicks">Number of periods covered by the number of files kept.</param>
/// <param name="ShortenedBy">Reason it is shorter than the window. null if it is not shorter.</param>
[DomainRole(DomainRole.ValueObject)]
internal sealed record SessionFileRange(DateTimeOffset From, long WindowTicks, SeekBackShortenedBy? ShortenedBy);
