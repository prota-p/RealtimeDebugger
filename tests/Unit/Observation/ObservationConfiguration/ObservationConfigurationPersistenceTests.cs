using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.Observation;
using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Application.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Tests.Unit.Observation.Support;

namespace RealtimeDebugger.Tests.Unit.Observation.ObservationConfiguration;

/// <summary>
/// Pins, deterministically with a fake store and a manual timer: loading at startup (one file per set and one file outside the sets; read all or discard all), debounced writing (only the sets that changed; removed sets are deleted;
/// there is no file outside the sets while the current set is default and there is no `Screenshot`), the flush on stop, and turning failures into state.
/// </summary>
public sealed class ObservationConfigurationPersistenceTests
{
    private const string Root = "/repo";
    // RtdRootState normalizes the output location to an absolute path (the folder is absolute even with a relative root).
    private static readonly string SetsDirectory = Path.GetFullPath(Path.Combine(Root, ".rtd", "config", "observation", "sets"));
    private static readonly string CurrentSetFile = Path.GetFullPath(Path.Combine(Root, ".rtd", "config", "observation", "current-set.json"));
    private static readonly string ScreenshotsFile = Path.GetFullPath(Path.Combine(Root, ".rtd", "config", "observation", "screenshots.json"));
    private static readonly string OrderFlowFile = SetFile("order-flow");
    private static readonly string AiProbeFile = SetFile("ai-probe");
    private static readonly string DefaultFile = SetFile(ObservationSet.DefaultId);

    private const string OrderFlowContent = """
        {
          "version": 2,
          "name": "注文の流れ",
          "rows": [
            { "project": "apps/App", "statementId": 1, "trace": { "expressions": [ { "expression": "payload" } ] }, "anchor": { "file": "A.cs", "method": "A.M()", "text": "a();", "occurrence": 0 } },
            { "project": "apps/App", "statementId": 2, "wait": { "ms": "infinite" }, "anchor": { "file": "A.cs", "method": "A.M()", "text": "b();", "occurrence": 0 } }
          ]
        }
        """;

    private const string AiProbeContent = """
        { "version": 2, "rows": [ { "project": "apps/App", "statementId": 3, "trace": { }, "anchor": { "file": "A.cs", "method": "A.M()", "text": "c();", "occurrence": 0 } } ] }
        """;

    [Fact]
    public async Task StartAsync_ShouldLoadEverySetFile_WithoutRewritingThem()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = Fixture.Create();
        fixture.Store.Put(OrderFlowFile, OrderFlowContent);
        fixture.Store.Put(AiProbeFile, AiProbeContent);
        // Only .json files directly under the folder are read.
        fixture.Store.Put(Path.Combine(SetsDirectory, "readme.txt"), "not a set");

        await fixture.Persistence.StartAsync(ct);

