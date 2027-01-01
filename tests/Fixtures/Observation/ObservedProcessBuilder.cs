using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Tests.Fixtures.Observation;

/// <summary>
/// Fluently builds an ObservedProcess with its project / InstrumentationMap, up to registration in the repository.
/// Test-specific preconditions (statementCount and so on) are passed as arguments, to keep them visible in the test body.
/// </summary>
internal sealed class ObservedProcessBuilder
{
    /// <summary>The default Flight Recorder retention policy for tests (a small ring; tests that try the retention boundaries pass their own values).</summary>
    public static readonly FlightRecorderRetention DefaultFlightRecorderRetention = new(RingTicks: 64, MemoryLimitBytes: 1 << 20, TraceMemoryLimitBytes: 1 << 20, CheckpointIntervalTicks: 0);

    /// <summary>The ProjectStableKey that WithProject writes in by default (the project path relative to the `.rtd/` root).</summary>
    public const string DefaultProjectStableKey = "tests/debuggees/TestProject";

    /// <summary>The file that holds all statements of WithProject(buildId, statementCount) (the source is not delivered = anchors are compared only by file and method name).</summary>
    public const string DefaultFileRelativePath = "Program.cs";

    /// <summary>The method that holds all statements of WithProject(buildId, statementCount).</summary>
    public const string DefaultMethodName = "TestProject.Program.Main()";

    private int? _processId = 1234;
    private bool _processConfirmed = true;
    private string _processName = "TestProcess";
    private Guid _runId = Guid.NewGuid();
    private DateTimeOffset _startTime = DateTimeOffset.UtcNow;
    private Guid _webSocketClientId = Guid.NewGuid();
    private readonly List<Func<ObservedProject>> _projectFactories = [];

    public ObservedProcessBuilder WithProcessId(int? processId)
    {
        _processId = processId;
        return this;
    }

    /// <summary>The debugger did not confirm that the connection comes from the declared process (another machine, a relay, a false id). By default the declared id is confirmed.</summary>
    public ObservedProcessBuilder WithUnconfirmedProcess()
    {
        _processConfirmed = false;
        return this;
    }

    public ObservedProcessBuilder WithProcessName(string processName)
    {
        _processName = processName;
        return this;
    }

    public ObservedProcessBuilder WithWebSocketClientId(Guid webSocketClientId)
    {
        _webSocketClientId = webSocketClientId;
        return this;
    }

    public ObservedProcessBuilder WithRunId(Guid runId)
    {
        _runId = runId;
        return this;
    }

    /// <summary>The start time of the debuggee process (the material for the run folder name). Tests that verify paths pass a fixed value.</summary>
    public ObservedProcessBuilder WithStartTime(DateTimeOffset startTime)
    {
        _startTime = startTime;
        return this;
    }

    /// <summary>Adds a project with an InstrumentationMap that has statementCount StatementMappings (all in <see cref="DefaultMethodName"/> of <see cref="DefaultFileRelativePath"/>).</summary>
    public ObservedProcessBuilder WithProject(
        Guid buildId,
        int statementCount,
        string projectStableKey = DefaultProjectStableKey,
        FlightRecorderRetention? flightRecorderRetention = null)
    {
        var instrumentationMap = InstrumentationMapFactory.Map(
            buildId: buildId,
            projectStableKey: projectStableKey,
            files: [InstrumentationMapFactory.File(DefaultFileRelativePath, [InstrumentationMapFactory.Method(DefaultMethodName)])],
            statements: [.. Enumerable.Range(0, statementCount).Select(statementId => InstrumentationMapFactory.Statement(startLine: statementId + 1))]);

        return WithProject(instrumentationMap, flightRecorderRetention);
    }

    /// <summary>Adds a project with an InstrumentationMap built specifically for the test (with FileMappings and so on). The BuildId is taken from the map.</summary>
    public ObservedProcessBuilder WithProject(
        ProjectInstrumentationMap instrumentationMap,
        FlightRecorderRetention? flightRecorderRetention = null)
    {
        _projectFactories.Add(() => new ObservedProject(
            instrumentationMap.BuildId,
            projectName: "TestProject",
            projectRootPath: string.Empty,
            instrumentationMap,
            flightRecorderRetention ?? DefaultFlightRecorderRetention));
        return this;
    }

    /// <summary>Builds only the process, without registering it in the repository (for tests that verify Register itself).</summary>
    public ObservedProcess Build()
    {
        var process = new ObservedProcess(
            _processId,
            _processName,
            startTime: _startTime,
            commandLineArgs: string.Empty,
            machineName: "TestMachine",
            runId: _runId,
            userLabel: string.Empty,
            entryAssemblyName: string.Empty,
            webSocketClientId: _webSocketClientId,
            confirmedProcessId: _processConfirmed ? _processId : null);
        foreach (var projectFactory in _projectFactories)
        {
            process.AddProject(projectFactory());
        }

        return process;
    }

    /// <summary>Registers the built process in the repository by its WebSocketClientId and returns it.</summary>
    public ObservedProcess RegisterTo(ProcessRepository repository)
    {
        var process = Build();
        repository.Register(process, process.WebSocketClientId);
        return process;
    }
}
