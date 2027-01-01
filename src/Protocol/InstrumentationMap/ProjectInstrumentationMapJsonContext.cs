using System.Text.Json.Serialization;

namespace RealtimeDebugger.Protocol.InstrumentationMap;

/// <summary>Compile-time JSON metadata for ProjectInstrumentationMap.</summary>
/// <remarks>
/// The rewriter is also built ahead of time, where reflection-based serialization does not fail but writes an empty object.
/// Written with indentation because humans diff and inspect the map as a build artifact. Does not affect compatibility on the reading side.
/// </remarks>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(ProjectInstrumentationMap))]
internal sealed partial class ProjectInstrumentationMapJsonContext : JsonSerializerContext
{
}
