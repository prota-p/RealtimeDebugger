using RealtimeDebugger.Tests.Architecture.Analyzers;
using RealtimeDebugger.Tests.Architecture.Analyzers.TestCode;
using RealtimeDebugger.Tests.Architecture.Support;

namespace RealtimeDebugger.Tests.Architecture.RuleSelfTests.Analyzers;

/// <summary>Allowed and forbidden examples of writing the time of a wait or sleep directly as a literal (RTD1601) and of declaring a Timeout (RTD1602) (Analyzer self-tests).</summary>
public class TimeLiteralInWaitAnalyzerSelfTests
{
    /// <summary>Places types outside the BCL (render waits of bUnit, wait limits) with the same names and the same parameter shapes (contains a namespace, so it is appended after the snippet).</summary>
    private const string Stubs = """
        namespace Bunit
        {
            public interface IRenderedComponent<T> { }

            public static class RenderedComponentWaitForHelperExtensions
            {
                public static void WaitForAssertion<T>(this IRenderedComponent<T> cut, System.Action assertion, System.TimeSpan? timeout = null) { }
                public static void WaitForState<T>(this IRenderedComponent<T> cut, System.Func<bool> statePredicate, System.TimeSpan? timeout = null) { }
                public static void WaitForElements<T>(this IRenderedComponent<T> cut, string cssSelector, int matchElementCount) { }
                public static void WaitForElements<T>(this IRenderedComponent<T> cut, string cssSelector, int matchElementCount, System.TimeSpan timeout) { }
            }
        }

        public static class UnitTimeouts { public static readonly System.TimeSpan Hang = System.TimeSpan.FromSeconds(10); }
        public static class TestTimeouts { public static readonly System.TimeSpan Condition = System.TimeSpan.FromSeconds(30); }
        """;

    private static readonly TimeLiteralInWaitAnalyzer Analyzer = new();

    [Fact]
    public async Task TimeLiteralInWait_ShouldAllow_NamedTimesAndNonWaitCalls()
    {
        const string Allowed = """
            using Bunit;

            public class SampleTests
            {
                private static readonly TimeSpan NegativeCheckWindow = TimeSpan.FromMilliseconds(200);

                private sealed class Controller { public void Wait(object state, int count) { } }

                private static void Wait(int count) { }

                public async Task A_ShouldDoIt(Bunit.IRenderedComponent<object> cut, Thread thread, SemaphoreSlim gate, CancellationToken ct)
                {
                    var done = true;
                    await Task.Delay(NegativeCheckWindow, ct);
                    await Task.Delay(Timeout.Infinite, ct);
                    Thread.Sleep(Timeout.InfiniteTimeSpan);
                    thread.Join(UnitTimeouts.Hang);
                    gate.Wait(UnitTimeouts.Hang, ct);
                    using var cts = new CancellationTokenSource(TestTimeouts.Condition);
                    SpinWait.SpinUntil(() => done, UnitTimeouts.Hang);
                    cut.WaitForAssertion(() => { }, UnitTimeouts.Hang);
                    cut.WaitForElements("tr", 3, UnitTimeouts.Hang);
                    cut.WaitForElements("tr", 3);

                    // Another method with the same name (the argument is not a time), and calls that are not waits
                    new Controller().Wait(new object(), 3);
                    var text = string.Join(",", 1, 2);
                    Wait(5);
                    _ = new TimeSpan(0, 0, 5);
                }
            }
            """ + Stubs;

        Assert.Empty(await AnalyzerRunner.RunAsync(Analyzer, Allowed));
    }

