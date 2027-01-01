using System.Diagnostics;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Benchmarks.UI;

/// <summary>The synthetic Map, the ticks and the way to measure, shared by the benchmarks of the data flow on the UI side.</summary>
internal static class UiDataFlowBenchmarkHarness
{
    private const string ResultFileName = "rtdg-ui-dataflow-benchmarks.txt";

    public const int FileCount = 500;
    public const int StatementsPerFile = 100;
    public const int MethodsPerFile = 10;
    public const int LinesPerFile = 2000;
    public const int HotFileCount = 5;
    private const int Iterations = 200;

    public static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    public static Measurement Measure(string name, Action operation)
    {
        for (var i = 0; i < 20; i++)
        {
            operation();
        }

        var bestNsPerOp = double.MaxValue;
        var bytesPerOp = 0.0;
        for (var round = 0; round < 3; round++)
        {
            var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            var stopwatch = Stopwatch.StartNew();
            for (var i = 0; i < Iterations; i++)
            {
                operation();
            }

            stopwatch.Stop();
            var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

            bestNsPerOp = Math.Min(bestNsPerOp, stopwatch.Elapsed.TotalMilliseconds * 1_000_000 / Iterations);
            bytesPerOp = (double)allocated / Iterations;
        }

        return new Measurement(name, bestNsPerOp, bytesPerOp);
    }

    public static void Report(IReadOnlyList<Measurement> measurements)
    {
        var lines = new List<string>
        {
            $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] files={FileCount} statements={FileCount * StatementsPerFile} lines/file={LinesPerFile} hot files/tick={HotFileCount} ({(Debugger.IsAttached ? "debugger" : "no debugger")}, {(IsRelease ? "Release" : "Debug")})",
        };
        lines.AddRange(measurements.Select(m => $"  {m.Name,-40} {m.BestNsPerOp / 1000,10:F1} us/op {m.BytesPerOp,12:N0} bytes/op"));

        var output = Xunit.TestContext.Current.TestOutputHelper;
        foreach (var line in lines)
        {
            output?.WriteLine(line);
        }

        File.AppendAllLines(Path.Combine(Path.GetTempPath(), ResultFileName), lines);
    }

    private static bool IsRelease
    {
        get
        {
#if DEBUG
            return false;
#else
            return true;
#endif
        }
    }

    public static ProjectInstrumentationMap BuildMap()
    {
        var files = new List<FileMapping>(FileCount);
        var statements = new List<StatementMapping>(FileCount * StatementsPerFile);

        for (var fileId = 0; fileId < FileCount; fileId++)
        {
            var methods = Enumerable.Range(0, MethodsPerFile)
                .Select(methodId => InstrumentationMapFactory.Method($"M{methodId}", statementId: fileId * StatementsPerFile + methodId * (StatementsPerFile / MethodsPerFile)))
                .ToList();
            files.Add(InstrumentationMapFactory.File($"File{fileId}.cs", methods));

            for (var i = 0; i < StatementsPerFile; i++)
            {
                // Places 100 statements over 2000 lines at intervals of 20 lines (1 statement per line)
                var line = 1 + i * (LinesPerFile / StatementsPerFile);
                statements.Add(InstrumentationMapFactory.Statement(fileId, methodId: i / (StatementsPerFile / MethodsPerFile), startLine: line));
            }
        }

        return InstrumentationMapFactory.Map(buildId: BuildId, files: files, statements: statements);
    }

    /// <summary>A copy of the same form as what CopyTick makes inside the window. Only hot files have statements; the others have only the last hit of the file (1).</summary>
    public static ObservationTickSnapshot TickAt(
        ProjectInstrumentationMap map,
        ulong tickSeq,
        int hotFileCount,
        IReadOnlyList<LatestTraceValueChange>? latestValueChanges = null)
    {
        var files = new List<FileActivitySnapshot>(FileCount);
        for (var fileId = 0; fileId < FileCount; fileId++)
        {
            if (fileId < hotFileCount)
            {
                var statements = new List<StatementHitSnapshot>(StatementsPerFile);
                for (var i = 0; i < StatementsPerFile; i++)
                {
                    statements.Add(new StatementHitSnapshot(fileId * StatementsPerFile + i, tickSeq));
                }

                files.Add(new FileActivitySnapshot(fileId, tickSeq, statements));
            }
            else
            {
                files.Add(new FileActivitySnapshot(fileId, 1, []));
            }
        }

        return new ObservationTickSnapshot(
            RunId,
            ProcessId: 4242,
            RunStartedAt: DateTimeOffset.UnixEpoch,
            TickSeq: tickSeq,
            Timestamp: DateTimeOffset.UnixEpoch.AddMilliseconds(tickSeq * 100),
            Projects:
            [
                new ProjectActivitySnapshot(
                    BuildId, ProjectName: "App", InstrumentationMap: map, Files: files,
                    LatestTraceValueChanges: latestValueChanges ?? [], Held: NoHeld, Waited: NoWaited, LossCount: 0),
            ],
            Unrecorded: []);
    }

    private static readonly IReadOnlyDictionary<int, HeldStatement> NoHeld = new Dictionary<int, HeldStatement>();
    private static readonly IReadOnlyDictionary<int, WaitedStatement> NoWaited = new Dictionary<int, WaitedStatement>();

    public static RunRegistrationSnapshot Registration(ProjectInstrumentationMap map) =>
        new(
            RunId,
            new RunSummary(4242, "App.exe", "DEV-01", "App", string.Empty, DateTimeOffset.UnixEpoch),
            [new ProjectRegistrationSnapshot(BuildId, "App", new ProjectSourceSnapshot(@"C:\repo\src\App", null, []), map)]);

    public sealed record Measurement(string Name, double BestNsPerOp, double BytesPerOp);
}
