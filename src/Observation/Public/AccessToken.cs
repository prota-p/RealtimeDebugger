using System.Security.Cryptography;
using System.Text;

namespace RealtimeDebugger.Observation.Public;

/// <summary>Storage location rules and matching for the Access Token that the debugger creates on each startup.</summary>
/// <remarks>
/// <para>
/// The Control API and UI endpoints let through only peers that know this value (the WebSocket for the debuggee does not check it). The debugger writes the value
/// to the file at <see cref="FilePath"/>, and tools of the same user (curl, AI, the development entry point) read it from there. The value itself is held by
/// <see cref="DebuggerHost.AccessToken"/>.
/// </para>
/// <para>
/// The file is JSON with <c>token</c>, <c>controlApiUrl</c>, <c>uiUrl</c> (null if there is no UI) and <c>pid</c>.
/// </para>
/// </remarks>
public static class AccessToken
{
    /// <summary>Environment variable that replaces the storage location of the file (for tests, and for startups that need a separate location).</summary>
    public const string DirectoryEnvironmentVariable = "RTD_TOKEN_DIR";

    /// <summary>Mark of the reason when the endpoint check rejected by token (value of <see cref="LocalOrigin.RejectedHeader"/>).</summary>
    public const string RejectedReason = "token";

    /// <summary>Storage location of the file. The default is under the user's profile (a place other users cannot read).</summary>
    public static string Directory()
        => Environment.GetEnvironmentVariable(DirectoryEnvironmentVariable) is { Length: > 0 } overridden
            ? overridden
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RealtimeDebugger");

    /// <summary>Name of the file (per Control API port).</summary>
    public static string FileName(int port) => $"debugger-{port}.json";

    /// <summary>Path of the file of the debugger listening on the Control API port.</summary>
    public static string FilePath(int port) => Path.Combine(Directory(), FileName(port));

    /// <summary>Whether the presented value matches. The comparison time is constant regardless of how many characters match.</summary>
    public static bool Matches(string expected, string? presented)
        => presented != null
           && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(presented));
}
