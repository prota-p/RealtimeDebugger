using RealtimeDebugger.Tests.Architecture.Analyzers;
using RealtimeDebugger.Tests.Architecture.Analyzers.Concurrency;
using static RealtimeDebugger.Tests.Architecture.Support.AnalyzerRunner;

namespace RealtimeDebugger.Tests.Architecture.RuleSelfTests.Analyzers;

/// <summary>Allowed and forbidden examples of async void (RTD1102) and object lock fields (RTD1103) (Analyzer self-tests).</summary>
public class ConcurrencyAnalyzerSelfTests
{
    [Fact]
    public async Task AsyncVoid_ShouldDistinguish_TaskFromVoid()
    {
        const string Allowed = """
            internal sealed class Sample
            {
                private async Task RunAsync() { await Task.CompletedTask; }
                private void Plain() { }
            }
            """;
        const string Banned = """
            internal sealed class Sample
            {
                private async void Fire() { await Task.CompletedTask; }

                private void Outer()
                {
                    async void Local() => await Task.CompletedTask;
                    Local();
                }
            }
            """;

        var analyzer = new AsyncVoidAnalyzer();
        Assert.Empty(await RunOnModuleAsync(analyzer, Allowed));
        Assert.Equal(
            ["async void method: Fire", "async void local function: Local"],
            (await RunOnModuleAsync(analyzer, Banned)).Select(Reason));
    }

    [Fact]
    public async Task ObjectLock_ShouldDistinguish_LockTypeFromObject()
    {
        const string Allowed = """
            internal sealed class Sample
            {
                private readonly System.Threading.Lock _stateGate = new();
                private readonly object _notALock = LoadSomething();
                private static object LoadSomething() => new();
            }
            """;
        const string Banned = """
            internal sealed class Sample
            {
                private readonly object _stateGate = new object();
                private readonly System.Object _otherGate = new();
            }
            """;

        var analyzer = new ObjectLockAnalyzer();
        Assert.Empty(await RunOnModuleAsync(analyzer, Allowed));
        var diagnostics = await RunOnModuleAsync(analyzer, Banned);
        Assert.Equal(["object lock field: _stateGate", "object lock field: _otherGate"], diagnostics.Select(Reason));
        Assert.All(diagnostics, diagnostic => Assert.Equal(GovernanceRules.Concurrency.ObjectLock.Id, diagnostic.Id));
    }

    [Fact]
    public async Task ConcurrencyRules_ShouldIgnore_TestAssemblies()
    {
        const string Source = """
            internal sealed class Sample
            {
                private readonly object _gate = new object();
                private async void Fire() { await Task.CompletedTask; }
            }
            """;

        Assert.Empty(await RunAsync(new AsyncVoidAnalyzer(), Source));
        Assert.Empty(await RunAsync(new ObjectLockAnalyzer(), Source));
    }
}
