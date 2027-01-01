using System.Diagnostics;

namespace RealtimeDebugger.Tests.Architecture.Governance.Docs;

/// <summary>List of the files of the repository (those git tracks, and untracked ones that .gitignore does not match), and the matches of .gitignore.</summary>
/// <remarks>
/// A document just written is also included in the checks before it is committed, and the Unity <c>Library</c> and the README of generated output are not.
/// That line is not drawn by reading .gitignore ourselves; git is asked.
/// </remarks>
public static class RepositoryFiles
{
    /// <summary>Paths relative to the root (separated by <c>/</c>). Excludes files deleted from the working tree but still in the index.</summary>
    public static IReadOnlyList<string> List(string repositoryRoot)
    {
        var output = RunGit(repositoryRoot, ["ls-files", "-z", "--cached", "--others", "--exclude-standard"], input: null, allowNoMatch: false);
        return [.. output.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.Ordinal)
            .Where(path => File.Exists(Path.Combine(repositoryRoot, path)))];
    }

    /// <summary>Of the passed paths (relative to the root), those that .gitignore matches (they need not exist, because documents mention the storage locations of generated output).</summary>
    public static IReadOnlySet<string> Ignored(string repositoryRoot, IReadOnlyCollection<string> paths)
    {
        var output = RunGit(repositoryRoot, ["check-ignore", "--no-index", "--stdin", "-z"], input: string.Join('\0', paths) + "\0", allowNoMatch: true);
        return output.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
    }

    private static string RunGit(string repositoryRoot, string[] arguments, string? input, bool allowNoMatch)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = repositoryRoot,
            RedirectStandardInput = input is not null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            UseShellExecute = false,
        };
        if (input is not null)
            start.StandardInputEncoding = new System.Text.UTF8Encoding(false);
        // Keeps the repository settings from starting an outside program (same argument as the git of the development entry point; "Security notes" in the DevCli README)
        foreach (var argument in (string[])["-c", "core.fsmonitor=false", .. arguments])
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("git could not be started");
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEndAsync();
        if (input is not null)
        {
            process.StandardInput.Write(input);
            process.StandardInput.Close();
        }

        process.WaitForExit();
        // check-ignore returns 1 when nothing matches
        if (process.ExitCode != 0 && !(allowNoMatch && process.ExitCode == 1))
            throw new InvalidOperationException($"git {arguments[0]} failed (exit code {process.ExitCode}): {errors.Result}");
        return output.Result;
    }
}
