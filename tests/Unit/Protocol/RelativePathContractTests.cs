using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Tests.Unit.Protocol;

/// <summary>
/// The lexical contract of relative paths under a folder. Rejects forms that can point outside the folder and forms Windows reads as another name, without touching the file system
/// (the inputs of security checklist item L-17). Accepts both <c>/</c> and <c>\</c> as separators.
/// </summary>
public sealed class RelativePathContractTests
{
    /// <summary>The inputs of L-17. Each of them can point outside the folder, to another name, or to a device.</summary>
    [Theory]
    [Trait("Threat", "registration-paths")]
    [Trait("Threat", "recording-paths")]
    [InlineData("..")]
    [InlineData("../x")]
    [InlineData("a/../b")]
    [InlineData("a\\..\\..\\b")]
    [InlineData(".")]
    [InlineData("./a")]
    [InlineData("C:/x")]
    [InlineData("C:\\x")]
    [InlineData("C:foo")]
    [InlineData("\\\\host\\share\\x")]
    [InlineData("//host/share/x")]
    [InlineData("\\\\?\\C:\\x")]
    [InlineData("\\\\.\\C:\\x")]
    [InlineData("/etc/passwd")]
    [InlineData("\\x")]
    [InlineData("a:stream")]
    [InlineData("a::$DATA")]
    [InlineData("src/a.")]
    [InlineData("src/a ")]
    [InlineData("a./b")]
    [InlineData("a /b")]
    [InlineData("CON")]
    [InlineData("src/NUL.txt")]
    [InlineData("com1")]
    [InlineData("COM¹")]
    [InlineData("src/LPT².txt")]
    [InlineData("LPT9.log")]
    [InlineData("COM1 .txt")]
    [InlineData("conin$")]
    [InlineData("a\u0001b")]
    [InlineData("a\nb")]
    [InlineData("a//b")]
    [InlineData("a/")]
    [InlineData("a\\")]
    [InlineData("")]
    [InlineData(null)]
    public void IsValid_ShouldReject_WhenValueCanEscapeOrBeRenamed(string? value)
    {
        Assert.False(RelativePathContract.IsValid(value));
    }

    /// <summary>Positive control: FileRelativePath of a regular Map (separators of the OS it was built on, spaces, non-ASCII, a leading dot).</summary>
    [Theory]
    [InlineData("Program.cs")]
    [InlineData("src/My App/日本語.cs")]
    [InlineData("Components\\Pages\\Detail.razor.cs")]
    [InlineData(".editorconfig")]
    [InlineData("a.b.c")]
    [InlineData("CONSOLE.cs")]
    [InlineData("nul1.cs")]
    [InlineData("..a/b..c")]
    public void IsValid_ShouldAccept_RegularRelativePaths(string value)
    {
        Assert.True(RelativePathContract.IsValid(value));
    }

    [Fact]
    public void IsValid_ShouldRejectBackslash_WhenOnlySlashIsAllowed()
    {
        Assert.False(RelativePathContract.IsValid("src\\App", allowBackslash: false));
        Assert.True(RelativePathContract.IsValid("src/App", allowBackslash: false));
    }

    [Theory]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("")]
    public void IsValidSegment_ShouldReject_WhenSegmentContainsSeparatorOrIsEmpty(string segment)
    {
        Assert.False(RelativePathContract.IsValidSegment(segment));
    }
}
