namespace RealtimeDebugger.Observation.Application.Session;

/// <summary>Physical IO port for the session output (`.rtd/session/`).</summary>
/// <remarks>So that readers (AI) never see anything half-written, the adapter replaces files atomically (temp + rename).</remarks>
internal interface ISessionFileWriter
{
    /// <summary>Initializes the session directory to an empty state (if it exists, deletes it with its content and recreates it).</summary>
    Task InitializeSessionDirectoryAsync(string sessionDirectory, CancellationToken cancellationToken);

    /// <summary>Creates the parent directory, and writes the whole file by atomic replacement.</summary>
    Task WriteFileAtomicAsync(string filePath, string content, CancellationToken cancellationToken);

    /// <summary>Creates the parent directory, and appends to the end of the file (for chunks of append logs; not a replacement).</summary>
    Task AppendFileAsync(string filePath, string content, CancellationToken cancellationToken);

    /// <summary>Deletes a file (does nothing if it does not exist; for rotation of trace-log chunks).</summary>
    Task DeleteFileAsync(string filePath, CancellationToken cancellationToken);
}
