using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using System.Text;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Tests.Unit.Observation.Session;

/// <summary>Verifies BuildSnapshotStore: importing the source delivered by registration per BuildId, idempotency, copying to a Recording, and detecting drift from the current disk. IO is replaced with a fake.</summary>
public sealed class BuildSnapshotStoreTests
{
    private const string RtdRoot = "C:/rtd-build-store-test-root";
    private const string ProgramSource = "class Program {}";

    private static readonly Guid BuildId = Guid.Parse("cccccccc-1111-2222-3333-444444444444");

    private static string BuildsDirectory => Path.Combine(Path.GetFullPath(RtdRoot), ".rtd", "session", "builds");

    private static string BuildDirectory => Path.Combine(BuildsDirectory, BuildId.ToString("D"));

    private static string ProjectDirectory => Path.GetFullPath("C:/debuggee-project/src");

    [Fact]
    public async Task Import_ShouldExtractSnapshotAndMap_KeyedByBuildId()
    {
        var (store, fileStore) = CreateStore();

        await store.ImportAsync(CreateMap(("Program.cs", ProgramSource)), Delivered(ProgramSource), TestContext.Current.CancellationToken);

        Assert.True(fileStore.FileExists(Path.Combine(BuildDirectory, "ProjectInstrumentationMap.json")));
        Assert.Equal(Encoding.UTF8.GetBytes(ProgramSource), fileStore.ContentOf(Path.Combine(BuildDirectory, "source-snapshot", "Program.cs")));
        Assert.Equal(BuildDirectory, store.TryGetBuildDirectory(BuildId));
    }

    [Fact]
    public async Task Import_ShouldBeIdempotent_PerBuildId()
    {
        var (store, fileStore) = CreateStore();
        var map = CreateMap(("Program.cs", ProgramSource));
        await store.ImportAsync(map, Delivered(ProgramSource), TestContext.Current.CancellationToken);

        // Even if another run of the same build registers, it is not imported again (the first copy is the truth even if the delivered contents differ).
        await store.ImportAsync(map, Delivered("class Program { /* changed */ }"), TestContext.Current.CancellationToken);

        Assert.Equal(Encoding.UTF8.GetBytes(ProgramSource), fileStore.ContentOf(Path.Combine(BuildDirectory, "source-snapshot", "Program.cs")));
    }

    /// <summary>The state of the copy is always written. If the delivered source lacks files of the Map, it says "partly missing" and lists the missing files (it never claims "complete").</summary>
    [Fact]
    [Trait("Spec", "Spec.Build.MissingSnapshotIsStated")]
    public async Task Import_ShouldWriteTheSnapshotState_ListingFilesMissingFromTheSnapshot()
    {
        var (store, fileStore) = CreateStore();
        var map = CreateMap(("Program.cs", ProgramSource), ("Generated/Table.cs", "class Table {}"));

        var state = await store.ImportAsync(map, Delivered(ProgramSource), TestContext.Current.CancellationToken);

        Assert.Equal((BuildSnapshotSource.Partial, (BuildSnapshotMissingReason?)null), (state.Source, state.Reason));
        Assert.Equal(["Generated/Table.cs"], state.MissingSourceFiles);
        Assert.Equal(state, store.TryGetState(BuildId));
        var written = Encoding.UTF8.GetString(fileStore.ContentOf(Path.Combine(BuildDirectory, "build-snapshot.json"))!);
        using var json = System.Text.Json.JsonDocument.Parse(written);
        Assert.Equal("partial", json.RootElement.GetProperty("source").GetString());
        Assert.Equal(["Generated/Table.cs"], json.RootElement.GetProperty("missingFiles").EnumerateArray().Select(file => file.GetString()));
    }

    /// <summary>For a build that did not embed its source, only the Map is kept, and the source is written as entirely missing, with the reason. The next registration of the same build returns the same state.</summary>
    [Fact]
    [Trait("Spec", "Spec.Build.MissingSnapshotIsStated")]
    public async Task Import_ShouldRecordThatTheSourceIsMissing_WhenTheBuildDidNotEmbedIt()
    {
        var (store, fileStore) = CreateStore();
        var map = CreateMap(("Program.cs", ProgramSource));

        var state = await store.ImportAsync(map, DeliveredSourceSnapshots.NotEmbedded, TestContext.Current.CancellationToken);
        var again = await store.ImportAsync(map, DeliveredSourceSnapshots.NotEmbedded, TestContext.Current.CancellationToken);

        Assert.Equal((BuildSnapshotSource.Missing, BuildSnapshotMissingReason.NoSourceSnapshot), (state.Source, state.Reason));
        Assert.Equal(["Program.cs"], state.MissingSourceFiles);
        Assert.Same(state, again);
        Assert.True(fileStore.FileExists(Path.Combine(BuildDirectory, "ProjectInstrumentationMap.json")));
        Assert.Contains("\"noSourceSnapshot\"", Encoding.UTF8.GetString(fileStore.ContentOf(Path.Combine(BuildDirectory, "build-snapshot.json"))!));
    }

