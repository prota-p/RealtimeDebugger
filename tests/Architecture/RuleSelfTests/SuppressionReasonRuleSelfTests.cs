using RealtimeDebugger.Tests.Architecture.Governance.Rules.Code;

namespace RealtimeDebugger.Tests.Architecture.RuleSelfTests;

public class SuppressionReasonRuleSelfTests
{
    private const string Source = """
        #pragma warning disable RTD1801 // the caller leaves the mark
        // before startup there is nowhere to inject TimeProvider
        #pragma warning disable RTD1101
            #pragma warning disable RTD1702 //
        #pragma warning disable RTD1602
        #pragma warning disable CS0168
        #pragma warning restore RTD1801
        """;

    [Fact]
    public void Find_ShouldAcceptAReasonOnTheSameOrPreviousLine_AndStopEmptyOnes()
    {
        Assert.Equal(
            ["snippet.cs:4", "snippet.cs:5"],
            SuppressionReasonRule.Find([("snippet.cs", Source)]).Select(finding => finding.Location));
    }
}
