using RealtimeDebugger.UnityCodeGen;

namespace RealtimeDebugger.Tests.Unit.UnityCodeGen;

public sealed class AsmdefFileTests
{
    [Fact]
    public void Parse_ShouldReadTopLevelNameAndPlatforms_IgnoringNestedNames()
    {
        // The elements of versionDefines also have name. They are not mixed up even when written before the top-level name
        var asmdef = AsmdefFile.Parse("""
            {
                "versionDefines": [ { "name": "com.unity.inputsystem", "expression": "1.0", "define": "HAS_INPUT" } ],
                "name": "MyGame.Editor",
                "references": [ "MyGame" ],
                "includePlatforms": [ "Editor" ],
                "excludePlatforms": []
            }
            """);

        Assert.NotNull(asmdef);
        Assert.Equal("MyGame.Editor", asmdef.Name);
        Assert.Equal(["Editor"], asmdef.IncludePlatforms);
        Assert.True(asmdef.IsEditorOnly);
    }

    [Theory]
    [InlineData("""{ "name": "MyGame" }""")]
    [InlineData("""{ "name": "MyGame", "includePlatforms": [] }""")]
    [InlineData("""{ "name": "MyGame", "includePlatforms": ["Editor", "WindowsStandalone64"] }""")]
    public void IsEditorOnly_ShouldBeFalse_UnlessEditorIsTheOnlyPlatform(string json)
    {
        Assert.False(AsmdefFile.Parse(json)!.IsEditorOnly);
    }

    [Fact]
    public void Parse_ShouldReturnNull_WithoutName()
    {
        Assert.Null(AsmdefFile.Parse("""{ "references": [] }"""));
    }

    [Fact]
    public void Parse_ShouldUnescapeStrings()
    {
        Assert.Equal("My\"Game", AsmdefFile.Parse("""{ "name": "My\"Game" }""")!.Name);
    }
}
