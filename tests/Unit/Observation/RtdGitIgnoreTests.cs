using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Infrastructure;
using RealtimeDebugger.Observation.Infrastructure.Recording;
using RealtimeDebugger.Observation.Infrastructure.Session;

namespace RealtimeDebugger.Tests.Unit.Observation;

/// <summary>One `.gitignore` that keeps all the contents out of git is placed directly under `.rtd/` (neither the records nor the configuration make a diff in the user's repository).</summary>
public sealed class RtdGitIgnoreTests : IDisposable
{
    private readonly string _rtd = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rtd-gitignore-" + Guid.NewGuid().ToString("N"), ".rtd")).FullName;

    public void Dispose() => Directory.Delete(Path.GetDirectoryName(_rtd)!, recursive: true);

    [Fact]
    public async Task InitializeSessionDirectory_ShouldPlaceGitIgnoreThatIgnoresEverything_InTheRtdRoot()
    {
        var session = SessionFileLayout.BuildSessionDirectory(_rtd);

        await new AtomicSessionFileWriter().InitializeSessionDirectoryAsync(session, TestContext.Current.CancellationToken);

        Assert.Equal(RtdGitIgnore.Content, File.ReadAllText(Path.Combine(_rtd, ".gitignore")));
        Assert.Contains("*", File.ReadAllLines(Path.Combine(_rtd, ".gitignore")));
        // Only the one in the root is placed
        Assert.False(File.Exists(Path.Combine(session, ".gitignore")));
        Assert.False(File.Exists(Path.Combine(_rtd, "config", ".gitignore")));
    }

    [Fact]
    public async Task CreateRecordingDirectory_ShouldPlaceGitIgnoreInTheRtdRoot()
    {
        var recordings = Path.Combine(_rtd, "recordings");

        await new FileSystemRecordingStore().CreateRecordingDirectoryAsync(recordings, "2026-12-13_120000", TestContext.Current.CancellationToken);

        Assert.Equal(RtdGitIgnore.Content, File.ReadAllText(Path.Combine(_rtd, ".gitignore")));
        Assert.False(File.Exists(Path.Combine(recordings, ".gitignore")));
        Assert.Equal(["2026-12-13_120000"], new FileSystemRecordingStore().EnumerateRecordingDirectoryNames(recordings));
    }

    [Fact]
    public async Task CreateRecordingDirectory_ShouldKeepGitIgnoreTheUserWrote()
    {
        File.WriteAllText(Path.Combine(_rtd, ".gitignore"), "session/\nrecordings/\n");

        await new FileSystemRecordingStore().CreateRecordingDirectoryAsync(Path.Combine(_rtd, "recordings"), "2026-12-13_120000", TestContext.Current.CancellationToken);

        Assert.Equal("session/\nrecordings/\n", File.ReadAllText(Path.Combine(_rtd, ".gitignore")));
    }

    [Fact]
    public async Task CreateRecordingDirectory_ShouldPlaceGitIgnoreInTheFolderItself_WhenTheParentIsNotRtd()
    {
        var elsewhere = Path.Combine(Path.GetDirectoryName(_rtd)!, "elsewhere", "recordings");

        await new FileSystemRecordingStore().CreateRecordingDirectoryAsync(elsewhere, "2026-12-13_120000", TestContext.Current.CancellationToken);

        Assert.Equal(RtdGitIgnore.Content, File.ReadAllText(Path.Combine(elsewhere, ".gitignore")));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(elsewhere)!, ".gitignore")));
    }
}
