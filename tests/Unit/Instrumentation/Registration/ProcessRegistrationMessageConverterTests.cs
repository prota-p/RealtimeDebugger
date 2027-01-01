using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Instrumentation.Application.Conversion;
using RealtimeDebugger.Instrumentation.Application.Registration;
using RealtimeDebugger.Instrumentation.Domain.Models.Runs;
using RealtimeDebugger.Tests.Unit.Instrumentation.Support;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Registration;

/// <summary>Copying the Run identity to the wire (configuration-persistence.md「観測事実の run 次元（Run）」).</summary>
public sealed class ProcessRegistrationMessageConverterTests
{
    [Fact]
    public void Convert_ShouldCopyEveryField_FromRunIdentity()
    {
        var runId = Guid.NewGuid();
        var identity = new RunIdentity(
            runId,
            userLabel: "batch-run-7",
            entryAssemblyName: "EntryAsm",
            processId: 4242,
            processName: "TestProcess",
            runStartedAt: RunStartedAt);

        var message = ProcessRegistrationMessageConverter.Convert(identity, "--demo", "TEST-MACHINE");

        Assert.Equal(4242, message.ProcessId);
        Assert.Equal("TestProcess", message.ProcessName);
        Assert.Equal(RunStartedAt, message.RunStartedAt);
        Assert.Equal("--demo", message.CommandLineArgs);
        Assert.Equal("TEST-MACHINE", message.MachineName);
        Assert.Equal(runId, message.RunIdGuid);
        Assert.Equal("EntryAsm", message.EntryAssemblyName);
        Assert.Equal("batch-run-7", message.UserLabel);
    }

    [Fact]
    public void Convert_ShouldMapAbsentMetadata_ToEmpty()
    {
        var identity = new RunIdentity(
            Guid.NewGuid(),
            userLabel: null,
            entryAssemblyName: null,
            processId: 4242,
            processName: "TestProcess",
            runStartedAt: RunStartedAt);

        var message = ProcessRegistrationMessageConverter.Convert(identity, string.Empty, string.Empty);

        Assert.Equal(string.Empty, message.EntryAssemblyName);
        Assert.Equal(string.Empty, message.UserLabel);
    }

    /// <summary>
    /// The degraded values on a platform without the process API (WebAssembly) are values, not missing ones, so they are copied to the wire as they are.
    /// The debugger uses them for the run folder name and the list display.
    /// </summary>
    [Fact]
    public void Convert_ShouldCopyDegradedProcessMetadata_AsValues_WhenProcessApiIsAbsent()
    {
        var timeProvider = new ManualTimeProvider();
        timeProvider.Advance(TimeSpan.FromMinutes(3));
        var provider = new RunIdentityProvider(
            timeProvider,
            environmentVariableReader: static _ => null,
            entryAssemblyNameReader: static () => "EntryAsm",
            currentProcessReader: static () => null);

        var message = ProcessRegistrationMessageConverter.Convert(provider.Current, string.Empty, string.Empty);

        Assert.Equal(0, message.ProcessId);
        Assert.Equal("EntryAsm", message.ProcessName);
        Assert.Equal(timeProvider.GetUtcNow(), message.RunStartedAt);
        Assert.Equal("EntryAsm", message.EntryAssemblyName);
    }

    private static readonly DateTimeOffset RunStartedAt = new(2026, 9, 16, 12, 0, 0, TimeSpan.Zero);
}
