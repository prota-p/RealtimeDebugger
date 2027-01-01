using RealtimeDebugger.UnityCodeGen;

namespace RealtimeDebugger.Tests.Unit.UnityCodeGen;

public sealed class TransformerInvocationTests
{
    private static readonly string Project = Path.Combine(Path.GetTempPath(), "UnityGame");
    private static readonly string Runtime = Path.Combine(Project, "Assets", "Plugins", "RealtimeDebugger", "RealtimeDebugger.Instrumentation.dll");

    [Fact]
    public void Paths_ShouldPutTheWorkUnderLibrary_AndTheTransformerNextToTheRuntime()
    {
        var invocation = new TransformerInvocation(Project, "Assembly-CSharp", Runtime, isPlayer: false);

        Assert.Equal(Path.Combine(Project, "Library", "RealtimeDebugger", "rtdg", "Assembly-CSharp"), invocation.WorkingDirectory);
        Assert.Equal(Path.Combine(invocation.WorkingDirectory, "Assembly-CSharp.dll"), invocation.AssemblyPath);
        Assert.Equal(
            Path.Combine(Project, "Assets", "Plugins", "RealtimeDebugger", "Transformer~", "RealtimeDebugger.Transformation.dll"),
            invocation.TransformerPath);
    }

    /// <summary>The rewriter compiled ahead of time is in a folder named after the OS and CPU, next to the IL one; there is none for an OS and CPU it is not built for.</summary>
    [Fact]
    public void NativeTransformerPath_ShouldBeInTheFolderOfTheOsAndCpu_AndAbsentWhereItIsNotBuilt()
    {
        var invocation = new TransformerInvocation(Project, "MyGame", Runtime, isPlayer: false);
        var transformers = Path.GetDirectoryName(invocation.TransformerPath)!;

        Assert.Equal(
            Path.Combine(transformers, "win-x64", "RealtimeDebugger.Transformation.exe"),
            invocation.NativeTransformerPath(TransformerInvocation.NativeRuntimeIdentifier(isWindows: true, isLinux: false, isX64: true)));
        Assert.Equal(
            Path.Combine(transformers, "linux-x64", "RealtimeDebugger.Transformation"),
            invocation.NativeTransformerPath(TransformerInvocation.NativeRuntimeIdentifier(isWindows: false, isLinux: true, isX64: true)));
        Assert.Null(invocation.NativeTransformerPath(TransformerInvocation.NativeRuntimeIdentifier(isWindows: false, isLinux: false, isX64: true)));
        Assert.Null(invocation.NativeTransformerPath(TransformerInvocation.NativeRuntimeIdentifier(isWindows: true, isLinux: false, isX64: false)));
    }

    /// <summary>
    /// Only a rewriter that could not run is replaced by the IL one. One that ran and reported a failure (its own exit code) is not retried,
    /// so that a defect of the ahead-of-time build is not hidden.
    /// </summary>
    [Theory]
    [InlineData(0, true)]
    [InlineData(TransformerInvocation.ReportedFailureExitCode, true)]
    [InlineData(1, false)]
    [InlineData(127, false)]
    [InlineData(-1073741819, false)]
    public void IsFinal_ShouldHoldForSuccessAndForAFailureTheRewriterReported(int exitCode, bool expected)
        => Assert.Equal(expected, TransformerInvocation.IsFinal(exitCode));

    /// <summary>The rewriter is started by passing its framework-dependent DLL to <c>dotnet</c> (no apphost per OS is searched for).</summary>
    [Fact]
    public void DotnetArguments_ShouldPutTheTransformerDllBeforeTheCliArguments()
    {
        var invocation = new TransformerInvocation(Project, "MyGame", Runtime, isPlayer: false);

        Assert.Equal($"\"{invocation.TransformerPath}\" {invocation.Arguments}", invocation.DotnetArguments);
    }

    /// <summary>The Player and the Editor are different builds with the same assembly name. Their working folders are separated so that they do not overwrite each other's handed-over DLLs.</summary>
    [Fact]
    public void WorkingDirectory_ShouldSeparatePlayerFromEditor()
    {
        var invocation = new TransformerInvocation(Project, "Assembly-CSharp", Runtime, isPlayer: true);

        Assert.Equal(Path.Combine(Project, "Library", "RealtimeDebugger", "player", "rtdg", "Assembly-CSharp"), invocation.WorkingDirectory);
        Assert.Contains($"--assembly \"{Path.Combine(invocation.WorkingDirectory, "Assembly-CSharp.dll")}\"", invocation.Arguments);
    }

    [Fact]
    public void Arguments_ShouldMatchTheCli_AndKeyTheProjectByAssemblyName()
    {
        var invocation = new TransformerInvocation(Project, "MyGame", Runtime, isPlayer: false);

        var arguments = invocation.Arguments;

        Assert.Contains($"--assembly \"{invocation.AssemblyPath}\"", arguments);
        Assert.Contains($"--pdb \"{invocation.PdbPath}\"", arguments);
        Assert.Contains($"--runtime \"{Runtime}\"", arguments);
        Assert.Contains($"--references \"{invocation.ReferenceListPath}\"", arguments);
        Assert.Contains($"--project \"{Project}\"", arguments);
        Assert.Contains($"--exclude \"{Path.Combine(Project, "Library")}\"", arguments);
        Assert.Contains($"--exclude \"{Path.Combine(Project, "Temp")}\"", arguments);
        Assert.Contains("--projectname \"MyGame\"", arguments);
        Assert.Contains("--stablekey-suffix \"MyGame\"", arguments);
        Assert.DoesNotContain("--working", arguments);
    }
}
