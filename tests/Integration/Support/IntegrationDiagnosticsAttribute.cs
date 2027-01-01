using System.Reflection;
using System.Runtime.CompilerServices;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.Tests.Harness.Debugger;
using Xunit.v3;

namespace RealtimeDebugger.Tests.Integration.Support;

/// <summary>
/// Injects xUnit's "collection of the running test" into Harness (which does not know the test framework).
/// Also replaces the storage location of the Access Token file the debugger writes with a temporary folder (does not write to a person's LocalApplicationData),
/// raises the minimum of the thread pool (<see cref="TestThreadPool"/>), and starts recording stalls of the test process (<see cref="ProcessStallWatch"/>).
/// </summary>
internal static class TestFrameworkBinding
{
    [ModuleInitializer]
    internal static void Bind()
    {
        DebuggeeIntegrationCollections.CurrentCollectionName =
            static () => TestContext.Current.Test?.TestCase.TestCollection.TestCollectionDisplayName;
        AccessTokenFile.UseTemporaryDirectory();
        TestThreadPool.EnsureMinimum();
        ProcessStallWatch.Start();
    }
}

/// <summary>An assembly-level hook that separates the diagnostics buffer before and after each test, and dumps it only for a failed test.</summary>
/// <remarks>
/// The test project that uses it applies it with <c>[assembly: IntegrationDiagnostics]</c> (an assembly attribute affects only the tests of the assembly it is applied to).
/// The browser tests (tests/Browser) also link this file and compile the same thing.
/// The target is limited to the tests of <see cref="DebuggeeIntegrationCollections"/>. Unit tests do not write diagnostics, and
/// they run in parallel, so emptying the buffer unconditionally would erase the diagnostics of a running integration test.
/// </remarks>
[AttributeUsage(AttributeTargets.Assembly)]
internal sealed class IntegrationDiagnosticsAttribute : BeforeAfterTestAttribute
{
    public override void Before(MethodInfo methodUnderTest, IXunitTest test)
    {
        if (IsDiagnosticsProducing(test))
        {
            IntegrationDiagnostics.BeginTest();
        }
    }

    public override void After(MethodInfo methodUnderTest, IXunitTest test)
    {
        if (IsDiagnosticsProducing(test))
        {
            DumpIfFailed();
        }
    }

    private static bool IsDiagnosticsProducing(IXunitTest test)
        => test.TestCase.TestCollection.TestCollectionDisplayName.StartsWith(
            DebuggeeIntegrationCollections.Prefix,
            StringComparison.Ordinal);

    private static void DumpIfFailed()
    {
        if (TestContext.Current.TestState?.Result != TestResult.Failed)
        {
            return;
        }

        if (TestContext.Current.TestOutputHelper is not { } output)
        {
            return;
        }

        var (lines, dropped) = IntegrationDiagnostics.Current.Snapshot();
        if (lines.Length == 0)
        {
            return;
        }

        // First, output the summary that can be read from all the lines (gaps in the interval at which the debuggee sends ticks)
        foreach (var line in TickSendGaps.Summarize(lines))
        {
            output.WriteLine(line);
        }

        output.WriteLine($"--- buffered debugger / debuggee output ({lines.Length} lines) ---");
        foreach (var line in lines)
        {
            output.WriteLine(line);
        }

        if (dropped > 0)
        {
            output.WriteLine($"--- {dropped} more line(s) dropped (buffer limit {DiagnosticsBuffer.MaxBufferedLines}) ---");
        }
    }
}
