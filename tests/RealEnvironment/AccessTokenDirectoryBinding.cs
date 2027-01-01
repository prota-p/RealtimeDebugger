using System.Runtime.CompilerServices;
using RealtimeDebugger.Tests.Harness.Debugger;

namespace RealtimeDebugger.Tests.RealEnvironment;

/// <summary>
/// Swaps the folder of the Access Token file the debugger writes for a temporary folder at startup (does not write to the person's LocalApplicationData).
/// It is an environment variable, so the development entry point and the debuggers that the self-observation test starts also use the same folder.
/// </summary>
internal static class AccessTokenDirectoryBinding
{
    [ModuleInitializer]
    internal static void Bind() => AccessTokenFile.UseTemporaryDirectory();
}
