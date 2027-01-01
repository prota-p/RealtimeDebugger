using Bunit;
using RealtimeDebugger.UI.Components.TraceLog;

namespace RealtimeDebugger.Tests.Unit.UI.TraceLog;

/// <summary>Changes the order of the Trace Log to time order with the choice in the bar of the pane.</summary>
internal static class TraceLogOrderTestExtensions
{
    public static void SelectTimeOrder(this IRenderedComponent<TraceLogPane> cut) => cut.Find("[data-order-toggle=time]").Click();
}
