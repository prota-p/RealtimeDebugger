using System.Net.Http.Json;
using System.Text.Json;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debugger;

namespace RealtimeDebugger.Tests.RealEnvironment.SelfObservation;

/// <summary>
/// The 3 stages of self-observation (the stimulus debuggee → the RTD under development → the observing RTD) work, and a Tracepoint placed on the observing side can read values of the RTD under development.
/// </summary>
/// <remarks>
/// To start them, it calls the development entry point as is (<c>build</c> / <c>up</c> / <c>down</c> of <c>dotnet dev.cs self-observe</c>).
/// What it observes is a statement the RTD under development goes through each time it receives a tick from the debuggee (a statement of <c>ObservationTickProcessor.Process</c>
/// where the received <c>message</c> is visible), and it checks that the value of the Watch Expression <c>message.TickSeq</c> appears in the records of the observing side.
/// It makes the set if there is none, so the first build takes a few minutes. Stop any debugger started with <c>dotnet dev.cs debugger</c> before running (the publish of the set uses the usual output).
/// </remarks>
public sealed class SelfObservationTests
{
    private const string ObservedProjectName = "RealtimeDebugger.Observation";
    private const string ObservedProject = "src/Observation";
    private const string ObservedMethod = "ObservationTickProcessor.Process";
    private const string ObservedVariable = "message";
    private const string WatchExpression = "message.TickSeq";

    [Fact(Explicit = true)]
    public async Task LatestRtd_ShouldBeObservedByStableObserver()
    {
        var ct = TestContext.Current.CancellationToken;
        var selfObservation = SelfObservationCli.Locate();
        await selfObservation.RunAsync("build", ct);
        var statementId = FindStatementSeeing(ReadEmbeddedMap(selfObservation.InstrumentedAssemblyPath(ObservedProjectName)), ObservedMethod, ObservedVariable);

        await using var up = await selfObservation.UpAsync(ct);
        try
        {
            // This assembly has swapped the folder for a temporary one (AccessTokenDirectoryBinding). The observing side started by the entry point also writes to the same folder.
            using var observer = await AccessTokenFile.CreateHttpClientAsync(TestPorts.SelfObservationObserver, ct);
            var runId = await TestWait.UntilAsync<string?>(
                () => FindLatestRtdRunAsync(observer, ct),
                found => found != null,
                $"the observer sees the latest RTD with {ObservedProject}",
                ct);

            var put = await observer.PutAsJsonAsync(
                $"/api/config/observation/sets/default/rows/{Uri.EscapeDataString(ObservedProject)}/{statementId}",
                new { expressions = new[] { WatchExpression } },
                ct);
            Assert.True(put.IsSuccessStatusCode, await put.Content.ReadAsStringAsync(ct));

            await TestWait.UntilAsync(
                () => HasWatchedHitAsync(observer, runId!, statementId, ct),
                $"a hit of {ObservedMethod} with {WatchExpression} recorded on the observer",
                ct);
        }
        finally
        {
            await selfObservation.RunAsync("down", CancellationToken.None);
        }
    }

    /// <summary>Expands the embedded Map of an instrumented DLL (it cannot be read if the stable version for self-observation is old and the embedded form differs: self-observe build --refresh-stable).</summary>
    private static ProjectInstrumentationMap ReadEmbeddedMap(string assemblyPath)
    {
        using var pe = new System.Reflection.PortableExecutable.PEReader(File.OpenRead(assemblyPath));
        var metadata = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
        foreach (var handle in metadata.ManifestResources)
        {
            var resource = metadata.GetManifestResource(handle);
            if (!resource.Implementation.IsNil || metadata.GetString(resource.Name) != InstrumentationMapFile.EmbeddedMapResourceName)
            {
                continue;
            }

            // Resources are laid out as "length (4 bytes) + content" at offsets from the start of the Resources directory of the CLI header
            var reader = pe.GetSectionData(pe.PEHeaders.CorHeader!.ResourcesDirectory.RelativeVirtualAddress + (int)resource.Offset).GetReader();
            using var compressed = new MemoryStream(reader.ReadBytes(reader.ReadInt32()));
            return ProjectInstrumentationMapSerializer.DeserializeCompressed(compressed)!;
        }

        throw new InvalidOperationException($"No embedded Instrumentation Map in {assemblyPath}. Refresh the stable set: dotnet dev.cs self-observe build --refresh-stable");
    }

    private static int FindStatementSeeing(ProjectInstrumentationMap map, string methodNamePart, string variableName)
    {
        var methods = map.FileMappings
            .SelectMany((file, fileId) => file.MethodMappings.Select((method, methodId) => (fileId, methodId, method.MethodName)))
            .Where(method => method.MethodName.Contains(methodNamePart, StringComparison.Ordinal))
            .Select(method => (method.fileId, method.methodId))
            .ToHashSet();

        return map.StatementMappings
            .Select((statement, statementId) => (statement, statementId))
            .First(entry => methods.Contains((entry.statement.FileId, entry.statement.MethodId))
                && entry.statement.Locals.Any(variable => variable.Name == variableName))
            .statementId;
    }

    private static async Task<string?> FindLatestRtdRunAsync(HttpClient observer, CancellationToken ct)
    {
        using var runs = JsonDocument.Parse(await observer.GetStringAsync("/api/runs", ct));
        return runs.RootElement.GetProperty("runs").EnumerateArray()
            .Where(run => run.GetProperty("projects").EnumerateArray()
                .Any(project => project.GetProperty("projectStableKey").GetString() == ObservedProject))
            .Select(run => run.GetProperty("runId").GetString())
            .FirstOrDefault();
    }

    private static async Task<bool> HasWatchedHitAsync(HttpClient observer, string runId, int statementId, CancellationToken ct)
    {
        var path = $"/api/runs/{runId}/projects/{Uri.EscapeDataString(ObservedProject)}/records";
        using var boundary = JsonDocument.Parse(await observer.GetStringAsync($"{path}?from=0&to=0", ct));
        var latest = boundary.RootElement.GetProperty("trace").GetProperty("latestObservedTickSeq").GetUInt64();
        var from = latest > 50 ? latest - 50 : 0;

        using var records = JsonDocument.Parse(await observer.GetStringAsync($"{path}?from={from}&to={latest}", ct));
        return records.RootElement.GetProperty("trace").GetProperty("records").EnumerateArray()
            .SelectMany(record => record.GetProperty("traceHits").EnumerateArray())
            .Where(hit => hit.GetProperty("statementId").GetInt32() == statementId)
            .SelectMany(hit => hit.GetProperty("locals").EnumerateArray())
            .Any(variable => variable.GetProperty("name").GetString() == WatchExpression);
    }
}
