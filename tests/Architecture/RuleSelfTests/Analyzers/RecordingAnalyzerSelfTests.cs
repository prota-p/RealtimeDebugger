using RealtimeDebugger.Tests.Architecture.Analyzers;
using RealtimeDebugger.Tests.Architecture.Analyzers.Recording;
using static RealtimeDebugger.Tests.Architecture.Support.AnalyzerRunner;

namespace RealtimeDebugger.Tests.Architecture.RuleSelfTests.Analyzers;

/// <summary>Allowed and forbidden examples, and scope, of a catch that exits with only a log (RTD1801), the content of an entry point that leaves a mark (RTD1802), and the order of the mark and the log (RTD1803) (Analyzer self-tests).</summary>
public class RecordingAnalyzerSelfTests
{
    private const string ApplicationPath = "/repo/src/Observation/Application/Sample.cs";

    /// <summary>Attributes of an entry point that leaves a mark and of a sink (a module holds them as internal types. The Analyzer checks by name).</summary>
    private const string MarkStub = """

        namespace RealtimeDebugger.Governance
        {
            [System.AttributeUsage(System.AttributeTargets.Method | System.AttributeTargets.Constructor)]
            internal sealed class LeavesMarkAttribute : System.Attribute { }

            [System.AttributeUsage(System.AttributeTargets.Method | System.AttributeTargets.Constructor)]
            internal sealed class MarkSinkAttribute : System.Attribute { }
        }

        internal interface IGapReporter
        {
            [RealtimeDebugger.Governance.LeavesMark]
            void Report(string detail);
        }

        internal sealed record Unevaluable(string Reason);
        """;

    [Fact]
    public async Task NoSilentCatch_ShouldPassCatchesThatLeaveAMark()
    {
        const string Source = """
            internal sealed class Sample(IGapReporter reporter)
            {
                public void Rethrows() { try { Work(); } catch (InvalidOperationException) { Log(); throw; } }
                public void Wraps() { try { Work(); } catch (InvalidOperationException ex) { throw new ArgumentException("x", ex); } }
                public void CallsMarkPort() { try { Work(); } catch (Exception ex) { reporter.Report(ex.Message); } }
                public void CatchesCancellation() { try { Work(); } catch (OperationCanceledException) { } }
                public void CatchesDerivedCancellation() { try { Work(); } catch (TaskCanceledException) { } }
                public object ReturnsNamedValue() { try { Work(); return 1; } catch (Exception ex) { return new Unevaluable(ex.Message); } }
                public void Dispose() { try { Work(); } catch (Exception) { Log(); } }
                public async Task StopAsync() { await Task.Yield(); Local(); void Local() { try { Work(); } catch (Exception) { Log(); } } }

                private static void Work() { }
                private static void Log() { }
            }
            """;

        Assert.Empty(await RunOnModuleAsync(new NoSilentCatchAnalyzer(), Source + MarkStub, ApplicationPath));
    }

    [Fact]
    public async Task NoSilentCatch_ShouldStopCatchesThatOnlyLogOrReturnEmptyValues()
    {
        const string Source = """
            internal sealed class Sample(IGapReporter reporter)
            {
                public void OnlyLogs() { try { Work(); } catch (Exception) { Log(); } }
                public object? ReturnsNull() { try { Work(); return 1; } catch (Exception) { return null; } }
                public bool ReturnsFalse() { try { Work(); return true; } catch (Exception) { return false; } }
                public int ReturnsDefault() { try { Work(); return 1; } catch (Exception) { return default; } }
                public void MarksOnlyInALambda() { try { Work(); } catch (Exception ex) { Action later = () => reporter.Report(ex.Message); } }
                public void ThrowsOnlyInALocalFunction() { try { Work(); } catch (Exception) { void Later() => throw new InvalidOperationException(); } }
                public void Start() { try { Work(); } catch { Log(); } }

                private static void Work() { }
                private static void Log() { }
            }
            """;

        var diagnostics = await RunOnModuleAsync(new NoSilentCatchAnalyzer(), Source + MarkStub, ApplicationPath);
        Assert.All(diagnostics, diagnostic => Assert.Equal(GovernanceRules.Recording.NoSilentCatch.Id, diagnostic.Id));
        Assert.Equal(
            [
                "catch that leaves no mark: catch (Exception) in OnlyLogs",
                "catch that leaves no mark: catch (Exception) in ReturnsNull",
                "catch that leaves no mark: catch (Exception) in ReturnsFalse",
                "catch that leaves no mark: catch (Exception) in ReturnsDefault",
                "catch that leaves no mark: catch (Exception) in MarksOnlyInALambda",
                "catch that leaves no mark: catch (Exception) in ThrowsOnlyInALocalFunction",
                "catch that leaves no mark: catch (all) in Start",
            ],
            diagnostics.Select(Reason));
    }

