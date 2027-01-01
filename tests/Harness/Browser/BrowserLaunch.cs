namespace RealtimeDebugger.Tests.Harness.Browser;

/// <summary>
/// How to find the browser started with CDP (Chrome / Chromium), and its startup arguments. Shared by the tests (<see cref="HeadlessBrowser"/>) and the development entry point (DevCli).
/// </summary>
public static class BrowserLaunch
{
    /// <summary>The environment variable that states the path of the executable explicitly. For using a browser that is not in the searched places (such as a build of Chromium).</summary>
    public const string BrowserPathEnvironmentVariableName = "RTD_BROWSER";

    /// <summary>
    /// The executable of a usable browser. The search order is the environment variable <see cref="BrowserPathEnvironmentVariableName"/> → Chrome / Chromium (the default folders of the OS, PATH). null if not found.
    /// Edge is never chosen automatically (because it implicitly signs in and starts syncing; to use it, state it in the environment variable).
    /// </summary>
    public static string? FindExecutable()
    {
        if (Environment.GetEnvironmentVariable(BrowserPathEnvironmentVariableName) is { Length: > 0 } configured)
        {
            return File.Exists(configured) ? configured : null;
        }

        string[] chromeCandidates =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Google", "Chrome", "Application", "chrome.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Google", "Chrome", "Application", "chrome.exe"),
            "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
        ];

        return chromeCandidates.FirstOrDefault(File.Exists)
            ?? FindOnPath("google-chrome", "google-chrome-stable", "chromium", "chromium-browser");
    }

    /// <summary>The startup arguments that open CDP with a disposable profile (the last one is the URL to open).</summary>
    public static IReadOnlyList<string> Arguments(int cdpPort, string profileDirectory, bool headless, string url)
    {
        List<string> arguments =
        [
            $"--remote-debugging-port={cdpPort}",
            $"--user-data-dir={profileDirectory}",
            "--no-first-run",
            "--no-default-browser-check",
            "--disable-sync",
            "--disable-extensions",
        ];
        if (headless)
        {
            arguments.AddRange(["--headless=new", "--window-size=1400,900"]);
        }

        arguments.Add(url);
        return arguments;
    }

    private static string? FindOnPath(params string[] names)
    {
        var directories = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);

        return names
            .SelectMany(name => directories.Select(directory => Path.Combine(directory, name)))
            .FirstOrDefault(File.Exists);
    }
}
