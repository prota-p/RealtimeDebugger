namespace RealtimeDebugger.Tests.Unit.Support;

/// <remarks>
/// Waits in unit tests are signals (<c>TaskCompletionSource</c>, <c>ManualResetEventSlim</c>, <c>Join</c> of a thread) and
/// render waits of bUnit (such as <c>WaitForAssertion</c>), and they proceed as soon as the condition holds. This value is a hang guard to
/// "fail when it hangs", and does not affect the duration unless it hangs. Waits in integration tests and real-environment tests use <c>TestTimeouts</c> of the Harness.
/// </remarks>
internal static class UnitTimeouts
{
    /// <summary>The limit of signal waits and bUnit render waits.</summary>
    public static readonly TimeSpan Hang = TimeSpan.FromSeconds(10);
}