    /// <summary>A registration from which the debuggee removed the source because it did not fit in one message is written as "not accepted".</summary>
    [Fact]
    [Trait("Spec", "Spec.Build.MissingSnapshotIsStated")]
    public async Task Import_ShouldRecordRejected_WhenTheSourceWasDroppedForSize()
    {
        var (store, _) = CreateStore();

        var state = await store.ImportAsync(
            CreateMap(("Program.cs", ProgramSource)),
            new DeliveredSourceSnapshot(null, BuildSnapshotMissingReason.Rejected),
            TestContext.Current.CancellationToken);

        Assert.Equal((BuildSnapshotSource.Missing, BuildSnapshotMissingReason.Rejected), (state.Source, state.Reason));
    }

    /// <summary>If the zip has an entry outside the Map, the whole copy is not accepted (it is never partly imported). The Map is kept.</summary>
    [Fact]
    [Trait("Threat", "registration-paths")]
    public async Task Import_ShouldRejectTheWholeSnapshot_WhenTheArchiveHasAnEntryOutsideTheMap()
    {
        var (store, fileStore) = CreateStore();
        var delivered = DeliveredSourceSnapshots.Of(new Dictionary<string, string> { ["Program.cs"] = ProgramSource, ["id_rsa"] = "secret" });

        var state = await store.ImportAsync(CreateMap(("Program.cs", ProgramSource)), delivered, TestContext.Current.CancellationToken);

        Assert.Equal((BuildSnapshotSource.Missing, BuildSnapshotMissingReason.Rejected), (state.Source, state.Reason));
        Assert.DoesNotContain(fileStore.Files.Keys, path => path.Contains("source-snapshot", StringComparison.OrdinalIgnoreCase));
        Assert.True(fileStore.FileExists(Path.Combine(BuildDirectory, "ProjectInstrumentationMap.json")));
    }

    /// <summary>An import failure is not only logged but returned as a state (shown in the live UI and the Control API). There is no Map marker, so it is retried at the next registration.</summary>
    [Fact]
    public async Task Import_ShouldReturnNotAvailable_WhenTheImportFails()
    {
        var (store, fileStore) = CreateStore();
        fileStore.WriteFailure = new IOException("disk full");

        var state = await store.ImportAsync(CreateMap(("Program.cs", ProgramSource)), Delivered(ProgramSource), TestContext.Current.CancellationToken);

        Assert.Equal((BuildSnapshotSource.NotAvailable, BuildSnapshotMissingReason.ImportFailed), (state.Source, state.Reason));
        Assert.Null(store.TryGetState(BuildId));
        Assert.Null(store.TryGetBuildDirectory(BuildId));

        fileStore.WriteFailure = null;
        Assert.Equal(BuildSnapshotSource.Complete, (await store.ImportAsync(CreateMap(("Program.cs", ProgramSource)), Delivered(ProgramSource), TestContext.Current.CancellationToken)).Source);
    }

    [Fact]
    public async Task Store_ShouldBeDisabled_WhenObservationConfigurationRootPathIsNull()
    {
        var fileStore = new FakeBuildSnapshotFileStore();
        var store = BuildSnapshotStoreFactory.Create(new DebuggerHostOptions { RtdRootPath = null }, fileStore);

        await store.ImportAsync(CreateMap(("Program.cs", ProgramSource)), Delivered(ProgramSource), TestContext.Current.CancellationToken);

        Assert.Empty(fileStore.Files);
        Assert.Null(store.TryGetBuildDirectory(BuildId));
    }

    [Fact]
    public async Task TryCopyBuildTo_ShouldCopyImportedBuild_AndReportMissingBuild()
    {
        var (store, fileStore) = CreateStore();
        await store.ImportAsync(CreateMap(("Program.cs", ProgramSource)), Delivered(ProgramSource), TestContext.Current.CancellationToken);

        var target = Path.GetFullPath("C:/recording/builds/" + BuildId.ToString("D"));
        Assert.True(await store.TryCopyBuildToAsync(BuildId, target, TestContext.Current.CancellationToken));
        Assert.True(fileStore.FileExists(Path.Combine(target, "ProjectInstrumentationMap.json")));
        Assert.True(fileStore.FileExists(Path.Combine(target, "source-snapshot", "Program.cs")));

        Assert.False(await store.TryCopyBuildToAsync(Guid.NewGuid(), target, TestContext.Current.CancellationToken));
    }

