namespace RealtimeDebugger.Tests.Architecture.Governance.Core;

/// <summary>Guard that prevents a vacuous pass (green with 0 items checked).</summary>
public static class ScanGuard
{
    /// <summary>Throws an exception when there are 0 items to check. Prevents the accident where a rule keeps passing while its scan finds nothing, for example after a change of the folder convention.</summary>
    public static void EnsureNotEmpty(int examinedCount, string subject)
    {
        if (examinedCount == 0)
        {
            throw new InvalidOperationException(
                $"{subject}: 0 found. The scan for what to check matched nothing (check the folder conventions and the scan conditions)");
        }
    }
}
