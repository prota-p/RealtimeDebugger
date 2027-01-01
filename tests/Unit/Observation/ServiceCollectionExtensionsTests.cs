using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Public;

namespace RealtimeDebugger.Tests.Unit.Observation;

/// <summary>Propagation of the public options to DI. Pins the contract of registering the instance directly, without per-property copying.</summary>
public sealed class ServiceCollectionExtensionsTests
{
    [Fact]
    public async Task AddRealtimeDebugger_ShouldRegisterGivenOptionsInstance_WithoutCopying()
    {
        // With property copying, a new option missing from the copy would silently not propagate, so registering the same instance is the contract.
        var options = new DebuggerHostOptions
        {
            FlightRecorderRingTicks = 42,
            FlightRecorderMemoryLimitBytesPerProject = 1234,
            FlightRecorderTraceMemoryLimitBytesPerProject = 5678,
        };

        var services = new ServiceCollection();
        services.AddRealtimeDebugger(options);
        await using var provider = services.BuildServiceProvider();

        Assert.Same(options, provider.GetRequiredService<DebuggerHostOptions>());
    }
}
