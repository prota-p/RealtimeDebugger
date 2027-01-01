using RealtimeDebugger.Observation.Application.Recording;
using RealtimeDebugger.Observation.Application.Registration;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Infrastructure;
using RealtimeDebugger.Observation.Infrastructure.Recording;
using RealtimeDebugger.Observation.Infrastructure.Session;

namespace RealtimeDebugger.Tests.Architecture.Observation;

public sealed class SessionFileIoArchitectureTests
{
    [Fact]
    public void PhysicalAdapters_ShouldImplementApplicationPorts()
    {
        Assert.True(
            typeof(ISessionFileWriter).IsAssignableFrom(typeof(AtomicSessionFileWriter)),
            "Physical file writing must implement the session writer port of Application");
        Assert.True(
            typeof(IRecordingStore).IsAssignableFrom(typeof(FileSystemRecordingStore)),
            "Physical IO of a Recording must implement the recording store port of Application");
        Assert.True(
            typeof(IBuildSnapshotFileStore).IsAssignableFrom(typeof(PhysicalBuildSnapshotFileStore)),
            "Physical IO of a build snapshot must implement the file store port of Application");
    }
}
