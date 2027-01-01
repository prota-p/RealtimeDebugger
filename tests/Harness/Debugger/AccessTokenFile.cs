using System.Net.Http.Headers;
using System.Text.Json;

namespace RealtimeDebugger.Tests.Harness.Debugger;

/// <summary>
/// Reads the Access Token file that the debugger writes on every start (<c>&lt;storage location&gt;/debugger-&lt;port of the Control API&gt;.json</c>), and
/// reaches the Control API with <c>Authorization: Bearer</c> and the UI with <c>?token=</c>. Used by the tests and the development entry point (DevCli).
/// </summary>
/// <remarks>
/// <para>
/// Does not reference the product (Observation); reads only the documented form of the file (<c>.rtd/SKILL.md</c>) (the same position as curl and AI).
/// The storage location is the environment variable <see cref="DirectoryEnvironmentVariableName"/>, or <c>RealtimeDebugger/</c> under the user's LocalApplicationData if it is not set.
/// </para>
/// <para>The value is a secret. <see cref="ToString"/> does not output the value (so that it does not get into the last observed value of a failed wait, or into logs).</para>
/// </remarks>
public sealed class AccessTokenFile
{
    /// <summary>The environment variable that replaces the storage location (the same name as <c>AccessToken.DirectoryEnvironmentVariable</c> of the product).</summary>
    public const string DirectoryEnvironmentVariableName = "RTD_TOKEN_DIR";

    /// <summary>The name of the query in which the UI endpoint receives the value.</summary>
    public const string TokenQueryName = "token";

    private AccessTokenFile(string token, string controlApiUrl, string? uiUrl, int pid)
    {
        Token = token;
        ControlApiUrl = controlApiUrl;
        UiUrl = uiUrl;
        Pid = pid;
    }

    /// <summary>The Access Token of this start. Never output it to logs, terminals, or reports.</summary>
    public string Token { get; }

    /// <summary>The URL of the Control API (<c>http://127.0.0.1:&lt;port&gt;/api</c>).</summary>
    public string ControlApiUrl { get; }

    /// <summary>The URL of the UI. null with <c>--no-ui</c>.</summary>
    public string? UiUrl { get; }

    /// <summary>The process ID of the debugger that wrote the file.</summary>
    public int Pid { get; }

    /// <summary>The origin of the Control API endpoint (used for <see cref="HttpClient.BaseAddress"/>).</summary>
    public Uri ControlApiBaseAddress => new(new Uri(ControlApiUrl), "/");

    /// <summary>The URL that opens the UI (with <c>?token=</c>). Only pass it to a browser; never output it to terminals or logs. null if there is no UI.</summary>
    public string? UiUrlWithToken => UiUrl is { } url ? WithToken(url, Token) : null;

    public static string Directory()
        => Environment.GetEnvironmentVariable(DirectoryEnvironmentVariableName) is { Length: > 0 } overridden
            ? overridden
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RealtimeDebugger");

    /// <summary>The path of the file of the debugger that listens on the port of the Control API.</summary>
    public static string PathOf(int port) => Path.Combine(Directory(), $"debugger-{port}.json");

    /// <summary>Reads the file. null if it is absent or unreadable (in the middle of being rewritten, or of a different form).</summary>
    public static AccessTokenFile? TryRead(int port)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(PathOf(port)));
            var root = document.RootElement;
            if (root.TryGetProperty("token", out var token) && token.GetString() is { Length: > 0 } value
                && root.TryGetProperty("controlApiUrl", out var controlApiUrl) && controlApiUrl.GetString() is { } controlApi
                && root.TryGetProperty("uiUrl", out var uiUrl)
                && root.TryGetProperty("pid", out var pid) && pid.TryGetInt32(out var processId))
            {
                return new AccessTokenFile(value, controlApi, uiUrl.ValueKind == JsonValueKind.Null ? null : uiUrl.GetString(), processId);
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            // FileNotFoundException and DirectoryNotFoundException are IOExceptions.
            return null;
        }
    }

    /// <summary>Waits until the file exists and reads it (the limit of waits in tests is <see cref="TestTimeouts"/>).</summary>
    public static async Task<AccessTokenFile> WaitAsync(int port, CancellationToken ct)
        => (await TestWait.UntilAsync(() => TryRead(port), static file => file != null, $"the access token file for port {port} exists", ct))!;

    /// <summary>Waits until the file exists and creates an <see cref="HttpClient"/> that calls the Control API endpoint with the Bearer.</summary>
    public static async Task<HttpClient> CreateHttpClientAsync(int port, CancellationToken ct)
        => (await WaitAsync(port, ct)).CreateHttpClient();

    /// <summary>An <see cref="HttpClient"/> that calls the Control API endpoint with the Bearer (<see cref="HttpClient.BaseAddress"/> is the origin of the endpoint).</summary>
    public HttpClient CreateHttpClient(TimeSpan? timeout = null)
    {
        var http = new HttpClient { BaseAddress = ControlApiBaseAddress };
        if (timeout is { } limit)
        {
            http.Timeout = limit;
        }

        http.DefaultRequestHeaders.Authorization = AuthorizationHeader;
        return http;
    }

    public AuthenticationHeaderValue AuthorizationHeader => new("Bearer", Token);

    /// <summary>Adds the <c>token</c> query to the URL (keeps the other queries).</summary>
    public static string WithToken(string url, string token)
        => url + (url.Contains('?', StringComparison.Ordinal) ? "&" : "?") + TokenQueryName + "=" + Uri.EscapeDataString(token);

    /// <summary>
    /// A test assembly that starts hosts replaces the storage location at startup with a temporary folder per process (so as not to write to the person's LocalApplicationData).
    /// Because it is an environment variable, child processes started by the tests (the development entry point, the debugger) also use the same storage location.
    /// </summary>
    internal static void UseTemporaryDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "rtd-test-tokens-" + Environment.ProcessId);
        System.IO.Directory.CreateDirectory(directory);
        Environment.SetEnvironmentVariable(DirectoryEnvironmentVariableName, directory);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                System.IO.Directory.Delete(directory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // If the deletion fails, it only stays in the temporary folder (the value has become invalid together with the debugger that owns it).
            }
        };
    }

    /// <summary>Does not output the value.</summary>
    public override string ToString() => $"access token file of {ControlApiUrl} (pid {Pid})";
}
