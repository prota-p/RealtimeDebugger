using System;
using System.Diagnostics;

namespace RealtimeDebugger.Governance;

/// <summary>Entry point that leaves a mark (calls the sink or another entry point. RTD1802 checks the content). A catch that calls this passes RTD1801. Not left in the artifacts.</summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor, Inherited = false)]
[Conditional("RTD_GOVERNANCE_METADATA")]
internal sealed class LeavesMarkAttribute : Attribute
{
}
