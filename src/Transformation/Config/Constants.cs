namespace RealtimeDebugger.Transformation.Config;

internal static class Constants
{
    public const string InstrumentationPublicNamespace = "RealtimeDebugger.Instrumentation.Public";
    public const string InstrumentationPublicInstrumentationNamespace = "RealtimeDebugger.Instrumentation.Public.Instrumentation";
    public const string ProjectRuntimeInstanceClassName = "GeneratedProjectRuntimeInstance";
    public const string ProjectRuntimeInstanceFieldName = "Instance";
    public const string InstrumentationFacadeClassName = "InstrumentationFacade";
    public const string ProjectRuntimeInstanceBaseClassName = "ProjectRuntimeInstanceBase";
    public const string ResolveStaticTypeMethodName = "ResolveStaticType";
    public const string StatementObservationDecisionClassName = "StatementObservationDecision";

    /// <summary>Field added to a state machine type for the number of its own Execution Node (shaped like a compiler-generated name so that it does not collide with user names).</summary>
    public const string StateMachineExecutionNodeFieldName = "<>rtd__executionNode";
}
