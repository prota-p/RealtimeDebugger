using RealtimeDebugger.Instrumentation.Domain.Models.Runs;
using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading;

namespace RealtimeDebugger.Instrumentation.Application.Registration;

/// <summary>Identifies the Run (assigns the run id) and collects its external metadata only once in the lifetime of the process, and returns the same <see cref="RunIdentity"/> afterwards.</summary>
/// <remarks>
/// The first access is assumed to come from the registration path on connection establishment (the dispatch loop thread).
/// Reading the environment can be injected as functions so that tests can replace it (the default reads Environment / Assembly / Process directly).
/// </remarks>
internal sealed class RunIdentityProvider
{
    /// <summary>Name of the environment variable that gives the debuggee a user-assigned label.</summary>
    public const string UserLabelEnvironmentVariable = "RTD_RUN_LABEL";

    private readonly Lazy<RunIdentity> _identity;

    public RunIdentityProvider(
        TimeProvider timeProvider,
        Func<string, string?>? environmentVariableReader = null,
        Func<string?>? entryAssemblyNameReader = null,
        Func<(int Id, string Name)?>? currentProcessReader = null)
    {
        var readEnvironmentVariable = environmentVariableReader ?? Environment.GetEnvironmentVariable;
        var readEntryAssemblyName = entryAssemblyNameReader
            ?? (static () => Assembly.GetEntryAssembly()?.GetName().Name);
        var readCurrentProcess = currentProcessReader ?? ReadCurrentProcess;

        // The start time of the run is the time the runtime was assembled (when instrumented code first ran). It is taken before connecting, so it is not delayed even if the debugger is started later.
        // The process start time cannot be obtained on some platforms (WebAssembly, IL2CPP in Unity), so it is taken the same way on all platforms.
        var runStartedAt = timeProvider.GetUtcNow();

        _identity = new Lazy<RunIdentity>(
            () =>
            {
                var entryAssemblyName = NormalizeAbsent(readEntryAssemblyName());
                var currentProcess = readCurrentProcess();

                return new RunIdentity(
                    runId: Guid.NewGuid(),
                    userLabel: NormalizeAbsent(readEnvironmentVariable(UserLabelEnvironmentVariable)),
                    entryAssemblyName: entryAssemblyName,
                    processId: currentProcess?.Id,
                    processName: currentProcess?.Name ?? entryAssemblyName ?? string.Empty,
                    runStartedAt: runStartedAt);
            },
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public RunIdentity Current => _identity.Value;

    /// <summary>pid and name of the current process. null on platforms without a process API (WebAssembly).</summary>
    private static (int Id, string Name)? ReadCurrentProcess()
    {
        try
        {
            using var currentProcess = Process.GetCurrentProcess();
            return (currentProcess.Id, currentProcess.ProcessName);
        }
#pragma warning disable RTD1801 // Not a failure (a platform without a process API). null correctly says "there is none"
        catch (PlatformNotSupportedException)
#pragma warning restore RTD1801
        {
            // The browser (WebAssembly) has no System.Diagnostics.Process at all, and every member throws this
            return null;
        }
    }

    private static string? NormalizeAbsent(string? value) => string.IsNullOrEmpty(value) ? null : value;
}
