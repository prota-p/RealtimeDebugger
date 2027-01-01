using System;
using System.Collections.Generic;

namespace RealtimeDebugger.Protocol.InstrumentationMap;


/// <summary>Root of the Instrumentation Map. File contract that holds the table mapping source locations to statementIds for one project.</summary>
/// <remarks>
/// The writer is Transformation (serializes to JSON at build time and embeds it in the DLL); the readers are Instrumentation (embedded resource) and Observation (the one received at registration, the one bundled in a Recording).
/// The JSON shape is itself the persistent schema; the serialization rules are in <see cref="ProjectInstrumentationMapSerializer"/> and the file name is in <see cref="InstrumentationMapFile"/>.
/// All properties are required + init: with a default value initializer, a missing field would be accepted as empty, and corruption would turn into a default value and become undetectable.
/// init is there so that the type closes off any path that rewrites after loading.
/// </remarks>
[Governance.ExternalShape]
public class ProjectInstrumentationMap
{
    /// <summary>Identifier of the build that output this Instrumentation Map. Only the writer (Transformation) generates it.</summary>
    public required Guid BuildId { get; init; }

    /// <summary>Stable key of the project. The project path relative to the `.rtd/` root.</summary>
    /// <remarks>
    /// Follows <see cref="ProjectStableKeyContract"/>. An empty string if there is no `.rtd/` root (configuration just cannot name the project; this is not corruption).
    /// "Empty" and "absent from the JSON" are different things, and the latter is rejected by required. ProjectAbsolutePath is not used to name the project (it is used as the root for reading source on the current disk and for diagnostic display).
    /// </remarks>
    public required string ProjectStableKey { get; init; }

    /// <summary>Absolute path of the project folder on the machine that built it. Used as the root for reading source on the current disk and for diagnostic display (not used to name the project).</summary>
    /// <remarks>Can be a path of another OS or a UNC path. The debugger reads the disk only when it is a local absolute path on this PC.</remarks>
    public required string ProjectAbsolutePath { get; init; }

    /// <summary>Name of the project (the registration name; the same as in SCOPE on screen).</summary>
    public required string ProjectName { get; init; }

    /// <summary>Table of source files. The position in the list is the fileId.</summary>
    public required List<FileMapping> FileMappings { get; init; }

    /// <summary>Table of statements. The position in the list is the statementId (the number that <c>stmtId</c> in configuration, the Control API, and files points to).</summary>
    public required List<StatementMapping> StatementMappings { get; init; }

    /// <summary>Table of the static types of variables. The position in the list is itself the staticTypeId numbering, and <see cref="LocalMapping.StaticTypeId"/> points to this index.</summary>
    /// <remarks>
    /// Each element is a CLR type name with its assembly name (e.g. "System.Single, netstandard"; compiler-generated types keep their generated names). The names are for humans and AI to read;
    /// the runtime type is returned from the number by the instrumented code itself (types are never looked up by name). The same type is merged into one number.
    /// </remarks>
    public required List<string> StaticTypes { get; init; }

    /// <summary>Table of loops. The position in the list is the loopId (the number that <see cref="StatementMapping.LoopId"/> points to).</summary>
    /// <remarks>Loops with the same Execution Node entry (loops of the same IL method) are listed consecutively, and a parent precedes its children (an inner loop follows immediately after its outer loop).</remarks>
    public required List<LoopMapping> LoopMappings { get; init; }

    /// <summary>Numbers of the Execution Node entry statements of methods whose loops could not be analyzed. The loops of those methods are not in <see cref="LoopMappings"/>, and their iterations are not counted.</summary>
    /// <remarks>A field that lets readers tell "there are no loops" from "the loops cannot be counted".</remarks>
    public required List<int> LoopUnanalyzedEntryStatementIds { get; init; }
}

/// <summary>Mapping for one loop. The position in the list is itself the loopId numbering.</summary>
[Governance.ExternalShape]
public class LoopMapping
{
    /// <summary>Number of the loop's head statement (the statement passed exactly once per iteration: the condition of `for` and `while`, the `in` of `foreach`, the start of the body of `do`). A loop is named by this statement.</summary>
    public required int HeadStatementId { get; init; }

    /// <summary>Number of the loop that directly encloses this loop. -1 if there is no enclosing loop.</summary>
    public required int ParentLoopId { get; init; }
}

