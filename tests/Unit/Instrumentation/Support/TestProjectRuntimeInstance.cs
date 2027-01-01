using RealtimeDebugger.Instrumentation.Public.Instrumentation;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Support;

/// <summary>A <see cref="ProjectRuntimeInstanceBase"/> without additional behavior, used in place of the derived type that transformed code generates.</summary>
/// <remarks>Tests use only the binding of the runtime state and the observation API that the base has. It does not answer static type numbers (the Map is given no static types).</remarks>
internal sealed class TestProjectRuntimeInstance : ProjectRuntimeInstanceBase
{
    protected override Type? ResolveStaticType(int staticTypeId) => null;
}
