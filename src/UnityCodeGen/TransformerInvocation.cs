#nullable enable
using System.IO;

namespace RealtimeDebugger.UnityCodeGen
{
    /// <summary>Invocation of the rewriter (the CLI of Transformation) to instrument one assembly.</summary>
    /// <remarks>
    /// The rewriter runs the engine in its own process (because in the ILPP runner the versions of Cecil / Logging conflict with those on the Unity side).
    /// The handover uses the same files as the MSBuild path: the DLL and PDB placed in the working directory are rewritten in place (the Map and the source of that time are embedded in the DLL).
    /// </remarks>
    internal sealed class TransformerInvocation
    {
        public const string TransformerDirectoryName = "Transformer~";
        public const string TransformerFileName = "RealtimeDebugger.Transformation.dll";

        /// <param name="isPlayer">Whether it is a Player compilation. Editor and Player are different builds with the same assembly name, so their working folders are separated.</param>
        public TransformerInvocation(string projectDirectory, string assemblyName, string runtimePath, bool isPlayer)
        {
            ProjectDirectory = projectDirectory;
            AssemblyName = assemblyName;
            RuntimePath = runtimePath;
            var root = Path.Combine(projectDirectory, "Library", "RealtimeDebugger");
            WorkingDirectory = isPlayer
                ? Path.Combine(root, "player", "rtdg", assemblyName)
                : Path.Combine(root, "rtdg", assemblyName);
        }

        public string ProjectDirectory { get; }

        public string AssemblyName { get; }

        public string RuntimePath { get; }

        /// <summary>Folder for handing over the DLL, PDB and reference list. Placed in <c>Library/</c>, which does not disappear when the Editor is closed (because the compile results are also reused at the next startup).</summary>
        public string WorkingDirectory { get; }

        public string AssemblyPath => Path.Combine(WorkingDirectory, AssemblyName + ".dll");

        public string PdbPath => Path.Combine(WorkingDirectory, AssemblyName + ".pdb");

        public string ReferenceListPath => Path.Combine(WorkingDirectory, "referencelist.txt");

        /// <summary>The rewriter is placed in <c>Transformer~</c> next to the runtime DLL (Unity does not import folders ending with <c>~</c>).</summary>
        public string TransformerPath => Path.Combine(Path.GetDirectoryName(RuntimePath) ?? "", TransformerDirectoryName, TransformerFileName);

        /// <summary>The same value as in Program of Transformation.</summary>
        public const int ReportedFailureExitCode = 70;

        /// <summary>null where the rewriter is not built ahead of time.</summary>
        public static string? NativeRuntimeIdentifier(bool isWindows, bool isLinux, bool isX64) =>
            !isX64 ? null : isWindows ? "win-x64" : isLinux ? "linux-x64" : null;

        /// <summary>The rewriter compiled ahead of time is tried first because it skips the JIT.</summary>
        public string? NativeTransformerPath(string? runtimeIdentifier) =>
            runtimeIdentifier == null
                ? null
                : Path.Combine(
                    Path.GetDirectoryName(TransformerPath) ?? "",
                    runtimeIdentifier,
                    Path.GetFileNameWithoutExtension(TransformerFileName) + (runtimeIdentifier.StartsWith("win-") ? ".exe" : ""));

        /// <summary>False when the ahead-of-time rewriter could not run here. A failure it reported itself is not retried with the IL one: that would hide a defect of one build.</summary>
        public static bool IsFinal(int exitCode) => exitCode == 0 || exitCode == ReportedFailureExitCode;

        /// <summary>The source of Unity itself and packages (<c>Library/PackageCache</c>) and temporary files are not instrumented.</summary>
        public string Arguments =>
            $"--assembly {Quote(AssemblyPath)} --pdb {Quote(PdbPath)} --runtime {Quote(RuntimePath)} --references {Quote(ReferenceListPath)} "
            + $"--project {Quote(ProjectDirectory)} --exclude {Quote(Path.Combine(ProjectDirectory, "Library"))} --exclude {Quote(Path.Combine(ProjectDirectory, "Temp"))} "
            + $"--projectname {Quote(AssemblyName)} --stablekey-suffix {Quote(AssemblyName)}";

        /// <summary>Arguments passed to <c>dotnet</c> (the DLL of the rewriter and <see cref="Arguments"/>). It is framework-dependent, so it is started in this form regardless of the OS.</summary>
        public string DotnetArguments => Quote(TransformerPath) + " " + Arguments;

        internal static string Quote(string value) => "\"" + value + "\"";
    }
}