    [Fact]
    [Trait("Spec", "Spec.Build.NoSilentMismatch")]
    public void DetectDrift_ShouldReportModifiedAndUnreadable_AndAcceptMatching()
    {
        var (store, fileStore) = CreateStore();
        var map = CreateMap(
            ("Matching.cs", "class A {}"),
            ("Modified.cs", "class B {}"),
            ("Missing.cs", "class C {}"));
        fileStore.SeedTextFile(Path.Combine(ProjectDirectory, "Matching.cs"), "class A {}");
        fileStore.SeedTextFile(Path.Combine(ProjectDirectory, "Modified.cs"), "class B { /* edited */ }");

        var report = store.DetectDrift(map, ProjectDirectory);

        Assert.Equal(BuildId, report.BuildId);
        Assert.Equal(2, report.Drifts.Count);
        Assert.Contains(report.Drifts, drift => drift is { FileRelativePath: "Modified.cs", Kind: SourceDriftKind.Modified });
        Assert.Contains(report.Drifts, drift => drift is { FileRelativePath: "Missing.cs", Kind: SourceDriftKind.Unreadable });
    }

    [Fact]
    [Trait("Spec", "Spec.Build.NoSilentMismatch")]
    public void DetectDrift_ShouldReportUnverifiable_WhenHashIsAbsent()
    {
        var (store, _) = CreateStore();
        var map = CreateMap();
        // A file without a build-time hash (ContentSha256 is empty).
        map.FileMappings.Add(InstrumentationMapFactory.File("Legacy.cs", contentSha256: string.Empty));

        // It cannot be compared, so it is listed as "unknown" instead of saying "no drift".
        var report = store.DetectDrift(map, ProjectDirectory);

        Assert.Contains(report.Drifts, drift => drift is { FileRelativePath: "Legacy.cs", Kind: SourceDriftKind.Unverifiable });
    }

    /// <summary>There is no project folder that may be read (a Map of another OS or with UNC). All files are "unreadable" without reading the disk.</summary>
    [Fact]
    [Trait("Threat", "registration-paths")]
    public void DetectDrift_ShouldReadNothing_AndReportUnreadable_WhenThereIsNoReadableProjectFolder()
    {
        var (store, fileStore) = CreateStore();
        var map = CreateMap(("Program.cs", ProgramSource));
        fileStore.SeedTextFile(Path.Combine(ProjectDirectory, "Program.cs"), ProgramSource);

        var report = store.DetectDrift(map, diskRoot: null);

        Assert.Equal(SourceDriftKind.Unreadable, Assert.Single(report.Drifts).Kind);
        Assert.Empty(fileStore.ReadPaths);
    }

    /// <summary>The drift check reads only when the relative path of the Map stays under the project folder. If it points outside, it is "unreadable" without being read.</summary>
    [Theory]
    [Trait("Threat", "registration-paths")]
    [InlineData("../outside.cs")]
    [InlineData("C:/debuggee-project/outside.cs")]
    public void DetectDrift_ShouldNotReadOutsideTheProject_WhenRelativePathLeavesIt(string fileRelativePath)
    {
        var (store, fileStore) = CreateStore();
        fileStore.SeedTextFile(Path.GetFullPath("C:/debuggee-project/outside.cs"), "class Outside {}");
        var map = CreateMap();
        map.FileMappings.Add(InstrumentationMapFactory.File(
            fileRelativePath,
            contentSha256: SourceContentHash.Compute(Encoding.UTF8.GetBytes("class Outside {}"))));

        var report = store.DetectDrift(map, ProjectDirectory);

        // If the outside file were read, the hash would match and there would be no drift.
        Assert.Contains(report.Drifts, drift => drift.FileRelativePath == fileRelativePath && drift.Kind == SourceDriftKind.Unreadable);
    }

    private static (BuildSnapshotStore Store, FakeBuildSnapshotFileStore FileStore) CreateStore()
    {
        var fileStore = new FakeBuildSnapshotFileStore();
        var store = BuildSnapshotStoreFactory.Create(new DebuggerHostOptions { RtdRootPath = RtdRoot }, fileStore);
        return (store, fileStore);
    }

    /// <summary>A registration that delivered a source zip holding only Program.cs.</summary>
    private static DeliveredSourceSnapshot Delivered(string programContent)
        => DeliveredSourceSnapshots.Of(new Dictionary<string, string> { ["Program.cs"] = programContent });

    private static ProjectInstrumentationMap CreateMap(params (string RelativePath, string Content)[] files)
    {
        return InstrumentationMapFactory.Map(
            buildId: BuildId,
            projectName: "StoreTestProject",
            projectStableKey: "src/App",
            projectAbsolutePath: ProjectDirectory,
            files:
            [
                .. files.Select(file => InstrumentationMapFactory.File(
                    file.RelativePath,
                    contentSha256: SourceContentHash.Compute(Encoding.UTF8.GetBytes(file.Content)))),
            ]);
    }
}
