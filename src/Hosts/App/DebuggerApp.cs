using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RealtimeDebugger.Hosts.App.Components;
using RealtimeDebugger.Hosts.App.Services;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.UI.Public;
using Serilog;
using Serilog.Events;

namespace RealtimeDebugger.Hosts.App;

/// <summary>Assembly of the debugger. Whether there is a UI is a startup option, and the assembly is in one place (with UI, <c>--no-ui</c> and tests all go through here).</summary>
internal sealed class DebuggerApp
{
    private readonly IHost _host;
    private readonly DebuggerAppOptions _options;
    private readonly ScreenCaptureLoad _screenCapture;
    private readonly string? _logFile;
    private bool _stopped;

    private DebuggerApp(IHost host, DebuggerAppOptions options, ScreenCaptureLoad screenCapture, string? logFile)
    {
        _host = host;
        _options = options;
        _screenCapture = screenCapture;
        _logFile = logFile;
    }

    /// <summary>URL of the UI. null with <c>--no-ui</c>.</summary>
    public string? UiUrl => UiUrlOf(_options);

    // Some people open it from another name with --allowed-origin, but the base is fixed to localhost (Focus Links of the Control API have the same base. The main use is AI and human on the same PC).
    internal static string? UiUrlOf(DebuggerAppOptions options) => options.NoUi ? null : $"http://localhost:{options.UiPort}/";

    /// <param name="configureServices">Replacement of registrations (tests put in fakes). Called after the default registrations.</param>
    /// <param name="configureLogging">Replacement of the log destination (tests send it to a diagnostic buffer). Console + File if null.</param>
    public static DebuggerApp Create(
        DebuggerAppOptions options,
        Action<IServiceCollection>? configureServices = null,
        Action<ILoggingBuilder>? configureLogging = null)
    {
        if (options.NoUi)
        {
            var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
            var logFile = ConfigureLogging(builder.Logging, configureLogging);
            var screenCapture = AddObservation(builder.Services, options);
            configureServices?.Invoke(builder.Services);
            return new DebuggerApp(builder.Build(), options, screenCapture, logFile);
        }

        // The arguments are already parsed, so they are not passed to ASP.NET Core. The content root is the folder of the exe (for a dotnet tool, different from the working directory).
        // The application name decides the name of the static asset manifest (<application name>.staticwebassets.*.json). It is fixed to the host's own name, not the entry assembly
        // (the test exe in tests), so the same manifest is read even when started inside a test process.
        var webBuilder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory,
            ApplicationName = typeof(DebuggerApp).Assembly.GetName().Name,
        });
#if DEBUG
        // Detects a wiring mistake that resolves a scoped service (FocusState) from the root, by failing at run time.
        webBuilder.Host.UseDefaultServiceProvider(o =>
        {
            o.ValidateScopes = true;
            o.ValidateOnBuild = true;
        });
