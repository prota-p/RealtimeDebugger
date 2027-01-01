using System.Diagnostics;
using System.Text;
using RealtimeDebugger.Instrumentation.Config;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Fixtures.Transformation;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.Tests.Integration.Support;

namespace RealtimeDebugger.Tests.Integration.Packaging;

/// <summary>
/// Builds a throwaway project outside the repository with the instrumentation package. A build that does not ask is not instrumented; the output of one that asks is copied to another folder and run after the original project (obj and source) is deleted.
/// Even without the place where it was built, the Map and the source of that time arrive by registration, and it connects to the debugger.
/// </summary>
/// <remarks>
/// The debuggees inside the repository are instrumented through project references, so the package path (the targets in build\, the rewriter in tools\, the bundling in lib\) is exercised only in this folder.
/// </remarks>
[Collection(DotnetBuildingCollection.Name)]
[Trait("Category", "Integration")]
public sealed class InstrumentationPackageE2ETests : IAsyncLifetime
{
    private const string ProjectName = "App";
    private const string ProgramSource = """
        Console.WriteLine("started");
        while (Console.ReadLine() is { } line && line != "exit")
        {
            Console.WriteLine(line);
        }
        """;

    private readonly PackageUserRepository _repository = new("connect");
    private readonly DebuggerTestFixture _fixture;

    public InstrumentationPackageE2ETests()
        => _fixture = new(TestPorts.InstrumentationPackage, DebuggerRoot);

    // The folder of the debugger's session (separate from the built project; the received snapshot is placed in builds/ here)
    private string DebuggerRoot => Path.Combine(_repository.Work, "debugger");

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Path.Combine(DebuggerRoot, ".rtd"));
        await _fixture.StartAsync(TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _fixture.DisposeAsync();
        _repository.Dispose();
    }

    [Fact]
    public async Task Package_ShouldInstrumentAProjectOutsideTheRepositoryOnlyWhenRequested_AndConnectItToTheDebugger()
    {
        var ct = TestContext.Current.CancellationToken;
        var project = _repository.PathOf(ProjectName);
        WriteProject();

        // Without asking, it is not instrumented (builds for tests, CI and publish). The assemblies of this package are not copied to the output either
        await _repository.DotnetAsync("build", ProjectName, "-c", "Debug");
        var plainOutput = Path.Combine(project, "bin", "Debug", "net10.0");
        Assert.Null(IlEngineHarness.ReadEmbeddedResource(Path.Combine(plainOutput, ProjectName + ".dll"), InstrumentationMapFile.EmbeddedMapResourceName));
        Assert.Empty(Directory.EnumerateFiles(plainOutput, "RealtimeDebugger.*"));

        // When asked, the configuration stays Debug, and the instrumented output goes to its own folder (bin/Rtd/Debug/). The usual folder stays uninstrumented
        await _repository.DotnetAsync("build", ProjectName, "-c", "Debug", "-p:RtdbInstrument=true");
        var output = Path.Combine(project, "bin", "Rtd", "Debug", "net10.0");
        Assert.NotNull(IlEngineHarness.ReadEmbeddedResource(Path.Combine(output, ProjectName + ".dll"), InstrumentationMapFile.EmbeddedMapResourceName));
        Assert.Null(IlEngineHarness.ReadEmbeddedResource(Path.Combine(plainOutput, ProjectName + ".dll"), InstrumentationMapFile.EmbeddedMapResourceName));

        // The rewrite adds only the reference to the runtime. A reference to another version of an assembly the compilation sees (netstandard) makes Hot Reload refuse every edit
        Assert.Equal(
            ["RealtimeDebugger.Instrumentation"],
            IlEngineHarness.ReadAssemblyReferenceNames(Path.Combine(output, ProjectName + ".dll"))
                .Except(IlEngineHarness.ReadAssemblyReferenceNames(Path.Combine(plainOutput, ProjectName + ".dll"))));

        // Leave no place where it was built: copy only the output to another folder, and delete the original project (the obj working directory and the source)
        var deployed = Path.Combine(_repository.Work, "deployed");
        CopyDirectory(output, deployed);
        Directory.Delete(project, recursive: true);

        var sinceStart = Stopwatch.StartNew();
        await using var app = StartApp(Path.Combine(deployed, ProjectName + ".dll"));
        ObservedProcess observedProcess;
        try
        {
            observedProcess = await DebuggerAssertions.AssertProcessReceivedAsync(_fixture.Client, app.ProcessId);
        }
        catch (TimeoutException ex)
        {
            // The outside app is set not to output the logs of the instrumentation runtime, so attach what the app output (exceptions and so on)
            var (stdout, stderr) = await app.CaptureAsync();
            // In a run under heavy load, the first line (started) did not appear even after 30 seconds. Attach the time since the start, to tell a startup delay from a registration delay
            throw new TimeoutException(
                $"{ex.Message}\napp exit code: {app.ExitCode?.ToString() ?? "running"} ({sinceStart.Elapsed.TotalSeconds:F1}s after start)\nstdout:\n{stdout}\nstderr:\n{stderr}",
                ex);
        }

        var observedProject = await DebuggerAssertions.AssertProjectWithInstrumentationMapReceivedAsync(observedProcess, ProjectName, ct);

        // The relative path from `.rtd/` (empty if there is no marker)
        Assert.Equal(ProjectName, observedProject.ProjectStableKey);
        Assert.NotEmpty(observedProject.InstrumentationMap!.StatementMappings);

        // The source of that time can be rendered from the snapshot that arrived by registration (the original source on disk no longer exists)
        Assert.Equal(BuildSnapshotSource.Complete, observedProject.BuildSnapshot?.Source);
        var snapshot = Path.Combine(DebuggerRoot, ".rtd", "session", "builds", observedProject.BuildId.ToString("D"), InstrumentationMapFile.SourceSnapshotDirectoryName, "Program.cs");
        Assert.Equal(ProgramSource, File.ReadAllText(snapshot));
        Assert.All(observedProject.SourceDrift!.Drifts, drift => Assert.Equal(SourceDriftKind.Unreadable, drift.Kind));

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(app);
    }

    private static void CopyDirectory(string source, string target)
    {
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }
    }

    private void WriteProject()
    {
        _repository.Write(Path.Combine(ProjectName, ProjectName + ".csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
              </PropertyGroup>
              <ItemGroup>
                {PackageUserRepository.PackageReference}
              </ItemGroup>
            </Project>
            """);

        // Keeps running until the input closes or exit comes (to match how DebuggeeLifecycleHelper stops it)
        _repository.Write(Path.Combine(ProjectName, "Program.cs"), ProgramSource);
    }

    private static DebuggeeProcessHandle StartApp(string dll)
    {
        var startInfo = new ProcessStartInfo(DotnetHost.Path)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            WorkingDirectory = Path.GetDirectoryName(dll)!,
        };
        startInfo.ArgumentList.Add(dll);
        startInfo.Environment[ObservationChannelOptions.ServerUrlEnvironmentVariable] = TestPorts.WebSocketUrl(TestPorts.InstrumentationPackage);
        return new DebuggeeProcessHandle(Process.Start(startInfo)!);
    }
}
