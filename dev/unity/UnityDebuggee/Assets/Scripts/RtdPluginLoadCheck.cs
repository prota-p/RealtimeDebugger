using System;
using UnityEngine;

/// <summary>
/// Script for verifying that dependency DLLs load (V1 / V2).
///
/// Checks that the dependency DLLs brought in by the instrumentation package (Runtime/ of com.prota-p.realtimedebugger)
/// can be loaded and run without conflicting with the assemblies bundled with Unity.
///
/// Important: "no error even with the DLLs in place" is not verification. A type conflict
/// becomes a compile error **only when a script references the type**, so
/// the candidate types for conflict must actually be touched.
///
/// Conflict candidates (where Unity 6000.5.5f1 supplies them from):
///   Editor/Data/BCLExtensions/runtime/netstandard2.1/
///     System.Text.Json / System.Text.Encodings.Web / System.Runtime.CompilerServices.Unsafe /
///     System.Diagnostics.DiagnosticSource / Microsoft.Extensions.Logging.Abstractions /
///     Microsoft.Extensions.DependencyInjection.Abstractions / Microsoft.Bcl.AsyncInterfaces
///   Editor/Data/Managed/UnityEngine/
///     Google.Protobuf
/// </summary>
internal static class RtdPluginLoadCheck
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Run()
    {
        Debug.Log("[RTD] plugin load check: start");

        var ok = 0;
        var ng = 0;

        // --- Dependencies that may conflict with Unity ---
        Check("System.Text.Json", () => System.Text.Json.JsonSerializer.Serialize(new { a = 1 }), ref ok, ref ng);
        Check("Google.Protobuf", () => Google.Protobuf.ByteString.CopyFromUtf8("rtd").Length.ToString(), ref ok, ref ng);

        // --- Dependencies that do not conflict but that Instrumentation needs ---
        Check("System.Threading.Channels",
            () => System.Threading.Channels.Channel.CreateUnbounded<int>().GetType().Name, ref ok, ref ng);

        // --- The main target: our assemblies ---
        Check("RealtimeDebugger.Protocol",
            () => typeof(RealtimeDebugger.Protocol.Transport.ProtobufEnvelopeCodec).FullName, ref ok, ref ng);
        Check("RealtimeDebugger.Protocol (codec generation)",
            () => new RealtimeDebugger.Protocol.Transport.ProtobufEnvelopeCodec().GetType().Name, ref ok, ref ng);
        Check("RealtimeDebugger.Instrumentation",
            () => typeof(RealtimeDebugger.Instrumentation.Public.InstrumentationFacade).FullName, ref ok, ref ng);

        if (ng == 0)
        {
            Debug.Log($"[RTD] plugin load check: ALL OK ({ok})");
        }
        else
        {
            Debug.LogError($"[RTD] plugin load check: FAILED ({ok} succeeded / {ng} failed)");
        }
    }

    /// <summary>
    /// V3: checks that a WebSocket connection from Unity (Mono) to the debugger goes through without trouble.
    /// The debugger (`RealtimeDebugger --no-ui` is enough) must be started on port 5700 beforehand.
    /// </summary>
    /// <remarks>
    /// Instrumentation uses ClientWebSocket internally, but its implementation type is internal, so
    /// here System.Net.WebSockets.ClientWebSocket, the same foundation, is called directly to judge whether it works.
    /// There are cases where Mono's ClientWebSocket does not work on some platforms, so
    /// this one point is settled first, independently of whether the instrumentation works.
    /// <para>
    /// Disabled by default, because where the instrumented DLL makes the real connection, this probe
    /// creates a bare connection (one that does not send a registration message) and produces confusing logs.
    /// To verify again, add RTD_WEBSOCKET_CHECK to
    /// Scripting Define Symbols in Player Settings.
    /// </para></remarks>
#if RTD_WEBSOCKET_CHECK
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
#endif
    private static async void RunWebSocketCheck()
    {
        const string url = "ws://localhost:5700/ws";
        Debug.Log($"[RTD] websocket check: connecting to {url}");

        try
        {
            using (var ws = new System.Net.WebSockets.ClientWebSocket())
            using (var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(5)))
            {
                await ws.ConnectAsync(new Uri(url), cts.Token);
                Debug.Log($"[RTD]   OK   ClientWebSocket connected. State={ws.State}");

                await ws.CloseAsync(
                    System.Net.WebSockets.WebSocketCloseStatus.NormalClosure,
                    "rtd check",
                    System.Threading.CancellationToken.None);
                Debug.Log($"[RTD] websocket check: OK (closed. State={ws.State})");
            }
        }
        catch (Exception ex)
        {
            Debug.LogError($"[RTD] websocket check: FAILED -> {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void Check(string label, Func<string> probe, ref int ok, ref int ng)
    {
        try
        {
            var result = probe();
            Debug.Log($"[RTD]   OK   {label} -> {result}");
            ok++;
        }
        catch (Exception ex)
        {
            Debug.LogError($"[RTD]   NG   {label} -> {ex.GetType().Name}: {ex.Message}");
            ng++;
        }
    }
}
