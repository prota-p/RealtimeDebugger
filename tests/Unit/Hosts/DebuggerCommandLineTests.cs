using RealtimeDebugger.Hosts.App;
using RealtimeDebugger.Instrumentation.Config;
using RealtimeDebugger.Observation.Public;

namespace RealtimeDebugger.Tests.Unit.Hosts;

/// <summary>
/// The debugger's startup options. Whether there is a UI is a startup option, and each entrance has its own port.
/// An unknown option is an error, not silently ignored (a typo must not start the debugger on the default port).
/// </summary>
public sealed class DebuggerCommandLineTests
{
    [Fact]
    public void Parse_ShouldUseDefaults_WhenNoArguments()
    {
        var result = DebuggerCommandLine.Parse([]);

        Assert.Equal(new DebuggerAppOptions(NoUi: false, Port: 5700, UiPort: 5710, NoBrowser: false), result.Options);
    }

    /// <summary>The 3 default ports are written separately. If only one of them changes, a debuggee left at the defaults cannot connect to the debugger.</summary>
    [Fact]
    public void DefaultPort_ShouldMatchObservationAndDebuggeeDefaults()
    {
        Assert.Equal(DebuggerCommandLine.DefaultPort, new DebuggerHostOptions().Port);
        Assert.Equal(DebuggerCommandLine.DefaultPort, new Uri(new ObservationChannelOptions().ServerUrl).Port);
    }

    [Fact]
    public void Parse_ShouldReadAllOptions()
    {
        var result = DebuggerCommandLine.Parse(["--no-browser", "--port", "6000", "--ui-port", "6100"]);

        Assert.Equal(new DebuggerAppOptions(NoUi: false, Port: 6000, UiPort: 6100, NoBrowser: true), result.Options);
    }

    /// <summary>
    /// Options for the exposure boundary: relay origins and the addresses to listen on for remote debuggees can be added by repeating the options,
    /// and the debuggee entrance opens to the outside only on the addresses stated explicitly.
    /// </summary>
    [Fact]
    public void Parse_ShouldReadAllowedOriginsAndRemoteDebuggeeListenAddresses()
    {
        var result = DebuggerCommandLine.Parse(
            ["--allowed-origin", "https://mypc.tailnet.ts.net", "--accept-remote-debuggees", "100.64.0.7", "--allowed-origin", "http://mypc.local:8080", "--accept-remote-debuggees", "fd7a:115c:a1e0::7"]);

        Assert.Equal(
            new DebuggerAppOptions(AllowedOrigins: "https://mypc.tailnet.ts.net:443;http://mypc.local:8080", RemoteDebuggeeListenAddresses: "100.64.0.7;fd7a:115c:a1e0::7"),
            result.Options);
    }

    /// <summary>
    /// The origin is held in one form however it is written: lower case, with the port (a browser omits the default port of the scheme, and a user may write it),
    /// and without the trailing <c>/</c> that copying from the address bar gives.
    /// </summary>
    [Theory]
    [InlineData("https://mypc.tailnet.ts.net", "https://mypc.tailnet.ts.net:443")]
    [InlineData("https://mypc.tailnet.ts.net:443", "https://mypc.tailnet.ts.net:443")]
    [InlineData("https://mypc.tailnet.ts.net/", "https://mypc.tailnet.ts.net:443")]
    [InlineData("HTTPS://MyPc.Tailnet.ts.net:8443", "https://mypc.tailnet.ts.net:8443")]
    [InlineData("http://mypc.local", "http://mypc.local:80")]
    [InlineData("http://100.64.0.7:8080", "http://100.64.0.7:8080")]
    public void Parse_ShouldNormalizeAllowedOrigin(string written, string expected)
    {
        var result = DebuggerCommandLine.Parse(["--allowed-origin", written]);

        Assert.Equal(new DebuggerAppOptions(AllowedOrigins: expected), result.Options);
    }

    /// <summary>
    /// The option cannot be given without an address, and the unspecified addresses are rejected: both would listen on every network the PC is on,
    /// which also reaches devices on the same LAN. A name or a shortened IPv4 address is not an address written in full.
    /// </summary>
    [Theory]
    [Trait("Threat", "ws-listen-address")]
    [InlineData("--accept-remote-debuggees")]
    [InlineData("--accept-remote-debuggees", "--no-ui")]
    [InlineData("--accept-remote-debuggees", "0.0.0.0")]
    [InlineData("--accept-remote-debuggees", "::")]
    [InlineData("--accept-remote-debuggees", "mypc.tailnet.ts.net")]
    [InlineData("--accept-remote-debuggees", "100")]
    public void Parse_ShouldFail_WhenRemoteDebuggeeAddressIsMissingUnspecifiedOrNotAnAddress(params string[] args)
    {
        var result = DebuggerCommandLine.Parse(args);

        Assert.Null(result.Options);
        Assert.Contains("--accept-remote-debuggees", result.Error);
    }

