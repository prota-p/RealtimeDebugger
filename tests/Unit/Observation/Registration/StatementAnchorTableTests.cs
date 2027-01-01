using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Protocol.InstrumentationMap;
using F = RealtimeDebugger.Tests.Fixtures.Protocol.InstrumentationMapFactory;

namespace RealtimeDebugger.Tests.Unit.Observation.Registration;

/// <summary>The table of statement anchors: slicing the text (Span, collapsing whitespace), how `occurrence` is counted, how statements without source are compared, and the reasons for a mismatch.</summary>
public sealed class StatementAnchorTableTests
{
    // Lines start at 1 (index + 1; Log() of Handle is on line 5, Ship is on line 10). Columns start at 1, and the end is exclusive.
    private static readonly string[] Source =
    [
        "class Checkout",
        "{",
        "    void Handle()",
        "    {",
        "        Log();",
        "        var total =",
        "            Sum(order);",
        "        Log();",
        "    }",
        "    void Ship() { Log(); }",
        "}",
    ];

    // 0: Log() (Handle) / 1: var total = Sum(order); (2 lines) / 2: Log() (Handle, the second one) / 3: Log() (Ship) / 4: the range is outside the source
    internal static readonly ProjectInstrumentationMap CheckoutMap = F.Map(
        files:
        [
            F.File("Services\\Checkout.cs", [F.Method("Shop.Checkout.Handle()"), F.Method("Shop.Checkout.Ship()")]),
            F.File("Services/Other.cs", [F.Method("Shop.Other.Run()")]),
        ],
        statements:
        [
            F.Statement(fileId: 0, methodId: 0, startLine: 5, startColumn: 9, endColumn: 15),
            F.Statement(fileId: 0, methodId: 0, startLine: 6, endLine: 7, startColumn: 9, endColumn: 24),
            F.Statement(fileId: 0, methodId: 0, startLine: 8, startColumn: 9, endColumn: 15),
            F.Statement(fileId: 0, methodId: 1, startLine: 10, startColumn: 19, endColumn: 25),
            F.Statement(fileId: 0, methodId: 0, startLine: 40, startColumn: 1, endColumn: 2),
            F.Statement(fileId: 1, methodId: 0, startLine: 1, startColumn: 1, endColumn: 5),
        ]);

    /// <summary>The contents of the first file of <see cref="CheckoutMap"/>.</summary>
    internal static IReadOnlyList<string> CheckoutSource => Source;

    private static StatementAnchorTable Table() => StatementAnchorTable.Build(CheckoutMap, fileId => fileId == 0 ? Source : null);

    [Fact]
    public void AnchorOf_ShouldSliceTheSpan_AndNormalizeFileAndWhitespace()
    {
        var anchor = Table().AnchorOf(1);

        // The separator is `/`, and in a multi-line text the line breaks and indentation are collapsed into one space.
        Assert.Equal(new StatementAnchor("Services/Checkout.cs", "Shop.Checkout.Handle()", "var total = Sum(order);", 0), anchor);
    }

    [Fact]
    public void AnchorOf_ShouldCountOccurrences_OfTheSameTextWithinTheSameMethod()
    {
        var table = Table();

        Assert.Equal(("Log();", 0), (table.AnchorOf(0)!.Text, table.AnchorOf(0)!.Occurrence));
        Assert.Equal(("Log();", 1), (table.AnchorOf(2)!.Text, table.AnchorOf(2)!.Occurrence));
        // The same text in another method is counted separately.
        Assert.Equal(("Shop.Checkout.Ship()", "Log();", 0), (table.AnchorOf(3)!.Method, table.AnchorOf(3)!.Text, table.AnchorOf(3)!.Occurrence));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(6)]
    [InlineData(4)] // the range does not fit in the source
    [InlineData(5)] // a file whose source was not delivered
    public void AnchorOf_ShouldBeNull_WhenTheTextCannotBeMade(int statementId)
    {
        Assert.Null(Table().AnchorOf(statementId));
    }

    [Fact]
    public void MismatchOf_ShouldBeNull_WhenEverythingMatches_IgnoringWhitespaceAndSeparators()
    {
        var anchor = new StatementAnchor("Services\\Checkout.cs", "Shop.Checkout.Handle()", "var   total =\r\n Sum(order);", 0);

        Assert.Null(Table().MismatchOf(1, anchor));
    }

    [Fact]
    public void MismatchOf_ShouldExplainEachKindOfMismatch()
    {
        var table = Table();
        var anchor = table.AnchorOf(2)!;

        Assert.Contains("is in 'Services/Checkout.cs', not in 'Other.cs'", table.MismatchOf(2, anchor with { File = "Other.cs" }));
        Assert.Contains("is in method 'Shop.Checkout.Handle()', not in 'Shop.Checkout.Ship()'", table.MismatchOf(2, anchor with { Method = "Shop.Checkout.Ship()" }));
        Assert.Contains("text is now 'Log();'", table.MismatchOf(2, anchor with { Text = "Trace();" }));
        Assert.Contains("occurrence 1 of the same text in the method, not 0", table.MismatchOf(2, anchor with { Occurrence = 0 }));
    }

    [Fact]
    public void MismatchOf_ShouldCompareOnlyFileAndMethod_WhenTheBuildHasNoSource()
    {
        var table = StatementAnchorTable.WithoutSource(CheckoutMap);
        var anchor = new StatementAnchor("Services/Checkout.cs", "Shop.Checkout.Handle()", "anything();", 7);

        // The text and occurrence cannot be checked, so they are not compared. An anchor for placing cannot be made.
        Assert.Null(table.MismatchOf(1, anchor));
        Assert.NotNull(table.MismatchOf(1, anchor with { Method = "Shop.Checkout.Ship()" }));
        Assert.Null(table.AnchorOf(1));
    }

    [Fact]
    public void MismatchOf_ShouldCompareOnlyFileAndMethod_ForAStatementWhoseFileWasNotDelivered()
    {
        var anchor = new StatementAnchor("Services/Other.cs", "Shop.Other.Run()", "anything();", 3);

        Assert.Null(Table().MismatchOf(5, anchor));
    }

    [Fact]
    public void AnchorOf_ShouldUseAnEmptyMethod_ForAStatementOutsideAnyMethod()
    {
        // Field initializers and the like have MethodId -1 (the contract of the Map). They can be placed and compared.
        var map = F.Map(
            files: [F.File("Services/Checkout.cs", [F.Method("Shop.Checkout.Handle()")])],
            statements: [F.Statement(fileId: 0, methodId: -1, startLine: 5, startColumn: 9, endColumn: 15)]);
        var table = StatementAnchorTable.Build(map, _ => Source);

        var anchor = table.AnchorOf(0);

        Assert.Equal(new StatementAnchor("Services/Checkout.cs", string.Empty, "Log();", 0), anchor);
        Assert.Null(table.MismatchOf(0, anchor!));
    }

    [Theory]
    [InlineData("  a \t b\r\n  c  ", "a b c")]
    [InlineData("\n\n", "")]
    [InlineData("x", "x")]
    public void NormalizeText_ShouldCollapseWhitespace_AndTrim(string text, string expected)
    {
        Assert.Equal(expected, StatementAnchor.NormalizeText(text));
    }
}
