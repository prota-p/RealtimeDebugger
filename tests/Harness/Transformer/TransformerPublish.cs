using System.Diagnostics;
using System.Runtime.InteropServices;
using RealtimeDebugger.Tests.Harness.Debuggee;

namespace RealtimeDebugger.Tests.Harness.Transformer;

/// <summary>Publishes the rewriter (src/Transformation) in its two forms: IL that <c>dotnet</c> runs on any OS, and compiled ahead of time for one OS and CPU.</summary>
/// <remarks>
/// Shared by the packaging commands and the test that compares the two forms, so that both publish the same way.
/// The project file declares the ahead-of-time build, and the lock was written for that. A publish that passes other properties must not restore
/// (the restore would disagree with the lock), so each publish restores first with no properties and then publishes without restoring.
/// </remarks>
public static class TransformerPublish
{
    public const string AssemblyName = "RealtimeDebugger.Transformation";

    /// <summary>The OS and CPU of this machine in the form the ahead-of-time folders are named after, or null if the rewriter is not built ahead of time for it.</summary>
    /// <remarks>Matches RuntimeIdentifiers in the project file of the rewriter, and the folder names that the MSBuild targets and the ILPostProcessor of Unity look for.</remarks>
    public static string? HostNativeRuntimeIdentifier
    {
        get
        {
            if (RuntimeInformation.OSArchitecture != Architecture.X64)
            {
                return null;
            }

            return OperatingSystem.IsWindows() ? "win-x64" : OperatingSystem.IsLinux() ? "linux-x64" : null;
        }
    }

    /// <summary>Every OS and CPU the rewriter is built ahead of time for. A released package holds all of them.</summary>
    public static IReadOnlyList<string> NativeRuntimeIdentifiers { get; } = ["win-x64", "linux-x64"];

    public static string NativeFileName => OperatingSystem.IsWindows() ? AssemblyName + ".exe" : AssemblyName;

    public static string NativeFileNameFor(string runtimeIdentifier) =>
        runtimeIdentifier.StartsWith("win-", StringComparison.Ordinal) ? AssemblyName + ".exe" : AssemblyName;

    /// <summary>Smaller than any real one (about 7 MB); an empty or cut-off file is below it.</summary>
    public const long SmallestNativeSize = 1024 * 1024;

    /// <summary>null when the bytes are an x64 executable of the OS that <paramref name="runtimeIdentifier"/> names; otherwise what is wrong.</summary>
    /// <remarks>A file handed over from another machine is checked before it is packed: the build would fall back to the IL rewriter on a wrong one, so nothing else would notice.</remarks>
    public static string? NativeProblem(string runtimeIdentifier, ReadOnlySpan<byte> head, long length)
    {
        if (length < SmallestNativeSize)
        {
            return $"only {length} bytes";
        }

        var windows = runtimeIdentifier.StartsWith("win-", StringComparison.Ordinal);
        // PE: "MZ". ELF: the magic, then the machine at offset 18 (0x3E is x86-64)
        var matches = windows
            ? head.Length >= 2 && head[0] == (byte)'M' && head[1] == (byte)'Z'
            : head.Length >= 20 && head[..4].SequenceEqual("\u007fELF"u8) && head[18] == 0x3E && head[19] == 0x00;
        return matches ? null : $"not {(windows ? "a Windows" : "a Linux x64")} executable";
    }

    public static string? NativeProblem(string runtimeIdentifier, string file)
    {
        using var stream = File.OpenRead(file);
        Span<byte> head = stackalloc byte[20];
        var read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        return NativeProblem(runtimeIdentifier, head[..read], stream.Length);
    }

    public static string ProjectPath(string repositoryRoot) =>
        Path.Combine(repositoryRoot, "src", "Transformation", AssemblyName + ".csproj");

