namespace RealtimeDebugger.Tests.Harness;

internal static class TestConstants
{
    public const string WorkloadAppProjectPath = "tests/Debuggees/WorkloadApp/WorkloadApp.csproj";
    public const string MessagePumpAppProjectPath = "tests/Debuggees/MessagePumpApp/MessagePumpApp.csproj";
    public const string MessagePumpAppProjectName = "MessagePumpApp";
    public const string NetFrameworkAppProjectPath = "tests/Debuggees/NetFrameworkApp/NetFrameworkApp.csproj";
    public const string NetFrameworkAppProjectName = "NetFrameworkApp";
    public const string RuntimeAsyncAppProjectPath = "tests/Debuggees/RuntimeAsyncApp/RuntimeAsyncApp.csproj";
    public const string RuntimeAsyncAppProjectName = "RuntimeAsyncApp";
    public const string StateMachineAsyncLibraryProjectName = "StateMachineAsyncLibrary";

    public static class DebugeeOutput
    {
        public const string ProcessRegistrationSent = "Enqueued ProcessRegistration";
        public const string ProjectRegistrationSent = "Enqueued ProjectRegistration";
        public const string BlockStarted = "BlockStarted";
        public const string BlockCompleted = "BlockCompleted";
        public const string WaitingStarted = "WaitingStarted";

        /// <summary>The pump was unblocked by the limit on the length of the block, without the signal coming.</summary>
        public const string BlockReleaseTimedOut = "BlockReleaseTimedOut";
    }

    public static class DebugeeCommands
    {
        public const string Exit = "exit";
        public const string Trace = "trace";
        public const string Delayed = "delayed";

        /// <summary>Starts the call of RuntimeAsyncApp that keeps waiting (outputs <see cref="DebugeeOutput.WaitingStarted"/>).</summary>
        public const string Waiting = "waiting";

        /// <summary>Advances the call of RuntimeAsyncApp that keeps waiting by 1 iteration.</summary>
        public const string Tick = "tick";

        /// <summary>Blocks the pump (main thread) of MessagePumpApp until <see cref="Release"/> arrives.</summary>
        public const string BlockUntilReleased = "block-until-released";

        /// <summary>The signal that unblocks the pump blocked by <see cref="BlockUntilReleased"/>.</summary>
        public const string Release = "release";
    }
}
