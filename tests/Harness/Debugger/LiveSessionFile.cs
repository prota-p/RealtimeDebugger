namespace RealtimeDebugger.Tests.Harness.Debugger;

/// <summary>
/// Reads the session files that the debugger keeps rewriting while it runs (`run-info.json`, `session-info.json`, `execution-activity.jsonl`).
/// </summary>
/// <remarks>
/// The writer replaces the whole file by renaming from an adjacent `.tmp`. On Windows, opening the file at the moment of the replacement fails as in use, so
/// the reader waits a little and retries (the same as the guidance for readers in `.rtd/SKILL.md`). An absent file is not retried (to wait for it, the caller waits on a condition).
/// </remarks>
public static class LiveSessionFile
{
    public static string ReadAllText(string path) => Retry(() => File.ReadAllText(path));

    public static string ReadFirstLine(string path) => Retry(() => File.ReadLines(path).First());

    private static T Retry<T>(Func<T> read)
    {
        var deadline = DateTimeOffset.UtcNow + TestTimeouts.Condition;
        while (true)
        {
            try
            {
                return read();
            }
            catch (IOException ex) when (ex is not FileNotFoundException and not DirectoryNotFoundException && DateTimeOffset.UtcNow < deadline)
            {
                Thread.Sleep(TestTimeouts.PollInterval);
            }
        }
    }
}
