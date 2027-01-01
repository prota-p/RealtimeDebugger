using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Public;

namespace RealtimeDebugger.Observation.Infrastructure.Messaging;

/// <summary>The Access Token of this launch, and the file that passes it to tools.</summary>
/// <remarks>
/// The value is newly made on every launch (even if leaked, it becomes invalid on the next launch). The file is written after the observation port starts listening. If it were written earlier,
/// a second debugger that failed to start because the port is in use would break the file of the first, running one. The value is never written to the log.
/// </remarks>
internal sealed class AccessTokenStore(DebuggerHostOptions options, ILogger<AccessTokenStore> logger)
{
    private static readonly JsonSerializerOptions FileJsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    private readonly string _filePath = AccessToken.FilePath(options.Port);

    /// <summary>Contents of the Access Token file (`debugger-&lt;port&gt;.json`). Deleted when the debugger stops.</summary>
    /// <param name="Token">The value of this launch. Pass it with `Authorization: Bearer`. Do not paste it in chats, logs, or commits.</param>
    /// <param name="ControlApiUrl">Root URL of the Control API.</param>
    /// <param name="UiUrl">URL of the UI. null for a debugger without a UI (<c>--no-ui</c>).</param>
    /// <param name="Pid">Process id of the debugger that wrote it.</param>
    [Governance.ExternalShape]
    private sealed record AccessTokenFileRecord(string Token, string ControlApiUrl, string? UiUrl, int Pid);

    /// <summary>The value of this launch (base64url of 32 random bytes).</summary>
    public string Value { get; } = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    /// <summary>Writes the file. Writes to a temporary file and then replaces (so that readers do not read a partially written file).</summary>
    public void WriteFile()
    {
        var directory = Path.GetDirectoryName(_filePath)!;
        var temporaryPath = $"{_filePath}.{Environment.ProcessId}.tmp";
        var fileOptions = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (OperatingSystem.IsWindows())
        {
            // The default storage location (LocalApplicationData) inherits an ACL that only the owner can read.
            Directory.CreateDirectory(directory);
        }
        else
        {
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            fileOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using (var stream = new FileStream(temporaryPath, fileOptions))
        {
            JsonSerializer.Serialize(
                stream,
                new AccessTokenFileRecord(Value, $"http://127.0.0.1:{options.Port}/api", options.UiUrl, Environment.ProcessId),
                FileJsonOptions);
        }

        File.Move(temporaryPath, _filePath, overwrite: true);
        logger.LogInformation("Access token file: {Path}", _filePath);
    }

    /// <summary>Deletes the file this instance wrote. Does not delete the file of a debugger started later on the same port.</summary>
    public void DeleteFile()
    {
        try
        {
            if (File.Exists(_filePath) && File.ReadAllText(_filePath).Contains(Value, StringComparison.Ordinal))
            {
                File.Delete(_filePath);
            }
        }
#pragma warning disable RTD1801 // Cleanup of the stop. The value in a remaining file has become invalid together with this launch
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
#pragma warning restore RTD1801
        {
            // Even if it remains, the value has become invalid together with this launch.
            logger.LogWarning(ex, "Could not delete the access token file: {Path}", _filePath);
        }
    }
}
