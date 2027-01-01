using System.Diagnostics;
using System.IO;

namespace RealtimeDebugger.VsProbe;

/// <summary>Starts and ends Visual Studio.</summary>
internal static class VisualStudioProcess
{
    private const string DefaultSuffix = "RtdProbe";

    public static void Launch(CommandOptions options)
    {
        var devenv = options.Find("devenv") ?? LocateDevenv();
        var arguments = $"/rootSuffix {options.Find("suffix") ?? DefaultSuffix}";
        if (options.Find("file") is { } file)
        {
            arguments += $" \"{Path.GetFullPath(file)}\"";
        }

        // Through the shell: a child that inherits standard output keeps $(...) in the caller waiting until Visual Studio exits
        using var process = Process.Start(new ProcessStartInfo(devenv, arguments) { UseShellExecute = true })
            ?? throw new InvalidOperationException($"could not start {devenv}");
        Console.WriteLine(process.Id);
    }

    public static void Kill(CommandOptions options)
    {
        using var process = Process.GetProcessById(options.Pid);
        process.Kill();
        Console.WriteLine($"killed {options.Pid}");
    }

    private static string LocateDevenv()
    {
        var vswhere = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Microsoft Visual Studio", "Installer", "vswhere.exe");
        if (!File.Exists(vswhere))
        {
            throw new FileNotFoundException($"vswhere was not found ({vswhere}). Give the path of devenv.exe with --devenv");
        }

        using var process = Process.Start(new ProcessStartInfo(vswhere, "-latest -prerelease -property productPath -utf8")
        {
            RedirectStandardOutput = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
        }) ?? throw new InvalidOperationException($"could not start {vswhere}");
        var path = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        return path.Length > 0
            ? path
            : throw new FileNotFoundException("vswhere found no Visual Studio. Give the path of devenv.exe with --devenv");
    }
}
