using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Harness;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Public;
using Serilog;

namespace RealtimeDebugger.Tests.Integration.Support;

/// <summary>Manages the DebuggerHost lifecycle for E2E tests.</summary>
internal sealed class DebuggerTestFixture : IAsyncDisposable
{
    private readonly DebuggerHost _client;
    private readonly IServiceProvider? _serviceProvider;
    private readonly bool _ownsServiceProvider;

    public DebuggerTestFixture(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;
        _ownsServiceProvider = false;
        _client = serviceProvider.GetRequiredService<DebuggerHost>();
    }

    /// <param name="port">The server port. If omitted, the port of the collection of the running test (<see cref="TestPorts.DebuggerServer"/>).</param>
    public DebuggerTestFixture(int? port = null, string? configurationRootPath = null)
    {
        var services = new ServiceCollection();

        // Keep recording at Debug level, but send it to the diagnostics buffer, not the console
        // (not shown in a successful run; output as failure diagnostics only on failure. See IntegrationDiagnostics).
        // The buffer is decided here (in the test context). Logs come from internal threads of the debugger, where the context cannot be looked up.
        var serilogLogger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .Enrich.FromLogContext()
            .WriteTo.Sink(new IntegrationDiagnosticsSink(IntegrationDiagnostics.Current))
            .CreateLogger();

        services.AddLogging(builder =>
        {
            builder.AddSerilog(serilogLogger, dispose: true);
        });

        services.AddRealtimeDebugger(config =>
        {
            config.Port = port ?? TestPorts.DebuggerServer;
            config.RtdRootPath = configurationRootPath;
        });

        _serviceProvider = services.BuildServiceProvider();
        _ownsServiceProvider = true;
        _client = _serviceProvider.GetRequiredService<DebuggerHost>();
    }

    public DebuggerHost Client => _client;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _client.StartAsync(cancellationToken: cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _client.DisposeAsync();

        if (_ownsServiceProvider && _serviceProvider is IAsyncDisposable asyncDisposable)
        {
            await asyncDisposable.DisposeAsync();
        }
        else if (_ownsServiceProvider && _serviceProvider is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }
}