    [Theory]
    [InlineData("/repo/src/Observation/Application/Sample.cs", true)]
    [InlineData("/repo/src/Observation/Domain/Sample.cs", true)]
    [InlineData("/repo/src/Instrumentation/Application/Sample.cs", true)]
    [InlineData("/repo/src/Instrumentation/Domain/Sample.cs", true)]
    [InlineData("/repo/src/UI/State/Sample.cs", true)]
    [InlineData("/repo/src/Observation/Infrastructure/Sample.cs", true)]
    [InlineData("/repo/src/Instrumentation/Infrastructure/Sample.cs", true)]
    [InlineData("/repo/src/Observation/Public/Sample.cs", false)]
    [InlineData("/repo/src/UI/Components/Sample.cs", false)]
    [InlineData("/repo/src/Protocol/Sample.cs", false)]
    public async Task NoSilentCatch_ShouldApplyOnlyToLayersThatCarryFacts(string path, bool applies)
    {
        const string Source = """
            internal static class Sample
            {
                public static void OnlyLogs() { try { Work(); } catch (Exception) { } }
                private static void Work() { }
            }
            """;

        Assert.Equal(applies ? 1 : 0, (await RunOnModuleAsync(new NoSilentCatchAnalyzer(), Source, path)).Count);
    }

    [Fact]
    public async Task NoSilentCatch_ShouldNotApplyToTestCode()
    {
        const string Source = """
            internal static class Sample
            {
                public static void OnlyLogs() { try { } catch (Exception) { } }
            }
            """;

        Assert.Empty(await RunAsync(new NoSilentCatchAnalyzer(), Source, path: ApplicationPath));
    }

    /// <summary>Extension methods of logging (the Analyzer checks by the Microsoft.Extensions.Logging namespace).</summary>
    private const string LogStub = """

        namespace Microsoft.Extensions.Logging
        {
            internal interface ILogger { }
            internal static class LoggerExtensions
            {
                public static void LogWarning(this ILogger logger, string message) { }
            }
        }
        """;

    [Fact]
    public async Task MarkPortReachesSink_ShouldStopPortsThatCallNoSinkOrPort()
    {
        const string Source = """
            internal sealed class Sample(IGapReporter reporter)
            {
                private int _failures;

                [RealtimeDebugger.Governance.MarkSink]
                public void Sink() => _failures++;

                [RealtimeDebugger.Governance.LeavesMark]
                public void CallsSink() => Sink();

                [RealtimeDebugger.Governance.LeavesMark]
                public void CallsPort(string detail) => reporter.Report(detail);

                [RealtimeDebugger.Governance.LeavesMark]
                public void OnlyCounts() => _failures++;

                [RealtimeDebugger.Governance.LeavesMark]
                public void SinkOnlyInALambda() { System.Action later = Sink; System.Action other = () => Sink(); }
            }
            """;

        var diagnostics = await RunOnModuleAsync(new MarkPortShapeAnalyzer(), Source + MarkStub, ApplicationPath);
        Assert.All(diagnostics, diagnostic => Assert.Equal(GovernanceRules.Recording.MarkPortReachesSink.Id, diagnostic.Id));
        Assert.Equal(
            ["Entry point that leaves a mark but calls neither a sink nor another entry point: OnlyCounts", "Entry point that leaves a mark but calls neither a sink nor another entry point: SinkOnlyInALambda"],
            diagnostics.Select(Reason));
    }

    [Fact]
    public async Task MarkBeforeLog_ShouldStopLogsBeforeTheFirstMark()
    {
        const string Source = """
            using Microsoft.Extensions.Logging;

            internal sealed class Sample(IGapReporter reporter, ILogger log)
            {
                public void MarkThenLog() { try { Work(); } catch (Exception ex) { reporter.Report(ex.Message); log.LogWarning("x"); } }
                public void LogThenMark() { try { Work(); } catch (Exception ex) { log.LogWarning("x"); reporter.Report(ex.Message); } }
                public void OnlyLogs() { try { Work(); } catch (Exception) { log.LogWarning("x"); throw; } }

                [RealtimeDebugger.Governance.LeavesMark]
                public void PortLogsFirst(string detail) { log.LogWarning(detail); reporter.Report(detail); }

                private static void Work() { }
            }
            """;

        var diagnostics = await RunOnModuleAsync(new MarkPortShapeAnalyzer(), Source + MarkStub + LogStub, ApplicationPath);
        Assert.All(diagnostics, diagnostic => Assert.Equal(GovernanceRules.Recording.MarkBeforeLog.Id, diagnostic.Id));
        Assert.Equal(["Log before the mark: catch in LogThenMark", "Log before the mark: PortLogsFirst"], diagnostics.Select(Reason));
    }
}
