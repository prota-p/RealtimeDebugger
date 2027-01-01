using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.UI.Projections;

namespace RealtimeDebugger.Tests.Unit.UI.Methods;

/// <summary>
/// The rule for shortening method names (ui/overview.md「全体レイアウト」).
/// Places that show a method name also show the file, so only the prefix shared by all methods in the file is dropped.
/// </summary>
public sealed class MethodDisplayNameTests
{
    /// <summary>With one type per file, both the namespace and the type name are shared, so both are dropped.</summary>
    [Fact]
    public void Shorten_ShouldDropNamespaceAndTypeName_WhenEveryMethodSharesThem()
    {
        Assert.Equal(
            ["TakeHit(Shell)", "FindIncomingShell()"],
            ShortNames("UnityDebuggee.BlueEnemyTank.TakeHit(Shell)", "UnityDebuggee.BlueEnemyTank.FindIncomingShell()"));
    }

    /// <summary>With multiple types in one file, the type name is not shared. It is kept, because dropping it would make it unclear which type the method belongs to.</summary>
    [Fact]
    public void Shorten_ShouldKeepTypeName_WhenFileHoldsMoreThanOneType()
    {
        Assert.Equal(
            ["Shell.Consume()", "ShellFaction.Parse(string)"],
            ShortNames("UnityDebuggee.Shell.Consume()", "UnityDebuggee.ShellFaction.Parse(string)"));
    }

    /// <summary>The prefix of a local function contains the name of the containing method. It is not dropped unless shared.</summary>
    [Fact]
    public void Shorten_ShouldKeepContainingMethodName_ForLocalFunctions()
    {
        Assert.Equal(
            ["Process()", "Process.Helper(int)"],
            ShortNames("MyApp.Svc.Process()", "MyApp.Svc.Process.Helper(int)"));
    }

    /// <summary>Parameter types are short names, so no dot appears inside the parentheses. Only the part before the parentheses is looked at for the cut.</summary>
    [Fact]
    public void Shorten_ShouldNotCutInsideParameterList()
    {
        Assert.Equal(
            ["PushOut(Vector3, float)", "PushOutOfInside(Vector3, Vector3, float)"],
            ShortNames("A.B.PushOut(Vector3, float)", "A.B.PushOutOfInside(Vector3, Vector3, float)"));
    }

    [Fact]
    public void Shorten_ShouldLeaveNameUnchanged_WhenThereIsNoSharedPrefix()
    {
        Assert.Equal(["Run", "Step"], ShortNames("Run", "Step"));
    }

    [Fact]
    public void Shorten_ShouldStopAtTheLastMatchingDotBoundary()
    {
        Assert.Equal(["B.One()", "C.Two()"], ShortNames("A.B.One()", "A.C.Two()"));
    }

    [Fact]
    public void Shorten_ShouldKeepMemberName_ForASingleMethodFile()
    {
        Assert.Equal(["Only()"], ShortNames("A.B.Only()"));
    }

    // The same usage as the projection: the shared prefix is computed once per file and passed for each method name.
    private static string[] ShortNames(params string[] methodNames)
    {
        var methods = FileOf(methodNames).MethodMappings;
        var sharedPrefixLength = MethodDisplayName.SharedPrefixLength(methods);
        return [.. methods.Select(method => MethodDisplayName.Shorten(method.MethodName, sharedPrefixLength))];
    }

    private static FileMapping FileOf(params string[] methodNames) =>
        InstrumentationMapFactory.File(
            "X.cs",
            [.. methodNames.Select((name, index) => InstrumentationMapFactory.Method(name, statementId: index))]);
}
