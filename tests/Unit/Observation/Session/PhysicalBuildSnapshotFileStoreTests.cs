using System.Diagnostics;
using System.Text;
using RealtimeDebugger.Observation.Application.Files;
using RealtimeDebugger.Observation.Infrastructure.Session;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Fixtures.Protocol;

namespace RealtimeDebugger.Tests.Unit.Observation.Session;

/// <summary>
/// Copying and extracting a build snapshot (physical IO). Copying (bundling into a Recording) does not copy what a link (junction, symlink) inside points to (outside the folder).
/// Extracting (the zip delivered by registration) places only the entries named in the Map under the folder. Both place nothing when the limit on the count or the total size is exceeded.
/// IO uses real files (in a temporary folder). Where links cannot be created, it is skipped with that reason.
/// </summary>
public sealed class PhysicalBuildSnapshotFileStoreTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rtd-snapshot-copy-" + Guid.NewGuid().ToString("N"))).FullName;

    private string Source => Path.Combine(_root, "obj", "rtdg", "source-snapshot");

    private string Target => Path.Combine(_root, "builds", "b1", "source-snapshot");

    private string Outside => Path.Combine(_root, "outside");

    private readonly List<string> _links = [];

    public void Dispose()
    {
        // Links are deleted first, and only the links (deleting a junction inside a recursive delete is refused).
        foreach (var link in _links)
        {
            Directory.Delete(link);
        }

        Directory.Delete(_root, recursive: true);
    }

    /// <summary>Reading for comparison returns a missing file as "missing" (distinguished from unreadable; the caller maps both to "cannot be compared").</summary>
    [Fact]
    public void ReadFileBytes_ShouldSayMissing_WhenTheFileDoesNotExist()
    {
        Assert.Equal(ReadStatus.Missing, new PhysicalBuildSnapshotFileStore().ReadFileBytes(Path.Combine(_root, "missing.cs")).Status);
    }

    /// <summary>Positive control: nested files and files with the hidden attribute are also copied as is.</summary>
    [Fact]
    public async Task CopyDirectoryAsync_ShouldCopyNestedFiles()
    {
        WriteFile(Path.Combine(Source, "Program.cs"), "class Program {}");
        WriteFile(Path.Combine(Source, "Components", "Pages", "Detail.razor.cs"), "class Detail {}");
        var hidden = WriteFile(Path.Combine(Source, ".editorconfig"), "root = true");
        File.SetAttributes(hidden, File.GetAttributes(hidden) | FileAttributes.Hidden);

        await new PhysicalBuildSnapshotFileStore().CopyDirectoryAsync(Source, Target, TestContext.Current.CancellationToken);

        Assert.True(File.Exists(Path.Combine(Target, "Program.cs")));
        Assert.True(File.Exists(Path.Combine(Target, "Components", "Pages", "Detail.razor.cs")));
        Assert.True(File.Exists(Path.Combine(Target, ".editorconfig")));
    }

    [Fact]
    [Trait("Threat", "registration-paths")]
    public async Task CopyDirectoryAsync_ShouldNotFollowDirectoryLink()
    {
        WriteFile(Path.Combine(Source, "Program.cs"), "class Program {}");
        WriteFile(Path.Combine(Outside, "id_rsa"), "secret");
        CreateDirectoryLinkOrSkip(Path.Combine(Source, "linked"), Outside);

        await new PhysicalBuildSnapshotFileStore().CopyDirectoryAsync(Source, Target, TestContext.Current.CancellationToken);

        Assert.True(File.Exists(Path.Combine(Target, "Program.cs")));
        Assert.False(Directory.Exists(Path.Combine(Target, "linked")));
        Assert.False(File.Exists(Path.Combine(Target, "linked", "id_rsa")));
    }

    [Fact]
    [Trait("Threat", "registration-paths")]
    public async Task CopyDirectoryAsync_ShouldNotFollowFileLink()
    {
        WriteFile(Path.Combine(Source, "Program.cs"), "class Program {}");
        var secret = WriteFile(Path.Combine(Outside, "id_rsa"), "secret");
        try
        {
            File.CreateSymbolicLink(Path.Combine(Source, "id_rsa"), secret);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip($"File symbolic links cannot be created in this environment ({ex.GetType().Name}: Windows needs Developer Mode or the privilege).");
        }

        await new PhysicalBuildSnapshotFileStore().CopyDirectoryAsync(Source, Target, TestContext.Current.CancellationToken);

        Assert.True(File.Exists(Path.Combine(Target, "Program.cs")));
        Assert.False(File.Exists(Path.Combine(Target, "id_rsa")));
    }

    /// <summary>If the source folder itself is a link, it is not copied (the import takes the path that keeps only the Map).</summary>
    [Fact]
    [Trait("Threat", "registration-paths")]
    public async Task CopyDirectoryAsync_ShouldReject_WhenSourceItselfIsALink()
    {
        WriteFile(Path.Combine(Outside, "id_rsa"), "secret");
        Directory.CreateDirectory(Path.GetDirectoryName(Source)!);
        CreateDirectoryLinkOrSkip(Source, Outside);

        var copy = await new PhysicalBuildSnapshotFileStore().CopyDirectoryAsync(Source, Target, TestContext.Current.CancellationToken);

        Assert.False(copy.IsCopied);
        Assert.False(Directory.Exists(Target));
    }

    [Theory]
    [Trait("Threat", "registration-paths")]
    [InlineData(2, 1_000_000L)]
    [InlineData(100, 20L)]
    public async Task CopyDirectoryAsync_ShouldRejectAndLeaveNothing_WhenLimitIsExceeded(int maxFileCount, long maxTotalBytes)
    {
        WriteFile(Path.Combine(Source, "A.cs"), "class A {}");
        WriteFile(Path.Combine(Source, "B.cs"), "class B {}");
        WriteFile(Path.Combine(Source, "C.cs"), "class C {}");

        var copy = await new PhysicalBuildSnapshotFileStore(maxFileCount, maxTotalBytes).CopyDirectoryAsync(Source, Target, TestContext.Current.CancellationToken);

        Assert.False(copy.IsCopied);
        Assert.False(Directory.Exists(Target));
        Assert.False(Directory.Exists(Target + ".tmp"));
    }

    /// <summary>Positive control: the entries named in the Map are extracted to their relative paths (paths with `\` separators, built on Windows, are also looked up from the `/` entry names of the zip).</summary>
    [Fact]
    public async Task ExtractArchive_ShouldPlaceMapEntries_UnderTheTarget()
    {
        var archive = ProjectRegistrationMessages.Archive(new Dictionary<string, string> { ["Checkout\\Order.cs"] = "class Order {}" });

        var extract = await new PhysicalBuildSnapshotFileStore().ExtractArchiveAsync(
            archive, EntryPaths("Checkout\\Order.cs"), Target, TestContext.Current.CancellationToken);

        Assert.True(extract.IsCopied);
        Assert.Equal("class Order {}", File.ReadAllText(Path.Combine(Target, "Checkout", "Order.cs")));
        Assert.False(Directory.Exists(Target + ".tmp"));
    }

    public static TheoryData<string, byte[]> ArchivesRejected => new()
    {
        { "entry outside the map", ProjectRegistrationMessages.Archive(new Dictionary<string, string> { ["A.cs"] = "a", ["planted.cs"] = "x" }) },
        { "entry twice", Zip(("A.cs", "a"), ("A.cs", "again")) },
        { "not a zip", Encoding.UTF8.GetBytes("not a zip") },
    };

    /// <summary>An entry outside the Map, a duplicate, and a broken zip are rejected without placing anything (it is never partly imported).</summary>
    [Theory]
    [Trait("Threat", "registration-paths")]
    [MemberData(nameof(ArchivesRejected))]
    public async Task ExtractArchive_ShouldPlaceNothing_WhenTheArchiveDoesNotMatchTheMap(string label, byte[] archive)
    {
        var extract = await new PhysicalBuildSnapshotFileStore().ExtractArchiveAsync(
            archive, EntryPaths("A.cs"), Target, TestContext.Current.CancellationToken);

        Assert.False(extract.IsCopied, label);
        Assert.False(Directory.Exists(Target));
        Assert.False(Directory.Exists(Target + ".tmp"));
    }

    /// <summary>If the relative path looked up from the entry name leaves the folder, it is rejected without writing (a second guard for when it slipped through the Map validation).</summary>
    [Fact]
    [Trait("Threat", "registration-paths")]
    public async Task ExtractArchive_ShouldWriteNothingOutside_WhenAnEntryPathLeavesTheTarget()
    {
        var archive = Zip(("escape", "planted"));

        var extract = await new PhysicalBuildSnapshotFileStore().ExtractArchiveAsync(
            archive, new Dictionary<string, string> { ["escape"] = "../planted.cs" }, Target, TestContext.Current.CancellationToken);

        Assert.False(extract.IsCopied);
        Assert.Empty(Directory.EnumerateFiles(_root, "planted.cs", SearchOption.AllDirectories));
    }

    /// <summary>There is a limit on the count and on the total size actually extracted (zip bombs). When it is exceeded, nothing is placed.</summary>
    [Theory]
    [Trait("Threat", "registration-paths")]
    [InlineData(1, 1_000_000)]
    [InlineData(10, 5)]
    public async Task ExtractArchive_ShouldPlaceNothing_WhenTheArchiveExceedsTheLimit(int maxFileCount, long maxTotalBytes)
    {
        var archive = ProjectRegistrationMessages.Archive(new Dictionary<string, string> { ["A.cs"] = "class A {}", ["B.cs"] = "class B {}" });

        var extract = await new PhysicalBuildSnapshotFileStore(maxFileCount, maxTotalBytes).ExtractArchiveAsync(
            archive, EntryPaths("A.cs", "B.cs"), Target, TestContext.Current.CancellationToken);

        Assert.False(extract.IsCopied);
        Assert.False(Directory.Exists(Target));
        Assert.False(Directory.Exists(Target + ".tmp"));
    }

    private static Dictionary<string, string> EntryPaths(params string[] fileRelativePaths)
        => fileRelativePaths.ToDictionary(SourceSnapshotArchive.EntryName, path => path);

    /// <summary>A zip listing the entry names and contents as is (whether or not they match the Map).</summary>
    private static byte[] Zip(params (string EntryName, string Content)[] entries)
    {
        using var output = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(output, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (entryName, content) in entries)
            {
                using var stream = zip.CreateEntry(entryName).Open();
                stream.Write(Encoding.UTF8.GetBytes(content));
            }
        }

        return output.ToArray();
    }

    private static string WriteFile(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>
    /// Creates a folder link. On Windows a symlink needs Developer Mode or the privilege, so if it cannot be created, a junction (no privilege needed) is tried.
    /// In an environment where neither can be created, it is skipped with that reason ("does not follow" must not go green without a link).
    /// </summary>
    private void CreateDirectoryLinkOrSkip(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            _links.Add(link);
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!OperatingSystem.IsWindows())
            {
                Assert.Skip($"Directory symbolic links cannot be created in this environment ({ex.GetType().Name}).");
            }
        }

        using var mklink = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        mklink.WaitForExit();
        if (Directory.Exists(link))
        {
            _links.Add(link);
        }

        if (mklink.ExitCode != 0 || !Directory.Exists(link))
        {
            Assert.Skip($"Neither a directory symbolic link nor a junction can be created in this environment (mklink /J exited with {mklink.ExitCode}).");
        }
    }
}
