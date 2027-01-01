using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.Instrumentation;
using RealtimeDebugger.Instrumentation.Application.Registration;
using RealtimeDebugger.Tests.Unit.Instrumentation.Support;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Registration;

/// <summary>Pins down that the run id is assigned once (unchanged for the life of the process) and that the summary metadata is copied (allowing missing values, normalized).</summary>
public sealed class RunIdentityProviderTests
{
    [Fact]
    public void Current_ShouldReturnSameIdentity_AcrossCalls()
    {
        var provider = DebuggeeRuntimeGraphFactory.CreateRunIdentityProvider();

        var first = provider.Current;
        var second = provider.Current;

        Assert.NotEqual(Guid.Empty, first.RunId);
        Assert.Same(first, second);
    }

    [Fact]
    public void Current_ShouldReadUserLabel_FromEnvironmentVariable()
    {
        var provider = new RunIdentityProvider(
            new ManualTimeProvider(),
            environmentVariableReader: name =>
                name == RunIdentityProvider.UserLabelEnvironmentVariable ? "batch-run-7" : null,
            entryAssemblyNameReader: static () => "EntryAsm",
            currentProcessReader: static () => (Id: 4242, Name: "TestProcess"));

        var identity = provider.Current;

        Assert.Equal("batch-run-7", identity.UserLabel);
        Assert.Equal("EntryAsm", identity.EntryAssemblyName);
    }

    [Fact]
    public void Current_ShouldNormalizeAbsentMetadata_ToNull()
    {
        var provider = new RunIdentityProvider(
            new ManualTimeProvider(),
            environmentVariableReader: static _ => string.Empty,
            entryAssemblyNameReader: static () => null,
            currentProcessReader: static () => (Id: 4242, Name: "TestProcess"));

        var identity = provider.Current;

        Assert.Null(identity.UserLabel);
        Assert.Null(identity.EntryAssemblyName);
    }

    [Fact]
    public void Current_ShouldCopyProcessMetadata_WhenProcessApiIsAvailable()
    {
        var provider = new RunIdentityProvider(
            new ManualTimeProvider(),
            environmentVariableReader: static _ => null,
            entryAssemblyNameReader: static () => "EntryAsm",
            currentProcessReader: static () => (Id: 4242, Name: "TestProcess"));

        var identity = provider.Current;

        Assert.Equal(4242, identity.ProcessId);
        Assert.Equal("TestProcess", identity.ProcessName);
    }

    /// <summary>
    /// The start time of a run is the time the runtime was assembled (the time instrumented code first ran). It is taken the same way on every platform, and is not announced as the start time of the process.
    /// It is taken before the first connection, so it is not late even if the debugger is started afterwards.
    /// </summary>
    [Fact]
    public void Current_ShouldUseTheRuntimeStartTime_NotTheFirstConnection()
    {
        var timeProvider = new ManualTimeProvider();
        var runtimeStartedAt = timeProvider.GetUtcNow();
        var provider = new RunIdentityProvider(
            timeProvider,
            environmentVariableReader: static _ => null,
            entryAssemblyNameReader: static () => null,
            currentProcessReader: static () => (Id: 4242, Name: "UnityDebuggee"));

        // The debugger started 3 minutes later, and the first connection was made.
        timeProvider.Advance(TimeSpan.FromMinutes(3));
        var identity = provider.Current;

        Assert.Equal(runtimeStartedAt, identity.RunStartedAt);
    }

    /// <summary>A browser (WebAssembly) does not have System.Diagnostics.Process, and the pid cannot be read. It does not announce 0 but carries "none".</summary>
    [Fact]
    public void Current_ShouldCarryNoProcessId_WhenProcessApiIsAbsent()
    {
        var provider = new RunIdentityProvider(
            new ManualTimeProvider(),
            environmentVariableReader: static _ => null,
            entryAssemblyNameReader: static () => "EntryAsm",
            currentProcessReader: static () => null);

        var identity = provider.Current;

        Assert.Null(identity.ProcessId);
        // The process name is substituted with the entry assembly name, so that people can tell runs apart
        Assert.Equal("EntryAsm", identity.ProcessName);
    }

    [Fact]
    public void Current_ShouldFallBackToEmptyProcessName_WhenEntryAssemblyIsAlsoAbsent()
    {
        var provider = new RunIdentityProvider(
            new ManualTimeProvider(),
            environmentVariableReader: static _ => null,
            entryAssemblyNameReader: static () => null,
            currentProcessReader: static () => null);

        var identity = provider.Current;

        Assert.Equal(string.Empty, identity.ProcessName);
    }
}
