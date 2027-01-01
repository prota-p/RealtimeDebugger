using RealtimeDebugger.UnityCodeGen;

namespace RealtimeDebugger.Tests.Unit.UnityCodeGen;

/// <summary>
/// Which assemblies the ILPostProcessor of Unity instruments.
/// </summary>
/// <remarks>
/// The example project: Assets/Scripts/ (Assembly-CSharp), Assets/Editor/ (Assembly-CSharp-Editor),
/// Assets/MyGame/MyGame.asmdef (MyGame), Assets/MyGame/Editor/MyGame.Editor.asmdef (the Editor-only MyGame.Editor), the UGUI package, and the ILPostProcessor itself.
/// </remarks>
public sealed class AssemblySelectionTests
{
    // The References of the ILPP runner come with the separators of the running OS
    private static readonly string Runtime = Path.Combine("Assets", "Plugins", "RealtimeDebugger", "RealtimeDebugger.Instrumentation.dll");
    private static readonly string OtherReference = Path.Combine("Library", "ScriptAssemblies", "Other.dll");

    private static readonly Dictionary<string, AsmdefFile> AsmdefsInAssets = new()
    {
        ["MyGame"] = AsmdefFile.Parse("""{ "name": "MyGame", "includePlatforms": [] }""")!,
        ["MyGame.Editor"] = AsmdefFile.Parse("""{ "name": "MyGame.Editor", "includePlatforms": ["Editor"] }""")!,
    };

    private static readonly string[] EditorDefines = ["UNITY_EDITOR", "UNITY_EDITOR_WIN", "ENABLE_MONO"];
    private static readonly string[] PlayerDefines = ["UNITY_STANDALONE_WIN", "DEVELOPMENT_BUILD", "ENABLE_IL2CPP"];
    private static readonly string[] OptedInPlayerDefines = [.. PlayerDefines, AssemblySelection.PlayerOptInDefine];

    [Theory]
    [InlineData("Assembly-CSharp", true)]
    [InlineData("Assembly-CSharp-firstpass", true)]
    [InlineData("Assembly-CSharp-Editor", false)]
    [InlineData("Assembly-CSharp-Editor-firstpass", false)]
    [InlineData("MyGame", true)]
    [InlineData("MyGame.Editor", false)]
    [InlineData("UnityEngine.UI", false)]
    public void ShouldInstrument_ShouldPickGameSideUserCode(string assemblyName, bool expected)
    {
        Assert.Equal(expected, AssemblySelection.ShouldInstrument(assemblyName, [OtherReference, Runtime], EditorDefines, Find));
    }

    [Fact]
    public void ShouldInstrument_ShouldSkip_WhenTheRuntimeIsNotReferenced()
    {
        // The ILPostProcessor itself (does not reference Plugins because of overrideReferences)
        Assert.False(AssemblySelection.ShouldInstrument("Assembly-CSharp", [OtherReference], EditorDefines, Find));
    }

    /// <summary>Player builds are not instrumented by default (not even a Development Build), so that an instrumented Player does not get into a release and try to connect to the debugger.</summary>
    [Theory]
    [InlineData("Assembly-CSharp")]
    [InlineData("MyGame")]
    public void ShouldInstrument_ShouldSkipPlayerCompilation_WithoutOptIn(string assemblyName)
    {
        Assert.False(AssemblySelection.ShouldInstrument(assemblyName, [Runtime], PlayerDefines, Find));
    }

    /// <summary>An opted-in Player is selected in the same way as the Editor.</summary>
    [Theory]
    [InlineData("Assembly-CSharp", true)]
    [InlineData("MyGame", true)]
    [InlineData("UnityEngine.UI", false)]
    public void ShouldInstrument_ShouldPickGameSideUserCode_InOptedInPlayerCompilation(string assemblyName, bool expected)
    {
        Assert.Equal(expected, AssemblySelection.ShouldInstrument(assemblyName, [Runtime], OptedInPlayerDefines, Find));
    }

    [Fact]
    public void IsPlayerCompilation_ShouldBeDecidedByTheEditorDefine()
    {
        Assert.False(AssemblySelection.IsPlayerCompilation(EditorDefines));
        Assert.True(AssemblySelection.IsPlayerCompilation(PlayerDefines));
    }

    [Fact]
    public void FindAsmdef_ShouldFindByNameUnderAssets()
    {
        var assets = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rtd-unity-assets-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var editor = Directory.CreateDirectory(Path.Combine(assets, "MyGame", "Editor")).FullName;
            File.WriteAllText(Path.Combine(assets, "MyGame", "MyGame.asmdef"), """{ "name": "MyGame" }""");
            File.WriteAllText(Path.Combine(editor, "MyGame.Editor.asmdef"), """{ "name": "MyGame.Editor", "includePlatforms": ["Editor"] }""");

            Assert.True(AssemblySelection.FindAsmdef(assets, "MyGame.Editor")!.IsEditorOnly);
            Assert.False(AssemblySelection.FindAsmdef(assets, "MyGame")!.IsEditorOnly);
            Assert.Null(AssemblySelection.FindAsmdef(assets, "UnityEngine.UI"));
        }
        finally
        {
            Directory.Delete(assets, recursive: true);
        }
    }

    private static AsmdefFile? Find(string name) => AsmdefsInAssets.GetValueOrDefault(name);
}
