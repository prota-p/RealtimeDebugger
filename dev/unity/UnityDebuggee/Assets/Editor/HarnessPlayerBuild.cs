using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace UnityDebuggeeEditor
{
    /// <summary>
    /// Builds the Player for the real-environment tests (Windows Standalone, 64 bit, Development). Called from <c>-executeMethod</c> in batchmode.
    /// </summary>
    /// <remarks>
    /// Arguments: <c>-rtdOut &lt;exe path&gt;</c>, <c>-rtdBackend mono|il2cpp</c>, <c>-rtdInstrument true|false</c> (default true).
    /// Instrumentation is opted in by adding <c>RTD_INSTRUMENT_PLAYER</c> to <c>extraScriptingDefines</c> (Player Settings are not rewritten).
    /// The backend can be passed only through <c>PlayerSettings</c>, so it is restored after the build.
    /// </remarks>
    public static class HarnessPlayerBuild
    {
        private const string PlayerOptInDefine = "RTD_INSTRUMENT_PLAYER";

        public static void Build()
        {
            var args = Environment.GetCommandLineArgs();
            var output = Argument(args, "-rtdOut") ?? throw new ArgumentException("-rtdOut <exe path> is required.");
            var backend = Argument(args, "-rtdBackend") switch
            {
                "mono" => ScriptingImplementation.Mono2x,
                "il2cpp" => ScriptingImplementation.IL2CPP,
                var other => throw new ArgumentException($"-rtdBackend must be mono or il2cpp (was '{other}')."),
            };
            var instrument = Argument(args, "-rtdInstrument") != "false";

            var previousBackend = PlayerSettings.GetScriptingBackend(NamedBuildTarget.Standalone);
            BuildReport report;
            try
            {
                PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, backend);
                report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = EditorBuildSettings.scenes.Where(scene => scene.enabled).Select(scene => scene.path).ToArray(),
                    locationPathName = output,
                    target = BuildTarget.StandaloneWindows64,
                    options = BuildOptions.Development,
                    extraScriptingDefines = instrument ? new[] { PlayerOptInDefine } : Array.Empty<string>(),
                });
            }
            finally
            {
                PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, previousBackend);
                AssetDatabase.SaveAssets();
            }

            Debug.Log($"[RTD-HARNESS] build result={report.summary.result} backend={backend} instrument={instrument} out={output} time={report.summary.totalTime}");
            EditorApplication.Exit(report.summary.result == BuildResult.Succeeded ? 0 : 1);
        }

        private static string Argument(string[] args, string name)
        {
            var index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }
    }
}
