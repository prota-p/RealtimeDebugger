using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.Code;

/// <summary>The location and authority of the source Code reads. "The code from that time" is the authority; only when it is missing does it fall back to the current disk, and the drift is stated explicitly.</summary>
public sealed class SourceLocationProjectionTests
{
    [Fact]
    public void Resolve_ShouldReadBuildSnapshot_WhenAvailable()
    {
        var run = new UiProjectStateBuilder()
            .WithFile("src/Worker.cs")
            .WithSource(rootPath: @"C:\repo\src\App", buildSnapshotDirectory: @"C:\repo\.rtd\session\builds\b1")
            .Build();

        var location = SourceLocationProjection.Resolve(run.Projects.Single(), fileIndex: 0)!;

        Assert.Equal(SourceAuthority.Snapshot, location.Authority);
        Assert.Equal(Path.GetFullPath(Path.Combine(@"C:\repo\.rtd\session\builds\b1", "source-snapshot", "src", "Worker.cs")), location.Path);
        Assert.Equal(SourceDrift.None, location.Drift);
    }

    /// <summary>A build without a snapshot falls back to the current disk. The fact of the drift is carried as is, and the display side warns.</summary>
    [Fact]
    public void Resolve_ShouldFallBackToDisk_AndCarryDrift_WhenSnapshotIsMissing()
    {
        var run = new UiProjectStateBuilder()
            .WithFile("Worker.cs")
            .WithSource(rootPath: @"C:\repo\src\App", buildSnapshotDirectory: null)
            .WithDrift("Worker.cs", SourceDrift.Modified)
            .Build();

        var location = SourceLocationProjection.Resolve(run.Projects.Single(), fileIndex: 0)!;

        Assert.Equal(SourceAuthority.Disk, location.Authority);
        Assert.Equal(Path.GetFullPath(Path.Combine(@"C:\repo\src\App", "Worker.cs")), location.Path);
        Assert.Equal(SourceDrift.Modified, location.Drift);
    }

    /// <summary>With neither a snapshot nor a root on the current disk (a Recording without a bundled one, a provisional project whose registration has not arrived), there is no source to draw. Returns "absent" instead of throwing.</summary>
    [Fact]
    public void Resolve_ShouldReturnAbsent_WhenNoSourceCanBeRead()
    {
        var run = new UiProjectStateBuilder()
            .WithFile("Worker.cs")
            .WithSource(rootPath: string.Empty, buildSnapshotDirectory: null)
            .Build();

        var location = SourceLocationProjection.Resolve(run.Projects.Single(), fileIndex: 0)!;

        Assert.Equal(string.Empty, location.Path);
        Assert.Equal(SourceAuthority.Absent, location.Authority);
    }

    /// <summary>
    /// Only when the snapshot lacks the source of that file from that time does live fall back to the current disk (other files stay on the snapshot).
    /// A Recording (no root on the current disk) does not fall back and says "absent".
    /// </summary>
    [Fact]
    public void Resolve_ShouldFallBackPerFile_WhenTheSnapshotLacksTheFile()
    {
        var live = new UiProjectStateBuilder()
            .WithFile("Worker.cs")
            .WithFile("Generated.cs")
            .WithSource(rootPath: @"C:\repo\src\App", buildSnapshotDirectory: @"C:\repo\.rtd\session\builds\b1")
            .WithSnapshotGaps(["Generated.cs"])
            .Build();
        var recording = new UiProjectStateBuilder()
            .WithFile("Worker.cs")
            .WithFile("Generated.cs")
            .WithSource(rootPath: string.Empty, buildSnapshotDirectory: @"C:\rec\builds\b1")
            .WithSnapshotGaps(["Generated.cs"])
            .Build();

        Assert.Equal(SourceAuthority.Snapshot, SourceLocationProjection.Resolve(live.Projects.Single(), fileIndex: 0)!.Authority);
        var fallback = SourceLocationProjection.Resolve(live.Projects.Single(), fileIndex: 1)!;
        Assert.Equal((SourceAuthority.Disk, Path.GetFullPath(Path.Combine(@"C:\repo\src\App", "Generated.cs"))), (fallback.Authority, fallback.Path));
        Assert.Equal(SourceAuthority.Snapshot, SourceLocationProjection.Resolve(recording.Projects.Single(), fileIndex: 0)!.Authority);
        Assert.Equal(SourceAuthority.Absent, SourceLocationProjection.Resolve(recording.Projects.Single(), fileIndex: 1)!.Authority);
    }

    /// <summary>
    /// If a relative path in the Map points outside the storage location (the snapshot, the project folder), no location to read is returned (null = cannot be read).
    /// In a Recording the Map is something people handed over; in live too, this is a second layer of defense against values that slipped through the registration validation.
    /// </summary>
    [Theory]
    [Trait("Threat", "registration-paths")]
    [Trait("Threat", "recording-paths")]
    [InlineData("C:/Windows/win.ini", true)]
    [InlineData("..\\..\\.ssh\\id_rsa", true)]
    [InlineData("\\\\host\\share\\x.cs", true)]
    [InlineData("C:/Windows/win.ini", false)]
    [InlineData("../../.ssh/id_rsa", false)]
    [InlineData("\\\\host\\share\\x.cs", false)]
    public void Resolve_ShouldReturnNull_WhenRelativePathLeavesTheSourceRoot(string fileRelativePath, bool withSnapshot)
    {
        var run = new UiProjectStateBuilder()
            .WithFile(fileRelativePath)
            .WithSource(rootPath: @"C:\repo\src\App", buildSnapshotDirectory: withSnapshot ? @"C:\repo\.rtd\session\builds\b1" : null)
            .Build();

        Assert.Null(SourceLocationProjection.Resolve(run.Projects.Single(), fileIndex: 0));
    }

    [Fact]
    public void Resolve_ShouldReturnNull_ForFileIndexOutsideMap()
    {
        var run = new UiProjectStateBuilder().WithFile("Worker.cs").Build();

        Assert.Null(SourceLocationProjection.Resolve(run.Projects.Single(), fileIndex: 5));
    }
}
