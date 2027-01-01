using RealtimeDebugger.Observation.Application.Files;

namespace RealtimeDebugger.Observation.Application.Recording;

/// <summary>Physical IO port for Recordings (`.rtd/recordings/`). Freeze only writes from memory (the Capture of the Flight Recorder) and never reads files back.</summary>
internal interface IRecordingStore
{
    /// <summary>Creates a directory named baseName under the recordings root. If it already exists, makes it unique with a suffix starting from "_2", and returns the path actually created.</summary>
    Task<string> CreateRecordingDirectoryAsync(string recordingsRoot, string baseName, CancellationToken cancellationToken);

    /// <summary>Creates the parent directory and writes the file (a Recording is written once at Freeze and is immutable afterwards).</summary>
    Task WriteFileAsync(string filePath, string content, CancellationToken cancellationToken);

    /// <summary>Enumerates the names of the directories directly under the recordings root (empty if there is no root). The caller judges the completion marker (recording-info.json).</summary>
    IReadOnlyList<string> EnumerateRecordingDirectoryNames(string recordingsRoot);

    /// <summary>
    /// Deletes one directory directly under the recordings root, with everything in it. false if there is no such directory.
    /// <paramref name="directoryName"/> is one of the names <see cref="EnumerateRecordingDirectoryNames"/> returned (the caller checks). Links inside are removed, never followed.
    /// </summary>
    bool DeleteRecordingDirectory(string recordingsRoot, string directoryName);

    /// <summary>Reads the file. Missing if it does not exist; TooLarge without reading if its size exceeds <paramref name="maxBytes"/> (Recordings are handed over between people, so the size is not trusted).</summary>
    Task<ReadResult<string>> ReadFileAsync(string filePath, long maxBytes, CancellationToken cancellationToken);
}
