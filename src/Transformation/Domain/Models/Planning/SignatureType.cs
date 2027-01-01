using System.Reflection.Metadata;
using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Transformation.Domain.Models.Planning;

/// <summary>Kind of a type read from a signature.</summary>
[DomainRole(DomainRole.ValueObject)]
internal enum SignatureTypeForm
{
    Primitive,
    Named,
    GenericInstance,
    SZArray,
    Array,
    ByReference,
    Pointer,
    FunctionPointer,
    TypeParameter,
    MethodTypeParameter,
}

/// <summary>Shape of a type read from a metadata signature. Material for type names (CLR type names of the Map, display names of methods) and for judging whether it can be boxed.</summary>
/// <param name="FullName">Primitive / Named: metadata name of namespace + nesting joined with '+' (including `n of generics).</param>
/// <param name="AssemblyName">Primitive / Named: name of the defining assembly (for a reference, the name of the AssemblyRef).</param>
/// <param name="Handle">Named: handle of the TypeDefinition / TypeReference (used to check byref-like).</param>
/// <param name="Element">Element type of an array, byref or pointer, or the generic type of a GenericInstance.</param>
/// <param name="Index">Position of the type parameter, or the rank of an Array.</param>
[DomainRole(DomainRole.ValueObject)]
internal sealed record SignatureType(
    SignatureTypeForm Kind,
    string FullName = "",
    string AssemblyName = "",
    bool IsValueType = false,
    EntityHandle Handle = default,
    PrimitiveTypeCode Primitive = default,
    SignatureType? Element = null,
    IReadOnlyList<SignatureType>? Arguments = null,
    int Index = 0)
{
    /// <summary>Last name without the nesting (including `n).</summary>
    public string SimpleName
    {
        get
        {
            var plus = FullName.LastIndexOf('+');
            var name = plus >= 0 ? FullName[(plus + 1)..] : FullName;
            var dot = plus >= 0 ? -1 : name.LastIndexOf('.');
            return dot >= 0 ? name[(dot + 1)..] : name;
        }
    }

    public string Namespace
    {
        get
        {
            var outermost = FullName.Split('+')[0];
            var dot = outermost.LastIndexOf('.');
            return dot >= 0 ? outermost[..dot] : "";
        }
    }
}