        var current = fixture.Registry.Current;
        Assert.Equal(1, current.Revision);
        Assert.Equal(["ai-probe", ObservationSet.DefaultId, "order-flow"], current.Accepted.Sets.Keys);
        var orderFlow = current.Accepted.Sets["order-flow"];
        Assert.Equal("注文の流れ", orderFlow.Name);
        Assert.Equal(["payload"], orderFlow.Rows[0].Expressions);
        Assert.Equal(Timeout.InfiniteTimeSpan, orderFlow.Rows[1].Wait);
        Assert.Equal(new ObservationConfigurationPersistenceState(SetsDirectory, null), fixture.Persistence.State);
        // The ObservationConfigurationChanged raised by the load itself does not cause a write.
        Assert.Equal(0, fixture.DebounceTimer.ChangeCount);
        Assert.Empty(fixture.Store.Writes);
    }

    [Fact]
    public async Task StartAsync_ShouldStartEmpty_WhenNoSetFileExists()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = Fixture.Create();

        await fixture.Persistence.StartAsync(ct);

        Assert.Equal(0, fixture.Registry.Current.Revision);
        Assert.True(fixture.Persistence.State.IsEnabled);
        Assert.Null(fixture.Persistence.State.LastFailure);
    }

    [Theory]
    [InlineData("""{ "version": 2 } // comment""", "sets['ai-probe']: invalid JSON")]
    [InlineData("""{ "version": 2, "rows": [ { "project": "apps/App", "statementId": 1, "trace": { } } ] }""", "invalid configuration: sets['ai-probe'].rows[0]: AnchorUnavailable")]
    [InlineData("""{ "version": 2, "rows": [ { "project": "apps/App", "statementId": 1, "anchor": { "file": "A.cs", "method": "A.M()", "text": "a();", "occurrence": 0 } } ] }""", "invalid configuration: sets['ai-probe'].rows[0]: EmptyRow")]
    [InlineData("""{ "version": 2, "name": " " }""", "invalid configuration: sets['ai-probe']: MissingName")]
    public async Task StartAsync_ShouldDiscardEverySet_AndRecordLoadFailure_WhenOneFileIsBroken(string content, string expectedMessage)
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = Fixture.Create();
        fixture.Store.Put(OrderFlowFile, OrderFlowContent);
        fixture.Store.Put(AiProbeFile, content);

        await fixture.Persistence.StartAsync(ct);

        // Sets that could be read are not loaded either (never run with only part of the configuration).
        Assert.Equal(0, fixture.Registry.Current.Revision);
        Assert.True(fixture.Registry.Current.Accepted.IsEmpty);
        var failure = Assert.IsType<ObservationConfigurationPersistenceFailure>(fixture.Persistence.State.LastFailure);
        Assert.Equal(ObservationConfigurationPersistenceFailureKind.Load, failure.Kind);
        Assert.StartsWith(expectedMessage, failure.Message, StringComparison.Ordinal);
        // A broken file is left as is (it is not overwritten by writing back an empty configuration).
        Assert.Equal(content, fixture.Store.ContentOf(AiProbeFile));
        Assert.Equal(OrderFlowContent, fixture.Store.ContentOf(OrderFlowFile));
    }

    [Fact]
    public async Task StartAsync_ShouldRecordLoadFailure_WhenReadThrows()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = Fixture.Create();
        fixture.Store.ReadFailure = new UnauthorizedAccessException("denied");

        await fixture.Persistence.StartAsync(ct);

        var failure = Assert.IsType<ObservationConfigurationPersistenceFailure>(fixture.Persistence.State.LastFailure);
        Assert.Equal(ObservationConfigurationPersistenceFailureKind.Load, failure.Kind);
        Assert.Contains("denied", failure.Message);
    }

    [Fact]
    public async Task StartAsync_ShouldDisablePersistence_WhenRootIsNull()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = Fixture.Create(configurationRootPath: null);

        await fixture.Persistence.StartAsync(ct);
        await fixture.Service.PutRowAsync(ObservationSet.DefaultId, Row("apps/App", 1), ct);
        await fixture.Persistence.StopAsync(ct);

        Assert.Same(ObservationConfigurationPersistenceState.Disabled, fixture.Persistence.State);
        Assert.Equal(0, fixture.Store.ReadCount);
        Assert.Empty(fixture.Store.Writes);
    }

    [Fact]
    public async Task Change_ShouldWriteTheSetFileOnce_AfterDebounce()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = Fixture.Create();
        await fixture.Persistence.StartAsync(ct);

        await fixture.Service.PutRowAsync(ObservationSet.DefaultId, Row("apps/App", 2), ct);
        await fixture.Service.PutRowAsync(ObservationSet.DefaultId, Row("apps/App", 1), ct);

        // 2 changes reschedule the timer 2 times, and nothing is written until it fires.
        Assert.Equal(2, fixture.DebounceTimer.ChangeCount);
        Assert.Empty(fixture.Store.Writes);

        fixture.DebounceTimer.Fire();

        var write = Assert.Single(fixture.Store.Writes);
        Assert.Equal(DefaultFile, write.FilePath);
        var deserialized = ObservationConfigurationFileSerializer.Deserialize(ObservationSet.DefaultId, write.Content);
        Assert.True(deserialized.TryGetValue(out var written), deserialized.Reason);
        Assert.Equal([2, 1], written.Rows.Select(row => row.StatementId));
        Assert.Null(fixture.Persistence.State.LastFailure);
    }

    [Fact]
    public async Task Change_ShouldWriteOnlyTheSetsThatChanged()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = Fixture.Create();
        fixture.Store.Put(OrderFlowFile, OrderFlowContent);
        fixture.Store.Put(AiProbeFile, AiProbeContent);
        await fixture.Persistence.StartAsync(ct);

        await fixture.Service.SetSetNoteAsync("ai-probe", "見直す", ct);
        fixture.DebounceTimer.Fire();

        // A set that has not changed since it was read (order-flow) is not rewritten.
        Assert.Equal([AiProbeFile], fixture.Store.Writes.Select(write => write.FilePath));
        Assert.Equal(OrderFlowContent, fixture.Store.ContentOf(OrderFlowFile));
        Assert.Contains("\"note\": \"見直す\"", fixture.Store.ContentOf(AiProbeFile));
    }

    [Fact]
    public async Task Change_ShouldDeleteTheFileOfARemovedSet()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = Fixture.Create();
        fixture.Store.Put(OrderFlowFile, OrderFlowContent);
        fixture.Store.Put(AiProbeFile, AiProbeContent);
        await fixture.Persistence.StartAsync(ct);

        await fixture.Service.RemoveSetAsync("ai-probe", ct);
        fixture.DebounceTimer.Fire();

        Assert.Equal([AiProbeFile], fixture.Store.Deletes);
        Assert.Null(fixture.Store.ContentOf(AiProbeFile));
        Assert.Empty(fixture.Store.Writes);
    }

    /// <summary>
    /// The default set, which always exists, has no file while it is as created (no contents and no note): changing another set does not write it, it is written once it has contents,
    /// and when it is removed and becomes empty again the file is deleted (the empty default stays in the ledger).
    /// </summary>
    [Fact]
    public async Task DefaultSet_ShouldHaveNoFile_WhileItIsPristine()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = Fixture.Create();
        fixture.Store.Put(AiProbeFile, AiProbeContent);
        await fixture.Persistence.StartAsync(ct);

        await fixture.Service.SetSetNoteAsync("ai-probe", "見直す", ct);
        fixture.DebounceTimer.Fire();
        Assert.Equal([AiProbeFile], fixture.Store.Writes.Select(write => write.FilePath));

        await fixture.Service.PutRowAsync(ObservationSet.DefaultId, Row("apps/App", 1), ct);
        fixture.DebounceTimer.Fire();
        Assert.Equal([AiProbeFile, DefaultFile], fixture.Store.Writes.Select(write => write.FilePath));

        await fixture.Service.RemoveSetAsync(ObservationSet.DefaultId, ct);
        fixture.DebounceTimer.Fire();

        Assert.Equal([DefaultFile], fixture.Store.Deletes);
        Assert.Null(fixture.Store.ContentOf(DefaultFile));
        Assert.True(fixture.Registry.Current.Accepted.TryGetSet(ObservationSet.DefaultId)!.IsPristine);
    }

    [Fact]
    public async Task Change_ShouldNotDeleteUnreadFiles_AfterLoadFailure_AndClearTheFailure_WhenWriteSucceeds()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = Fixture.Create();
        fixture.Store.Put(AiProbeFile, "{ broken");
        await fixture.Persistence.StartAsync(ct);
        Assert.NotNull(fixture.Persistence.State.LastFailure);

        await fixture.Service.PutRowAsync(ObservationSet.DefaultId, Row("apps/App", 1), ct);
        fixture.DebounceTimer.Fire();

        Assert.Null(fixture.Persistence.State.LastFailure);
        Assert.Equal([DefaultFile], fixture.Store.Writes.Select(write => write.FilePath));
        // A file that could not be read in this startup is not deleted even though it is not in the ledger (it is kept so that a person can fix it).
        Assert.Empty(fixture.Store.Deletes);
        Assert.Equal("{ broken", fixture.Store.ContentOf(AiProbeFile));
    }

    [Fact]
    public async Task StopAsync_ShouldFlushPendingChange_WithoutWaitingForDebounce()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = Fixture.Create();
        await fixture.Persistence.StartAsync(ct);
        await fixture.Service.PutRowAsync(ObservationSet.DefaultId, Row("apps/App", 1), ct);
        Assert.Empty(fixture.Store.Writes);

        await fixture.Persistence.StopAsync(ct);

        Assert.Contains("\"statementId\": 1", Assert.Single(fixture.Store.Writes).Content);

        // Neither a change after the stop nor a late fire of the timer writes anything.
        await fixture.Service.PutRowAsync(ObservationSet.DefaultId, Row("apps/App", 2), ct);
        fixture.DebounceTimer.FireEvenIfDisposed();
        Assert.Single(fixture.Store.Writes);
    }

    [Fact]
    public async Task StopAsync_ShouldBeIdempotent_AndSkipWriteWhenNothingChanged()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = Fixture.Create();
        fixture.Store.Put(OrderFlowFile, OrderFlowContent);
        await fixture.Persistence.StartAsync(ct);

        await fixture.Persistence.StopAsync(ct);
        await fixture.Persistence.StopAsync(ct);

        Assert.Empty(fixture.Store.Writes);
        Assert.Empty(fixture.Store.Deletes);
    }

    [Fact]
    public async Task WriteFailure_ShouldRecordSaveFailure_AndKeepAccepted_UntilNextSuccess()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = Fixture.Create();
        await fixture.Persistence.StartAsync(ct);
        fixture.Store.WriteFailure = new IOException("disk full");

        await fixture.Service.PutRowAsync(ObservationSet.DefaultId, Row("apps/App", 1), ct);
        fixture.DebounceTimer.Fire();

        var failure = Assert.IsType<ObservationConfigurationPersistenceFailure>(fixture.Persistence.State.LastFailure);
        Assert.Equal(ObservationConfigurationPersistenceFailureKind.Save, failure.Kind);
        Assert.Contains("disk full", failure.Message);
        Assert.Equal(1, fixture.Registry.Current.Revision);
        Assert.Empty(fixture.Store.Writes);

        // The failed version is overtaken by the next change (the version itself is not retried). On success the failure is cleared.
        fixture.Store.WriteFailure = null;
        await fixture.Service.PutRowAsync(ObservationSet.DefaultId, Row("apps/App", 2), ct);
        fixture.DebounceTimer.Fire();

        Assert.Null(fixture.Persistence.State.LastFailure);
        var content = Assert.Single(fixture.Store.Writes).Content;
        Assert.Contains("\"statementId\": 1", content);
        Assert.Contains("\"statementId\": 2", content);
    }

    /// <summary>A write failure happens asynchronously after the change, so both recording the failure and clearing it on success are reported by the event. The event does not fire while writes keep succeeding.</summary>
    [Fact]
    public async Task StateChanged_ShouldFire_OnSaveFailure_AndOnRecovery_ButNotOnRoutineSuccess()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = Fixture.Create();
        await fixture.Persistence.StartAsync(ct);
        var states = new List<ObservationConfigurationPersistenceState>();
        fixture.Persistence.StateChanged += states.Add;

        await fixture.Service.PutRowAsync(ObservationSet.DefaultId, Row("apps/App", 1), ct);
        fixture.DebounceTimer.Fire();
        Assert.Empty(states);

        fixture.Store.WriteFailure = new IOException("disk full");
        await fixture.Service.PutRowAsync(ObservationSet.DefaultId, Row("apps/App", 2), ct);
        fixture.DebounceTimer.Fire();
        var failed = Assert.Single(states);
        Assert.Equal(ObservationConfigurationPersistenceFailureKind.Save, failed.LastFailure!.Kind);

        fixture.Store.WriteFailure = null;
        await fixture.Service.PutRowAsync(ObservationSet.DefaultId, Row("apps/App", 3), ct);
        fixture.DebounceTimer.Fire();
        Assert.Equal(2, states.Count);
        Assert.Null(states[1].LastFailure);
        Assert.Equal(SetsDirectory, states[1].DirectoryPath);
    }

    [Fact]
    public async Task StartAsync_ShouldLoadTheCurrentSetAndTheScreenshots_FromTheirFiles()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = Fixture.Create();
        fixture.Store.Put(OrderFlowFile, OrderFlowContent);
        fixture.Store.Put(CurrentSetFile, """{ "version": 1, "currentSet": "order-flow" }""");
        fixture.Store.Put(ScreenshotsFile, """{ "version": 1, "screenshots": { "apps/App": { "target": "process", "longEdge": 640 } } }""");

        await fixture.Persistence.StartAsync(ct);

        var configuration = fixture.Registry.Current.Accepted;
        Assert.Equal("order-flow", configuration.CurrentSetId);
        var screenshot = Assert.Single(configuration.Screenshots.Values);
        Assert.Equal(("apps/App", ScreenshotTargetKind.Process, (int?)640), (screenshot.ProjectStableKey, screenshot.Target, screenshot.LongEdge));
        Assert.Null(fixture.Persistence.State.LastFailure);
        // The load itself does not cause a write.
        Assert.Empty(fixture.Store.Writes);
    }

    /// <summary>If the current set points to a set that does not exist, default is the current set (for example, when the set's file was deleted).</summary>
    [Fact]
    public async Task StartAsync_ShouldFallBackToTheDefaultSet_WhenTheCurrentSetIsMissing()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = Fixture.Create();
        fixture.Store.Put(CurrentSetFile, """{ "version": 1, "currentSet": "gone" }""");
        fixture.Store.Put(ScreenshotsFile, """{ "version": 1, "screenshots": { "apps/App": { "target": "desktop" } } }""");

        await fixture.Persistence.StartAsync(ct);

        Assert.Equal(1, fixture.Registry.Current.Revision);
        Assert.Equal(ObservationSet.DefaultId, fixture.Registry.Current.Accepted.CurrentSetId);
        Assert.Single(fixture.Registry.Current.Accepted.Screenshots);
    }

    [Fact]
    public async Task Write_ShouldRepairACurrentSetThatPointedAtAMissingSet()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = Fixture.Create();
        fixture.Store.Put(CurrentSetFile, """{ "version": 1, "currentSet": "gone" }""");
        await fixture.Persistence.StartAsync(ct);

        await fixture.Service.PutSetAsync(ObservationConfigurationTestData.Set("order-flow"), ct);
        await fixture.Persistence.StopAsync(ct);

        // If this is not repaired, a set created later with the id `gone` becomes the current set after a restart.
        // The current set is `default` now, so the repair is the removal of the file.
        Assert.Equal([CurrentSetFile], fixture.Store.Deletes);
        Assert.Null(fixture.Store.ContentOf(CurrentSetFile));
    }

    [Theory]
    [InlineData("current-set.json", """{ "version": 2, "currentSet": "order-flow" }""", "current-set: unsupported version: 2")]
    [InlineData("screenshots.json", """{ "version": 1, "screenshots": { "apps/App": { "target": "monitor" } } }""", "screenshots['apps/App'].target: must be one of")]
    public async Task StartAsync_ShouldDiscardEverything_AndRecordLoadFailure_WhenAFileOutsideTheSetsIsBroken(string fileName, string content, string expectedMessage)
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = Fixture.Create();
        fixture.Store.Put(OrderFlowFile, OrderFlowContent);
        var brokenFile = Path.Combine(Path.GetDirectoryName(CurrentSetFile)!, fileName);
        fixture.Store.Put(brokenFile, content);

        await fixture.Persistence.StartAsync(ct);

        Assert.Equal(0, fixture.Registry.Current.Revision);
        Assert.True(fixture.Registry.Current.Accepted.IsEmpty);
        var failure = Assert.IsType<ObservationConfigurationPersistenceFailure>(fixture.Persistence.State.LastFailure);
        Assert.Equal(ObservationConfigurationPersistenceFailureKind.Load, failure.Kind);
        Assert.StartsWith(expectedMessage, failure.Message, StringComparison.Ordinal);
        Assert.Equal(content, fixture.Store.ContentOf(brokenFile));
    }

    /// <summary>Changing the current set writes its file, and going back to default deletes it (the absence of the file represents that state).</summary>
    [Fact]
    public async Task CurrentSet_ShouldBeWritten_AndTheFileRemoved_WhenBackToTheDefault()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = Fixture.Create();
        fixture.Store.Put(OrderFlowFile, OrderFlowContent);
        await fixture.Persistence.StartAsync(ct);

        await fixture.Service.SetCurrentSetAsync("order-flow", ct);
        fixture.DebounceTimer.Fire();

        Assert.Equal([CurrentSetFile], fixture.Store.Writes.Select(write => write.FilePath));
        var deserialized = ObservationConfigurationFileSerializer.DeserializeCurrentSet(fixture.Store.ContentOf(CurrentSetFile)!);
        Assert.True(deserialized.TryGetValue(out var written), deserialized.Reason);
        Assert.Equal("order-flow", written);

        await fixture.Service.SetCurrentSetAsync(ObservationSet.DefaultId, ct);
        fixture.DebounceTimer.Fire();

        Assert.Equal([CurrentSetFile], fixture.Store.Deletes);
        Assert.Null(fixture.Store.ContentOf(CurrentSetFile));
    }

    [Fact]
    public async Task Screenshot_ShouldBeWrittenToItsOwnFile_AndTheFileRemoved_WhenThereIsNone()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = Fixture.Create();
        await fixture.Persistence.StartAsync(ct);

        await fixture.Service.PutScreenshotAsync(new ScreenshotEntry("apps/App", ScreenshotTargetKind.Desktop), ct);
        fixture.DebounceTimer.Fire();

        // default is as created and is the current set, so neither has a file, and only the file of the `Screenshot` is written.
        Assert.Equal([ScreenshotsFile], fixture.Store.Writes.Select(write => write.FilePath));
        Assert.Contains("\"apps/App\"", fixture.Store.ContentOf(ScreenshotsFile));

        await fixture.Service.RemoveScreenshotAsync("apps/App", ct);
        fixture.DebounceTimer.Fire();

        Assert.Equal([ScreenshotsFile], fixture.Store.Deletes);
    }

    [Fact]
    public async Task StartAsync_ShouldRejectNonPositiveDebounce()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = Fixture.Create(debounce: TimeSpan.Zero);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => fixture.Persistence.StartAsync(ct));
    }

    private static string SetFile(string setId) => Path.Combine(SetsDirectory, setId + ".json");

    private sealed class Fixture
    {
        public required FakeObservationConfigurationFileStore Store { get; init; }
        public required ManualTimeProvider Time { get; init; }
        public required ObservationConfigurationService Service { get; init; }
        public required ObservationConfigurationRegistry Registry { get; init; }
        public required ObservationConfigurationPersistence Persistence { get; init; }

        /// <summary>The debounce timer (the only timer that persistence creates). Fired manually, without advancing the time.</summary>
        public ManualTimer DebounceTimer => Time.Timers[0];

        public static Fixture Create(string? configurationRootPath = Root, TimeSpan? debounce = null)
        {
            var store = new FakeObservationConfigurationFileStore();
            var time = new ManualTimeProvider();
            var service = ObservationServiceFactory.CreateObservationConfigurationService(new ProcessRepository(), out var registry);
            var options = new DebuggerHostOptions
            {
                RtdRootPath = configurationRootPath,
                ObservationConfigurationWriteDebounce = debounce ?? TimeSpan.FromMilliseconds(300),
            };
            return new Fixture
            {
                Store = store,
                Time = time,
                Service = service,
                Registry = registry,
                Persistence = new ObservationConfigurationPersistence(NullLogger<ObservationConfigurationPersistence>.Instance, options, service, store, time),
            };
        }
    }
}
