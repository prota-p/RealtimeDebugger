using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Browser.Support;

/// <summary>
/// A host started with the store (<see cref="IObservationState"/>) and the Request Adapter (<see cref="IDebuggerRequests"/>) replaced with fakes by DI.
/// Without starting a debuggee, makes the real renderer render the data the test chose (1 run, 1 project, 1 file).
/// </summary>
/// <remarks>
/// The shared part (<c>SharedObservationState</c>) starts as the real one (there is no debuggee, so it does nothing).
/// The source is written under the root of the test and passed as the project root (Code renders the lines by really reading the file).
/// </remarks>
public sealed class StubBrowserDebuggerHost() : BrowserDebuggerHost(DebuggeeIntegrationCollections.BrowserStub)
{
    /// <summary>The name of the file to render (the label of the Explorer row).</summary>
    public const string FileName = "Sample.cs";

    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private protected override Action<IServiceCollection> PrepareSession(string rootPath)
    {
        var projectRoot = Path.Combine(rootPath, "src", "App");
        Directory.CreateDirectory(projectRoot);
        File.WriteAllLines(
            Path.Combine(projectRoot, FileName),
            [
                "class Sample",
                "{",
                "    void Run()",
                "    {",
                "        var count = 0;",
                "        count++;",
                "    }",
                "}",
            ]);

        // A run with 1 file, 1 method and 2 statements (lines 5 and 6).
        var map = InstrumentationMapFactory.Map(
            buildId: BuildId,
            projectAbsolutePath: projectRoot,
            files: [InstrumentationMapFactory.File(FileName, methods: [InstrumentationMapFactory.Method("Run", 0)])],
            statements:
            [
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 5),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 6),
            ]);
        var run = new RunState(RunId, new RunSummary(1, "App.exe", string.Empty, string.Empty, string.Empty, DateTimeOffset.UnixEpoch));
        run.GetOrAddProject(BuildId, () => new RunProjectState(BuildId, "App", map, new ProjectSourceSnapshot(projectRoot, null, [])));

        var state = new StubObservationState { RtdRoot = new RtdRootState(Path.Combine(rootPath, ".rtd")) };
        state.Add(run);
        var requests = new StubDebuggerRequests();

        return services =>
        {
            services.RemoveAll<IObservationState>();
            services.AddSingleton<IObservationState>(state);
            services.RemoveAll<IDebuggerRequests>();
            services.AddSingleton<IDebuggerRequests>(requests);
        };
    }
}
