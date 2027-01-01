using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Fixtures.Transformation;
using RealtimeDebugger.Tests.Integration.Support;

namespace RealtimeDebugger.Tests.Integration.Packaging;

/// <summary>
/// Instrumented assemblies stay in their own folders: a solution outside the repository (an app, a library and a test project) is built with and without instrumentation in the same working tree.
/// </summary>
/// <remarks>
/// The targets of the package use names internal to the SDK (the items of publish and pack, the resolved project references). If an SDK changes them, these tests notice.
/// </remarks>
[Collection(DotnetBuildingCollection.Name)]
[Trait("Category", "Integration")]
public sealed class InstrumentationPackageSeparationE2ETests
{
    private const string Requested = "-p:RtdbInstrument=true";

    [Fact]
    public async Task Marker_ShouldInstrumentAnOrdinarySolutionBuild_LeaveThePlainOutputRunnable_AndGiveTheTestProjectPlainAssemblies()
    {
        using var repository = CreateSolution("solution");
        var marker = repository.WriteMarker();

        var build = await repository.DotnetAsync("build", "Sample.slnx");

        Assert.Contains($"RealtimeDebugger: App is instrumented ({marker})", build, StringComparison.Ordinal);
        AssertInstrumented(repository.PathOf("App", "bin", "Rtd", "Debug", "net10.0", "App.dll"));
        AssertInstrumented(repository.PathOf("App", "bin", "Rtd", "Debug", "net10.0", "Lib.dll"));
        AssertOnlyRtdFoldersAreInstrumented(repository);
        Assert.True(File.Exists(repository.PathOf("App.Tests", "bin", "Debug", "net10.0", "App.dll")));
        // The platform a solution build passes does not appear in the folder
        Assert.Equal(["Debug"], Directory.GetDirectories(repository.PathOf("App", "bin", "Rtd")).Select(Path.GetFileName));

        // The request on the spot wins over the marker, in both directions
        Assert.Contains("started 3", await repository.DotnetAsync("run", "--project", "App", "-p:RtdbInstrument=false"), StringComparison.Ordinal);
        Assert.True(File.Exists(repository.PathOf("App", "bin", "Debug", "net10.0", "App.dll")));
        Assert.Contains("started 3", await repository.DotnetAsync("run", "--project", "App", Requested), StringComparison.Ordinal);
        AssertOnlyRtdFoldersAreInstrumented(repository);

        await repository.DotnetAsync("clean", "Sample.slnx");
        Assert.Empty(Directory.EnumerateFiles(repository.PathOf("App", "obj", "Rtd"), "*.dll", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Marker_ShouldNotReachPublishAndPack_WhichLetInstrumentedAssembliesOutOnlyWhenRequestedOnTheSpot()
    {
        using var repository = CreateSolution("exits");
        repository.WriteMarker();
        var app = Path.Combine("App", "App.csproj");
        var library = Path.Combine("Lib", "Lib.csproj");

        // The commands say what they are for, so the marker does not instrument
        Assert.Contains("App is not instrumented: this build publishes", await repository.DotnetAsync("publish", app, "-c", "Debug"), StringComparison.Ordinal);
        Assert.Contains("Lib is not instrumented: this build makes a package", await repository.DotnetAsync("pack", library, "-c", "Debug", "-o", "packages"), StringComparison.Ordinal);
        Assert.True(File.Exists(repository.PathOf("App", "bin", "Debug", "net10.0", "publish", "App.dll")));
        Assert.Single(Directory.EnumerateFiles(repository.PathOf("packages"), "*.nupkg"));
        AssertOnlyRtdFoldersAreInstrumented(repository);

        // The targets alone do not say it, so the marker instruments, and the check of the files stops the build
        Assert.Contains("error RTDB002", await repository.FailingDotnetAsync("msbuild", app, "-t:Publish"), StringComparison.Ordinal);
        Assert.Contains("error RTDB002", await repository.FailingDotnetAsync("msbuild", library, "-t:Pack"), StringComparison.Ordinal);
        Assert.False(File.Exists(repository.PathOf("App", "bin", "Rtd", "Debug", "net10.0", "publish", "App.dll")));
        Assert.Single(Directory.EnumerateFiles(repository.Root, "Lib.*.nupkg", SearchOption.AllDirectories));

        Assert.Contains("warning RTDB003", await repository.DotnetAsync("msbuild", app, "-t:Publish", Requested), StringComparison.Ordinal);
        Assert.Contains("warning RTDB003", await repository.DotnetAsync("msbuild", library, "-t:Pack", Requested), StringComparison.Ordinal);
        AssertInstrumented(repository.PathOf("App", "bin", "Rtd", "Debug", "net10.0", "publish", "App.dll"));
    }

    [Fact]
    public async Task Marker_ShouldNotInstrument_InRelease_WhenSwitchedOff_OrWhenItHoldsMoreThanItsValues()
    {
        using var repository = CreateSolution("marker");
        var marker = repository.WriteMarker();
        var written = File.ReadAllText(marker);

        Assert.Contains("Lib is not instrumented: the configuration is Release, not Debug", await repository.DotnetAsync("build", "Lib", "-c", "Release"), StringComparison.Ordinal);

        // The extra content is not evaluated: neither the target nor the property that would move the output takes effect
        File.WriteAllText(marker, written.Replace(
            "</Project>",
            """<PropertyGroup><OutputPath>evaluated\</OutputPath></PropertyGroup><Target Name="Extra" BeforeTargets="CoreCompile"><Message Text="extra content ran" Importance="High" /></Target></Project>""",
            StringComparison.Ordinal));
        var ignored = await repository.DotnetAsync("build", "Lib");
        Assert.Contains("warning RTDB004", ignored, StringComparison.Ordinal);
        Assert.DoesNotContain("extra content ran", ignored, StringComparison.Ordinal);
        Assert.True(File.Exists(repository.PathOf("Lib", "bin", "Debug", "net10.0", "Lib.dll")));

        File.WriteAllText(marker, written.Replace("true</RtdbAuto>", "false</RtdbAuto>", StringComparison.Ordinal));
        Assert.DoesNotContain("RealtimeDebugger:", await repository.DotnetAsync("build", "Lib"), StringComparison.Ordinal);
        Assert.False(Directory.Exists(repository.PathOf("Lib", "bin", "Rtd")));
        AssertOnlyRtdFoldersAreInstrumented(repository);
    }

    [Fact]
    public async Task PlainBuild_WhenItsIntermediateOutputHoldsAnInstrumentedAssembly_ShouldCompileAgain()
    {
        using var repository = CreateSolution("heal");
        await repository.DotnetAsync("build", "App");
        await repository.DotnetAsync("build", "App", Requested);

        // What a package that did not separate the output left behind: the instrumented DLL and the stamp in the usual obj, and a deps.json that names a runtime which is not there
        var usual = repository.PathOf("App", "obj", "Debug", "net10.0");
        var instrumented = repository.PathOf("App", "obj", "Rtd", "Debug", "net10.0");
        Directory.CreateDirectory(Path.Combine(usual, "rtdg"));
        foreach (var file in new[] { "App.dll", "App.pdb", Path.Combine("rtdg", "instrument.stamp") })
        {
            File.Copy(Path.Combine(instrumented, file), Path.Combine(usual, file), overwrite: true);
        }

        var output = repository.PathOf("App", "bin", "Debug", "net10.0");
        File.Copy(repository.PathOf("App", "bin", "Rtd", "Debug", "net10.0", "App.deps.json"), Path.Combine(output, "App.deps.json"), overwrite: true);

        Assert.Contains("started 3", await repository.DotnetAsync("run", "--project", "App"), StringComparison.Ordinal);
        AssertOnlyRtdFoldersAreInstrumented(repository);
        Assert.DoesNotContain("RealtimeDebugger.Instrumentation.dll", File.ReadAllText(Path.Combine(output, "App.deps.json")), StringComparison.Ordinal);
    }

    private static PackageUserRepository CreateSolution(string logPrefix)
    {
        var repository = new PackageUserRepository(logPrefix);
        repository.Write("Sample.slnx", """
            <Solution>
              <Project Path="App/App.csproj" />
              <Project Path="App.Tests/App.Tests.csproj" />
              <Project Path="Lib/Lib.csproj" />
            </Solution>
            """);
        repository.Write("Lib/Lib.csproj", ProjectFile("Library", PackageUserRepository.PackageReference));
        repository.Write("Lib/Adder.cs", "namespace Lib; public static class Adder { public static int Add(int left, int right) { var sum = left + right; return sum; } }");
        repository.Write("App/App.csproj", ProjectFile("Exe", $"""{PackageUserRepository.PackageReference}<ProjectReference Include="../Lib/Lib.csproj" />"""));
        repository.Write("App/Program.cs", """public static class Program { public static void Main() { var sum = Lib.Adder.Add(1, 2); Console.WriteLine($"started {sum}"); } }""");
        // It does not reference the package itself, like the test project of a user
        repository.Write("App.Tests/App.Tests.csproj", ProjectFile("Library", """<ProjectReference Include="../App/App.csproj" />"""));
        repository.Write("App.Tests/Test.cs", "public static class Test { public static void Run() => Program.Main(); }");
        return repository;
    }

    private static string ProjectFile(string outputType, string items) => $"""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <OutputType>{outputType}</OutputType>
            <TargetFramework>net10.0</TargetFramework>
            <ImplicitUsings>enable</ImplicitUsings>
          </PropertyGroup>
          <ItemGroup>{items}</ItemGroup>
        </Project>
        """;

    private static void AssertInstrumented(string assembly)
        => Assert.True(IsInstrumented(assembly), $"not instrumented: {assembly}");

    private static void AssertOnlyRtdFoldersAreInstrumented(PackageUserRepository repository)
    {
        var usualAssemblies = Directory.EnumerateFiles(repository.Root, "*.dll", SearchOption.AllDirectories)
            .Select(assembly => Path.GetRelativePath(repository.Root, assembly))
            .Where(assembly => Path.GetFileName(assembly) is "App.dll" or "Lib.dll" or "App.Tests.dll")
            .Where(assembly => !assembly.Split(Path.DirectorySeparatorChar).Contains("Rtd"));
        Assert.DoesNotContain(usualAssemblies, assembly => IsInstrumented(repository.PathOf(assembly)));
    }

    private static bool IsInstrumented(string assembly)
        => IlEngineHarness.ReadEmbeddedResource(assembly, InstrumentationMapFile.EmbeddedMapResourceName) != null;
}
