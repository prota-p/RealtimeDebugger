using RealtimeDebugger.Tests.Harness.Browser;

namespace RealtimeDebugger.Tests.Harness;

/// <summary>
/// The limits of waits in tests. The values are decided only here and never written per test (testing.md「決定性」).
/// </summary>
internal static class TestTimeouts
{
    /// <summary>
    /// The limit for waiting until a condition is met. What is waited for is always a fact that eventually becomes true, so the limit does not affect the duration of passing tests.
    /// Therefore it is one generous value, not extended even for heavily loaded full test runs.
    /// </summary>
    public static readonly TimeSpan Condition = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The overall limit for the form that waits while there is progress (<see cref="TestWait.UntilWhileProgressingAsync"/>). It is insurance that cuts off what keeps progressing without ending, and
    /// does not affect the duration of passing tests. Set to several times the measurement on a slow machine (loading 221 wasm files was 40% done in 35 seconds).
    /// </summary>
    public static readonly TimeSpan ProgressingCondition = TimeSpan.FromMinutes(3);

    public static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// A wait that is met after more than this is reported as a slow wait (does not fail; <see cref="SlowWaits"/>).
    /// Like the order-of-magnitude guard of the benchmarks, the value picks up only an abnormal order of magnitude. In full test runs, the measured median is 0.1 seconds and the maximum 5.2 seconds
    /// (the maximum is the wait for a debuggee to start while parallel execution is ramping up); this is set to twice that.
    /// </summary>
    public static readonly TimeSpan SlowWait = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The interval when continuously sending commands to a debuggee (the pace of input, not a wait). Well below the 10 ticks (about 1 second) after which the heat display disappears, so that
    /// while sending continues, "there is activity" is a fact that always eventually becomes true.
    /// </summary>
    public static readonly TimeSpan CommandInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// The interval when sending commands to a statement with a finite WaitPoint (300 ms) (the pace of input). Longer than the wait, to create a time in which the thread that left the wait
    /// stops to wait for the next input (a time when it is not held). With <see cref="CommandInterval"/>, input piles up and the thread enters the next wait right after leaving one.
    /// </summary>
    public static readonly TimeSpan CommandIntervalAcrossWait = TimeSpan.FromMilliseconds(800);

    /// <summary>The limit until the headless browser opens CDP. Longer than a condition wait, because the first time includes creating the profile.</summary>
    public static readonly TimeSpan BrowserStartup = TimeSpan.FromSeconds(60);

    /// <summary>The limit from asking the browser to close (<c>Browser.close</c> of CDP) until it writes the profile and exits. When it passes, the process is killed.</summary>
    public static readonly TimeSpan BrowserClose = TimeSpan.FromSeconds(10);

    /// <summary>
    /// When creating the seed profile, the time from CDP opening until closing (a pause, not a wait). Closes after Chrome has finished checking, behind its startup,
    /// whether the Windows password is blank, so that it writes the result to <c>Local State</c> (<see cref="BrowserProfile"/>).
    /// </summary>
    public static readonly TimeSpan BrowserSeedSettle = TimeSpan.FromSeconds(3);

    /// <summary>
    /// The limit until the 3 tiers of self-observation are up (the <c>ready:</c> line of <c>dotnet dev.cs self-observe up</c>).
    /// Includes building the stimulus debuggee and starting 2 debuggers. Measured at about 35 seconds with the full set and the instrumented build in place.
    /// </summary>
    public static readonly TimeSpan SelfObservationUp = TimeSpan.FromMinutes(3);

    /// <summary>
    /// The limit for running one dotnet pack, restore, or build inside a test. restore downloads from nuget.org (the first time; every time in CI), so
    /// this is on the order of minutes, allowing for network fluctuation.
    /// </summary>
    public static readonly TimeSpan DotnetCommand = TimeSpan.FromMinutes(3);

    public static readonly TimeSpan DebuggeeBuild = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The limit from starting the Unity Editor in batchmode until it enters Play (and from the end of Play until the Editor closes).
    /// Measured at about 30 seconds for startup and exit. Rebuilding `Library/` (the first time, and after changing the Unity version) takes several minutes, so this is on that order.
    /// </summary>
    public static readonly TimeSpan UnityEditor = TimeSpan.FromMinutes(10);

    /// <summary>The limit for building the Unity Player. Measured at about 6 minutes for the first IL2CPP build and about 1.5 minutes from the second on.</summary>
    public static readonly TimeSpan UnityPlayerBuild = TimeSpan.FromMinutes(20);
}
