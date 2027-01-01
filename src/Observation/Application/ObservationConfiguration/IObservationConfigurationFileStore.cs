using RealtimeDebugger.Observation.Application.Files;

namespace RealtimeDebugger.Observation.Application.ObservationConfiguration;

/// <summary>Physical I/O port for the files of the Observation Sets.</summary>
internal interface IObservationConfigurationFileStore
{
    /// <summary>Lists only the files directly under the folder. Empty if the folder does not exist.</summary>
    Task<IReadOnlyList<string>> ListFilesAsync(string directoryPath, string extension, CancellationToken cancellationToken);

    /// <summary>Reads the full text of the file. <see cref="ReadStatus.Missing"/> if the file (or directory) does not exist.</summary>
    Task<ReadResult<string>> ReadAsync(string filePath, CancellationToken cancellationToken);

    /// <summary>Replaces the file atomically (temporary file + rename; readers never see a half-written file). Creates the parent directory.</summary>
    Task WriteAtomicAsync(string filePath, string content, CancellationToken cancellationToken);

    /// <summary>Does nothing if the file does not exist.</summary>
    Task DeleteAsync(string filePath, CancellationToken cancellationToken);
}
