using RealtimeDebugger.Tests.Harness.Debuggee;

namespace RealtimeDebugger.Tests.Harness;

/// <summary>
/// The port assignment table of the integration tests. Never hard-code a port used by integration tests anywhere but here.
/// </summary>
/// <remarks>
/// The safety of parallel execution is the responsibility of this table:
/// - Tests with a real debuggee and the browser layer have ports per collection (<see cref="DebuggeeIntegrationCollections"/>; from 5001, browser UI ports from 5205, CDP from 9230), and are serial only within a collection
/// - Tests that operate the broker directly have a dedicated port per test (from 5101). Different ports may run in parallel
/// - Do not use the product default ports (5700, 5710) (so that the tests run even with a debugger under development left open)
/// - When a new integration test needs a port, add an unused port here and use it
/// </remarks>
internal static class TestPorts
{
    /// <summary>The server port assigned to the collection of the running test (tests with a real debuggee). Throws when read from outside a collection.</summary>
    public static int DebuggerServer
        => DebuggeeIntegrationCollections.CurrentName() is { } collection
            ? DebuggeeIntegrationCollections.PortOf(collection)
            : throw new InvalidOperationException($"{nameof(DebuggerServer)} is only available inside a {DebuggeeIntegrationCollections.Prefix} collection.");

    /// <summary>Only for DebuggerLifecycleTests (registration right after connecting).</summary>
    public const int LifecycleImmediateRegistration = 5101;

    /// <summary>Only for DebuggerLifecycleTests (drain at Stop).</summary>
    public const int LifecycleDrain = 5102;

    /// <summary>Only for InspectE2ETests (abandon on disconnect; operates the broker directly).</summary>
    public const int InspectAbandonOnDisconnect = 5103;

    /// <summary>Only for SessionResumeTests (disconnect → re-registration with the same PID; operates the broker directly).</summary>
    public const int SessionResume = 5104;

    /// <summary>Only for ObservationConfigurationBindingReportTests (partial application with unbound rows; operates the broker directly).</summary>
    public const int ObservationConfigurationBindingReport = 5105;

    /// <summary>Only for BuildSnapshotE2ETests (2 runs with a rebuild in between, included in one Freeze; operates the broker directly).</summary>
    public const int BuildSnapshot = 5107;

    /// <summary>Only for ObservationStateStoreIntegrationTests (register → disconnect → reconnect with the same run id).</summary>
    public const int ObservationStateStore = 5108;

    /// <summary>Only for ScreenshotControlApiE2ETests (the HTTP surface of `Screenshot` entries and the window list; needs no debuggee).</summary>
    public const int ScreenshotControlApi = 5109;

    /// <summary>Only for the real-environment tests of Unity (Play in the Editor, and the Player; explicit). Avoids the product default, so that they run even with a debugger app under development left open.</summary>
    public const int UnityRealEnvironment = 5110;

    /// <summary>Only for ShutdownControlApiE2ETests (the HTTP surface of the shutdown request; needs no debuggee; serial within the class).</summary>
    public const int ShutdownControlApi = 5111;

    /// <summary>Only for ObservationPortGuardE2ETests (the origin, reachable range, and receive limit of the observation endpoint; needs no debuggee; serial within the class).</summary>
    public const int ObservationPortGuard = 5112;

    /// <summary>Only for ControlApiConventionTests (the conventions applied to all endpoints of the Control API; needs no debuggee; one host per class).</summary>
    public const int ControlApiConventions = 5113;

    /// <summary>The Observation port of UiPortGuardHost (the tests of the guards of the UI endpoint; needs no browser; serial within its collection).</summary>
    public const int UiPortGuardObservation = 5114;

    /// <summary>Only for RegistrationPathGuardE2ETests (the guards on the paths and contents of the Map in a registration; operates the broker directly; serial within the class).</summary>
    public const int RegistrationPathGuard = 5115;

    /// <summary>Only for DebuggeeMessageRobustnessE2ETests (the host and the other runs continue despite broken debuggee messages; operates the broker directly; serial within the class).</summary>
    public const int DebuggeeMessageRobustness = 5116;

    /// <summary>Only for ProjectIdentityE2ETests (a run that has 2 builds with the same Key and a project without a key; operates the broker directly).</summary>
    public const int ProjectIdentity = 5117;

    /// <summary>Only for InstrumentationPackageE2ETests (connects an outside project instrumented with the package; the test builds the debuggee).</summary>
    public const int InstrumentationPackage = 5118;

    /// <summary>Only for ServerLogOutputTests (the destination of the log of the server inside Observation; needs no debuggee).</summary>
    public const int ServerLogOutput = 5119;

    /// <summary>Only for ToolPackageE2ETests (the debugger installed from its tool package; a process of its own).</summary>
    public const int ToolPackage = 5120;

    /// <summary>The UI port of ToolPackageE2ETests.</summary>
    public const int ToolPackageUi = 5209;

    /// <summary>The UI port of UiPortGuardHost. Must not overlap the UI ports of the collections of the browser layer (from 5205).</summary>
    public const int UiPortGuardUi = 5207;

    /// <summary>The port of the dev server with which WasmExecutionNodeSmokeTests serves `BlazorWasmSample` (must not overlap the UI ports of the collections of the browser layer).</summary>
    public const int WasmSampleServer = 5208;

    /// <summary>The observing debugger of self-observation (Control API). The development entry point (dotnet dev.cs self-observe; SelfObserveCommand of DevCli) decides the port; this is a note of it for the reading side.</summary>
    public const int SelfObservationObserver = 5310;

    /// <summary>The RTD under development in self-observation (for debuggees and the Control API). The development entry point (SelfObserveCommand of DevCli) decides the port.</summary>
    public const int SelfObservationLatest = 5300;

    public static string WebSocketUrl(int port) => $"ws://localhost:{port}/ws";
}
