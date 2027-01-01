using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace RealtimeDebugger.Hosts.App.Services;

/// <summary>Sends JavaScript failures in the browser (uncaught exceptions, <c>console.error</c> / <c>console.warn</c>) to the debugger's own log.</summary>
/// <remarks>
/// In Blazor Server, failures on the JS side never appear in the server log. Hitting "the log is clean but the screen does not appear" when checking on the real app turns the diagnosis
/// into a binary search, so they are gathered into one endpoint. The sender is <c>client-log.js</c>, loaded by HostPage.
/// Only a JSON body is accepted (rejects <c>text/plain</c> and forms, which pages of other sites can send without a preflight. The origin is
/// checked first by the Origin check of <see cref="UiPortAccessPolicy"/>). Written to the log repacked into one line of JSON (so that newlines cannot make fake lines).
/// </remarks>
internal static class BrowserConsoleLog
{
    /// <summary>Path of the receiving endpoint placed on the UI endpoint.</summary>
    public const string Path = "/_rtd/client-log";

    // Limit of one entry. Large enough for a stack trace, and small enough that a runaway loop does not fill everything up.
    private const int MaxBodyChars = 8 * 1024;

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(Path, async (HttpContext http, ILoggerFactory loggers) =>
        {
            if (!http.Request.HasJsonContentType())
            {
                UiPortAccessPolicy.Reject(http, StatusCodes.Status415UnsupportedMediaType, "content-type");
                return Results.Empty;
            }

            using var reader = new StreamReader(http.Request.Body);
            var buffer = new char[MaxBodyChars];
            var length = await reader.ReadBlockAsync(buffer, http.RequestAborted);
            Write(loggers.CreateLogger("RealtimeDebugger.Browser"), new string(buffer, 0, length));
            return Results.NoContent();
        });
    }

    /// <summary>Uncaught exceptions are Error, <c>console.error</c> is Error, and <c>console.warn</c> is Warning. Unreadable JSON is not discarded either but written as Warning.</summary>
    /// <remarks>All are written as one line of JSON (readable JSON is repacked, and an unreadable body is made a JSON string with newlines escaped).</remarks>
    internal static void Write(ILogger logger, string body)
    {
        var (kind, json) = Parse(body);
        switch (kind)
        {
            case "error" or "unhandledrejection":
                logger.LogError("Browser exception: {Event}", json);
                break;
            case "console.error" or "csp":
                logger.LogError("Browser console: {Event}", json);
                break;
            default:
                logger.LogWarning("Browser console: {Event}", json);
                break;
        }
    }

    private static (string? Kind, string OneLineJson) Parse(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            var kind = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.String
                ? k.GetString()
                : null;
            return (kind, JsonSerializer.Serialize(root));
        }
        catch (JsonException)
        {
            return (null, JsonSerializer.Serialize(body));
        }
    }
}
