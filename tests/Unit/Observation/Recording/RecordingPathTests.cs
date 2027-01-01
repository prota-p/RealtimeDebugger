using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Application.Problems;
using RealtimeDebugger.Observation.Application.Recording;
using RealtimeDebugger.Observation.Application.Screenshots;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Infrastructure.Recording;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Fixtures.Protocol;

namespace RealtimeDebugger.Tests.Unit.Observation.Recording;

/// <summary>
/// A Recording is something people hand over or put into a repository (untrusted input). Even if a run folder name, a project key, or an image name in it
/// points outside the Recording, files outside are never read (a run, project, or frame that does not fit is skipped).
/// Real files that "would be restored if read" are placed outside, and the result shows that they were not read. IO uses real files (in a temporary folder).
/// </summary>
public sealed class RecordingPathTests : IDisposable
{
    private const string ProjectStableKey = ObservedProcessBuilder.DefaultProjectStableKey;

    private static readonly DateTimeOffset BaseTime = DateTimeOffset.Parse("2026-09-06T12:00:00+00:00");
    private static readonly Guid RunId = Guid.Parse("aaaaaaaa-3333-4444-8555-666666666666");
    private static readonly Guid BuildId = Guid.Parse("b2b2b2b2-0000-4000-8000-00000000000b");
    private static readonly DateTimeOffset RunStartedAt = BaseTime.AddSeconds(-30);
    private static readonly string RunDirectoryName = SessionFileLayout.BuildRunDirectoryName(RunStartedAt, RunId);

    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rtd-recording-paths-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>Positive control: an untouched Recording restores the project and reads the images inside the Recording.</summary>
    [Fact]
    public async Task OpenRecording_ShouldRestoreProjectAndScreenshot_WhenRecordingIsUntouched()
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, recordingDirectory, notices) = await FreezeAsync(ct);
        WriteImage(Path.Combine(ScreenshotsDirectory(recordingDirectory), "tick-00000011.jpg"));
        WriteImage(Path.Combine(ScreenshotsDirectory(recordingDirectory), "tick-00000011.thumb.jpg"));
        WriteScreenshotIndex(recordingDirectory, "tick-00000011.jpg", "tick-00000011.thumb.jpg");

        using var lease = await readService.OpenRecordingAsync(Path.GetFileName(recordingDirectory), ct);

        Assert.NotNull(lease);
        Assert.NotNull(readService.CaptureActivityTickHistory(Path.GetFileName(recordingDirectory), RunId, BuildId, 0, 100));
        Assert.Empty(notices.GetNotices());
        var query = new ScreenshotQueryService(ObservationServiceFactory.CreateScreenshotCaptureWorker(), ObservationServiceFactory.CreateScreenshotStore());
        var index = readService.GetScreenshotIndex(Path.GetFileName(recordingDirectory), RunId);
        Assert.Equal(ScreenshotAsOfStatus.Available, query.GetScreenshotAt(index, 11).Status);
        Assert.Single(query.GetScreenshotHistory(index, RunId, 0, 100)!.Frames);
    }

    public static TheoryData<string> ProjectDirectoriesOutsideTheRecording => new()
    {
        // 6 levels up from projects/ = the root of the temporary folder
        "projects/../../../../../../outside-project",
        // Not under `projects/` (the folder of the per-run files)
        "screenshots",
    };

    /// <summary>The folder of the project (`directory`) points outside the Recording or outside `projects/`. Even with a real record placed outside, it is not read, and the project is skipped.</summary>
    [Theory]
    [Trait("Threat", "recording-paths")]
    [MemberData(nameof(ProjectDirectoriesOutsideTheRecording))]
    public async Task OpenRecording_ShouldSkipProject_WhenProjectDirectoryPointsOutsideTheRecording(string directory)
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, recordingDirectory, notices) = await FreezeAsync(ct);
        MoveDirectory(ProjectDirectory(recordingDirectory), Path.Combine(_root, "outside-project"));
        EditRecordingInfo(recordingDirectory, info => info["runs"]![0]!["projects"]![0]!["directory"] = directory);

        using var lease = await readService.OpenRecordingAsync(Path.GetFileName(recordingDirectory), ct);

        Assert.NotNull(lease);
        Assert.Null(readService.CaptureActivityTickHistory(Path.GetFileName(recordingDirectory), RunId, BuildId, 0, 100));
        Assert.Equal(RecordingProjectReadStatus.PathOutside, readService.GetRecordingProject(Path.GetFileName(recordingDirectory), RunId, BuildId)?.Status);
        Assert.Empty(notices.GetNotices());
    }

    /// <summary>The run folder name leaves the Recording with `..`. Even with a real run placed outside, it is not read, and the projects of that run are skipped.</summary>
    [Fact]
    [Trait("Threat", "recording-paths")]
    public async Task OpenRecording_ShouldSkipRun_WhenRunDirectoryLeavesTheRecording()
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, recordingDirectory, notices) = await FreezeAsync(ct);

        // <root>/.rtd/recordings/<id>/runs/../../../../outside-run = <root>/outside-run
        MoveDirectory(Path.Combine(recordingDirectory, "runs", RunDirectoryName), Path.Combine(_root, "outside-run"));
        EditRecordingInfo(recordingDirectory, info => info["runs"]![0]!["directory"] = "../../../../outside-run");

        using var lease = await readService.OpenRecordingAsync(Path.GetFileName(recordingDirectory), ct);

        Assert.NotNull(lease);
        Assert.Null(readService.CaptureActivityTickHistory(Path.GetFileName(recordingDirectory), RunId, BuildId, 0, 100));
        Assert.Equal(RecordingProjectReadStatus.PathOutside, readService.GetRecordingProject(Path.GetFileName(recordingDirectory), RunId, BuildId)?.Status);
        Assert.Empty(notices.GetNotices());
    }

    public static TheoryData<string> ImageNamesOutsideTheRecording => new()
    {
        // 6 levels up from screenshots/ = the root of the temporary folder
        "../../../../../../outside.jpg",
        "..\\..\\..\\..\\..\\..\\outside.jpg",
    };

    /// <summary>An image name in `screenshots.jsonl` points outside the Recording. The image outside is not read, and the frame is skipped.</summary>
    [Theory]
    [Trait("Threat", "recording-paths")]
    [MemberData(nameof(ImageNamesOutsideTheRecording))]
    public async Task ScreenshotAt_ShouldNotReadImageOutsideTheRecording(string fileName)
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, recordingDirectory, _) = await FreezeAsync(ct);
        WriteImage(Path.Combine(_root, "outside.jpg"));
        WriteScreenshotIndex(recordingDirectory, fileName, fileName);

        using var lease = await readService.OpenRecordingAsync(Path.GetFileName(recordingDirectory), ct);

        var query = new ScreenshotQueryService(ObservationServiceFactory.CreateScreenshotCaptureWorker(), ObservationServiceFactory.CreateScreenshotStore());
        var index = readService.GetScreenshotIndex(Path.GetFileName(recordingDirectory), RunId);
        Assert.NotEqual(ScreenshotAsOfStatus.Available, query.GetScreenshotAt(index, 11).Status);
        Assert.Empty(query.GetScreenshotHistory(index, RunId, 0, 100)?.Frames ?? []);
    }

    /// <summary>The image name is an absolute path. The image outside is not read.</summary>
    [Fact]
    [Trait("Threat", "recording-paths")]
    public async Task ScreenshotAt_ShouldNotReadImage_WhenFileNameIsAbsolute()
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, recordingDirectory, _) = await FreezeAsync(ct);
        var outsideImage = Path.Combine(_root, "outside.jpg");
        WriteImage(outsideImage);
        WriteScreenshotIndex(recordingDirectory, outsideImage, outsideImage);

        using var lease = await readService.OpenRecordingAsync(Path.GetFileName(recordingDirectory), ct);

        var query = new ScreenshotQueryService(ObservationServiceFactory.CreateScreenshotCaptureWorker(), ObservationServiceFactory.CreateScreenshotStore());
        var index = readService.GetScreenshotIndex(Path.GetFileName(recordingDirectory), RunId);
        Assert.NotEqual(ScreenshotAsOfStatus.Available, query.GetScreenshotAt(index, 11).Status);
        Assert.Empty(query.GetScreenshotHistory(index, RunId, 0, 100)?.Frames ?? []);
    }

    /// <summary>
    /// The list shows the first and the last screen of a Recording without opening it: the two thumbnails of the run that carries images are read from the files,
    /// and nothing of the Recording is loaded (positive control of the two tests below).
    /// </summary>
    [Fact]
    public async Task RecordingPreview_ShouldReadTheFirstAndTheLastThumbnail_WithoutOpening()
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, recordingDirectory, _) = await FreezeAsync(ct);
        WriteFrames(recordingDirectory, 11, 12, 13);

        var preview = await readService.GetRecordingPreviewAsync(Path.GetFileName(recordingDirectory), ct);

        Assert.NotNull(preview);
        Assert.Equal((RunId, 11UL, 13UL, 0), (preview.RunId, preview.First.TickSeq, preview.Last?.TickSeq, preview.OtherRunsWithScreenshots));
        Assert.Equal(new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }, preview.First.Image.ToArray());
        Assert.Equal(new OpenedRecordingUsage(0, 4), readService.Usage);
    }

    /// <summary>A Recording with one image has no last screen, and one without images (or with an index that says so but no files) has no preview.</summary>
    [Fact]
    public async Task RecordingPreview_ShouldBeAbsent_WhenTheRecordingCarriesNoImage()
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, recordingDirectory, _) = await FreezeAsync(ct);
        var recordingId = Path.GetFileName(recordingDirectory);

        Assert.Null(await readService.GetRecordingPreviewAsync(recordingId, ct));

        EditRecordingInfo(recordingDirectory, info => info["runs"]![0]!["screenshots"] = new JsonObject { ["frames"] = 1, ["bytes"] = 4 });
        Assert.Null(await readService.GetRecordingPreviewAsync(recordingId, ct));

        WriteFrames(recordingDirectory, 11);
        var single = await readService.GetRecordingPreviewAsync(recordingId, ct);
        Assert.NotNull(single);
        Assert.Null(single.Last);
    }

    /// <summary>The preview is read by an id the page sends: an id that is not a folder name directly under recordings/ reads nothing.</summary>
    [Theory]
    [Trait("Threat", "recording-paths")]
    [InlineData("..")]
    [InlineData("../outside")]
    [InlineData("..\\outside")]
    [InlineData("C:/Windows")]
    public async Task RecordingPreview_ShouldReadNothing_WhenTheIdLeavesTheRecordingsFolder(string recordingId)
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, _, _) = await FreezeAsync(ct);

        Assert.Null(await readService.GetRecordingPreviewAsync(recordingId, ct));
    }

    /// <summary>An image name in `screenshots.jsonl` points outside the Recording. The preview does not read the image outside.</summary>
    [Theory]
    [Trait("Threat", "recording-paths")]
    [MemberData(nameof(ImageNamesOutsideTheRecording))]
    public async Task RecordingPreview_ShouldNotReadImageOutsideTheRecording(string fileName)
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, recordingDirectory, _) = await FreezeAsync(ct);
        WriteImage(Path.Combine(_root, "outside.jpg"));
        WriteScreenshotIndex(recordingDirectory, fileName, fileName);
        EditRecordingInfo(recordingDirectory, info => info["runs"]![0]!["screenshots"] = new JsonObject { ["frames"] = 1, ["bytes"] = 4 });

        Assert.Null(await readService.GetRecordingPreviewAsync(Path.GetFileName(recordingDirectory), ct));
    }

    /// <summary>
    /// ProjectAbsolutePath of the bundled Map is a path on the PC that froze it (on another PC it can be a UNC path or another drive). It is not used in a Recording, so
    /// only that one item is not checked, and the Map is read as bundled. The source is located in the snapshot inside the Recording (positive control).
    /// </summary>
    [Fact]
    public async Task BundledMap_ShouldBeRead_WhenOnlyProjectAbsolutePathIsForeign()
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, recordingDirectory, _) = await FreezeAsync(ct);
        var buildDirectory = BundleMap(recordingDirectory, map => map["ProjectAbsolutePath"] = @"\\other-pc\share\repo\src\App");

        using var lease = await readService.OpenRecordingAsync(Path.GetFileName(recordingDirectory), ct);

        var project = readService.GetRecordingProject(Path.GetFileName(recordingDirectory), RunId, BuildId);
        Assert.NotNull(project?.InstrumentationMap);
        Assert.Equal(buildDirectory, project.BuildSnapshotDirectory);
    }

    /// <summary>The contents of the bundled Map point outside its folder (FileRelativePath is an absolute path). It is rejected by the same validation as registration, and treated as "no bundled Map" (the record can be read).</summary>
    [Theory]
    [Trait("Threat", "recording-paths")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("..\\..\\..\\..\\outside.cs")]
    public async Task BundledMap_ShouldBeTreatedAsMissing_WhenFileRelativePathLeavesTheSnapshot(string fileRelativePath)
    {
        var ct = TestContext.Current.CancellationToken;
        var (readService, recordingDirectory, _) = await FreezeAsync(ct);
        BundleMap(recordingDirectory, map => map["FileMappings"]![0]!["FileRelativePath"] = fileRelativePath);

        using var lease = await readService.OpenRecordingAsync(Path.GetFileName(recordingDirectory), ct);

        var project = readService.GetRecordingProject(Path.GetFileName(recordingDirectory), RunId, BuildId);
        Assert.NotNull(project);
        Assert.Null(project.InstrumentationMap);
        Assert.NotNull(readService.CaptureActivityTickHistory(Path.GetFileName(recordingDirectory), RunId, BuildId, 0, 100));
    }

    private async Task<(RecordingReadService ReadService, string RecordingDirectory, NoticeStore Notices)> FreezeAsync(CancellationToken ct)
    {
        var options = new DebuggerHostOptions { RtdRootPath = _root, FlightRecorderRingTicks = 8 };
        var repository = new ProcessRepository();
        new ObservedProcessBuilder()
            .WithProcessId(100)
            .WithRunId(RunId)
            .WithStartTime(RunStartedAt)
            .WithProject(BuildMap())
            .RegisterTo(repository);
        var project = repository.GetProjects(RunId).Single();
        project.RecordActivityDiff([0b11], 11, BaseTime.AddMilliseconds(1_100));

        var recordingStore = new FileSystemRecordingStore();
        var buildSnapshotStore = BuildSnapshotStoreFactory.Create(options);
        var freezeService = new FlightRecorderFreezeService(
            NullLogger<FlightRecorderFreezeService>.Instance,
            options,
            ObservationServiceFactory.CreateProcessRegistrationService(repository, buildSnapshotStore, options),
            recordingStore,
            buildSnapshotStore,
            ObservationServiceFactory.CreateScreenshotCaptureWorker(),
            ObservationServiceFactory.CreateScreenshotFreezeCopier(),
            new ManualTimeProvider(BaseTime.AddMinutes(10)));
        var result = await freezeService.FreezeAsync(note: null, ct);
        Assert.NotNull(result);

        var notices = ObservationServiceFactory.CreateNoticeStore();
        var readService = new RecordingReadService(
            NullLogger<RecordingReadService>.Instance, options, recordingStore, ObservationServiceFactory.CreateScreenshotStore());
        return (readService, result.RecordingDirectory, notices);
    }

    /// <summary>A valid Map (with `\` separators, the form built on Windows).</summary>
    private static ProjectInstrumentationMap BuildMap() =>
        InstrumentationMapFactory.Map(
            buildId: BuildId,
            projectStableKey: ProjectStableKey,
            projectName: "TestProject",
            files: [InstrumentationMapFactory.File("App\\Order.cs", [InstrumentationMapFactory.Method("Order.Place")])],
            statements:
            [
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 10),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 12),
            ]);

    /// <summary>Bundles the Map into builds/&lt;BuildId&gt;/ of the Recording (the fake BuildSnapshotStore does not copy, so it is placed directly). <paramref name="tamper"/> breaks the JSON.</summary>
    private static string BundleMap(string recordingDirectory, Action<JsonNode> tamper)
    {
        var json = JsonNode.Parse(ProjectInstrumentationMapSerializer.Serialize(BuildMap()))!;
        tamper(json);
        var buildDirectory = Path.Combine(recordingDirectory, "builds", BuildId.ToString("D"));
        Directory.CreateDirectory(buildDirectory);
        File.WriteAllText(Path.Combine(buildDirectory, InstrumentationMapFile.Name), json.ToJsonString());
        return buildDirectory;
    }

    private static string ProjectDirectory(string recordingDirectory)
        => Path.Combine([recordingDirectory, "runs", RunDirectoryName, "projects", .. ProjectStableKey.Split('/'), BuildId.ToString("D")]);

    private static string ScreenshotsDirectory(string recordingDirectory)
        => Path.Combine(recordingDirectory, "runs", RunDirectoryName, "screenshots");

    private static void MoveDirectory(string source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        Directory.Move(source, destination);
    }

    private static void EditRecordingInfo(string recordingDirectory, Action<JsonNode> edit)
    {
        var path = Path.Combine(recordingDirectory, "recording-info.json");
        var info = JsonNode.Parse(File.ReadAllText(path))!;
        edit(info);
        File.WriteAllText(path, info.ToJsonString());
    }

    private static void WriteImage(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [0xFF, 0xD8, 0xFF, 0xD9]);
    }

    /// <summary>Writes the images and the index of a run whose screen changed at the given ticks, and the number of images into the index of the Recording (the form Freeze leaves).</summary>
    private static void WriteFrames(string recordingDirectory, params ulong[] ticks)
    {
        var directory = ScreenshotsDirectory(recordingDirectory);
        var index = ScreenshotIndexFormatter.FormatMetaLine(RunId, 100, 256, 80, BaseTime)
                    + ScreenshotIndexFormatter.FormatCoverageStartedLine(0, BaseTime, ScreenshotTargetKind.Process, "Test");
        foreach (var tick in ticks)
        {
            WriteImage(Path.Combine(directory, SessionFileLayout.BuildScreenshotThumbnailFileName(tick)));
            index += ScreenshotIndexFormatter.FormatFrameLine(
                tick, BaseTime.AddMilliseconds(tick * 100.0), SessionFileLayout.BuildScreenshotFileName(tick), SessionFileLayout.BuildScreenshotThumbnailFileName(tick), 4, 4, 4);
        }

        File.WriteAllText(Path.Combine(directory, SessionFileLayout.ScreenshotIndexFileName), index);
        EditRecordingInfo(recordingDirectory, info => info["runs"]![0]!["screenshots"] = new JsonObject { ["frames"] = ticks.Length, ["bytes"] = 4 * ticks.Length });
    }

    /// <summary>Writes an index in which the capture interval starts at tick 0 and the screen changed at tick 11.</summary>
    private static void WriteScreenshotIndex(string recordingDirectory, string fileName, string thumbnailFileName)
    {
        var directory = ScreenshotsDirectory(recordingDirectory);
        Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, SessionFileLayout.ScreenshotIndexFileName),
            ScreenshotIndexFormatter.FormatMetaLine(RunId, 100, 256, 80, BaseTime)
            + ScreenshotIndexFormatter.FormatCoverageStartedLine(0, BaseTime, ScreenshotTargetKind.Process, "Test")
            + ScreenshotIndexFormatter.FormatFrameLine(11, BaseTime.AddMilliseconds(1_100), fileName, thumbnailFileName, 4, 4, 4));
    }
}
