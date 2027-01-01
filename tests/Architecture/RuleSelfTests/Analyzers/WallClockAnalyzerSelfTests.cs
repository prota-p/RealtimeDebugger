using Microsoft.CodeAnalysis;
using RealtimeDebugger.Tests.Architecture.Analyzers;
using RealtimeDebugger.Tests.Architecture.Analyzers.Concurrency;
using RealtimeDebugger.Tests.Architecture.Support;
using static RealtimeDebugger.Tests.Architecture.Support.AnalyzerRunner;

namespace RealtimeDebugger.Tests.Architecture.RuleSelfTests.Analyzers;

/// <summary>Allowed and forbidden examples of calling a real-time API directly (RTD1101) (Analyzer self-tests).</summary>
public class WallClockAnalyzerSelfTests
{
    private static readonly WallClockAnalyzer Analyzer = new();

    [Fact]
    public async Task WallClock_ShouldDistinguish_TimeProviderFromDirectCall()
    {
        const string Allowed = """
            internal sealed class Sample(TimeProvider timeProvider)
            {
                public DateTimeOffset Now() => timeProvider.GetUtcNow();
                public string Name() => nameof(DateTime.Now);
            }
            """;
        const string Banned = """
            internal sealed class Sample
            {
                public DateTimeOffset A() => System.DateTimeOffset.UtcNow;
                public DateTime B() => DateTime.Now;
            }
            """;

        Assert.Empty(await RunOnModuleAsync(Allowed));
        var diagnostics = await RunOnModuleAsync(Banned);
        Assert.Equal(["Direct call to DateTimeOffset.UtcNow", "Direct call to DateTime.Now"], diagnostics.Select(Reason));
        Assert.All(diagnostics, diagnostic => Assert.Equal(GovernanceRules.Concurrency.WallClock.Id, diagnostic.Id));
    }

    /// <summary>Judged by symbol, so neither `using static` nor an alias slips through (checked by syntax alone, both would pass).</summary>
    [Fact]
    public async Task WallClock_ShouldDetect_UsingStaticAndAliasedAccess()
    {
        const string UsingStatic = """
            using static System.DateTime;

            internal sealed class Sample
            {
                public System.DateTime A() => Now;
            }
            """;
        const string Aliased = """
            using Clock = System.DateTimeOffset;

            internal sealed class Sample
            {
                public Clock A() => Clock.UtcNow;
            }
            """;

        Assert.Single(await RunOnModuleAsync(UsingStatic));
        Assert.Single(await RunOnModuleAsync(Aliased));
    }

    [Fact]
    public async Task WallClock_ShouldIgnore_SameNamedCustomType()
    {
        const string CustomType = """
            namespace Sample
            {
                internal static class DateTime
                {
                    public static int Now => 0;
                }

                internal sealed class User
                {
                    public int A() => DateTime.Now;
                }
            }
            """;

        Assert.Empty(await RunOnModuleAsync(CustomType));
    }

    /// <summary>Applied only to modules (test code may read the clock directly).</summary>
    [Fact]
    public async Task WallClock_ShouldIgnore_TestAssemblies()
    {
        const string Source = """
            internal sealed class Sample
            {
                public DateTime A() => DateTime.Now;
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync(Analyzer, Source));
        Assert.Single(await RunOnModuleAsync(Source));
    }

    [Fact]
    public async Task WallClock_ShouldBeSuppressed_ByPragmaWithReason()
    {
        const string Source = """
            internal sealed class Sample
            {
                // Before startup there is nowhere to inject TimeProvider (an exception to the rule).
            #pragma warning disable RTD1101
                public DateTime A() => DateTime.Now;
            #pragma warning restore RTD1101
                public DateTime B() => DateTime.UtcNow;
            }
            """;

        Assert.Equal(["Direct call to DateTime.UtcNow"], (await RunOnModuleAsync(Source)).Select(Reason));
    }

    private static Task<IReadOnlyList<Diagnostic>> RunOnModuleAsync(string source) =>
        AnalyzerRunner.RunOnModuleAsync(Analyzer, source);
}
