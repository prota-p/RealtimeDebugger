using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using RealtimeDebugger.Observation.Application.Problems;
using RealtimeDebugger.Observation.Application.Registration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Fixtures.Protocol;

namespace RealtimeDebugger.Tests.Unit.Observation.Registration;

/// <summary>
/// Protects the paths in a Map received at registration. It arrives in a registration message (gzip), is expanded up to the limit, and used after checking its contents (key, relative paths, indexes).
/// If invalid, the registration is rejected with a Notice. If the Map's project folder is not a local absolute path on this PC, the registration is accepted and the disk is not read
/// (just trying to open UNC sends authentication outside, so a fake reader checks that it is "not touched").
/// </summary>
public sealed class ProcessRegistrationPathTests
{
    private const string ProjectStableKey = "src/App";

    private static readonly Guid RunId = Guid.Parse("aaaaaaaa-2222-4333-8444-555555555555");
    private static readonly Guid ClientId = Guid.Parse("c1c1c1c1-0000-4000-8000-000000000003");
    private static readonly Guid BuildId = Guid.Parse("0ffcc44a-94f5-4ffb-8715-37d0cd126f22");

    private static readonly string ProjectDirectory = Path.Combine(Path.GetTempPath(), "rtd-registration-paths", "My App");

    public static TheoryData<string> ProjectFoldersNotRead => new()
    {
        @"\\host\share\repo",
        "//host/share/repo",
        @"\\?\C:\repo",
        @"\\.\C:\repo",
        @"\\?\UNC\host\share\repo",
        @"C:repo",
        "repo",
        "/home/build/repo",
        string.Empty,
    };

    /// <summary>The project folder is not a local absolute path on this PC (another OS, UNC, a device). The registration is accepted, and the disk is not read.</summary>
    [Theory]
    [Trait("Threat", "registration-paths")]
    [MemberData(nameof(ProjectFoldersNotRead))]
    public async Task RegisterProjectAsync_ShouldRegisterWithoutReadingDisk_WhenProjectFolderIsNotLocal(string projectFolder)
    {
        var (service, _, notices, fileStore) = CreateService();

        var registered = await service.RegisterProjectAsync(Registration(MapJson($$"""{"ProjectAbsolutePath":{{JsonValue.Create(projectFolder).ToJsonString()}}}""")), ClientId);

        Assert.NotNull(registered);
        Assert.Equal(string.Empty, registered.ProjectRootPath);
        Assert.All(registered.SourceDrift!.Drifts, drift => Assert.Equal(SourceDriftKind.Unreadable, drift.Kind));
        Assert.Empty(fileStore.ReadPaths);
        Assert.Empty(notices.GetNotices());
    }

    /// <summary>Positive control: a project folder that is a local absolute path becomes the root on the current disk and is read for matching. A FileRelativePath with the separator of the OS that built it (`\`) and a statement that belongs to no method (-1) are also accepted.</summary>
    [Fact]
    public async Task RegisterProjectAsync_ShouldRegisterAndReadDisk_WhenProjectFolderIsLocal()
    {
        var (service, repository, notices, fileStore) = CreateService();

        var registered = await service.RegisterProjectAsync(Registration(MapJson()), ClientId);

        Assert.NotNull(registered);
        Assert.Equal(ProjectDirectory, registered.ProjectRootPath);
        Assert.Equal([Path.Combine(ProjectDirectory, "Components\\Pages\\Detail.razor.cs")], fileStore.ReadPaths);
        Assert.Same(registered, repository.GetProject(RunId, BuildId));
        Assert.Empty(notices.GetNotices());
    }

    /// <summary>For a Map that exceeds the limit when expanded (a compression bomb), reading stops at the limit and it is rejected.</summary>
    [Fact]
    [Trait("Threat", "registration-paths")]
    public async Task RegisterProjectAsync_ShouldReject_WhenMapExpandsBeyondLimit()
    {
        var (service, repository, notices, _) = CreateService();
        var registration = Registration(MapJson());
        registration.InstrumentationMapBytes = Gzip(new byte[InstrumentationMapValidation.MaxFileBytes + 1]);

        Assert.Null(await service.RegisterProjectAsync(registration, ClientId));

        Assert.Empty(repository.GetProjects(RunId));
        AssertRejectedNotice(notices);
    }

    public static TheoryData<string, byte[]> MissingOrBrokenMaps => new()
    {
        { "missing (did not fit in one message)", [] },
        { "not gzip", Encoding.UTF8.GetBytes("{}") },
    };

    /// <summary>A registration without a Map and a Map that cannot be expanded are rejected.</summary>
    [Theory]
    [Trait("Threat", "registration-paths")]
    [MemberData(nameof(MissingOrBrokenMaps))]
    public async Task RegisterProjectAsync_ShouldReject_WhenMapIsMissingOrBroken(string label, byte[] compressedMap)
    {
        var (service, repository, notices, _) = CreateService();
        var registration = Registration(MapJson());
        registration.InstrumentationMapBytes = compressedMap;

        Assert.Null(await service.RegisterProjectAsync(registration, ClientId));

        Assert.True(!repository.GetProjects(RunId).Any(), label);
        AssertRejectedNotice(notices);
    }

