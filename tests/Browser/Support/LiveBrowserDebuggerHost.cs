using RealtimeDebugger.Tests.Harness.Debuggee;

namespace RealtimeDebugger.Tests.Browser.Support;

/// <summary>A host started with the real observation stack. The tests connect a real debuggee (<see cref="DebuggeeLifecycleHelper"/>).</summary>
public sealed class LiveBrowserDebuggerHost() : BrowserDebuggerHost(DebuggeeIntegrationCollections.Browser);
