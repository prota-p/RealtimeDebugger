#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace RealtimeDebugger.UnityCodeGen
{
    /// <summary>Selects, among the assemblies compiled by Unity, those to instrument (user code on the game side).</summary>
    /// <remarks>
    /// In Unity, DLLs in <c>Plugins/</c> are automatically referenced by all assemblies, so unlike MSBuild, "references the runtime = wants instrumentation" cannot be read from it.
    /// Editor tools, Unity itself and packages are excluded by name and asmdef.
    /// Player compilation is instrumented only when opted in by a define, so that an instrumented Player does not get into a release and go connect to the debugger.
    /// </remarks>
    internal static class AssemblySelection
    {
        public const string RuntimeAssemblyName = "RealtimeDebugger.Instrumentation";

        /// <summary>Opt-in to instrument a Player build (Scripting Define Symbols of Player Settings, or <c>BuildPlayerOptions.extraScriptingDefines</c>).</summary>
        public const string PlayerOptInDefine = "RTD_INSTRUMENT_PLAYER";

        private const string EditorDefine = "UNITY_EDITOR";

        /// <param name="defines">Scripting defines of the compilation (<c>ICompiledAssembly.Defines</c>).</param>
        /// <param name="findAsmdefInAssets">Looks up the asmdef under <c>Assets/</c> from the assembly name. null if there is none.</param>
        public static bool ShouldInstrument(string assemblyName, IEnumerable<string> referencePaths, IReadOnlyCollection<string> defines, Func<string, AsmdefFile?> findAsmdefInAssets)
        {
            if (FindRuntime(referencePaths) == null)
            {
                return false;
            }

            if (IsPlayerCompilation(defines) && !defines.Contains(PlayerOptInDefine))
            {
                return false;
            }

            switch (assemblyName)
            {
                // Containers of scripts without an asmdef. Only the content of Editor folders is assigned to the -Editor side
                case "Assembly-CSharp":
                case "Assembly-CSharp-firstpass":
                    return true;
                case "Assembly-CSharp-Editor":
                case "Assembly-CSharp-Editor-firstpass":
                    return false;
            }

            // No asmdef in Assets/ = Unity itself or a package
            var asmdef = findAsmdefInAssets(assemblyName);
            return asmdef != null && !asmdef.IsEditorOnly;
        }

        /// <summary>In Editor compilation all assemblies have <c>UNITY_EDITOR</c>, and in Player compilation they do not.</summary>
        public static bool IsPlayerCompilation(IReadOnlyCollection<string> defines) => !defines.Contains(EditorDefine);

        public static string? FindRuntime(IEnumerable<string> referencePaths) =>
            referencePaths.FirstOrDefault(path => Path.GetFileNameWithoutExtension(path) == RuntimeAssemblyName);

        /// <summary>Searches under <paramref name="assetsDirectory"/> for the asmdef whose <c>name</c> matches.</summary>
        public static AsmdefFile? FindAsmdef(string assetsDirectory, string assemblyName)
        {
            if (!Directory.Exists(assetsDirectory))
            {
                return null;
            }

            foreach (var path in Directory.EnumerateFiles(assetsDirectory, "*.asmdef", SearchOption.AllDirectories))
            {
                var asmdef = AsmdefFile.Parse(File.ReadAllText(path));
                if (asmdef != null && asmdef.Name == assemblyName)
                {
                    return asmdef;
                }
            }

            return null;
        }
    }
}
