namespace RealtimeDebugger.Observation.Public.Recording;

/// <summary>Result of Freeze. The absolute path of the created Recording directory, and a copy of its index (recording-info.json).</summary>
/// <remarks>Summary is the same type as <see cref="RecordingSummary"/> and matches what is obtained from the list. The reader can open the Recording with this id as is.</remarks>
public sealed record FreezeResult(string RecordingDirectory, RecordingSummary Summary);
