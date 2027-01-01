using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Tests.Harness;

namespace RealtimeDebugger.Tests.Integration.ControlApi;

/// <summary>
/// The logs of the server inside Observation (the ASP.NET Core framework) go to the factory passed by the embedding host
/// (only the outermost host decides the output destination; the governance rule <c>Arch.Logging.OutputIsOwnedByHost</c> checks that the default destinations are removed).
/// </summary>
[Trait("Category", "Integration")]
public sealed class ServerLogOutputTests
{
    private const int Port = TestPorts.ServerLogOutput;

    [Fact]
    public async Task FrameworkLogs_ShouldGoToHostLoggerFactory_AndLeaveItUsableAfterStop()
    {
        var provider = new CapturingLoggerProvider();
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Information).AddProvider(provider));
        services.AddRealtimeDebugger(options => options.Port = Port);
        await using var serviceProvider = services.BuildServiceProvider();
        var host = serviceProvider.GetRequiredService<DebuggerHost>();
        var loggerFactory = serviceProvider.GetRequiredService<ILoggerFactory>();

        await host.StartAsync(TestContext.Current.CancellationToken);
        using (var http = new HttpClient { BaseAddress = new Uri($"http://localhost:{Port}") })
        {
            // A request without the Access Token (401). The framework writes the start and end of a request at Information.
            await http.GetAsync("/api/runs", TestContext.Current.CancellationToken);
        }

        await host.DisposeAsync();

        // The per-request lines (framework categories) reach the host's factory. The host's level setting decides whether they are output.
        Assert.Contains(provider.Categories, category => category.StartsWith("Microsoft.AspNetCore.", StringComparison.Ordinal));
        // The start and stop guidance (Ctrl+C, environment, content root) belongs to the embedding host, and the server inside does not repeat it.
        Assert.DoesNotContain(provider.Messages, message => message.Contains("Press Ctrl+C", StringComparison.Ordinal));
        // The owner of the factory is the embedding host. Stopping the server inside does not dispose it (it would throw if disposed).
        loggerFactory.CreateLogger("after-stop").LogInformation("still usable");
        Assert.Contains("still usable", provider.Messages);
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<(string Category, string Message)> _entries = new();

        public IEnumerable<string> Categories => _entries.Select(entry => entry.Category);

        public IEnumerable<string> Messages => _entries.Select(entry => entry.Message);

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, _entries);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(string category, ConcurrentQueue<(string Category, string Message)> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                entries.Enqueue((category, formatter(state, exception)));
        }
    }
}
