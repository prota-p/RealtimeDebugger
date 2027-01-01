using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Tests.Unit.Observation.Support;

namespace RealtimeDebugger.Tests.Unit.Observation.Registration;

public sealed class ProcessRepositoryTests
{
    private const int ProcessId = 1234;
    private static readonly Guid RunId = Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444");

    [Fact]
    public void Unregister_ShouldRemoveProcess_WhenClientOwnsCurrentSession()
    {
        var repository = new ProcessRepository();
        var clientId = Guid.NewGuid();
        var process = CreateProcess(clientId);
        repository.Register(process, clientId);

        var terminated = repository.Unregister(clientId);

        Assert.Same(process, terminated);
        Assert.Null(repository.GetByRunId(RunId));
    }

    [Fact]
    public void Unregister_ShouldNotRemoveNewSession_WhenStaleClientDisconnects()
    {
        var repository = new ProcessRepository();
        var oldClientId = Guid.NewGuid();
        var newClientId = Guid.NewGuid();
        var oldSession = CreateProcess(oldClientId);
        var newSession = CreateProcess(newClientId);
        repository.Register(oldSession, oldClientId);
        // The same run is registered again on a new connection (a reconnect after a momentary disconnect; connection ≠ execution).
        repository.Register(newSession, newClientId);

        // The disconnect of the old connection is detected. The owner in the ledger has moved to the new session, so nothing is removed.
        var staleResult = repository.Unregister(oldClientId);

        Assert.Null(staleResult);
        Assert.Same(newSession, repository.GetByRunId(RunId));

        // The disconnect of the new connection removes the new session as usual.
        var terminated = repository.Unregister(newClientId);
        Assert.Same(newSession, terminated);
        Assert.Null(repository.GetByRunId(RunId));
    }

    [Fact]
    public void Unregister_ShouldKeepBothRuns_WhenAnotherRunReusesProcessIdBeforeStaleDisconnectIsDetected()
    {
        var repository = new ProcessRepository();
        var oldClientId = Guid.NewGuid();
        var newClientId = Guid.NewGuid();
        var oldRun = CreateProcess(oldClientId);
        // Another run (the pid is reused). Runs are identified by run id, so even if it arrives before the disconnect of the old run is detected, it does not overwrite the old run.
        var newRunId = Guid.Parse("bbbbbbbb-1111-2222-3333-444444444444");
        var newRun = CreateProcess(newClientId, newRunId);
        repository.Register(oldRun, oldClientId);
        repository.Register(newRun, newClientId);

        Assert.Equal(2, repository.GetAll().Count());

        // Detecting the disconnect of the old connection removes only the old run and returns it as the target of the termination notification.
        Assert.Same(oldRun, repository.Unregister(oldClientId));
        Assert.Null(repository.GetByRunId(RunId));
        Assert.Same(newRun, repository.GetByRunId(newRunId));
    }

    // Register itself is under test, so registration to the repository is done in the test body.
    private static ObservedProcess CreateProcess(Guid webSocketClientId, Guid? runId = null) => new ObservedProcessBuilder()
        .WithProcessId(ProcessId)
        .WithRunId(runId ?? RunId)
        .WithWebSocketClientId(webSocketClientId)
        .Build();
}
