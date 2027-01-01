using System;
using System.Collections.Generic;
using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Instrumentation.Domain.Services;

/// <summary>Resolves type names written by people (new and casts in expressions) to a Type of the running process. An abstraction; the implementation is in Infrastructure (dependency inversion).</summary>
/// <remarks>
/// Not used for the static types of variables (those are received by number from the instrumented code itself; <c>StaticTypeTable</c>).
/// The Infrastructure implementation handles nested types (+), generics (backtick), and assemblies not loaded. Failure to resolve is null, not an exception.
/// </remarks>
[DomainRole(DomainRole.DomainService)]
internal interface IClrTypeNameResolver
{
    /// <summary>Looks up a CLR type name with an assembly name (the syntax of <c>Type.GetType</c>).</summary>
    Type? Resolve(string clrTypeName);

    /// <summary>Looks up a type definition (the open type for generics) in the loaded assemblies from a C# qualified name (the name of each level written from the namespace, and the number of type arguments of each level).</summary>
    /// <param name="ambiguous">true when two or more types with the same name were found (the return value is null).</param>
    Type? ResolveQualified(IReadOnlyList<string> names, IReadOnlyList<int> arities, out bool ambiguous);
}