    public static TheoryData<string, string> InvalidMapContents => new()
    {
        { "ProjectStableKey drive", """{"ProjectStableKey":"C:/x"}""" },
        { "ProjectStableKey parent", """{"ProjectStableKey":"../x"}""" },
        { "FileRelativePath absolute", """{"FileMappings":[{"FileRelativePath":"C:/Windows/win.ini"}]}""" },
        { "FileRelativePath parent", """{"FileMappings":[{"FileRelativePath":"..\\..\\secret.txt"}]}""" },
        { "FileRelativePath unc", """{"FileMappings":[{"FileRelativePath":"\\\\host\\share\\x.cs"}]}""" },
        { "FileRelativePath stream", """{"FileMappings":[{"FileRelativePath":"Program.cs::$DATA"}]}""" },
        { "FileId out of range", """{"StatementMappings":[{"FileId":5}]}""" },
        { "MethodId out of range", """{"StatementMappings":[{"MethodId":3}]}""" },
        { "MethodId below -1", """{"StatementMappings":[{"MethodId":-2}]}""" },
        { "StaticTypeId out of range", """{"StatementMappings":[{"Locals":[{"Name":"x","StaticTypeId":4}]}]}""" },
        { "null file", """{"FileMappings":[null]}""" },
        { "null statement list", """{"StatementMappings":null}""" },
        { "null span", """{"StatementMappings":[{"Span":null}]}""" },
        { "null method list", """{"FileMappings":[{"MethodMappings":null}]}""" },
        { "null project folder", """{"ProjectAbsolutePath":null}""" },
    };

    /// <summary>The contents of the Map are checked exactly once before use. If they are not valid, the registration is rejected and a Notice is issued (so that the side reading it later does not crash).</summary>
    [Theory]
    [Trait("Threat", "registration-paths")]
    [MemberData(nameof(InvalidMapContents))]
    public async Task RegisterProjectAsync_ShouldReject_WhenMapContentIsInvalid(string label, string patch)
    {
        var (service, repository, notices, _) = CreateService();

        Assert.Null(await service.RegisterProjectAsync(Registration(MapJson(patch)), ClientId));

        Assert.True(!repository.GetProjects(RunId).Any(), label);
        AssertRejectedNotice(notices);
    }

    private static (ProcessRegistrationService Service, ProcessRepository Repository, NoticeStore Notices, FakeBuildSnapshotFileStore FileStore) CreateService()
    {
        var options = new DebuggerHostOptions();
        var repository = new ProcessRepository();
        var notices = ObservationServiceFactory.CreateNoticeStore();
        var fileStore = new FakeBuildSnapshotFileStore();
        var service = ObservationServiceFactory.CreateProcessRegistrationService(
            repository, BuildSnapshotStoreFactory.Create(options, fileStore), options, notices);
        service.RegisterProcess(
            new ProcessRegistrationMessage
            {
                ProcessId = 4321,
                ProcessName = "RegistrationPathTestProcess",
                RunStartedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                CommandLineArgs = string.Empty,
                MachineName = "TestMachine",
                RunIdGuid = RunId,
            },
            ClientId,
            ConnectionPeer.Unknown());
        return (service, repository, notices, fileStore);
    }

    /// <summary>Turns the JSON of a Map into a registration in the form the debuggee sends (gzip) (a build that did not embed its source).</summary>
    private static ProjectRegistrationMessage Registration(string mapJson) => new()
    {
        BuildIdGuid = BuildId,
        ProjectName = "App",
        InstrumentationMapBytes = Gzip(Encoding.UTF8.GetBytes(mapJson)),
        SourceSnapshotStatus = SourceSnapshotStatus.NotEmbedded,
    };

    private static byte[] Gzip(byte[] content)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest))
        {
            gzip.Write(content);
        }

        return output.ToArray();
    }

    private static void AssertRejectedNotice(NoticeStore notices)
    {
        var notice = Assert.Single(notices.GetNotices());
        Assert.Equal(NoticeKind.RegistrationRejected, notice.Kind);
        Assert.Equal((RunId, BuildId), (notice.RunId, notice.BuildId));
    }

    /// <summary>
    /// The JSON of a valid Map (the form built on Windows). The items of <paramref name="patch"/> overwrite it (array elements that are objects are merged item by item).
    /// The writer (serialization) cannot write an invalid key, so broken Maps are made at the JSON stage.
    /// </summary>
    private static string MapJson(string? patch = null)
    {
        var map = InstrumentationMapFactory.Map(
            buildId: BuildId,
            projectStableKey: ProjectStableKey,
            projectName: "App",
            projectAbsolutePath: ProjectDirectory,
            files:
            [
                InstrumentationMapFactory.File("Components\\Pages\\Detail.razor.cs", [InstrumentationMapFactory.Method("Detail.OnInitialized")]),
            ],
            statements:
            [
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, locals: [InstrumentationMapFactory.Local("x", staticTypeId: 0)]),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: -1),
            ],
            staticTypes: ["System.Int32, System.Private.CoreLib"]);
        var root = JsonNode.Parse(ProjectInstrumentationMapSerializer.Serialize(map))!.AsObject();
        if (patch != null)
        {
            Merge(root, JsonNode.Parse(patch)!.AsObject());
        }

        return root.ToJsonString();
    }

    private static void Merge(JsonObject target, JsonObject patch)
    {
        foreach (var (name, value) in patch.ToList())
        {
            if (value is JsonArray patchArray && target[name] is JsonArray targetArray)
            {
                for (var i = 0; i < patchArray.Count; i++)
                {
                    if (patchArray[i] is JsonObject patchItem && i < targetArray.Count && targetArray[i] is JsonObject targetItem)
                    {
                        Merge(targetItem, patchItem);
                    }
                    else
                    {
                        targetArray[i] = patchArray[i]?.DeepClone();
                    }
                }

                continue;
            }

            target[name] = value?.DeepClone();
        }
    }
}
