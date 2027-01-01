#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Unity.CompilationPipeline.Common.Diagnostics;
using Unity.CompilationPipeline.Common.ILPostProcessing;

namespace RealtimeDebugger.UnityCodeGen
{
    /// <summary>Instruments the game-side assemblies compiled by Unity with the rewriter (the CLI of Transformation).</summary>
    /// <remarks>The current directory of the ILPP runner is the root of the Unity project, and <see cref="ICompiledAssembly.References"/> also come as paths relative to it.</remarks>
    internal sealed class RtdILPostProcessor : ILPostProcessor
    {
        public override ILPostProcessor GetInstance() => this;

        public override bool WillProcess(ICompiledAssembly compiledAssembly)
        {
            if (compiledAssembly.InMemoryAssembly.PeData == null || compiledAssembly.InMemoryAssembly.PdbData == null)
            {
                return false;
            }

            var assetsDirectory = Path.Combine(Directory.GetCurrentDirectory(), "Assets");
            return AssemblySelection.ShouldInstrument(
                compiledAssembly.Name,
                compiledAssembly.References,
                compiledAssembly.Defines,
                name => AssemblySelection.FindAsmdef(assetsDirectory, name));
        }

        public override ILPostProcessResult Process(ICompiledAssembly compiledAssembly)
        {
            var diagnostics = new List<DiagnosticMessage>();
            var runtimePath = Path.GetFullPath(AssemblySelection.FindRuntime(compiledAssembly.References)!);
            var invocation = new TransformerInvocation(
                Directory.GetCurrentDirectory(), compiledAssembly.Name, runtimePath, AssemblySelection.IsPlayerCompilation(compiledAssembly.Defines));
            if (!File.Exists(invocation.TransformerPath))
            {
                diagnostics.Add(Error($"RealtimeDebugger: the transformer was not found at {invocation.TransformerPath}. Reinstall the RealtimeDebugger package (com.prota-p.realtimedebugger)."));
                return new ILPostProcessResult(null, diagnostics);
            }

            Directory.CreateDirectory(invocation.WorkingDirectory);
            var compiled = compiledAssembly.InMemoryAssembly.PeData;
            File.WriteAllBytes(invocation.AssemblyPath, compiled);
            File.WriteAllBytes(invocation.PdbPath, compiledAssembly.InMemoryAssembly.PdbData);
            File.WriteAllLines(invocation.ReferenceListPath, compiledAssembly.References.Select(Path.GetFullPath));

            var run = RunNative(invocation, diagnostics) ?? RunWithDotnet(invocation, diagnostics);
            if (run == null)
            {
                return new ILPostProcessResult(null, diagnostics);
            }

            var (exitCode, output) = run.Value;
            if (exitCode != 0)
            {
                diagnostics.Add(Error($"RealtimeDebugger: instrumentation failed for {compiledAssembly.Name} (exit code {exitCode}).\n{output}"));
                return new ILPostProcessResult(null, diagnostics);
            }

            // Warnings of the rewriter (canonical MSBuild format "origin : warning CODE : text") go to the Unity console
            foreach (var line in output.Split('\n').Where(line => line.Contains(": warning RTDG")))
            {
                diagnostics.Add(new DiagnosticMessage { DiagnosticType = DiagnosticType.Warning, File = "", MessageData = line.Trim() });
            }

            // When there are no statements (NoStatements), the DLL remains as it is
            var instrumented = File.ReadAllBytes(invocation.AssemblyPath);
            if (instrumented.SequenceEqual(compiled))
            {
                return new ILPostProcessResult(null, diagnostics);
            }

            return new ILPostProcessResult(new InMemoryAssembly(instrumented, File.ReadAllBytes(invocation.PdbPath)), diagnostics);
        }

        /// <summary>null when the package has no rewriter compiled ahead of time for this OS and CPU, or when it could not run here.</summary>
        private static (int ExitCode, string Output)? RunNative(TransformerInvocation invocation, List<DiagnosticMessage> diagnostics)
        {
            var runtimeIdentifier = TransformerInvocation.NativeRuntimeIdentifier(
                RuntimeInformation.IsOSPlatform(OSPlatform.Windows),
                RuntimeInformation.IsOSPlatform(OSPlatform.Linux),
                RuntimeInformation.OSArchitecture == Architecture.X64);
            var native = invocation.NativeTransformerPath(runtimeIdentifier);
            if (native == null || !File.Exists(native))
            {
                return null;
            }

            string reason;
            try
            {
                if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    // The tarball records no execute bit
                    Run("chmod", "+x " + TransformerInvocation.Quote(native));
                }

                var run = Run(native, invocation.Arguments);
                if (TransformerInvocation.IsFinal(run.ExitCode))
                {
                    return run;
                }

                reason = $"exit code {run.ExitCode}";
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
            {
                reason = ex.Message;
            }

            diagnostics.Add(new DiagnosticMessage
            {
                DiagnosticType = DiagnosticType.Warning,
                File = "",
                MessageData = $"RealtimeDebugger: the ahead-of-time transformer could not run here ({reason}: {native}). Using the one that dotnet runs; compiling takes about a second longer per assembly.",
            });
            return null;
        }

        /// <summary>null (with an error added) when no dotnet is found.</summary>
        private static (int ExitCode, string Output)? RunWithDotnet(TransformerInvocation invocation, List<DiagnosticMessage> diagnostics)
        {
            var dotnet = DotnetLocator.Locate(
                relative => File.Exists(relative) ? File.ReadAllText(relative) : null,
                Environment.GetEnvironmentVariable,
                File.Exists,
                RuntimeInformation.IsOSPlatform(OSPlatform.Windows));
            if (dotnet == null || !File.Exists(dotnet))
            {
                var tried = dotnet == null ? "" : $" ({DotnetLocator.PathFileRelativePath} points to {dotnet}, which does not exist)";
                diagnostics.Add(Error(
                    $"RealtimeDebugger: the dotnet that runs the transformer was not found{tried}. Install the .NET 10 SDK or runtime, "
                    + $"or write the full path of the dotnet executable on one line in {DotnetLocator.PathFileRelativePath} under the project."));
                return null;
            }

            return Run(dotnet, invocation.DotnetArguments);
        }

        private static (int ExitCode, string Output) Run(string executable, string arguments)
        {
            var startInfo = new ProcessStartInfo(executable, arguments)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            var error = new StringBuilder();
            using var process = new Process { StartInfo = startInfo };
            process.ErrorDataReceived += (_, e) => error.AppendLine(e.Data);
            process.Start();
            process.BeginErrorReadLine();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return (process.ExitCode, output + error);
        }

        private static DiagnosticMessage Error(string message) =>
            new DiagnosticMessage { DiagnosticType = DiagnosticType.Error, File = "", MessageData = message };
    }
}
