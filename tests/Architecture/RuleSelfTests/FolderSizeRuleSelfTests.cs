using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Governance.Rules.Code;

namespace RealtimeDebugger.Tests.Architecture.RuleSelfTests;

public class FolderSizeRuleSelfTests
{
    private static readonly RuleIdentity Identity = new("Arch.Sample.FolderSize", "Sample", "Sample");

    [Fact]
    public void Scan_ShouldReportOnlyFoldersOverTheLimit_CountingEachFolderAlone()
    {
        string[] files =
        [
            "tests/Full/A.cs", "tests/Full/B.cs", "tests/Full/README.md", "tests/Full/Inner/C.cs",
            "tests/Over/A.cs", "tests/Over/B.cs", "tests/Over/C.cs",
            "src/Over/A.cs", "src/Over/B.cs", "src/Over/C.cs",
        ];

        var violation = Assert.Single(FolderSizeRule.Scan(files, "tests/", maxFiles: 2, Identity).Violations);
        Assert.Equal(("tests/Over", "3 .cs files (limit 2)"), (violation.Location, violation.Reason));
    }

    [Fact]
    public void Scan_ShouldThrow_WhenNothingIsUnderTheRoot() =>
        Assert.Throws<InvalidOperationException>(() => FolderSizeRule.Scan(["src/A.cs"], "tests/", maxFiles: 2, Identity));
}
