using System.Diagnostics;

namespace RealtimeDebugger.DevCli;

/// <summary>Calls git.</summary>
internal static class Git
{
    /// <summary>Returns standard output (without leading and trailing whitespace). Throws <see cref="InvalidOperationException"/> if git is missing or fails.</summary>
    public static string Output(string repositoryRoot, params string[] arguments)
    {
        try
        {
            using var process = Process.Start(StartInfo(repositoryRoot, redirectInput: false, arguments))!;
            var errors = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode == 0
                ? output.Trim()
                : throw new InvalidOperationException($"git {string.Join(' ', arguments)} failed: {errors.Result.Trim()}");
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new InvalidOperationException("git was not found", ex);
        }
    }

    /// <summary>Starts a git that is written to through standard input and then read (such as <c>cat-file --batch</c>).</summary>
    public static Process StartWithInput(string repositoryRoot, params string[] arguments)
    {
        try
        {
            return Process.Start(StartInfo(repositoryRoot, redirectInput: true, arguments))!;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new InvalidOperationException("git was not found", ex);
        }
    }

    private static ProcessStartInfo StartInfo(string repositoryRoot, bool redirectInput, string[] arguments)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            UseShellExecute = false,
            RedirectStandardInput = redirectInput,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // Standard arguments (do not run the `core.fsmonitor` command in the repository's `.git/config`). Never call a git that runs an external diff tool
        foreach (var argument in (string[])["-c", "core.fsmonitor=false", "-C", repositoryRoot, .. arguments])
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    /// <summary>Whether the working tree has uncommitted changes (in tracked files).</summary>
    public static bool IsDirty(string repositoryRoot) =>
        Output(repositoryRoot, "status", "--porcelain", "--untracked-files=no").Length > 0;
}
