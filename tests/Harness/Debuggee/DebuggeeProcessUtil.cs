using System.Diagnostics;
using System.Text;
using RealtimeDebugger.Instrumentation.Config;

namespace RealtimeDebugger.Tests.Harness.Debuggee;

internal static class DebuggeeProcessUtil
{
    /// <summary>Starts an already built debuggee (the build is guaranteed by the ProjectReference of the test project that uses it).</summary>
    public static DebuggeeProcessHandle StartDebugee(
         string relativeCsprojPath,
         string[]? args = null)
    {
#if DEBUG
        const string config = "Debug";
#else
        const string config = "Release";
#endif
        var slnRoot = FindUpwards("RealtimeDebugger.slnx")
            ?? throw new InvalidOperationException("Solution root not found.");

        var csprojFullPath = Path.Combine(slnRoot, relativeCsprojPath);
        if (!File.Exists(csprojFullPath))
            throw new FileNotFoundException($"csproj not found: {csprojFullPath}");

        var projDir = Path.GetDirectoryName(csprojFullPath)
            ?? throw new InvalidOperationException("Invalid project path.");

        var binCfg = Path.Combine(projDir, "bin", config);
        if (!Directory.Exists(binCfg))
            throw new DirectoryNotFoundException($"Build output not found: {binCfg} (did you build the project?)");

        var tfmDir = Directory.GetDirectories(binCfg)
            .OrderByDescending(Directory.GetLastWriteTimeUtc)
            .FirstOrDefault()
            ?? throw new DirectoryNotFoundException($"No target framework directory under {binCfg}");

        var baseName = Path.GetFileNameWithoutExtension(csprojFullPath);
        var exePath = Path.Combine(tfmDir, baseName + ".exe");
        var dllPath = Path.Combine(tfmDir, baseName + ".dll");

        ProcessStartInfo psi;
        if (File.Exists(exePath))
        {
            psi = new ProcessStartInfo(exePath);
            if (args is { Length: > 0 })
                psi.Arguments = string.Join(" ", args.Select(QuoteIfNeeded));
        }
        else if (File.Exists(dllPath))
        {
            var argStr = args is { Length: > 0 }
                ? " " + string.Join(" ", args.Select(QuoteIfNeeded))
                : string.Empty;
            psi = new ProcessStartInfo("dotnet", $"\"{dllPath}\"{argStr}");
        }
        else
        {
            throw new FileNotFoundException(
                $"Neither exe nor dll found under: {tfmDir}\nTried:\n  {exePath}\n  {dllPath}");
        }

        psi.WorkingDirectory = tfmDir;
        psi.UseShellExecute = false;
        // The debuggee connects to the port of the collection of the test that started it (with the product default 5700, collections would get mixed up with each other and also collide with the app under development).
        psi.Environment[ObservationChannelOptions.ServerUrlEnvironmentVariable] = TestPorts.WebSocketUrl(TestPorts.DebuggerServer);
        // Send the instrumentation log to the standard output. Tests wait for the line that says the registration was sent (TestConstants.DebugeeOutput), and it is also included in the output on failure
        psi.Environment[RealtimeDebugger.Instrumentation.Infrastructure.Logger.InstrumentationLogSinkFactory.EnvironmentVariable] =
            RealtimeDebugger.Instrumentation.Infrastructure.Logger.InstrumentationLogSinkFactory.ConsoleValue;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.RedirectStandardInput = true;
        psi.StandardOutputEncoding = Encoding.UTF8;
        psi.StandardErrorEncoding = Encoding.UTF8;
        // Do not write a BOM. Encoding.UTF8 outputs a preamble on the first write, which corrupts the first line of the debuggee.
        psi.StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        psi.CreateNoWindow = true;

        var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start debuggee.");

        var handle = new DebuggeeProcessHandle(proc);
        return handle;
    }

    private static string? FindUpwards(string markerFile)
    {
        var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, markerFile))) return dir.FullName;
            dir = dir.Parent;
        }
        return null;
    }

    private static string QuoteIfNeeded(string s)
    {
        if (string.IsNullOrEmpty(s)) return "\"\"";
        return s.Any(char.IsWhiteSpace) || s.Contains('"')
            ? $"\"{s.Replace("\"", "\\\"")}\""
            : s;
    }
}
