using RealtimeDebugger.Instrumentation.Config;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.ObservationTick;

public sealed class ObservationChannelOptionsTests
{
    [Fact]
    public void FromEnvironment_ShouldUseTheDefaultServerUrl_WhenTheVariableIsAbsentOrBlank()
    {
        var expected = new ObservationChannelOptions().ServerUrl;

        Assert.Equal(expected, ObservationChannelOptions.FromEnvironment(_ => null).ServerUrl);
        Assert.Equal(expected, ObservationChannelOptions.FromEnvironment(_ => "   ").ServerUrl);
    }

    [Fact]
    public void FromEnvironment_ShouldOverrideTheServerUrl_WhenTheVariableIsSet()
    {
        var options = ObservationChannelOptions.FromEnvironment(name =>
            name == ObservationChannelOptions.ServerUrlEnvironmentVariable ? " ws://localhost:5001/ws " : null);

        Assert.Equal("ws://localhost:5001/ws", options.ServerUrl);
    }
}
