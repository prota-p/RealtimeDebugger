using RealtimeDebugger.Tests.Harness.Debuggee;

[assembly: RealtimeDebugger.Tests.Integration.Support.IntegrationDiagnosticsAttribute]

namespace RealtimeDebugger.Tests.Browser.Support;

// DebuggeeIntegrationCollections in Harness has the names and ports of the collections. xUnit looks for the definitions in the same assembly, so they are placed here.
// There is 1 host and 1 browser per collection (collection fixture). The 2 collections differ in host configuration, and have separate ports, so they run in parallel.

[CollectionDefinition(DebuggeeIntegrationCollections.Browser)]
public sealed class BrowserCollection : ICollectionFixture<LiveBrowserDebuggerHost>;

[CollectionDefinition(DebuggeeIntegrationCollections.BrowserStub)]
public sealed class BrowserStubCollection : ICollectionFixture<StubBrowserDebuggerHost>;

// No fixture: each test starts its own host on the same dedicated ports, so the classes only need to be serial.
[CollectionDefinition(UiPortGuardHost.Collection)]
public sealed class UiPortGuardCollection;
