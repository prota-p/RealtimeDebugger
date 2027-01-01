using RealtimeDebugger.Governance;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Transformation.Domain.Models.Planning;

/// <summary>One planned statement. Corresponds to one sequence point (all of them if the same span appears in multiple methods), and holds the injection sites and Locals.</summary>
/// <param name="MethodIndex">Position of the method in the document. -1 for a statement that belongs to no method (top-level statement, initializer, shared statement) (same as methodId of the Map).</param>
/// <param name="Sites">Places to insert a probe. Multiple for a shared statement such as an initializer that goes into multiple ctors (Locals is the part common to all sites).</param>
/// <param name="ExecutionNodeEntryStatementId">Entry statement of the wrap (<see cref="PlannedExecutionNodeWrap"/>) that contains this statement. -1 for a statement of code that is not wrapped (same as the field of the same name in the Map).</param>
/// <param name="LoopId">Loop that directly encloses this statement (position in <see cref="InstrumentationPlan.Loops"/>). -1 outside a loop (same as the field of the same name in the Map).</param>
[DomainRole(DomainRole.ValueObject)]
internal sealed record PlannedStatement(
    int StatementId,
    int DocumentIndex,
    int MethodIndex,
    StatementSpan Span,
    IReadOnlyList<InjectionSite> Sites,
    IReadOnlyList<PlannedVariable> Locals,
    int ExecutionNodeEntryStatementId,
    int LoopId = -1);

/// <summary>One loop extracted from the control flow of the IL (result of <see cref="Services.LoopAnalyzer"/>). Positions are IL offsets.</summary>
/// <param name="HeadOffset">Start of the head block (passed exactly once per iteration).</param>
/// <param name="Start">Start of the textual range (the minimum of the blocks that belong to it).</param>
/// <param name="End">End of the textual range (the maximum end of the blocks that belong to it. Exclusive). The range also has blocks that do not belong to the cycle (code on the way to a <c>break</c>).</param>
/// <param name="Parent">Directly enclosing loop (position in the result list). -1 if there is none. A parent comes before its children.</param>
/// <param name="Blocks">Ranges of the blocks that belong to the cycle (start, end).</param>
[DomainRole(DomainRole.ValueObject)]
internal sealed record MethodLoop(int HeadOffset, int Start, int End, int Parent, IReadOnlyList<(int Start, int End)> Blocks);

/// <summary>One planned loop. The order is the loopId; loops of the same IL method are consecutive, and inner loops follow directly after the outer one.</summary>
/// <param name="HeadStatementId">Head statement (used to name the loop. The instruction that advances the iteration goes before the probe of this statement).</param>
/// <param name="ParentLoopId">Directly enclosing loop. -1 if there is none.</param>
/// <param name="Slot">Position within the method (index of the slot at run time. The first loop of the method is 0).</param>
/// <param name="MethodLoopCount">Number of loops of the method (number of slots at run time).</param>
/// <param name="DescendantCount">Number of inner loops (including grandchildren). Their slots follow directly after its own, so the head statement resets this many in a row.</param>
[DomainRole(DomainRole.ValueObject)]
internal sealed record PlannedLoop(int MethodToken, int HeadStatementId, int ParentLoopId, int Slot, int MethodLoopCount, int DescendantCount);

/// <summary>One IL method to put an Execution Node wrap in. The unit of a wrap is the IL method (lambdas and local functions get a wrap separate from the containing method).</summary>
/// <param name="EntryStatementId">Statement whose IL position is first in the wrap (for a state machine, the first statement of MoveNext). At run time this number is used to look up "does this method have a Tracepoint", and node records also refer to the method by it.</param>
/// <param name="AfterCallOffset">Only for constructor wraps: IL offset of the base / this ctor call (wrapping starts directly after it). -1 for others.</param>
[DomainRole(DomainRole.ValueObject)]
internal sealed record PlannedExecutionNodeWrap(int MethodToken, int EntryStatementId, ExecutionNodeWrapKind Kind, int AfterCallOffset = -1);

/// <summary>Form of an Execution Node wrap.</summary>
[DomainRole(DomainRole.ValueObject)]
internal enum ExecutionNodeWrapKind
{
    /// <summary>Wraps the whole body (synchronous methods, static ctors, struct ctors).</summary>
    Method,

    /// <summary>Method of a state machine type. The node is held in a field of the type, and the entry is passed on every resume.</summary>
    StateMachine,

    /// <summary>ctor of a class. Wraps from directly after the base / this ctor call to the end.</summary>
    Constructor,
}

/// <summary>Place to insert a probe (token of the IL method, and IL offset of the original sequence point).</summary>
[DomainRole(DomainRole.ValueObject)]
internal sealed record InjectionSite(int MethodToken, int IlOffset);

/// <summary>One variable of Locals. The order is the positional contract of the value array.</summary>
/// <param name="StaticTypeName">CLR type name with the assembly name (key of the static type table). null if the instrumented code cannot refer to the type, such as when it contains a type parameter.</param>
[DomainRole(DomainRole.ValueObject)]
internal sealed record PlannedVariable(string Name, string? StaticTypeName, VariableRoute Route);

/// <summary>One method as seen by the user (per document). Statements of a lambda go into the containing method, and statements of a state machine into the kickoff method.</summary>
[DomainRole(DomainRole.ValueObject)]
internal sealed record PlannedMethod(string MethodName, int EntryStatementId);

/// <summary>One planned document. The order is the fileId, and the order of <see cref="Methods"/> is the methodId.</summary>
/// <param name="Sha256">Value of the PDB checksum when it is SHA256. null otherwise (the caller computes it from disk).</param>
[DomainRole(DomainRole.ValueObject)]
internal sealed record PlannedDocument(string AbsolutePath, byte[]? Sha256, IReadOnlyList<PlannedMethod> Methods);

/// <summary>Instrumentation plan. The order of the statements is the StatementId.</summary>
/// <param name="LoopUnanalyzedEntryStatementIds">Methods whose loops could not be analyzed (entry statement of the wrap). The loops of those methods are not in <paramref name="Loops"/>.</param>
[DomainRole(DomainRole.ValueObject)]
internal sealed record InstrumentationPlan(
    IReadOnlyList<PlannedDocument> Documents,
    IReadOnlyList<PlannedStatement> Statements,
    IReadOnlyList<PlannedExecutionNodeWrap> ExecutionNodeWraps,
    IReadOnlyList<PlannedLoop> Loops,
    IReadOnlyList<int> LoopUnanalyzedEntryStatementIds,
    PlannedStaticTypes StaticTypes,
    int DroppedVariableCount);
