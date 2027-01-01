namespace RealtimeDebugger.Tests.Harness;

/// <summary>
/// Records, one line each, the waits that took longer than <see cref="TestTimeouts.SlowWait"/> to be met.
/// </summary>
/// <remarks>
/// A wait that is slow but passes does not fail the test (failing on a wall-clock threshold would bring back flakiness in heavily loaded full test runs), so
/// if left alone, it keeps eating time without anyone noticing. Record it and show it every time in the summary of <c>dotnet dev.cs test</c>.
/// Records to the environment variable <c>RTD_SLOW_WAIT_LOG</c> (passed by <c>dotnet dev.cs test</c> per test project); if absent, does not record.
/// </remarks>
internal static class SlowWaits
{
    private static readonly string? LogPath = Environment.GetEnvironmentVariable("RTD_SLOW_WAIT_LOG");
    private static readonly Lock Gate = new();

    public static void Report(string description, TimeSpan elapsed, string callerFilePath, int callerLineNumber)
    {
        if (LogPath is null || elapsed < TestTimeouts.SlowWait)
        {
            return;
        }

        var line = $"{elapsed.TotalSeconds:F1}s\t{Path.GetFileName(callerFilePath)}:{callerLineNumber}\t{description}{Environment.NewLine}";

        lock (Gate)
        {
            File.AppendAllText(LogPath, line);
        }
    }
}
