using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Tests.Fixtures.Observation;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Application;
using RealtimeDebugger.Observation.Application.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Tests.Unit.Observation.Support;

using RealtimeDebugger.Observation.Public.ObservationConfiguration;

namespace RealtimeDebugger.Tests.Unit.Observation;

/// <summary>The client disconnect handling of the orchestrator. Pins that the memo of judged bindings is cleaned up on disconnect, and that the bindings of all 3 kinds are reported again on reconnect.</summary>
public sealed class DebuggerRuntimeOrchestratorTests
{
    private const int ProcessId = 1234;
    private const string ProjectStableKey = ObservedProcessBuilder.DefaultProjectStableKey;

    [Fact]
    public async Task OnClientDisconnected_ShouldPruneJudgedBindings_ForAllObservationConfigurationKinds()
    {
        var ct = TestContext.Current.CancellationToken;
        var services = new ServiceCollection();
        services.AddRealtimeDebugger();
        await using var provider = services.BuildServiceProvider();

        var orchestrator = provider.GetRequiredService<DebuggerRuntimeOrchestrator>();
        var repository = provider.GetRequiredService<ProcessRepository>();
        var configuration = provider.GetRequiredService<ObservationConfigurationService>();

        var reportsByKind = new Dictionary<ObservationConfigurationKind, int>();
        configuration.BindingReported += report => reportsByKind[report.ObservationConfigurationKind] = reportsByKind.GetValueOrDefault(report.ObservationConfigurationKind) + 1;

        var clientId = Guid.NewGuid();
        var buildId = Guid.NewGuid();
        new ObservedProcessBuilder()
            .WithProcessId(ProcessId)
            .WithWebSocketClientId(clientId)
            .WithProject(buildId, statementCount: 10)
            .RegisterTo(repository);

        await configuration.PutSetAsync(
            Default((Row(ProjectStableKey, 3, "payload") with { Wait = Timeout.InfiniteTimeSpan }).OnBuilder()),
            ct);
        Assert.Equal((1, 1, 1), (reportsByKind[ObservationConfigurationKind.Tracepoint], reportsByKind[ObservationConfigurationKind.WatchExpression], reportsByKind[ObservationConfigurationKind.WaitPoint]));

        orchestrator.HandleClientDisconnected(clientId);

        // Reconnect with the same build → the bindings of all 3 kinds are reported again (= already pruned on disconnect).
        var reconnected = new ObservedProcessBuilder()
            .WithProcessId(ProcessId)
            .WithProject(buildId, statementCount: 10)
            .RegisterTo(repository);
        await configuration.ApplyObservationConfigurationAsync(reconnected.RunId, ct);

        Assert.Equal((2, 2, 2), (reportsByKind[ObservationConfigurationKind.Tracepoint], reportsByKind[ObservationConfigurationKind.WatchExpression], reportsByKind[ObservationConfigurationKind.WaitPoint]));
    }
}
