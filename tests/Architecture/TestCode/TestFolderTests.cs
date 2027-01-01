using RealtimeDebugger.Tests.Architecture.Docs;
using RealtimeDebugger.Tests.Architecture.Governance.Rules.Code;
using RealtimeDebugger.Tests.Architecture.Policies;
using static RealtimeDebugger.Tests.Architecture.Support.ArchitectureTestHelpers;

namespace RealtimeDebugger.Tests.Architecture.TestCode;

/// <summary>Size of the folders under <c>tests/</c>. The files are those of the repository (git tracks them, or does not ignore them).</summary>
public class TestFolderTests
{
    private const int MaxFilesPerFolder = 15;

    [Fact]
    public void TestFolders_ShouldHoldFewEnoughFiles() =>
        AssertSatisfied(FolderSizeRule.Scan(DocumentPolicy.Repository.Files, "tests/", MaxFilesPerFolder, ArchitecturePolicies.TestCode.FolderSize));
}
