using System.Diagnostics;

namespace RealtimeDebugger.Tests.Harness.Unity;

/// <summary>The Unity Editor running a PlayMode test in batchmode.</summary>
public sealed class UnityEditorRun : IAsyncDisposable
{
    private const string PlayStartMark = "[RTD-HARNESS] play start";

    private readonly UnityProcess _editor;

    internal UnityEditorRun(UnityProcess editor)
    {
        _editor = editor;
    }

    public string LogPath => _editor.LogPath;

    /// <summary>Waits until it enters Play and finishes loading the scene (about 30 seconds for startup and the start of Play).</summary>
    /// <remarks>Starting the Editor takes longer than the limit of a condition wait (<see cref="TestTimeouts.Condition"/>), so this waits with <see cref="TestTimeouts.UnityEditor"/>.</remarks>
    public async Task WaitForPlayStartAsync(CancellationToken ct = default)
    {
        var deadline = Stopwatch.GetTimestamp() + (long)(TestTimeouts.UnityEditor.TotalSeconds * Stopwatch.Frequency);
        while (!_editor.ReadLog().Contains(PlayStartMark, StringComparison.Ordinal))
        {
            if (_editor.HasExited)
            {
                _editor.ThrowIfFailed("the PlayMode test");
                throw new InvalidOperationException($"Unity exited before entering Play. Log: {LogPath}");
            }

            if (Stopwatch.GetTimestamp() > deadline)
            {
                throw new TimeoutException($"Unity did not enter Play within {TestTimeouts.UnityEditor}. Log: {LogPath}");
            }

            await Task.Delay(TestTimeouts.PollInterval, ct);
        }
    }

    /// <summary>Waits until the PlayMode test ends and the Editor closes. Throws if the test failed.</summary>
    public async Task WaitForExitAsync(CancellationToken ct = default)
    {
        await _editor.WaitForExitAsync(TestTimeouts.UnityEditor, "the PlayMode test", ct);
        _editor.ThrowIfFailed("the PlayMode test");
    }

    public ValueTask DisposeAsync()
    {
        _editor.Dispose();
        return ValueTask.CompletedTask;
    }
}
