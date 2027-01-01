using RealtimeDebugger.Observation.Application.Registration;
using RealtimeDebugger.Protocol.InstrumentationMap;
using System.Text;

namespace RealtimeDebugger.Tests.Unit.Observation.Registration;

/// <summary>Builds the anchor table from the source zip delivered at registration: only files in the Map are read, how line breaks are counted, the BOM, and a table without source for a broken zip or one over the limit.</summary>
public sealed class StatementAnchorTableReaderTests
{
    private static readonly ProjectInstrumentationMap Map = StatementAnchorTableTests.CheckoutMap;

    [Theory]
    [InlineData("\r\n")]
    [InlineData("\n")]
    [InlineData("\r")]
    public void Read_ShouldBuildTheTable_FromTheDeliveredSource_WithAnyLineBreak(string lineBreak)
    {
        var archive = Archive(("Services/Checkout.cs", Encoding.UTF8.GetBytes(string.Join(lineBreak, StatementAnchorTableTests.CheckoutSource))));

        var table = StatementAnchorTableReader.Read(Map, archive);

        Assert.Equal("var total = Sum(order);", table.AnchorOf(1)?.Text);
        Assert.Equal(1, table.AnchorOf(2)?.Occurrence);
    }

    [Fact]
    public void Read_ShouldHonorTheByteOrderMark()
    {
        var withBom = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(string.Join("\n", StatementAnchorTableTests.CheckoutSource))).ToArray();

        var table = StatementAnchorTableReader.Read(Map, Archive(("Services/Checkout.cs", withBom)));

        // The BOM does not get into the text of line 1 (here the statement on line 5 shows that the line counting is not shifted).
        Assert.Equal("Log();", table.AnchorOf(0)?.Text);
    }

    [Fact]
    public void Read_ShouldIgnoreEntriesThatAreNotInTheMap()
    {
        var archive = Archive(
            ("Services/Checkout.cs", Encoding.UTF8.GetBytes(string.Join("\n", StatementAnchorTableTests.CheckoutSource))),
            ("Secrets/appsettings.json", Encoding.UTF8.GetBytes("{}")));

        var table = StatementAnchorTableReader.Read(Map, archive);

        Assert.NotNull(table.AnchorOf(0));
        // Even a file in the Map has no text if it is not in the zip.
        Assert.Null(table.AnchorOf(5));
    }

    [Fact]
    public void Read_ShouldReturnATableWithoutSource_WhenNothingWasDelivered()
    {
        Assert.Null(StatementAnchorTableReader.Read(Map, archive: null).AnchorOf(0));
    }

    [Fact]
    public void Read_ShouldReturnATableWithoutSource_WhenTheArchiveIsBroken()
    {
        var table = StatementAnchorTableReader.Read(Map, [0x50, 0x4B, 0x03, 0x04, 0xFF, 0xFF]);

        Assert.Null(table.AnchorOf(0));
        // It can still be compared by file and method name.
        Assert.Null(table.MismatchOf(0, new("Services/Checkout.cs", "Shop.Checkout.Handle()", "x", 0)));
    }

    [Fact]
    public void Read_ShouldReturnATableWithoutSource_WhenTheExpandedSourceExceedsTheLimit()
    {
        var archive = Archive(("Services/Checkout.cs", Encoding.UTF8.GetBytes(string.Join("\n", StatementAnchorTableTests.CheckoutSource))));

        // Never build a partial table.
        var table = StatementAnchorTableReader.Read(Map, archive, maxTotalBytes: 16);

        Assert.Null(table.AnchorOf(0));
    }

    private static byte[] Archive(params (string FileRelativePath, byte[] Content)[] files) => SourceSnapshotArchive.Create(files);
}
