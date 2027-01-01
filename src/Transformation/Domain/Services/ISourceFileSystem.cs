using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Transformation.Domain.Services;

/// <summary>Whether the source files referenced by planning exist (abstraction. The implementation is in Infrastructure).</summary>
/// <remarks>Used so that documents not on disk (output of a Source Generator) are not instrumented. Dependency inversion to separate planning from file I/O.</remarks>
[DomainRole(DomainRole.DomainService)]
internal interface ISourceFileSystem
{
    bool Exists(string absolutePath);

    /// <summary>Reads to take the hash of a document whose PDB checksum is not SHA256.</summary>
    byte[] ReadAllBytes(string absolutePath);
}

/// <summary>Shape of types in referenced assemblies (abstraction. The implementation is in Infrastructure).</summary>
/// <remarks>
/// Used to exclude from Locals the byref-like types (ref struct) that cannot be boxed into object?[].
/// A signature shows only that it is a value type, so <c>IsByRefLikeAttribute</c> on the definition side must be looked at.
/// </remarks>
[DomainRole(DomainRole.DomainService)]
internal interface IReferencedTypeInspector
{
    /// <summary>Whether a type of a referenced assembly is byref-like. null if it cannot be confirmed (the caller drops it to be on the safe side).</summary>
    bool? IsByRefLike(string assemblyName, string fullName);
}