    [Fact]
    public async Task TimeLiteralInWait_ShouldDetect_LiteralTimesInWaits()
    {
        const string Banned = """
            using Bunit;

            public class SampleTests
            {
                public async Task A_ShouldDoIt(
                    Bunit.IRenderedComponent<object> cut, Thread thread, SemaphoreSlim gate, Task task, CancellationTokenSource cts, CancellationToken ct)
                {
                    var done = false;
                    await Task.Delay(500, ct);
                    await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(1));
                    Thread.Sleep(100);
                    thread!.Join(TimeSpan.FromSeconds(5));
                    thread?.Join(5000);
                    gate.Wait(new TimeSpan(0, 0, 1), ct);
                    await task.WaitAsync(TimeSpan.FromSeconds(3), ct);
                    cts.CancelAfter(1000);
                    using var a = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    CancellationTokenSource b = new(10_000);
                    SpinWait.SpinUntil(() => done, 1000);
                    cut.WaitForAssertion(() => { }, TimeSpan.FromSeconds(3));
                    cut.WaitForState(() => done, timeout: TimeSpan.FromSeconds(3));
                    cut.WaitForElements("tr", 3, TimeSpan.FromSeconds(3));
                }
            }
            """ + Stubs;

        var diagnostics = await AnalyzerRunner.RunAsync(Analyzer, Banned);

        Assert.Equal(14, diagnostics.Count);
        Assert.All(diagnostics, diagnostic =>
        {
            Assert.Equal(GovernanceRules.TestCode.TimeLiteralInWait.Id, diagnostic.Id);
            Assert.Contains("Literal time in ", diagnostic.GetMessage());
        });
    }

    /// <summary>Types are resolved, so a call through `using static` is caught, and Delay of another type with the same name is not affected.</summary>
    [Fact]
    public async Task TimeLiteralInWait_ShouldResolve_UsingStaticAndSameNamedMethods()
    {
        const string Source = """
            using static System.Threading.Tasks.Task;

            public static class Animation { public static void Delay(int millisecondsDelay) { } }

            public class SampleTests
            {
                public async Task A_ShouldDoIt()
                {
                    await Delay(500);
                    Animation.Delay(500);
                }
            }
            """;

        var diagnostic = Assert.Single(await AnalyzerRunner.RunAsync(Analyzer, Source));
        Assert.StartsWith("Literal time in Delay: 500", diagnostic.GetMessage());
        Assert.Equal(8, diagnostic.Location.GetLineSpan().StartLinePosition.Line);
    }

    [Fact]
    public async Task TimeoutDeclaration_ShouldDetect_TimeoutNamedTimes_ExceptSuppressed()
    {
        const string Allowed = """
            public class SampleTests
            {
                private static readonly TimeSpan StartLimit = TimeSpan.FromMilliseconds(50);
                private readonly string _timeoutLabel = "timeout";

                public void A_ShouldDoIt()
                {
                    using var inspectTimeout = new CancellationTokenSource(TestTimeouts.Condition);
                }
            }
            """ + Stubs;
        const string Banned = """
            public class SampleTests
            {
                private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);
                private readonly int _timeoutMs = 3000;
            #pragma warning disable RTD1602 // an input value passed to the product, not the limit of a wait
                private static readonly TimeSpan? StartTimeout = null;
            #pragma warning restore RTD1602

                public int A_ShouldDoIt()
                {
                    const int TimeoutMs = 1000;
                    return TimeoutMs + _timeoutMs;
                }
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync(Analyzer, Allowed));
        var diagnostics = await AnalyzerRunner.RunAsync(Analyzer, Banned);
        Assert.Equal(
            ["Timeout declaration: Timeout", "Timeout declaration: _timeoutMs", "Timeout declaration: TimeoutMs"],
            diagnostics.Select(AnalyzerRunner.Reason));
        Assert.All(diagnostics, diagnostic => Assert.Equal(GovernanceRules.TestCode.TimeoutDeclaration.Id, diagnostic.Id));
    }

    [Fact]
    public async Task TimeLiteralInWait_ShouldIgnore_NonTestAssemblies()
    {
        const string Source = """
            public class Sample
            {
                private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

                public Task RunAsync() => Task.Delay(500);
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync(Analyzer, Source, AnalyzerRunner.ModuleAssemblyName));
        Assert.Equal(2, (await AnalyzerRunner.RunAsync(Analyzer, Source)).Count);
    }}
