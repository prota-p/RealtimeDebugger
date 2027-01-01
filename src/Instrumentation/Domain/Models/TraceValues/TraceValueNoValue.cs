using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;

/// <summary>Mark for the result of evaluating an expression that returns no value (a void method call). Distinguished from null (the value is null).</summary>
[DomainRole(DomainRole.ValueObject)]
internal sealed class TraceValueNoValue
{
    public static readonly TraceValueNoValue Instance = new TraceValueNoValue();

    private TraceValueNoValue()
    {
    }
}