    /// <summary>
    /// Anything other than an origin (a name without a scheme, another scheme, a path, a query, user information, the next option) is an error and is not added to the allowed origins.
    /// A name without a scheme is not completed: which scheme and port the relay shows is what the option is for.
    /// </summary>
    [Theory]
    [InlineData("--allowed-origin")]
    [InlineData("--allowed-origin", "mypc.tailnet.ts.net")]
    [InlineData("--allowed-origin", "mypc.tailnet.ts.net:443")]
    [InlineData("--allowed-origin", "ftp://mypc.tailnet.ts.net")]
    [InlineData("--allowed-origin", "https://mypc.tailnet.ts.net/ui")]
    [InlineData("--allowed-origin", "https://mypc.tailnet.ts.net//")]
    [InlineData("--allowed-origin", "https://mypc.tailnet.ts.net?x=1")]
    [InlineData("--allowed-origin", "https://user@mypc.tailnet.ts.net")]
    [InlineData("--allowed-origin", "https://a.example;https://b.example")]
    [InlineData("--allowed-origin", "--no-ui")]
    public void Parse_ShouldFail_WhenAllowedOriginIsMissingOrNotAnOrigin(params string[] args)
    {
        var result = DebuggerCommandLine.Parse(args);

        Assert.Null(result.Options);
        Assert.Contains("--allowed-origin", result.Error);
    }

    /// <summary>A wildcard is not a name: Host filtering would accept every Host (or every name of a domain), and the Host check is what closes DNS rebinding.</summary>
    [Theory]
    [Trait("Threat", "ui-reach")]
    [InlineData("https://*")]
    [InlineData("https://*.ts.net")]
    [InlineData("https://mypc.*")]
    public void Parse_ShouldFail_WhenAllowedOriginIsAWildcard(string origin)
    {
        var result = DebuggerCommandLine.Parse(["--allowed-origin", origin]);

        Assert.Null(result.Options);
        Assert.Contains("--allowed-origin", result.Error);
    }

    /// <summary>
    /// A localhost name cannot be allowed: the UI's own page always passes, and any other port of localhost is a page that must not reach the UI
    /// (the browser attaches the cookie to its requests), so the option must not be a way to let one through.
    /// </summary>
    [Theory]
    [Trait("Threat", "ui-circuit")]
    [InlineData("http://localhost:5074")]
    [InlineData("https://localhost")]
    [InlineData("http://127.0.0.1:5074")]
    [InlineData("http://[::1]:5074")]
    public void Parse_ShouldFail_WhenAllowedOriginIsALocalhostName(string origin)
    {
        var result = DebuggerCommandLine.Parse(["--allowed-origin", origin]);

        Assert.Null(result.Options);
        Assert.Contains("--allowed-origin", result.Error);
    }

    /// <summary>The folder of `.rtd` can be stated explicitly and is held as an absolute path (the default is null = search upward from the current directory and the folder of the exe).</summary>
    [Fact]
    public void Parse_ShouldReadRootAsFullPath()
    {
        var existing = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var relative = Path.GetRelativePath(Directory.GetCurrentDirectory(), existing);

        Assert.Equal(new DebuggerAppOptions(RootPath: Path.GetFullPath(existing)), DebuggerCommandLine.Parse(["--root", relative]).Options);
        Assert.Null(DebuggerCommandLine.Parse([]).Options!.RootPath);
    }

    /// <summary>A directory that does not exist or a missing value is an error (`.rtd` must not be created in a mistyped folder).</summary>
    [Theory]
    [InlineData("--root")]
    [InlineData("--root", "--no-ui")]
    [InlineData("--root", "does-not-exist-7f3c")]
    public void Parse_ShouldFail_WhenRootIsMissingOrNotADirectory(params string[] args)
    {
        var result = DebuggerCommandLine.Parse(args);

        Assert.Null(result.Options);
        Assert.Contains("--root", result.Error);
    }

    [Fact]
    public void Parse_ShouldAllowSamePorts_WhenNoUi()
    {
        // Without the UI, the UI port is not opened, so overlapping with the default UI port is allowed
        var result = DebuggerCommandLine.Parse(["--no-ui", "--port", "5710"]);

        Assert.Equal(new DebuggerAppOptions(NoUi: true, Port: 5710, UiPort: 5710, NoBrowser: false), result.Options);
    }

    [Fact]
    public void Parse_ShouldFail_WhenPortsCollide()
    {
        var result = DebuggerCommandLine.Parse(["--ui-port", "5700"]);

        Assert.Null(result.Options);
        Assert.Contains("--ui-port", result.Error);
    }

    [Theory]
    [InlineData("--port")]
    [InlineData("--port", "abc")]
    [InlineData("--port", "0")]
    [InlineData("--port", "65536")]
    [InlineData("--port", "-1")]
    [InlineData("--ui-port", "+5100")]
    public void Parse_ShouldFail_WhenPortIsMissingOrInvalid(params string[] args)
    {
        var result = DebuggerCommandLine.Parse(args);

        Assert.Null(result.Options);
        Assert.Contains(args[0], result.Error);
    }

    [Fact]
    public void Parse_ShouldFail_WhenOptionIsUnknown()
    {
        var result = DebuggerCommandLine.Parse(["--no-ui", "--nobrowser"]);

        Assert.Null(result.Options);
        Assert.Contains("--nobrowser", result.Error);
    }

    [Theory]
    [InlineData("-h")]
    [InlineData("--help")]
    public void Parse_ShouldRequestHelp_EvenWithOtherOptions(string help)
    {
        var result = DebuggerCommandLine.Parse(["--no-ui", help, "--bogus"]);

        Assert.True(result.HelpRequested);
        Assert.Null(result.Error);
    }
}
