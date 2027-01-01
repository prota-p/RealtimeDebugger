using System.Diagnostics;
using RealtimeDebugger.Tests.Harness.Debuggee;

namespace RealtimeDebugger.DevCli;

/// <summary>Calls the dotnet CLI and built apps.</summary>
internal static class Dotnet
{
    /// <summary>Runs with the output going straight to the screen and returns the exit code.</summary>
    public static async Task<int> RunAsync(params string[] arguments)
    {
        using var process = Process.Start(StartInfo(arguments))!;
        await process.WaitForExitAsync();
        return process.ExitCode;
    }

    /// <summary>Runs with the output going straight to the screen; on failure, writes the reason and returns false.</summary>
    public static async Task<bool> RunOrReportAsync(params string[] arguments)
    {
        var exitCode = await RunAsync(arguments);
        if (exitCode != 0)
        {
            Console.Error.WriteLine($"dotnet {string.Join(' ', arguments)} failed with exit code {exitCode}");
        }

        return exitCode == 0;
    }

    /// <summary>Reads an MSBuild property of a project.</summary>
    public static async Task<string> GetPropertyAsync(string project, string property)
    {
        var startInfo = StartInfo("msbuild", project, $"-getProperty:{property}");
        startInfo.RedirectStandardOutput = true;
        using var process = Process.Start(startInfo)!;
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"dotnet msbuild -getProperty:{property} failed for {project}: {output}");
        }

        return output.Trim();
    }

    public static ProcessStartInfo StartInfo(params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(DotnetHost.Path) { UseShellExecute = false };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    /// <summary>
    /// How to start a built app (path without the extension; the apphost if there is one, otherwise dotnet &lt;dll&gt;). null if there is neither.
    /// </summary>
    public static ProcessStartInfo? AppStartInfo(string pathWithoutExtension)
    {
        var apphost = OperatingSystem.IsWindows() ? pathWithoutExtension + ".exe" : pathWithoutExtension;
        if (File.Exists(apphost))
        {
            return new ProcessStartInfo(apphost);
        }

        return File.Exists(pathWithoutExtension + ".dll") ? StartInfo(pathWithoutExtension + ".dll") : null;
    }
}
