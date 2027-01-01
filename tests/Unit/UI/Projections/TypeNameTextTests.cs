using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.UI.Projections;

namespace RealtimeDebugger.Tests.Unit.UI.Projections;

/// <summary>Telling apart values whose summary is only a type name, and the short type name shown on list rows.</summary>
public sealed class TypeNameTextTests
{
    [Theory]
    [InlineData("Shop.Domain.Item", "Item")]
    [InlineData("Item", "Item")]
    [InlineData("Shop.Program+Cart", "Program+Cart")]
    [InlineData("System.Int32[]", "Int32[]")]
    [InlineData("System.Int32[,]", "Int32[,]")]
    [InlineData("System.Collections.Generic.List`1[Shop.Item]", "List<Item>")]
    [InlineData("System.Collections.Generic.Dictionary`2[System.String,System.Collections.Generic.List`1[System.Int32]]", "Dictionary<String,List<Int32>>")]
    [InlineData("System.Collections.Generic.List`1[System.Int32][]", "List<Int32>[]")]
    [InlineData("System.Collections.Generic.List`1[System.Int32", "System.Collections.Generic.List`1[System.Int32")]
    public void Short_ShouldDropNamespacesAndWriteGenericsWithAngleBrackets(string typeName, string expected) =>
        Assert.Equal(expected, TypeNameText.Short(typeName));

    /// <summary>The form of the type name field (generic arguments enclosed in `[[...]]` with their assembly) is also read as the same short name, and the assembly names are dropped. A form that cannot be read stays as is.</summary>
    [Theory]
    [InlineData("System.Collections.Generic.List`1[[System.Int32, System.Private.CoreLib, Version=10.0.0.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e]]", "List<Int32>")]
    [InlineData(
        "System.Collections.Generic.Dictionary`2[[System.String, System.Private.CoreLib, Version=10.0.0.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e],"
        + "[System.Collections.Generic.List`1[[Shop.Item, Shop, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null]], System.Private.CoreLib, Version=10.0.0.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e]]",
        "Dictionary<String,List<Item>>")]
    [InlineData("System.Collections.Generic.List`1[[System.Int32[], System.Private.CoreLib, Version=10.0.0.0]][]", "List<Int32[]>[]")]
    [InlineData("System.Collections.Generic.List`1[[System.Int32, System.Private.CoreLib", "System.Collections.Generic.List`1[[System.Int32, System.Private.CoreLib")]
    public void Short_ShouldReadTheAssemblyQualifiedArgumentsOfTheTypeNameField(string typeName, string expected) =>
        Assert.Equal(expected, TypeNameText.Short(typeName));

    /// <summary>Regarded as only a type name only when the summary of an object is the same as the full name (the ToString() form for a generic).</summary>
    [Fact]
    public void IsTypeNameOnly_ShouldMatchTheDefaultToStringOfTheType()
    {
        Assert.True(TypeNameText.IsTypeNameOnly(Object("Shop.Item", "Shop.Item")));
        Assert.True(TypeNameText.IsTypeNameOnly(Object(
            "System.Collections.Generic.List`1[[Shop.Item, Shop, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null]]",
            "System.Collections.Generic.List`1[Shop.Item]")));

        Assert.False(TypeNameText.IsTypeNameOnly(Object("Shop.Item", "Item #3")));
        Assert.False(TypeNameText.IsTypeNameOnly(Object("Shop.Item", "Shop.Item2")));
        Assert.False(TypeNameText.IsTypeNameOnly(new VariableNode("s", "System.String", "System.String", VariableKind.String, [])));
        Assert.False(TypeNameText.IsTypeNameOnly(new VariableNode("x", string.Empty, "null", VariableKind.Null, [])));
        Assert.Equal("Item #3", TypeNameText.ShortSummary(Object("Shop.Item", "Item #3")));
        Assert.Equal("Item", TypeNameText.ShortSummary(Object("Shop.Item", "Shop.Item")));
    }

    private static VariableNode Object(string typeName, string summary) => new("v", typeName, summary, VariableKind.Object, []);
}
