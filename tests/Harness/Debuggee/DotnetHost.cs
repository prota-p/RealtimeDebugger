namespace RealtimeDebugger.Tests.Harness.Debuggee;

/// <summary>The dotnet executable to start as a child process.</summary>
public static class DotnetHost
{
    /// <summary>
    /// When started from dotnet, <c>DOTNET_HOST_PATH</c> passed by the CLI (uses the same SDK even in an environment where it is not on PATH); if absent, the dotnet on PATH.
    /// </summary>
    public static string Path => Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet";
}