/// <summary>Mapping for one source file. The position in the list is itself the fileId numbering, and <see cref="StatementMapping.FileId"/> points to this index.</summary>
[Governance.ExternalShape]
public class FileMapping
{
    /// <summary>Relative path within the project (the separator is that of the OS it was built on).</summary>
    public required string FileRelativePath { get; init; }

    /// <summary>SHA-256 of the raw bytes of the source file at build time (lowercase hex; the format is owned by <see cref="SourceContentHash"/>).</summary>
    public required string ContentSha256 { get; init; }

    /// <summary>Table of the methods in this file. The position in the list is the methodId.</summary>
    public required List<MethodMapping> MethodMappings { get; init; }
}

/// <summary>Mapping for one member. The position in the list is itself the methodId numbering within the file, and <see cref="StatementMapping.MethodId"/> points to this index.</summary>
[Governance.ExternalShape]
public class MethodMapping
{
    /// <summary>Method name (in the form <c>Namespace.Type.Method(int, string)</c>).</summary>
    public required string MethodName { get; init; }

    /// <summary>Number of the entry statement of this method.</summary>
    public required int StatementId { get; init; }
}

/// <summary>Mapping for one statement. The position in the list is itself the statementId numbering, and the statementId sent by the debuggee points to this index.</summary>
[Governance.ExternalShape]
public class StatementMapping
{
    /// <summary>File of the statement (position in <see cref="ProjectInstrumentationMap.FileMappings"/>).</summary>
    public required int FileId { get; init; }

    /// <summary>Method of the statement (position in <see cref="FileMapping.MethodMappings"/> of that file).</summary>
    public required int MethodId { get; init; }

    /// <summary>Locals of this statement (the in-scope variables captured when it is hit).
    /// The order is itself the positional contract of the object?[] that EmitTraceValues generates.</summary>
    public required List<LocalMapping> Locals { get; init; }

    /// <summary>Span of the code that the statement itself executes.</summary>
    public required StatementSpan Span { get; init; }

    /// <summary>Number of the entry statement used when the call containing this statement becomes an Execution Node. -1 for code that does not become a node.</summary>
    /// <remarks>
    /// The unit of a node is one call of an IL method, and the entry is the first statement of that IL method (lambdas and local functions have an entry separate from the containing method).
    /// If any of the statements with the same entry has a Tracepoint, the call becomes a node. The record of a node refers to the method by this number.
    /// </remarks>
    public required int ExecutionNodeEntryStatementId { get; init; }

    /// <summary>The loop that directly encloses this statement (position in <see cref="ProjectInstrumentationMap.LoopMappings"/>). -1 outside any loop.</summary>
    /// <remarks>Outer loops are obtained by following <see cref="LoopMapping.ParentLoopId"/>. A head statement belongs to its own loop.</remarks>
    public required int LoopId { get; init; }
}

/// <summary>One variable of Locals. This contract is the authority for its static type; the configuration side does not hold it.</summary>
[Governance.ExternalShape]
public class LocalMapping
{
    /// <summary>Name of the variable (the name written at the start of a Watch Expression).</summary>
    public required string Name { get; init; }

    /// <summary>Number of the static type at the declaration (position in <see cref="ProjectInstrumentationMap.StaticTypes"/>).
    /// null means that the type cannot be pointed to (a type that contains type parameters), so the field is required but allows null.</summary>
    public required int? StaticTypeId { get; init; }
}

/// <summary>
/// Span in the source of **the code that the statement itself executes**. Read by the debugger side to decide where to display the heatmap.
/// </summary>
/// <remarks>
/// A probe is inserted immediately before its target, so heat means "control reached here". Therefore, the span of a statement that has inner statements
/// (`if` / `for` / `while` / `switch` / `try` / `using` / an expression containing a multi-line lambda) **does not include the inner statements**
/// (for `if`, only up to `if (cond)`). If it did, the whole block would be painted even when the body was never passed through,
/// and it would read as "the body was executed". A span is one contiguous region, and nesting is expressed by containment (there are no parent-child links).
/// </remarks>
[Governance.ExternalShape]
public class StatementSpan
{
    /// <summary>Start line (1-based).</summary>
    public required int StartLine { get; init; }

    /// <summary>End line (1-based).</summary>
    public required int EndLine { get; init; }

    /// <summary>Start column (1-based).</summary>
    public required int StartColumn { get; init; }

    /// <summary>End column (1-based).</summary>
    public required int EndColumn { get; init; }
}
