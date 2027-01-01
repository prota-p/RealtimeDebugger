using RealtimeDebugger.Observation.Public;

namespace RealtimeDebugger.Tests.Unit.Observation;

/// <summary>
/// Turns a relative path received from outside into an absolute path only when it stays under the folder (root). Both the reading side and the writing side go through this (all the inputs of L-17 are tried).
/// Does not touch the file system (root does not have to exist).
/// </summary>
/// <remarks><c>GetFullPath</c> does not expand 8.3 short names (`PROGRA~1`), so they are outside the containment check.</remarks>
public sealed class ContainedPathTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "rtd-contained-path", "root");

    [Theory]
    [Trait("Threat", "registration-paths")]
    [Trait("Threat", "session-write-path")]
    [Trait("Threat", "recording-paths")]
    [InlineData("..")]
    [InlineData("../x")]
    [InlineData("..\\root2\\x")]
    [InlineData("../root2/x")]
    [InlineData("a/../../x")]
    [InlineData("a/../b")]
    [InlineData("C:/x")]
    [InlineData("C:\\x")]
    [InlineData("C:foo")]
    [InlineData("\\\\host\\share\\x")]
    [InlineData("//host/share/x")]
    [InlineData("\\\\?\\C:\\x")]
    [InlineData("\\\\.\\C:\\x")]
    [InlineData("/etc/passwd")]
    [InlineData("a:stream")]
    [InlineData("a::$DATA")]
    [InlineData("a.")]
    [InlineData("a ")]
    [InlineData("CON")]
    [InlineData("NUL.txt")]
    [InlineData("com1")]
    [InlineData("a\u0001b")]
    [InlineData("a//b")]
    [InlineData(".")]
    [InlineData("")]
    [InlineData(null)]
    public void TryCombine_ShouldReject_WhenRelativePathCanLeaveTheRoot(string? relativePath)
    {
        Assert.False(ContainedPath.TryCombine(Root, relativePath, out var fullPath));
        Assert.Null(fullPath);
    }

    /// <summary>Positive control: with either separator, the result is an absolute path under root.</summary>
    [Theory]
    [InlineData("Program.cs", new[] { "Program.cs" })]
    [InlineData("src/My App/日本語.cs", new[] { "src", "My App", "日本語.cs" })]
    [InlineData("Components\\Pages\\Detail.razor.cs", new[] { "Components", "Pages", "Detail.razor.cs" })]
    [InlineData(".editorconfig", new[] { ".editorconfig" })]
    [InlineData("a.b.c", new[] { "a.b.c" })]
    public void TryCombine_ShouldReturnPathUnderRoot_ForRegularRelativePaths(string relativePath, string[] expectedSegments)
    {
        Assert.True(ContainedPath.TryCombine(Root, relativePath, out var fullPath));
        Assert.Equal(Path.Combine([Root, .. expectedSegments]), fullPath);
    }

    [Fact]
    public void TryCombine_ShouldAcceptRootWithTrailingSeparator()
    {
        Assert.True(ContainedPath.TryCombine(Root + Path.DirectorySeparatorChar, "a.cs", out var fullPath));
        Assert.Equal(Path.Combine(Root, "a.cs"), fullPath);
    }

    [Fact]
    public void TryCombine_ShouldReject_WhenRootIsEmpty()
    {
        Assert.False(ContainedPath.TryCombine(string.Empty, "a.cs", out _));
    }

    /// <summary>UNC, device, relative and drive-relative paths are rejected before opening (for UNC, Windows goes to authenticate with the peer as soon as an open is attempted).</summary>
    [Theory]
    [Trait("Threat", "registration-paths")]
    [InlineData("\\\\host\\share\\ProjectInstrumentationMap.json")]
    [InlineData("//host/share/ProjectInstrumentationMap.json")]
    [InlineData("\\\\?\\C:\\x\\ProjectInstrumentationMap.json")]
    [InlineData("\\\\.\\C:\\x\\ProjectInstrumentationMap.json")]
    [InlineData("\\\\?\\UNC\\host\\share\\x")]
    [InlineData("C:foo\\ProjectInstrumentationMap.json")]
    [InlineData("obj\\ProjectInstrumentationMap.json")]
    [InlineData("\\x\\ProjectInstrumentationMap.json")]
    [InlineData("")]
    [InlineData(null)]
    public void IsLocalAbsolutePath_ShouldReject_RemoteDeviceAndRelativePaths(string? path)
    {
        Assert.False(ContainedPath.IsLocalAbsolutePath(path));
    }

    [Fact]
    [Trait("Threat", "registration-paths")]
    public void IsLocalAbsolutePath_ShouldReject_ControlCharacters()
    {
        Assert.False(ContainedPath.IsLocalAbsolutePath(Path.Combine(Root, "a\u0001b")));
    }

    /// <summary>Positive control: fully qualified paths of this PC (with a drive on Windows, starting with `/` on Unix).</summary>
    [Fact]
    public void IsLocalAbsolutePath_ShouldAccept_LocalFullyQualifiedPaths()
    {
        Assert.True(ContainedPath.IsLocalAbsolutePath(Path.Combine(Root, "obj", "ProjectInstrumentationMap.json")));
        Assert.True(ContainedPath.IsLocalAbsolutePath(OperatingSystem.IsWindows() ? "C:\\repo\\My App\\obj\\x.json" : "/repo/My App/obj/x.json"));
    }
}
