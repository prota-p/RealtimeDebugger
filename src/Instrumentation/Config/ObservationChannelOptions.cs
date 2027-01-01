using System;

namespace RealtimeDebugger.Instrumentation.Config;

internal sealed class ObservationChannelOptions
{
    /// <summary>Name of the environment variable that overrides the connection target (so that the test harness can separate ports; the default target if not set).</summary>
    public const string ServerUrlEnvironmentVariable = "RTD_OBSERVATION_URL";

    public string ServerUrl { get; set; } = "ws://localhost:5700/ws";

    /// <summary>Creates the settings, using the environment variable as the connection target if it exists. A value of only whitespace is the same as not set.</summary>
    public static ObservationChannelOptions FromEnvironment(Func<string, string?>? environmentVariableReader = null)
    {
        var read = environmentVariableReader ?? Environment.GetEnvironmentVariable;
        var options = new ObservationChannelOptions();
        if (read(ServerUrlEnvironmentVariable) is { } url && !string.IsNullOrWhiteSpace(url))
        {
            options.ServerUrl = url.Trim();
        }

        return options;
    }
}
