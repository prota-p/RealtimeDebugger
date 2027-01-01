using System.Text.Json.Nodes;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Unity;

namespace RealtimeDebugger.Tests.RealEnvironment.Unity;

/// <summary>
/// When the Unity package in its distributed form (the <c>.tgz</c> of <c>dotnet dev.cs pack</c>) is installed into a new Unity project outside the repository,
/// only the game scripts are instrumented, and observations reach the debugger in Play in the Editor.
/// </summary>
/// <remarks>
/// UnityDebuggee installs the package from the folder where it is assembled, so only this test goes through extracting the tarball (<c>Library/PackageCache/</c>) and .meta files in a read-only place.
/// The tarball is the one in <c>artifacts/pack/packages/</c> (run <c>pack</c> first). The Mono and IL2CPP Players do not depend on how it is installed, so <see cref="UnityObservationTests"/> checks them.
/// </remarks>
[Collection(UnityCollection.Name)]
public sealed class UnityPackageTests : IDisposable
{
    private const string PackageName = "com.prota-p.realtimedebugger";
    private const string ObservedMethod = "Ticker.Update";
    private const string ObservedLocal = "next";
    private const int EditorPlaySeconds = 30;

    private static readonly string ObservationUrl = TestPorts.WebSocketUrl(TestPorts.UnityRealEnvironment);

    // Outside the repository (so as not to pick up the .rtd/ that becomes the root of ProjectStableKey from the RTD repository)
    private readonly DirectoryInfo _work = Directory.CreateTempSubdirectory("rtd-unity-package-");

    [Fact(Explicit = true)]
    public async Task Tarball_ShouldInstrumentOnlyTheGameInAFreshProject_AndBeObservedInEditorPlay()
    {
        var ct = TestContext.Current.CancellationToken;
        var debuggee = UnityProject.Locate();
        var tarball = LatestTarball(debuggee.RepositoryRoot);
        var project = debuggee.ForThrowawayProject(Path.Combine(_work.FullName, "Game"), "package");
        WriteProject(project.ProjectDirectory, tarball, TestFrameworkVersion(debuggee.ProjectDirectory));

        await using var debugger = new DebuggerHost(new DebuggerHostOptions { Port = TestPorts.UnityRealEnvironment });
        await debugger.StartAsync(ct);
        await using var editor = UnityBatch.StartPlayMode(project, ObservationUrl, EditorPlaySeconds);
        await editor.WaitForPlayStartAsync(ct);

        var (_, game) = await TestWait.UntilAsync(
            () => FindGameProject(debugger),
            found => found.Project is not null,
            $"Unity registered {UnityProject.GameAssemblyName} with its Instrumentation Map",
            ct);
        // .rtd/ is at the project root, so the key is just the assembly name
        Assert.Equal(UnityProject.GameAssemblyName, game!.ProjectStableKey);

        var statementId = GameMap.FindStatementCapturing(game, ObservedMethod, ObservedLocal);
        var acceptance = await debugger.PutObservationSetRowAsync(
            ObservationSet.DefaultId, new ObservationSetRow(game.ProjectStableKey, statementId, TraceIntent.On, Wait: null, Anchor: null), ct);
        Assert.True(acceptance.IsAccepted);
        var recorded = await TestWait.UntilAsync(
            () => game.LatestRecordedValueOf(statementId),
            value => value != null,
            $"Tracepoint value of {ObservedMethod} recorded",
            ct);
        Assert.Equal(VariableKind.Primitive, Assert.Single(recorded!.Hit.Locals, variable => variable.Name == ObservedLocal).Kind);

        await editor.WaitForExitAsync(ct);

        // A package installed from a tarball is extracted into PackageCache (a file: folder would point directly outside the project)
        var library = Path.Combine(project.ProjectDirectory, "Library");
        Assert.Single(Directory.GetDirectories(Path.Combine(library, "PackageCache"), PackageName + "@*"));
        // Only the game scripts were instrumented (the package's ILPostProcessor, the PlayMode tests and Unity's packages are excluded)
        Assert.Equal(
            [UnityProject.GameAssemblyName],
            Directory.GetDirectories(Path.Combine(library, "RealtimeDebugger", "rtdg")).Select(Path.GetFileName));
        // Unity silently drops assets with a missing .meta because the place is read-only. This warning appears only then
        Assert.DoesNotContain("has no meta file", File.ReadAllText(editor.LogPath), StringComparison.Ordinal);
    }

