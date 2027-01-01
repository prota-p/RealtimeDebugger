using System;
using System.Diagnostics;

namespace RealtimeDebugger.Governance;

/// <summary>Entry point that writes directly to the mark itself (sink). A human reads the content. A catch that calls this passes RTD1801. Not left in the artifacts.</summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor, Inherited = false)]
[Conditional("RTD_GOVERNANCE_METADATA")]
internal sealed class MarkSinkAttribute : Attribute
{
}
