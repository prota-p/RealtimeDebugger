namespace RealtimeDebugger.Tests.RealEnvironment.Unity;

/// <summary>
/// The collection that runs the Unity real environment tests one at a time. The Editor and Player builds compete for the CPU, and they also share the debugger port (<c>TestPorts.UnityRealEnvironment</c>).
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class UnityCollection
{
    public const string Name = "Unity";
}
