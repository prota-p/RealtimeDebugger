using System.Net;
using System.Net.Sockets;
using RealtimeDebugger.Observation.Public;

namespace RealtimeDebugger.Hosts.App;

/// <param name="AllowedOrigins">Origins of pages additionally allowed to use the UI endpoint (the outward origins of relays, in the form of <see cref="LocalOrigin.TryNormalize"/>. Separated by `;`. The UI's own localhost page is always allowed).</param>
/// <param name="RemoteDebuggeeListenAddresses">IP addresses of this PC on which the endpoint for debuggees also listens (separated by `;`. Loopback only by default).</param>
/// <param name="RootPath">Directory that holds `.rtd` (absolute path). If null, `.rtd` is searched upward from the current directory, then upward from the folder of the exe, and created if there is none (<see cref="DebuggerLocations.ChooseRtdRoot"/>).</param>
internal sealed record DebuggerAppOptions(
    bool NoUi = false,
    int Port = DebuggerCommandLine.DefaultPort,
    int UiPort = DebuggerCommandLine.DefaultUiPort,
    bool NoBrowser = false,
    string AllowedOrigins = "",
    string RemoteDebuggeeListenAddresses = "",
    string? RootPath = null);

/// <summary>Result of parsing the startup options. Exactly one of the values, showing the usage, or an error.</summary>
internal sealed record DebuggerCommandLineResult(DebuggerAppOptions? Options, bool HelpRequested, string? Error);

/// <remarks>Covered by linking the source into the Unit tests, so it does not depend on other types of the host.</remarks>
internal static class DebuggerCommandLine
{
    /// <summary>Default of Observation (WebSocket for debuggees and the Control API). Must match the default connection target of the debuggee.</summary>
    /// <remarks>The lower 5000s and lower 7000s are avoided because they conflict with the ASP.NET Core defaults (5000, 5001), the ports `dotnet new` assigns (5000 to 5300, 7000 to 7300) and AirPlay of macOS (5000, 7000).</remarks>
    public const int DefaultPort = 5700;

    /// <summary>Default of the UI. For the same reason as the default of Observation, avoids the range that Web apps being debugged tend to use.</summary>
    public const int DefaultUiPort = 5710;

    public const string Usage = """
        Usage: rtd [options]

          --no-ui                     Run without the browser UI (observation and Control API only)
          --port <n>                  Port for debuggees and the Control API (default 5700)
          --ui-port <n>               Port for the browser UI, bound to localhost (default 5710)
          --no-browser                Do not open the browser on startup
          --allowed-origin <origin>   Also accept the UI being opened at this origin (repeatable;
                                      the start of the address a relay such as `tailscale serve`
                                      shows in the browser, e.g. https://mypc.example.ts.net)
          --accept-remote-debuggees <address>
                                      Also listen for debuggees on this IP address of this PC
                                      (repeatable; e.g. its tailnet address, not 0.0.0.0;
                                      default: loopback only)
          --root <dir>                Directory that holds .rtd (configuration and recordings;
                                      default: the nearest .rtd above the current directory,
                                      then above the executable; if there is none, it is
                                      created at the root of the git repository, or next to
                                      the solution in the current directory)
          -h, --help                  Show this help
        """;

    public static DebuggerCommandLineResult Parse(IReadOnlyList<string> args)
    {
        var options = new DebuggerAppOptions();
        var allowedOrigins = new List<string>();
        var remoteDebuggeeListenAddresses = new List<string>();

        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "-h" or "--help":
                    return new DebuggerCommandLineResult(null, HelpRequested: true, Error: null);
                case "--no-ui":
                    options = options with { NoUi = true };
                    break;
                case "--no-browser":
                    options = options with { NoBrowser = true };
                    break;
                case "--accept-remote-debuggees":
                    if (i + 1 >= args.Count || !TryParseListenAddress(args[i + 1], out var address))
                    {
                        return Failure("--accept-remote-debuggees requires an IP address of this PC to listen on (for example its tailnet address; not a name, and not 0.0.0.0 or ::).");
                    }

                    i++;
                    remoteDebuggeeListenAddresses.Add(address);
                    break;
                case "--port" or "--ui-port":
                    var name = args[i];
                    if (i + 1 >= args.Count || !TryParsePort(args[i + 1], out var port))
                    {
                        return Failure($"{name} requires a port number (1-65535).");
                    }

                    i++;
                    options = name == "--port" ? options with { Port = port } : options with { UiPort = port };
                    break;
                case "--allowed-origin":
                    if (i + 1 >= args.Count || !TryParseAllowedOrigin(args[i + 1], out var allowedOrigin))
                    {
                        return Failure(
                            "--allowed-origin requires the origin the UI is opened at through a relay: http:// or https://, a name, and a port if the address shows one "
                            + "(for example https://mypc.example.ts.net; without a path or wildcard, and not a localhost name).");
                    }

                    i++;
                    allowedOrigins.Add(allowedOrigin);
                    break;
                case "--root":
                    // Accepts only an existing directory, so that `.rtd` is not silently created in a mistyped location.
                    if (i + 1 >= args.Count || args[i + 1].StartsWith('-') || !Directory.Exists(args[i + 1]))
                    {
                        return Failure("--root requires an existing directory.");
                    }

                    i++;
                    options = options with { RootPath = Path.GetFullPath(args[i]) };
                    break;
                default:
                    return Failure($"Unknown option: {args[i]}");
            }
        }

        // Without the UI, the UI port is not opened, so an overlap does not matter.
        if (!options.NoUi && options.Port == options.UiPort)
        {
            return Failure($"--port and --ui-port must differ (both {options.Port}).");
        }

        options = options with
        {
            AllowedOrigins = string.Join(';', allowedOrigins),
            RemoteDebuggeeListenAddresses = string.Join(';', remoteDebuggeeListenAddresses),
        };
        return new DebuggerCommandLineResult(options, HelpRequested: false, Error: null);
    }

    private static DebuggerCommandLineResult Failure(string error) => new(null, HelpRequested: false, error);

    private static bool TryParsePort(string text, out int port) =>
        int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out port)
        && port is >= 1 and <= 65535;

    // Only an address written in full: a name would resolve differently from launch to launch, and the unspecified addresses would listen on all interfaces.
    // An IPv4 address needs its 4 parts, because the parser also reads `100` as 0.0.0.100.
    private static bool TryParseListenAddress(string text, out string address)
    {
        address = string.Empty;
        if (!IPAddress.TryParse(text, out var parsed)
            || parsed.Equals(IPAddress.Any)
            || parsed.Equals(IPAddress.IPv6Any)
            || (parsed.AddressFamily == AddressFamily.InterNetwork && text.Count(c => c == '.') != 3))
        {
            return false;
        }

        address = parsed.ToString();
        return true;
    }

    // An origin as the address bar shows it (one trailing `/` is what copying it gives). Not `*`: Host filtering reads the name as a wildcard, which would accept every Host.
    // Not a localhost name: the UI's own page is always allowed, and any other port of localhost is a page that must not reach the UI.
    private static bool TryParseAllowedOrigin(string text, out string origin)
    {
        origin = string.Empty;
        if (text.Contains('*') || text.Contains(';') || text.Any(char.IsWhiteSpace))
        {
            return false;
        }

        var value = text.EndsWith('/') ? text[..^1] : text;
        return LocalOrigin.TryNormalize(value, out origin) && !LocalOrigin.IsLocalHostName(new Uri(origin).Host);
    }
}
