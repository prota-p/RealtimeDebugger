namespace RealtimeDebugger.Tests.Harness.Debuggee;

/// <summary>
/// The collections of the integration tests with a real debuggee and of the browser tests. Each collection has a server port; tests run serially within a collection and in parallel between collections.
/// </summary>
/// <remarks>
/// A test class has one of <c>[Collection(DebuggeeIntegrationCollections.X)]</c>, and reads the port with <see cref="TestPorts.DebuggerServer"/>
/// (looked up from the collection of the running test). The same port is passed to the debuggee at startup in an environment variable (<c>DebuggeeProcessUtil</c>).
/// The assignment is balanced by duration (24-28 s each). Add a new test class to the lightest collection.
/// <see cref="Browser"/> and <see cref="BrowserStub"/> are for the browser layer (tests/Browser), and also have, per collection, a UI port of the host and a CDP port of the headless browser.
/// The definitions of the collections (<c>CollectionDefinition</c> of xUnit) are held by Support of the test project that uses them (xUnit looks for definitions in the same assembly).
/// </remarks>
internal static class DebuggeeIntegrationCollections
{
    // The common prefix of the names. The check for whether a diagnostics buffer applies (IntegrationDiagnosticsAttribute) looks at this.
    public const string Prefix = "DebuggeeIntegration";

    public const string A = Prefix + "-A";
    public const string B = Prefix + "-B";
    public const string C = Prefix + "-C";
    public const string D = Prefix + "-D";

    /// <summary>The browser layer: starts the host with the real observation stack (a real debuggee).</summary>
    public const string Browser = Prefix + "-Browser";

    /// <summary>The browser layer: a host whose store and Request Adapter are replaced with fakes through DI. Started separately from <see cref="Browser"/>, because the composition of the host differs.</summary>
    public const string BrowserStub = Prefix + "-BrowserStub";

    private static readonly IReadOnlyDictionary<string, int> PortByCollection = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        [A] = 5001,
        [B] = 5002,
        [C] = 5003,
        [D] = 5004,
        [Browser] = 5005,
        [BrowserStub] = 5006,
    };

    // The UI ports avoid 5105 (it overlaps a dedicated port of the tests that operate the broker directly; TestPorts).
    private static readonly IReadOnlyDictionary<string, (int Ui, int Cdp)> BrowserPortsByCollection = new Dictionary<string, (int Ui, int Cdp)>(StringComparer.Ordinal)
    {
        [Browser] = (5205, 9230),
        [BrowserStub] = (5206, 9231),
    };

    /// <summary>
    /// The hook that returns the name of the collection the running test belongs to. Harness does not know the test framework, so
    /// the test framework side (<c>TestFrameworkBinding</c> in Support of tests/Integration, which tests/Browser links) plugs it in at startup.
    /// </summary>
    public static Func<string?> CurrentCollectionName { get; set; } = static () => null;

    /// <summary>The server port of the collection. Throws for an unknown collection instead of falling back to the product default, to find misplacement early.</summary>
    public static int PortOf(string collectionName)
        => PortByCollection.TryGetValue(collectionName, out var port)
            ? port
            : throw new InvalidOperationException($"Test collection '{collectionName}' has no server port. Add it to {nameof(DebuggeeIntegrationCollections)}.");

    /// <summary>The UI port of the host and the CDP port of the headless browser, for a collection of the browser layer.</summary>
    public static (int Ui, int Cdp) BrowserPortsOf(string collectionName)
        => BrowserPortsByCollection.TryGetValue(collectionName, out var ports)
            ? ports
            : throw new InvalidOperationException($"Test collection '{collectionName}' has no UI / CDP port. Add it to {nameof(DebuggeeIntegrationCollections)}.");

    /// <summary>The name of the collection the running test belongs to. null outside tests (a context without a collection).</summary>
    public static string? CurrentName()
        => CurrentCollectionName() is { } name && name.StartsWith(Prefix, StringComparison.Ordinal)
            ? name
            : null;
}
