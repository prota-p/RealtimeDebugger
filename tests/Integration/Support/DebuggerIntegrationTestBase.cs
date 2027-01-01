using RealtimeDebugger.Tests.Harness.Debuggee;

[assembly: RealtimeDebugger.Tests.Integration.Support.IntegrationDiagnosticsAttribute]

namespace RealtimeDebugger.Tests.Integration.Support;

// DebuggeeIntegrationCollections in Harness has the names and ports of the collections. xUnit looks for the definitions in the same assembly, so they are placed here.

[CollectionDefinition(DebuggeeIntegrationCollections.A)]
public sealed class DebuggeeIntegrationCollectionA;

[CollectionDefinition(DebuggeeIntegrationCollections.B)]
public sealed class DebuggeeIntegrationCollectionB;

[CollectionDefinition(DebuggeeIntegrationCollections.C)]
public sealed class DebuggeeIntegrationCollectionC;

[CollectionDefinition(DebuggeeIntegrationCollections.D)]
public sealed class DebuggeeIntegrationCollectionD;

/// <summary>
/// The collection that runs pack, restore and build inside tests. It runs alone after all parallel collections finish
/// (if a build takes the CPU, waiting for the debuggee startup in other parallel tests gets close to the limit).
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class DotnetBuildingCollection
{
    public const string Name = "DotnetBuilding";
}


/// <summary>
/// Base of the integration tests that start a real debuggee. Starts and disposes a DebuggerTestFixture (server + client) for each test.
/// Tests that operate the broker directly (DebuggerLifecycleTests) do not use this base.
/// </summary>
public abstract class DebuggerIntegrationTestBase : IAsyncLifetime
{
    private DebuggerTestFixture? _fixture;

    private protected DebuggerTestFixture Fixture =>
        _fixture ?? throw new InvalidOperationException("Fixture is not initialized.");

    public async ValueTask InitializeAsync()
    {
        _fixture = new DebuggerTestFixture();
        await _fixture.StartAsync(TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (_fixture != null)
        {
            await _fixture.DisposeAsync();
        }
    }
}
