using System.Diagnostics;
using System.Runtime.CompilerServices;
using Bunit;
using Microsoft.AspNetCore.Components;
using RealtimeDebugger.Tests.Harness;

namespace RealtimeDebugger.Tests.Integration.Support;

/// <summary>
/// The entry for waiting on bUnit rendering (for integration tests). The limit is <see cref="TestTimeouts.Condition"/>, and the caller cannot pass one.
/// </summary>
/// <remarks>
/// bUnit re-evaluates the assertion on every render, and on reaching the limit gives the failure of the last assertion (= the last state seen).
/// Harness does not depend on bUnit, so only this entry is placed on the integration test side.
/// </remarks>
internal static class RenderWaits
{
    public static void WaitUntil<TComponent>(
        this IRenderedComponent<TComponent> cut,
        Action assertion,
        [CallerFilePath] string callerFilePath = "",
        [CallerLineNumber] int callerLineNumber = 0)
        where TComponent : IComponent
    {
        var startedAt = Stopwatch.GetTimestamp();
        // This is the entry itself for waiting on rendering in integration tests (RTD1608 forbids calls outside this).
#pragma warning disable RTD1608
        cut.WaitForAssertion(assertion, TestTimeouts.Condition);
#pragma warning restore RTD1608
        SlowWaits.Report($"{typeof(TComponent).Name} render", Stopwatch.GetElapsedTime(startedAt), callerFilePath, callerLineNumber);
    }
}
