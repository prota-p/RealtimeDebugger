using System.Diagnostics;
using RealtimeDebugger.Observation.Public.Recording;

namespace RealtimeDebugger.Tests.Unit.Observation.Recording;

/// <summary>
/// Deleting a Recording from the list removes files from the disk, by an id that a page sends. Only a folder directly under `recordings/` that the list enumerates
/// is deleted: never a path, never anything outside, never what a link points to. A loaded Recording and the one being written are kept.
/// Real folders that "would be deleted if the check were missing" are placed outside, and the result shows that they remain. IO uses real files (in a temporary folder).
/// </summary>
public sealed class RecordingDeleteTests : IDisposable
{
    private readonly RecordingRobustnessHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    /// <summary>Positive control: the folder and everything in it go away, and the list no longer has the Recording.</summary>
    [Fact]
    public async Task Delete_ShouldRemoveTheFolder_AndTheRecordingFromTheList()
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, recordingDirectory, _) = await _harness.FreezeAsync(ct);
        var recordingId = Path.GetFileName(recordingDirectory);
        Assert.Single((await readService.GetRecordingsAsync(ct)).Recordings);

        var result = await readService.DeleteRecordingAsync(recordingId, NotWriting, ct);

        Assert.Equal(RecordingDeleteResult.Deleted, result);
        Assert.False(Directory.Exists(recordingDirectory));
        var list = await readService.GetRecordingsAsync(ct);
        Assert.Empty(list.Recordings);
        Assert.Empty(list.Unreadable);
        Assert.Equal(RecordingDeleteResult.NotFound, await readService.DeleteRecordingAsync(recordingId, NotWriting, ct));
    }

    /// <summary>A Recording whose index cannot be read (it only takes up space in the list) can be deleted too.</summary>
    [Fact]
    public async Task Delete_ShouldRemoveARecordingThatCannotBeOpened()
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, recordingDirectory, _) = await _harness.FreezeAsync(ct);
        File.WriteAllText(Path.Combine(recordingDirectory, "recording-info.json"), "not json");
        Assert.Single((await readService.GetRecordingsAsync(ct)).Unreadable);

        Assert.Equal(RecordingDeleteResult.Deleted, await readService.DeleteRecordingAsync(Path.GetFileName(recordingDirectory), NotWriting, ct));

        Assert.False(Directory.Exists(recordingDirectory));
    }

    /// <summary>
    /// The id is not a name directly under `recordings/`: a relative reference, a path, an absolute path, or the name of a file.
    /// Nothing is deleted: neither the folder outside that the id points to, nor the Recording.
    /// </summary>
    [Theory]
    [Trait("Threat", "recording-delete")]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("../outside")]
    [InlineData("..\\outside")]
    [InlineData("{recording}/runs")]
    [InlineData("{recording}/../../outside")]
    [InlineData("{outside}")]
    [InlineData("a-file")]
    [InlineData("no-such-recording")]
    public async Task Delete_ShouldDeleteNothing_WhenTheIdIsNotAFolderDirectlyUnderRecordings(string recordingId)
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, recordingDirectory, _) = await _harness.FreezeAsync(ct);
        var recordingsRoot = Path.GetDirectoryName(recordingDirectory)!;
        var outside = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(recordingsRoot)!, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "keep.txt"), "keep");
        File.WriteAllText(Path.Combine(recordingsRoot, "a-file"), "keep");
        var filesBefore = Directory.GetFiles(_harness.Root, "*", SearchOption.AllDirectories).Order().ToList();
        var id = recordingId.Replace("{recording}", Path.GetFileName(recordingDirectory), StringComparison.Ordinal).Replace("{outside}", outside, StringComparison.Ordinal);

        var result = await readService.DeleteRecordingAsync(id, NotWriting, ct);

        Assert.Equal(RecordingDeleteResult.NotFound, result);
        Assert.Equal(filesBefore, Directory.GetFiles(_harness.Root, "*", SearchOption.AllDirectories).Order());
    }

    /// <summary>
    /// A link is deleted as a link. A Recording that holds a link to a folder outside, and a "Recording" that is itself a link to a folder outside,
    /// are removed from the list, and the files outside remain.
    /// </summary>
    [Fact]
    [Trait("Threat", "recording-delete")]
    public async Task Delete_ShouldNotDeleteWhatALinkPointsTo()
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, recordingDirectory, _) = await _harness.FreezeAsync(ct);
        var recordingsRoot = Path.GetDirectoryName(recordingDirectory)!;
        var outside = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(recordingsRoot)!, "outside")).FullName;
        var kept = Path.Combine(outside, "keep.txt");
        File.WriteAllText(kept, "keep");
        CreateDirectoryLink(Path.Combine(recordingDirectory, "runs", "link-inside"), outside);
        CreateDirectoryLink(Path.Combine(recordingsRoot, "link-recording"), outside);
        Assert.True(File.Exists(Path.Combine(recordingsRoot, "link-recording", "keep.txt")));

        Assert.Equal(RecordingDeleteResult.Deleted, await readService.DeleteRecordingAsync(Path.GetFileName(recordingDirectory), NotWriting, ct));
        Assert.Equal(RecordingDeleteResult.Deleted, await readService.DeleteRecordingAsync("link-recording", NotWriting, ct));

        Assert.False(Directory.Exists(recordingDirectory));
        Assert.False(Directory.Exists(Path.Combine(recordingsRoot, "link-recording")));
        Assert.True(File.Exists(kept));
    }

    /// <summary>A loaded Recording is kept (its images are read from the files on request). It can be deleted once the last window closes it.</summary>
    [Fact]
    [Trait("Threat", "recording-delete")]
    public async Task Delete_ShouldKeepALoadedRecording_UntilItIsClosed()
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, recordingDirectory, _) = await _harness.FreezeAsync(ct);
        var recordingId = Path.GetFileName(recordingDirectory);
        var lease = await readService.OpenRecordingAsync(recordingId, ct);
        Assert.NotNull(lease);

        Assert.Equal(RecordingDeleteResult.Opened, await readService.DeleteRecordingAsync(recordingId, NotWriting, ct));
        Assert.True(File.Exists(Path.Combine(recordingDirectory, "recording-info.json")));

        lease.Dispose();

        Assert.Equal(RecordingDeleteResult.Deleted, await readService.DeleteRecordingAsync(recordingId, NotWriting, ct));
    }

    /// <summary>The Recording that Freeze is writing now is kept (deleting it would leave Freeze writing into a folder that is gone).</summary>
    [Fact]
    [Trait("Threat", "recording-delete")]
    public async Task Delete_ShouldKeepTheRecordingBeingWritten()
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, recordingDirectory, _) = await _harness.FreezeAsync(ct);
        var recordingId = Path.GetFileName(recordingDirectory);

        Assert.Equal(RecordingDeleteResult.Writing, await readService.DeleteRecordingAsync(recordingId, () => recordingId, ct));

        Assert.True(File.Exists(Path.Combine(recordingDirectory, "recording-info.json")));
    }

    private static string? NotWriting() => null;

    // A junction on Windows (needs no privilege, unlike a symbolic link there), a symbolic link elsewhere.
    private static void CreateDirectoryLink(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }

        using var process = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        process.WaitForExit();
        Assert.True(Directory.Exists(link), "the junction could not be created: " + process.StandardError.ReadToEnd());
    }
}
