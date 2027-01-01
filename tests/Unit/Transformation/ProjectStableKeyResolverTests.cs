using RealtimeDebugger.Transformation.Infrastructure.BuildOutput;

namespace RealtimeDebugger.Tests.Unit.Transformation;

public sealed class ProjectStableKeyResolverTests : IDisposable
{
    private readonly string _temporaryRoot = Path.Combine(
        Path.GetTempPath(),
        $"rtd-project-stable-key-{Guid.NewGuid():N}");

    [Fact]
    public void Resolve_ShouldReturnDot_ForRootProject()
    {
        Directory.CreateDirectory(Path.Combine(_temporaryRoot, ".rtd"));

        Assert.Equal(".", ProjectStableKeyResolver.Resolve(_temporaryRoot));
    }

    [Fact]
    public void Resolve_ShouldReturnNestedPath_WithForwardSlashes()
    {
        Directory.CreateDirectory(Path.Combine(_temporaryRoot, ".rtd"));
        var projectDirectory = Directory.CreateDirectory(
            Path.Combine(_temporaryRoot, "src", "NestedProject"));

        Assert.Equal("src/NestedProject", ProjectStableKeyResolver.Resolve(projectDirectory.FullName));
    }

    [Fact]
    public void Resolve_ShouldReturnEmpty_WhenMarkerIsAbsent()
    {
        var projectDirectory = Directory.CreateDirectory(
            Path.Combine(_temporaryRoot, "src", "NestedProject"));

        Assert.Equal(string.Empty, ProjectStableKeyResolver.Resolve(projectDirectory.FullName));
    }

    [Fact]
    public void Resolve_ShouldAppendSuffixAsLastSegment()
    {
        Directory.CreateDirectory(Path.Combine(_temporaryRoot, ".rtd"));
        var projectDirectory = Directory.CreateDirectory(Path.Combine(_temporaryRoot, "dev", "UnityGame"));

        Assert.Equal("dev/UnityGame/Assembly-CSharp", ProjectStableKeyResolver.Resolve(projectDirectory.FullName, "Assembly-CSharp"));
    }

    [Fact]
    public void Resolve_ShouldUseSuffixAlone_ForRootProject()
    {
        Directory.CreateDirectory(Path.Combine(_temporaryRoot, ".rtd"));

        Assert.Equal("MyGame", ProjectStableKeyResolver.Resolve(_temporaryRoot, "MyGame"));
    }

    [Fact]
    public void Resolve_ShouldStayEmpty_WithSuffix_WhenMarkerIsAbsent()
    {
        var projectDirectory = Directory.CreateDirectory(Path.Combine(_temporaryRoot, "dev", "UnityGame"));

        Assert.Equal(string.Empty, ProjectStableKeyResolver.Resolve(projectDirectory.FullName, "Assembly-CSharp"));
    }

    [Theory]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("..")]
    public void Resolve_ShouldRejectSuffix_ThatIsNotASingleSegment(string suffix)
    {
        Directory.CreateDirectory(Path.Combine(_temporaryRoot, ".rtd"));

        Assert.Throws<ArgumentException>(() => ProjectStableKeyResolver.Resolve(_temporaryRoot, suffix));
    }

    [Fact]
    public void Resolve_ShouldUseActualDirectoryEntryCasing_OnCaseInsensitiveFileSystem()
    {
        Directory.CreateDirectory(Path.Combine(_temporaryRoot, ".rtd"));
        var projectDirectory = Directory.CreateDirectory(
            Path.Combine(_temporaryRoot, "Source", "NestedProject"));
        var wrongCasingPath = Path.Combine(_temporaryRoot, "source", "nestedproject");

        if (!Directory.Exists(wrongCasingPath))
        {
            // On a case-sensitive filesystem such as Linux, the path with the wrong casing does not exist in the first place.
            return;
        }

        Assert.Equal("Source/NestedProject", ProjectStableKeyResolver.Resolve(wrongCasingPath));
        Assert.NotEqual(projectDirectory.FullName, wrongCasingPath, StringComparer.Ordinal);
    }

    public void Dispose()
    {
        if (Directory.Exists(_temporaryRoot))
        {
            Directory.Delete(_temporaryRoot, recursive: true);
        }
    }
}
