#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace RealtimeDebugger.UnityCodeGen
{
    /// <summary>Searches for the <c>dotnet</c> installed by the user, to start the rewriter with <c>dotnet &lt;dll&gt;</c>.</summary>
    /// <remarks>
    /// The ILPP runner's own <c>dotnet</c> is an old version bundled with Unity and cannot run the <c>net10.0</c> rewriter.
    /// On Mac, neither the shell's PATH nor its environment variables reach a Unity started from the Hub, so the default install locations are searched,
    /// and the fallback is a file in <c>UserSettings/</c> of the project (per person, not managed by git).
    /// </remarks>
    internal static class DotnetLocator
    {
        /// <summary>Fallback: a file with the full path of <c>dotnet</c> on one line (relative to the project root).</summary>
        public static readonly string PathFileRelativePath = Path.Combine("UserSettings", "RealtimeDebugger", "dotnet-path.txt");

        /// <summary>
        /// Search order: (1) <see cref="PathFileRelativePath"/> → (2) <c>DOTNET_ROOT</c> → (3) PATH → (4) default install locations.
        /// If (1) is written, its value is returned as is (a missing explicit location is not silently hidden by another dotnet). null if not found.
        /// </summary>
        /// <param name="readPathFile">Reads a file by path relative to the project root. null if there is none.</param>
        public static string? Locate(Func<string, string?> readPathFile, Func<string, string?> getEnvironmentVariable, Func<string, bool> fileExists, bool isWindows)
        {
            var specified = readPathFile(PathFileRelativePath)?.Trim();
            if (!string.IsNullOrEmpty(specified))
            {
                return specified;
            }

            return SearchDirectories(getEnvironmentVariable, isWindows)
                .Select(directory => Join(directory, isWindows ? "dotnet.exe" : "dotnet", isWindows))
                .FirstOrDefault(fileExists);
        }

        private static IEnumerable<string> SearchDirectories(Func<string, string?> getEnvironmentVariable, bool isWindows)
        {
            var dotnetRoot = getEnvironmentVariable("DOTNET_ROOT");
            if (!string.IsNullOrEmpty(dotnetRoot))
            {
                yield return dotnetRoot!;
            }

            foreach (var directory in (getEnvironmentVariable("PATH") ?? "").Split(isWindows ? ';' : ':'))
            {
                if (directory.Length > 0)
                {
                    yield return directory;
                }
            }

            if (isWindows)
            {
                foreach (var (variable, relative) in new[] { ("ProgramFiles", "dotnet"), ("LOCALAPPDATA", @"Microsoft\dotnet") })
                {
                    var root = getEnvironmentVariable(variable);
                    if (!string.IsNullOrEmpty(root))
                    {
                        yield return Join(root!, relative, isWindows);
                    }
                }
            }
            else
            {
                // Defaults of the official Mac installer, Linux distribution packages, and dotnet-install.sh
                yield return "/usr/local/share/dotnet";
                yield return "/usr/share/dotnet";
                yield return "/usr/lib/dotnet";
                var home = getEnvironmentVariable("HOME");
                if (!string.IsNullOrEmpty(home))
                {
                    yield return Join(home!, ".dotnet", isWindows);
                }
            }
        }

        // Joins with the separator of the target OS (Path.Combine uses the separator of the running OS, and tests of the resolution order could not be written per OS)
        private static string Join(string directory, string name, bool isWindows) =>
            directory.TrimEnd('/', '\\') + (isWindows ? '\\' : '/') + name;
    }
}