    /// <summary>Publishes the IL form (no apphost: it is started with <c>dotnet &lt;dll&gt;</c> on every OS).</summary>
    public static async Task<PublishResult> PortableAsync(string repositoryRoot, string configuration, string output)
    {
        var restore = await RunAsync("restore", ProjectPath(repositoryRoot), "-v:q", "--nologo");
        return restore.ExitCode != 0
            ? restore
            : await RunAsync(
                "publish", ProjectPath(repositoryRoot), "-c", configuration, "-o", output, "--no-restore",
                "-p:PublishAot=false", "-p:UseAppHost=false", "-v:q", "--nologo");
    }

    /// <summary>Publishes the ahead-of-time form for <paramref name="runtimeIdentifier"/> and leaves only the executable in <paramref name="output"/>.</summary>
    /// <remarks>Needs the platform's C toolchain (on Windows the C++ build tools of Visual Studio, on Linux clang and zlib). It cannot build for another OS.</remarks>
    public static async Task<PublishResult> NativeAsync(string repositoryRoot, string configuration, string runtimeIdentifier, string output)
    {
        var restore = await RunAsync("restore", ProjectPath(repositoryRoot), "-v:q", "--nologo");
        if (restore.ExitCode != 0)
        {
            return restore;
        }

        // Not quiet: the trim and AOT warnings are what the caller reads
        var publish = await RunAsync(
            "publish", ProjectPath(repositoryRoot), "-c", configuration, "-r", runtimeIdentifier, "-o", output, "--no-restore", "-v:m", "--nologo");
        if (publish.ExitCode == 0)
        {
            // Debug symbols of the native code (tens of MB) and of the referenced assemblies are not distributed
            foreach (var file in Directory.GetFiles(output).Where(file => Path.GetFileName(file) != NativeFileName))
            {
                File.Delete(file);
            }
        }

        return publish;
    }

    /// <summary>The list of what the build for <paramref name="runtimeIdentifier"/> holds, left by <see cref="NativeAsync"/>. Unlike the list of the IL rewriter, it names the .NET runtime that is compiled into the executable.</summary>
    public static string NativeDependencyFile(string repositoryRoot, string configuration, string runtimeIdentifier) =>
        Path.Combine(repositoryRoot, "src", "Transformation", "bin", configuration, "net10.0", runtimeIdentifier, AssemblyName + ".deps.json");

    /// <summary>The version of the .NET runtime compiled into the executable, read from <see cref="NativeDependencyFile"/>; null when the file does not name one.</summary>
    public static string? NativeRuntimeVersion(string dependencyFile, string runtimeIdentifier)
    {
        var marker = $"\"runtimepack.Microsoft.NETCore.App.Runtime.{runtimeIdentifier}/";
        var text = File.ReadAllText(dependencyFile);
        var start = text.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        start += marker.Length;
        return text[start..text.IndexOf('"', start)];
    }

    private static async Task<PublishResult> RunAsync(params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(DotnetHost.Path)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        // The scripts of the C++ build tools that the AOT compiler calls find the Visual Studio locator through the variable ProgramFiles(x86).
        // A POSIX shell on Windows drops that variable (its name is not a valid identifier there) and the link step fails, so the locator's folder is put on PATH
        if (OperatingSystem.IsWindows())
        {
            var installer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "Installer");
            if (Directory.Exists(installer))
            {
                startInfo.Environment["PATH"] = installer + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
            }
        }

        using var process = Process.Start(startInfo)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        return new PublishResult(process.ExitCode, output + await error, $"dotnet {string.Join(' ', arguments)}");
    }

    /// <param name="Output">Standard output and standard error of the last command that ran.</param>
    public sealed record PublishResult(int ExitCode, string Output, string Command)
    {
        /// <summary>Trim and AOT warnings (IL codes) in the output, without the project suffix that MSBuild appends.</summary>
        public IReadOnlyList<string> LinkerWarnings =>
            [.. Output.Split('\n')
                .Where(line => line.Contains(": warning IL", StringComparison.Ordinal))
                .Select(line => line.Trim())
                .Select(line => line.LastIndexOf(" [", StringComparison.Ordinal) is var suffix and > 0 ? line[..suffix] : line)
                .Distinct(StringComparer.Ordinal)];
    }
}
