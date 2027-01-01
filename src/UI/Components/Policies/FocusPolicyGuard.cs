using Microsoft.Extensions.Logging;
using RealtimeDebugger.UI.State.Focus;

namespace RealtimeDebugger.UI.Components.Policies;

/// <summary>
/// Catches failures of one evaluation of an invisible pane. A failure is logged, and the Focus is told "this policy is not in effect" (the status bar lamp).
/// Invisible panes are outside the catching of panes (the notice bar), and passing to <c>DispatchExceptionAsync</c> has no receiver and would bring down the whole connection, so it is stopped here.
/// </summary>
internal static class FocusPolicyGuard
{
    /// <summary>Runs <paramref name="evaluate"/> and reports the result to <paramref name="focus"/>. Call from the renderer.</summary>
    public static void Run(FocusState focus, FocusPolicyKind policy, ILogger log, Action evaluate)
    {
        var failuresBefore = focus.PolicyFailures(policy);
        try
        {
            evaluate();
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Focus policy failed: {Policy}", policy);
            focus.ReportPolicyFailed(policy);
            return;
        }

        // If an inner evaluation re-entered during this one has failed, the outer success must not clear it.
        if (focus.PolicyFailures(policy) == failuresBefore)
        {
            focus.ReportPolicySucceeded(policy);
        }
    }
}
