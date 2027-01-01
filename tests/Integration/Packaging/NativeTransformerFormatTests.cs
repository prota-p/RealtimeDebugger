using RealtimeDebugger.Tests.Harness.Transformer;

namespace RealtimeDebugger.Tests.Integration.Packaging;

/// <summary>The check that a rewriter compiled on another machine passes before it is packed.</summary>
[Trait("Category", "Integration")]
public class NativeTransformerFormatTests
{
    private static readonly byte[] Elf64 = [0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 3, 0, 0x3E, 0];
    private static readonly byte[] ElfArm64 = [0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 3, 0, 0xB7, 0];
    private static readonly byte[] Pe = [(byte)'M', (byte)'Z', 0x90, 0, 3, 0, 0, 0, 4, 0, 0, 0, 0xFF, 0xFF, 0, 0, 0xB8, 0, 0, 0];

    [Fact]
    public void NativeProblem_ShouldAcceptTheExecutableOfTheNamedOs()
    {
        Assert.Null(TransformerPublish.NativeProblem("linux-x64", Elf64, TransformerPublish.SmallestNativeSize));
        Assert.Null(TransformerPublish.NativeProblem("win-x64", Pe, TransformerPublish.SmallestNativeSize));
    }

    [Fact]
    public void NativeProblem_ShouldRejectAnExecutableOfAnotherOsOrCpu()
    {
        Assert.Equal("not a Linux x64 executable", TransformerPublish.NativeProblem("linux-x64", Pe, TransformerPublish.SmallestNativeSize));
        Assert.Equal("not a Linux x64 executable", TransformerPublish.NativeProblem("linux-x64", ElfArm64, TransformerPublish.SmallestNativeSize));
        Assert.Equal("not a Windows executable", TransformerPublish.NativeProblem("win-x64", Elf64, TransformerPublish.SmallestNativeSize));
    }

    [Fact]
    public void NativeProblem_ShouldRejectAnEmptyOrCutOffFile()
    {
        Assert.Equal("only 0 bytes", TransformerPublish.NativeProblem("linux-x64", [], 0));
        Assert.Equal("only 4096 bytes", TransformerPublish.NativeProblem("linux-x64", Elf64, 4096));
    }
}
