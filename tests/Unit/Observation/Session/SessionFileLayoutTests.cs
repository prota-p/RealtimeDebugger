using RealtimeDebugger.Observation.Application.Session;

namespace RealtimeDebugger.Tests.Unit.Observation.Session;

/// <summary>
/// Checking the form of folder names (the inverse of the functions that build them), and building the run × project folder. The names inside a Recording are untrusted input, so
/// only the forms the writer builds are accepted, and the built path is returned only when it stays under the folder.
/// </summary>
public sealed class SessionFileLayoutTests
{
    private static readonly DateTimeOffset StartTime = DateTimeOffset.Parse("2026-08-28T08:53:01Z");
    private static readonly Guid RunId = Guid.Parse("a1b2c3d4-0000-4000-8000-000000000001");
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "rtd-session-layout", "session");

    [Fact]
    public void IsRunDirectoryName_ShouldAcceptWhatBuildRunDirectoryNameProduces()
    {
        Assert.True(SessionFileLayout.IsRunDirectoryName(SessionFileLayout.BuildRunDirectoryName(StartTime, RunId)));
        Assert.True(SessionFileLayout.IsRunDirectoryName("20260828T085301Z_a1b2c3d4"));
    }

    [Theory]
    [Trait("Threat", "recording-paths")]
    [InlineData("..")]
    [InlineData("../../outside")]
    [InlineData("C:/x")]
    [InlineData("20260828T085301Z_a1b2c3d4/..")]
    [InlineData("20260828T085301Z_A1B2C3D4")]
    [InlineData("20260828T085301Z_a1b2c3d")]
    [InlineData("20260828T085301Z_a1b2c3d45")]
    [InlineData("20260828X085301Z_a1b2c3d4")]
    [InlineData("2026082aT085301Z_a1b2c3d4")]
    [InlineData("20260828T085301Z-a1b2c3d4")]
    [InlineData("20260828T085301Z_a1b2c3g4")]
    [InlineData("")]
    [InlineData(null)]
    public void IsRunDirectoryName_ShouldReject_OtherForms(string? name)
    {
        Assert.False(SessionFileLayout.IsRunDirectoryName(name));
    }

    [Theory]
    [InlineData(1234UL)]
    [InlineData(123_456_789_012UL)]
    public void TryParseScreenshotFileNames_ShouldInvertTheBuilders(ulong tickSeq)
    {
        Assert.True(SessionFileLayout.TryParseScreenshotFileName(SessionFileLayout.BuildScreenshotFileName(tickSeq), out var imageTick));
        Assert.True(SessionFileLayout.TryParseScreenshotThumbnailFileName(SessionFileLayout.BuildScreenshotThumbnailFileName(tickSeq), out var thumbnailTick));
        Assert.Equal((tickSeq, tickSeq), (imageTick, thumbnailTick));
    }

    [Theory]
    [Trait("Threat", "recording-paths")]
    [InlineData("../../outside.jpg")]
    [InlineData("C:/Users/someone/.ssh/id_ed25519")]
    [InlineData("tick-00000001.thumb.jpg")]
    [InlineData("tick-1.jpg")]
    [InlineData("tick-0000000a.jpg")]
    [InlineData("tick-00000001.jpg/../../x.jpg")]
    [InlineData("tick-+0000001.jpg")]
    [InlineData("tick-00000001.JPG")]
    [InlineData("")]
    [InlineData(null)]
    public void TryParseScreenshotFileName_ShouldReject_OtherForms(string? fileName)
    {
        Assert.False(SessionFileLayout.TryParseScreenshotFileName(fileName, out _));
    }

    [Theory]
    [Trait("Threat", "recording-paths")]
    [InlineData("tick-00000001.jpg")]
    [InlineData("../tick-00000001.thumb.jpg")]
    [InlineData("tick-0000001.thumb.jpg")]
    public void TryParseScreenshotThumbnailFileName_ShouldReject_OtherForms(string fileName)
    {
        Assert.False(SessionFileLayout.TryParseScreenshotThumbnailFileName(fileName, out _));
    }

    private static readonly Guid BuildId = Guid.Parse("5a6b7c8d-1111-4222-8333-444444444444");

    /// <summary>Folders are separated by identity (BuildId), and the Key is a level on the way (a name). The root Key and a project without a key go into levels with fixed names.</summary>
    [Theory]
    [InlineData("src/My App", "projects/src/My App/5a6b7c8d-1111-4222-8333-444444444444")]
    [InlineData(".", "projects/_root/5a6b7c8d-1111-4222-8333-444444444444")]
    [InlineData("", "projects/_unkeyed/5a6b7c8d-1111-4222-8333-444444444444")]
    public void TryBuildRunProjectRelativePath_ShouldSeparateByBuild_UnderProjects(string projectStableKey, string expected)
    {
        Assert.True(SessionFileLayout.TryBuildRunProjectRelativePath(projectStableKey, BuildId, out var relativePath));
        Assert.Equal(expected, relativePath);
    }

    [Theory]
    [Trait("Threat", "session-write-path")]
    [Trait("Threat", "recording-paths")]
    [InlineData("C:/x")]
    [InlineData("../x")]
    [InlineData("src/../../x")]
    [InlineData("//host/share")]
    [InlineData("src\\App")]
    public void TryBuildRunProjectRelativePath_ShouldReject_WhenKeyLeavesTheRunFolder(string projectStableKey)
    {
        Assert.False(SessionFileLayout.TryBuildRunProjectRelativePath(projectStableKey, BuildId, out _));
    }

    [Fact]
    public void TryResolveRunProjectDirectory_ShouldReturnFolderUnderRoot()
    {
        var run = SessionFileLayout.BuildRunDirectoryName(StartTime, RunId);

        Assert.True(SessionFileLayout.TryResolveRunProjectDirectory(Root, run, "projects/src/My App/" + BuildId.ToString("D"), out var nested));
        Assert.Equal(Path.Combine(Root, "runs", run, "projects", "src", "My App", BuildId.ToString("D")), nested);
    }

    [Theory]
    [Trait("Threat", "session-write-path")]
    [Trait("Threat", "recording-paths")]
    [InlineData("projects/../../../x")]
    [InlineData("projects/C:/x")]
    [InlineData("screenshots")]
    [InlineData("run-info.json")]
    [InlineData("C:/x")]
    [InlineData("")]
    public void TryResolveRunProjectDirectory_ShouldReject_WhenDirectoryIsNotUnderProjects(string runProjectRelativePath)
    {
        Assert.False(SessionFileLayout.TryResolveRunProjectDirectory(Root, SessionFileLayout.BuildRunDirectoryName(StartTime, RunId), runProjectRelativePath, out _));
    }

    [Fact]
    [Trait("Threat", "recording-paths")]
    public void TryResolveRunProjectDirectory_ShouldReject_WhenRunFolderNameIsNotTheBuiltForm()
    {
        Assert.False(SessionFileLayout.TryResolveRunProjectDirectory(Root, "../../../outside", "projects/src/App/" + BuildId.ToString("D"), out _));
    }
}
