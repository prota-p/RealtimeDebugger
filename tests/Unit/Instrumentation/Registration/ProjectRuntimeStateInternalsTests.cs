using RealtimeDebugger.Tests.Fixtures.Instrumentation;
using RealtimeDebugger.Tests.Unit.Instrumentation.Support;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Registration;

/// <summary>
/// Pins down that the private field referred to by the test-only reflection accessor (ProjectRuntimeStateInternals) exists.
/// If the field is renamed on the product side, this test detects it first, instead of a runtime failure in the race tests.
/// </summary>
public sealed class ProjectRuntimeStateInternalsTests
{
    [Fact]
    public void GetSnapshotCache_ShouldResolvePrivateField()
    {
        var projectState = ProjectRuntimeStateFactory.Create(statementCount: 8, statementId: 3, ("value", typeof(string)));

        Assert.NotNull(ProjectRuntimeStateInternals.GetSnapshotCache(projectState));
    }
}
