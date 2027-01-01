using System;
using System.Diagnostics;

namespace RealtimeDebugger.Governance;

/// <summary>Type of an External Shape. The meaning of its fields and values is written in the XML doc of the type (checked by RTD1901 to 1904). Not left in the artifacts.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Enum, Inherited = false)]
[Conditional("RTD_GOVERNANCE_METADATA")]
internal sealed class ExternalShapeAttribute : Attribute
{
}
