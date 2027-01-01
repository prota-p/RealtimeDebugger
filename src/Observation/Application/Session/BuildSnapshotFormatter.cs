using System.Text.Json;
using RealtimeDebugger.Observation.Application.Files;
using RealtimeDebugger.Observation.Domain.Models.Processes;

namespace RealtimeDebugger.Observation.Application.Session;

/// <summary>The single owner of the schema of `builds/&lt;BuildId&gt;/build-snapshot.json` (the snapshot state), and of the vocabulary of the snapshot state (the same camelCase in the file and the index).</summary>
/// <remarks>
/// The snapshot state is always written (so that its absence is not read as "complete"). `missingFiles` are the files of the Map that are not in the snapshot (empty if complete).
/// `reason` is written only when the whole source is missing.
/// </remarks>
internal static class BuildSnapshotFormatter
{
    /// <summary>File name of the snapshot state (in the same build folder as the Map).</summary>
    public const string FileName = "build-snapshot.json";

    private static readonly JsonSerializerOptions SerializerOptions = AiReadableFileJson.IndentedOptions;

    /// <summary>`build-snapshot.json` (<see cref="BuildSnapshotState"/> written together with the identifier of the build).</summary>
    /// <param name="BuildId">Build of the snapshot.</param>
    /// <param name="Source"><see cref="BuildSnapshotState.Source"/>.</param>
    /// <param name="Reason"><see cref="BuildSnapshotState.Reason"/>. The field is present only when the whole is missing.</param>
    /// <param name="MissingFiles"><see cref="BuildSnapshotState.MissingSourceFiles"/>.</param>
    [Governance.ExternalShape]
    private sealed record BuildSnapshotRecord(Guid BuildId, BuildSnapshotSource Source, BuildSnapshotMissingReason? Reason, IReadOnlyList<string> MissingFiles);

    public static string Format(Guid buildId, BuildSnapshotState state)
        => JsonSerializer.Serialize(new BuildSnapshotRecord(buildId, state.Source, state.Reason, state.MissingSourceFiles), SerializerOptions) + "\n";

    /// <summary>Reads the snapshot state. Broken content, unknown vocabulary, or a missing field gives an unreadable result (the state is unknown).</summary>
    public static ReadResult<BuildSnapshotState> Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!RequiredJsonProperties.HasAll(document.RootElement, "buildId", "source", "missingFiles"))
            {
                return ReadResult<BuildSnapshotState>.Unreadable("build-snapshot.json does not have the shape the writer makes.");
            }

            // Unknown vocabulary is a JsonException (unreadable).
            var record = document.RootElement.Deserialize<BuildSnapshotRecord>(SerializerOptions);
            if (record is not { MissingFiles: not null } || record.MissingFiles.Any(file => file is null))
            {
                return ReadResult<BuildSnapshotState>.Unreadable("build-snapshot.json does not have the shape the writer makes.");
            }

            return ReadResult<BuildSnapshotState>.Read(new BuildSnapshotState(record.Source, record.Reason, record.MissingFiles));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return ReadResult<BuildSnapshotState>.Unreadable(ex.Message);
        }
    }
}