#endif
        // Serves the static assets of the RCL (_content/) from the build output. In publish output there is no manifest and this does nothing.
        webBuilder.WebHost.UseStaticWebAssets();
        // The UI endpoint is localhost only. From outside, go through a tool that relays to localhost (tailscale serve etc.).
        webBuilder.WebHost.ConfigureKestrel(kestrel => kestrel.ListenLocalhost(options.UiPort));
        webBuilder.Services.Configure<HostOptions>(host => host.ShutdownTimeout = DebuggerAppTimeouts.UiShutdown);
        // The Host header may only be a localhost name or the name of an --allowed-origin (the relay) (400 if it does not match). Closes DNS rebinding, which makes another name point to localhost.
        // The Web defaults place the Host filtering middleware first, so only the list of allowed hosts is given.
        webBuilder.Services.Configure<HostFilteringOptions>(filtering =>
        {
            filtering.AllowedHosts = UiAllowedHosts(options);
            filtering.AllowEmptyHosts = false;
        });
        var webLogFile = ConfigureLogging(webBuilder.Logging, configureLogging);

        var capture = AddObservation(webBuilder.Services, options);
        webBuilder.Services.AddDebuggerUi();
        // The host provides environment-dependent implementations (the RCL does not know the file system).
        webBuilder.Services.AddSingleton<ISourceFileReader, FileSystemSourceFileReader>();
        webBuilder.Services.AddRazorComponents().AddInteractiveServerComponents();
        configureServices?.Invoke(webBuilder.Services);

        var app = webBuilder.Build();
        // A UI endpoint that has begun stopping rejects new requests. The browser immediately reconnects to the circuit that SignalR closed at the start of the stop,
        // and if that were accepted, stopping Kestrel would not finish until the grace period (DebuggerAppTimeouts.UiShutdown) is used up.
        var stopping = app.Lifetime.ApplicationStopping;
        app.Use((context, next) =>
        {
            if (stopping.IsCancellationRequested)
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                return Task.CompletedTask;
            }

            return next(context);
        });
        // Rejects requests from pages of other sites (WebSocket of the circuit, client-log) and requests without the Access Token, and adds a CSP to responses.
        var accessToken = app.Services.GetRequiredService<DebuggerHost>().AccessToken;
        var accessLogger = app.Services.GetRequiredService<ILogger<UiPortAccessPolicy>>();
        app.Use(new UiPortAccessPolicy(UiAllowedOrigins(options), options, accessToken, accessLogger).EnforceAsync);
        app.UseAntiforgery();
        app.MapStaticAssets();
        BrowserConsoleLog.Map(app);
        // The CSP of UiPortAccessPolicy has the frame protection (frame-ancestors), so Blazor's default CSP line is not added (no duplication).
        app.MapRazorComponents<HostPage>().AddInteractiveServerRenderMode(o => o.ContentSecurityFrameAncestorsPolicy = null);

        return new DebuggerApp(app, options, capture, webLogFile);
    }

    /// <summary>Origins of <c>--allowed-origin</c> (in the form of <see cref="LocalOrigin.TryNormalize"/>).</summary>
    internal static string[] UiAllowedOrigins(DebuggerAppOptions options)
        => options.AllowedOrigins.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// Host header names the UI endpoint accepts. Adds the names of <c>--allowed-origin</c> to the default localhost names. The port is not looked at:
    /// a relay may rewrite Host, and the name alone closes DNS rebinding.
    /// </summary>
    internal static List<string> UiAllowedHosts(DebuggerAppOptions options)
    {
        List<string> hosts = [.. LocalOrigin.LocalHostNames];
        hosts.AddRange(UiAllowedOrigins(options).Select(origin => new Uri(origin).Host).Distinct(StringComparer.OrdinalIgnoreCase));
        return hosts;
    }

    /// <summary>Guidance on how to stop, written directly to the terminal at startup (so that it is not buried in log lines). With a UI, it first says that the debugger itself remains after the tab is closed.</summary>
    internal static string StopNotice(bool noUi) => noUi
        ? "To stop the debugger: press Ctrl+C here, or POST /api/shutdown."
        : "The debugger keeps running after you close the browser tab. To stop it: press Ctrl+C here, or press Stop in the UI toolbar (or POST /api/shutdown).";

    /// <summary>Starts and runs until Ctrl+C (or the host stops). Returns the exit code.</summary>
    public async Task<int> RunAsync()
    {
        var logger = Logger();

        try
        {
            await StartAsync();
        }
        catch (Exception ex) when (ex is PortInUseException or ListenAddressUnavailableException)
        {
            logger.LogError("{Message}", ex.Message);
            return 1;
        }

        logger.LogInformation(
            "Observation: ws://localhost:{Port}/ws (debuggees{Remote}), http://localhost:{Port}/api (Control API)",
            _options.Port,
            _options.RemoteDebuggeeListenAddresses.Length > 0 ? $", also listening on {_options.RemoteDebuggeeListenAddresses.Replace(";", ", ")} for remote machines" : string.Empty,
            _options.Port);
        if (UiUrl is { } url)
        {
            logger.LogInformation("UI: {Url}", url);
            // The Access Token is passed to the browser in the URL to open. Only the URL without the value goes to the log, and the URL with the value goes only to the terminal.
            var accessToken = _host.Services.GetRequiredService<DebuggerHost>().AccessToken;
            BrowserLauncher.WriteUrlToTerminal(url, accessToken, AccessToken.FilePath(_options.Port), Console.Out, Console.IsOutputRedirected);
            if (!_options.NoBrowser)
            {
                BrowserLauncher.Open(url, accessToken, logger);
            }
        }

        Console.Out.WriteLine();
        Console.Out.WriteLine(StopNotice(_options.NoUi));
        Console.Out.WriteLine();
        await _host.WaitForShutdownAsync();
        await DisposeHostAsync();
        return 0;
    }

    /// <summary>
    /// Opens the endpoints and returns (does not open the browser). If a port is in use, stops and discards what was started, then throws <see cref="PortInUseException"/>
    /// (<see cref="ListenAddressUnavailableException"/> if an address for remote debuggees is not an address of this PC).
    /// </summary>
    /// <remarks>Tests repeatedly start a host in one process and discard it with <see cref="StopAsync"/>.</remarks>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_logFile != null)
        {
            Logger().LogInformation("Log file: {LogFile}", _logFile);
        }

        _screenCapture.Log(Logger());
        var rtdRoot = _host.Services.GetRequiredService<DebuggerHost>().RtdRoot;
        if (rtdRoot.IsAvailable)
        {
            PrepareRtdDirectory(rtdRoot.DirectoryPath!);
            RtdSkill.Refresh(rtdRoot.DirectoryPath!, RtdSkill.Content(), Logger());
        }
        else
        {
            // If it were disabled silently, an AI that reads the files would misread it as "nothing happened".
            Logger().LogWarning(
                "No .rtd directory was found above the current directory ({CurrentDirectory}) or the executable ({BaseDirectory}). Session output, configuration persistence, and Freeze are disabled. rtd creates .rtd itself when it is started inside a git repository or in the folder of a solution (.sln, .slnx). Start it there, or use --root <dir>.",
                Environment.CurrentDirectory,
                AppContext.BaseDirectory);
        }

        if (!_options.NoUi)
        {
            // Finish subscribing before the observation server starts to listen. In the reverse order, the connection event of a debuggee
            // that connects in that gap would be missed, and ticks would be known before the registration (remarks of ActivateDebuggerUi).
            _host.Services.ActivateDebuggerUi();
        }

        try
        {
            await _host.StartAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is PortInUseException or ListenAddressUnavailableException || PortInUseException.IsAddressInUse(ex))
        {
            // Observation has already started when the UI endpoint fails. Stop it so that the port does not remain.
            await StopAsync();
            if (ex is PortInUseException or ListenAddressUnavailableException)
            {
                throw;
            }

            throw new PortInUseException("--ui-port", _options.UiPort, ex);
        }
    }

    /// <summary>Closes the endpoints and discards (the UI endpoint stops first, Observation after). Does nothing from the second time on (can be called even after being discarded by a startup failure).</summary>
    public async Task StopAsync()
    {
        if (_stopped)
        {
            return;
        }

        _stopped = true;
        await _host.StopAsync();
        await DisposeHostAsync();
    }

    private void PrepareRtdDirectory(string directoryPath)
    {
        try
        {
            var preparation = RtdDirectory.Prepare(directoryPath);
            if (preparation.DirectoryCreated)
            {
                Logger().LogInformation("Created {Path} (settings and session output of this repository; git ignores its contents).", directoryPath);
            }

            if (preparation.WrittenMarkerPath is { } marker)
            {
                Logger().LogInformation(
                    "Instrumentation is on for Debug builds of the projects that reference the package RealtimeDebugger.Instrumentation. To turn it off, set RtdbAuto to false in {Path}.",
                    marker);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Observation works without it, so startup continues.
            Logger().LogWarning(ex, "Could not prepare {Path}. Builds are not instrumented unless they are requested with -p:RtdbInstrument=true.", directoryPath);
        }
    }

    private Microsoft.Extensions.Logging.ILogger Logger() =>
        _host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("RealtimeDebugger");

    // Not a synchronous Dispose, because there are singletons with asynchronous disposal, such as DebuggerHost.
    private async ValueTask DisposeHostAsync()
    {
        if (_host is IAsyncDisposable asyncDisposable)
        {
            await asyncDisposable.DisposeAsync();
        }
        else
        {
            _host.Dispose();
        }
    }

    private static ScreenCaptureLoad AddObservation(IServiceCollection services, DebuggerAppOptions options)
    {
        services.AddRealtimeDebugger(o =>
        {
            o.Port = options.Port;
            o.RemoteDebuggeeListenAddresses = [.. options.RemoteDebuggeeListenAddresses.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(IPAddress.Parse)];
            o.RtdRootPath = options.RootPath ?? FindRtdRoot();
            o.UiUrl = UiUrlOf(options);
        });
        // Registered before the UI endpoint (the host's Web server). Observation starts first, and the UI stops first.
        services.AddHostedService<ObservationServerHostedService>();

        try
        {
            return new ScreenCaptureLoad(ScreenCaptureLoader.TryAdd(services), null);
        }
        catch (Exception ex)
        {
            // Only capture is unavailable and observation works, so startup continues.
            return new ScreenCaptureLoad(null, ex);
        }
    }

    private static string? FindRtdRoot() =>
        DebuggerLocations.ChooseRtdRoot(Environment.CurrentDirectory, AppContext.BaseDirectory);

    /// <summary>The part of a log line after the time. <c>{Exception}</c> is not used: it writes control characters in the exception text as is.</summary>
    internal const string LogEventTemplate =
        " [{Level:u3}] {SourceContext} {Message:lj}{NewLine}{" + LogControlCharacterEscaper.ExceptionTextProperty + "}";

    /// <returns>Path of the log file. null when the destination was replaced.</returns>
    private static string? ConfigureLogging(ILoggingBuilder logging, Action<ILoggingBuilder>? configureLogging)
    {
        if (configureLogging != null)
        {
            logging.ClearProviders();
            configureLogging(logging);
            return null;
        }

        // UI operations and drawing are also subject to diagnosis, so in addition to the terminal Console there is a File sink that always remains
        // (it is the debugger's own log and is not mixed into .rtd/, where facts of the debuggee are stored). The terminal is from Information (host.md「App（デバッガ）」).
        var logFile = DebuggerLocations.PrepareLogFile(DebuggerLocations.LogDirectory(), DateTime.Now);
        var serilogLogger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            // Blazor writes a Debug log per render and ASP.NET Core writes Information per request, so our own logs would be buried.
            .MinimumLevel.Override("Microsoft", LogEventLevel.Information)
            .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
            .Enrich.FromLogContext()
            // Newlines and escape sequences in strings stated by the debuggee are not written as is to the terminal and the file.
            .Enrich.With(new LogControlCharacterEscaper())
            .WriteTo.Console(
                restrictedToMinimumLevel: LogEventLevel.Information,
                outputTemplate: "{Timestamp:HH:mm:ss.fff}" + LogEventTemplate)
            .WriteTo.File(
                logFile,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff}" + LogEventTemplate)
            .CreateLogger();

        logging.ClearProviders();
        logging.AddSerilog(serilogLogger, dispose: true);
        return logFile;
    }

    /// <summary>Result of loading the capture. It is registered before the logger exists, so the result is held and written at startup.</summary>
    private sealed record ScreenCaptureLoad(string? LoadedFrom, Exception? Error)
    {
        public void Log(Microsoft.Extensions.Logging.ILogger logger)
        {
            if (Error != null)
            {
                logger.LogWarning(Error, "Screenshot capture could not be loaded. Screenshots are disabled.");
            }
            else if (LoadedFrom != null)
            {
                logger.LogInformation("Screenshot capture loaded: {Path}", LoadedFrom);
            }
            else
            {
                logger.LogInformation("Screenshot capture is not available on this platform. Screenshots are disabled.");
            }
        }
    }
}