    public void Dispose()
    {
        try
        {
            _work.Delete(recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Right after closing, Unity may still hold files. It is a temporary folder, so it may be left
        }
    }

    private static string LatestTarball(string repositoryRoot)
    {
        var packages = Path.Combine(repositoryRoot, "artifacts", "pack", "packages");
        return (Directory.Exists(packages) ? Directory.GetFiles(packages, PackageName + "-*.tgz") : [])
            .Order(StringComparer.Ordinal)
            .LastOrDefault()
            ?? throw new InvalidOperationException($"No Unity package in {packages}. Run 'dotnet dev.cs pack' first.");
    }

    // The PlayMode test framework is kept at the same version as UnityDebuggee (the one that fits the Unity version)
    private static string TestFrameworkVersion(string debuggeeDirectory)
    {
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(debuggeeDirectory, "Packages", "manifest.json")))!;
        return (string?)manifest["dependencies"]?["com.unity.test-framework"]
            ?? throw new InvalidOperationException("com.unity.test-framework not found in the UnityDebuggee manifest.");
    }

    /// <summary>A user's minimal project: puts <c>.rtd/</c> at the root, installs the package from the tarball, and has one game script. Play is started by the test framework.</summary>
    private static void WriteProject(string projectDirectory, string tarball, string testFrameworkVersion)
    {
        Directory.CreateDirectory(Path.Combine(projectDirectory, ".rtd"));
        Write(projectDirectory, "Packages/manifest.json", $$"""
            {
              "dependencies": {
                "{{PackageName}}": "file:{{tarball.Replace('\\', '/')}}",
                "com.unity.test-framework": "{{testFrameworkVersion}}"
              }
            }
            """);

        // Runs once Play is entered even without a scene, and goes through instrumented statements every frame
        Write(projectDirectory, "Assets/Ticker.cs", """
            using UnityEngine;

            public class Ticker : MonoBehaviour
            {
                private int _count;

                [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
                private static void Spawn() => new GameObject(nameof(Ticker)).AddComponent<Ticker>();

                private void Update()
                {
                    var next = _count + 1;
                    _count = next;
                }
            }
            """);

        // The same contract as the harness's PlayMode test (Plays for RTD_PLAY_SECONDS and writes a start mark to the log). It does not reference the instrumentation runtime, so it is not instrumented
        Write(projectDirectory, "Assets/Tests/PlayMode/PlayModeTests.asmdef", """
            {
                "name": "PlayModeTests",
                "references": ["UnityEngine.TestRunner", "UnityEditor.TestRunner"],
                "overrideReferences": true,
                "precompiledReferences": ["nunit.framework.dll"],
                "autoReferenced": false,
                "defineConstraints": ["UNITY_INCLUDE_TESTS"]
            }
            """);
        Write(projectDirectory, "Assets/Tests/PlayMode/PlayForSeconds.cs", """
            using System;
            using System.Collections;
            using NUnit.Framework;
            using UnityEngine;
            using UnityEngine.TestTools;

            public class PlayForSeconds
            {
                [UnityTest]
                [Timeout(3600000)]
                public IEnumerator Play()
                {
                    var seconds = float.Parse(Environment.GetEnvironmentVariable("RTD_PLAY_SECONDS"));
                    Debug.Log($"[RTD-HARNESS] play start seconds={seconds}");
                    var start = Time.realtimeSinceStartup;
                    while (Time.realtimeSinceStartup - start < seconds)
                    {
                        yield return null;
                    }
                }
            }
            """);
    }

    private static void Write(string projectDirectory, string relativePath, string content)
    {
        var path = Path.Combine(projectDirectory, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    // Instrumented code can be registered in Edit mode too (closed when Play starts), so this looks at the last started one
    private static (ObservedProcess? Process, ObservedProject? Project) FindGameProject(DebuggerHost debugger)
    {
        var process = debugger.GetProcesses()
            .OrderBy(candidate => candidate.RunStartedAt)
            .LastOrDefault();
        return (process, process?.FindProjects(UnityProject.GameAssemblyName).SingleOrDefault());
    }
}
