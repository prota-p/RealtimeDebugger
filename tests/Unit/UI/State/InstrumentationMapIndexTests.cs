using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.State;

/// <summary>The rules of Map → index (file / method / line → statement). The basis for Projections not having to scan all statements.</summary>
public sealed class InstrumentationMapIndexTests
{
    [Fact]
    public void Build_ShouldGroupStatementsByFile_InMapOrder()
    {
        var index = InstrumentationMapIndex.Build(InstrumentationMapFactory.Map(
            files: [InstrumentationMapFactory.File("A.cs"), InstrumentationMapFactory.File("B.cs")],
            statements:
            [
                InstrumentationMapFactory.Statement(fileId: 0),
                InstrumentationMapFactory.Statement(fileId: 1),
                InstrumentationMapFactory.Statement(fileId: 0),
            ]));

        Assert.Equal(2, index.FileCount);
        Assert.Equal([0, 2], index.StatementsOfFile(0).ToArray());
        Assert.Equal([1], index.StatementsOfFile(1).ToArray());
    }

    [Fact]
    public void Build_ShouldGroupStatementsByMethod_WithinFile()
    {
        var index = InstrumentationMapIndex.Build(InstrumentationMapFactory.Map(
            files:
            [
                InstrumentationMapFactory.File("A.cs", [InstrumentationMapFactory.Method("M0"), InstrumentationMapFactory.Method("M1", statementId: 1)]),
            ],
            statements:
            [
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 0),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 1),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 0),
            ]));

        Assert.Equal(2, index.MethodCount(0));
        Assert.Equal([0, 2], index.StatementsOfMethod(0, 0).ToArray());
        Assert.Equal([1], index.StatementsOfMethod(0, 1).ToArray());
    }

    /// <summary>A multi-line statement can be reached from each line of its span (the premise of Projections that color line by line).</summary>
    [Fact]
    public void Build_ShouldPlaceStatementOnEveryLineOfItsSpan()
    {
        var index = InstrumentationMapIndex.Build(InstrumentationMapFactory.Map(
            files: [InstrumentationMapFactory.File("A.cs")],
            statements:
            [
                InstrumentationMapFactory.Statement(fileId: 0, startLine: 2, endLine: 3),
                InstrumentationMapFactory.Statement(fileId: 0, startLine: 3, endLine: 3),
            ]));

        Assert.Empty(index.StatementsOnLine(0, 1).ToArray());
        Assert.Equal([0], index.StatementsOnLine(0, 2).ToArray());
        Assert.Equal([0, 1], index.StatementsOnLine(0, 3).ToArray());
    }

    /// <summary>Ids inconsistent with the Map and inverted spans are not put in the index, and out-of-range queries return empty (not an exception).</summary>
    [Fact]
    public void Build_ShouldSkipInvalidEntries_AndAnswerEmptyOutOfRange()
    {
        var index = InstrumentationMapIndex.Build(InstrumentationMapFactory.Map(
            files: [InstrumentationMapFactory.File("A.cs")],
            statements:
            [
                InstrumentationMapFactory.Statement(fileId: 5),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 9, startLine: 4, endLine: 2),
            ]));

        Assert.Equal([1], index.StatementsOfFile(0).ToArray());
        Assert.Empty(index.StatementsOfMethod(0, 9).ToArray());
        Assert.Empty(index.StatementsOnLine(0, 4).ToArray());
        Assert.Empty(index.StatementsOfFile(5).ToArray());
        Assert.Empty(index.StatementsOnLine(5, 1).ToArray());
    }
}
