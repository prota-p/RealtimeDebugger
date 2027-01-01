using System.Collections.Immutable;
using System.Reflection.Metadata;
using RealtimeDebugger.Governance;
using RealtimeDebugger.Transformation.Domain.Models.Planning;

namespace RealtimeDebugger.Transformation.Domain.Services;

/// <summary>Reads a metadata signature into a <see cref="SignatureType"/> (type provider of System.Reflection.Metadata).</summary>
/// <remarks>Confined to one assembly (holds its own assembly name and the corlib name).</remarks>
[DomainRole(DomainRole.DomainService)]
internal sealed class SignatureTypeDecoder : ISignatureTypeProvider<SignatureType, object?>
{
    private readonly string _ownAssemblyName;
    private readonly string _corlibName;

    public SignatureTypeDecoder(MetadataReader metadata)
    {
        _ownAssemblyName = metadata.GetString(metadata.GetAssemblyDefinition().Name);
        _corlibName = FindCorlibName(metadata);
    }

    public SignatureType GetPrimitiveType(PrimitiveTypeCode typeCode) =>
        new(SignatureTypeForm.Primitive, PrimitiveFullName(typeCode), _corlibName,
            IsValueType: typeCode is not (PrimitiveTypeCode.Object or PrimitiveTypeCode.String), Primitive: typeCode);

    public SignatureType GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) =>
        new(SignatureTypeForm.Named, DefinitionFullName(reader, handle), _ownAssemblyName,
            IsValueType: rawTypeKind == (byte)ValueTypeRawKind, Handle: handle);

    public SignatureType GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
    {
        var (fullName, assemblyName) = ReferenceFullName(reader, handle);
        return new(SignatureTypeForm.Named, fullName, assemblyName,
            IsValueType: rawTypeKind == (byte)ValueTypeRawKind, Handle: handle);
    }

    public SignatureType GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
        reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);

    public SignatureType GetSZArrayType(SignatureType elementType) => new(SignatureTypeForm.SZArray, Element: elementType);

    public SignatureType GetArrayType(SignatureType elementType, ArrayShape shape) => new(SignatureTypeForm.Array, Element: elementType, Index: shape.Rank);

    public SignatureType GetByReferenceType(SignatureType elementType) => new(SignatureTypeForm.ByReference, Element: elementType);

    public SignatureType GetPointerType(SignatureType elementType) => new(SignatureTypeForm.Pointer, Element: elementType);

    public SignatureType GetFunctionPointerType(MethodSignature<SignatureType> signature) => new(SignatureTypeForm.FunctionPointer);

    public SignatureType GetGenericInstantiation(SignatureType genericType, ImmutableArray<SignatureType> typeArguments) =>
        new(SignatureTypeForm.GenericInstance, IsValueType: genericType.IsValueType, Element: genericType, Arguments: typeArguments);

    public SignatureType GetGenericTypeParameter(object? genericContext, int index) => new(SignatureTypeForm.TypeParameter, Index: index);

    public SignatureType GetGenericMethodParameter(object? genericContext, int index) => new(SignatureTypeForm.MethodTypeParameter, Index: index);

    public SignatureType GetModifiedType(SignatureType modifier, SignatureType unmodifiedType, bool isRequired) => unmodifiedType;

    public SignatureType GetPinnedType(SignatureType elementType) => elementType;

    // System.Reflection.Metadata.SignatureTypeKind.ValueType (0x11)
    private const int ValueTypeRawKind = 0x11;

    public static string DefinitionFullName(MetadataReader reader, TypeDefinitionHandle handle)
    {
        var type = reader.GetTypeDefinition(handle);
        var name = reader.GetString(type.Name);
        if (type.IsNested)
        {
            return DefinitionFullName(reader, type.GetDeclaringType()) + "+" + name;
        }

        var ns = reader.GetString(type.Namespace);
        return ns.Length == 0 ? name : ns + "." + name;
    }

    private (string FullName, string AssemblyName) ReferenceFullName(MetadataReader reader, TypeReferenceHandle handle)
    {
        var type = reader.GetTypeReference(handle);
        var name = reader.GetString(type.Name);
        switch (type.ResolutionScope.Kind)
        {
            case HandleKind.TypeReference:
                var (parentName, parentAssembly) = ReferenceFullName(reader, (TypeReferenceHandle)type.ResolutionScope);
                return (parentName + "+" + name, parentAssembly);
            case HandleKind.AssemblyReference:
                var assembly = reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name);
                return (QualifyNamespace(reader, type, name), assembly);
            default:
                return (QualifyNamespace(reader, type, name), _ownAssemblyName);
        }
    }

    private static string QualifyNamespace(MetadataReader reader, TypeReference type, string name)
    {
        var ns = reader.GetString(type.Namespace);
        return ns.Length == 0 ? name : ns + "." + name;
    }

    /// <summary>Assembly that primitive types belong to. A signature has no assembly for primitives, so the reference target of System.Object represents it.</summary>
    private static string FindCorlibName(MetadataReader metadata)
    {
        foreach (var handle in metadata.TypeReferences)
        {
            var type = metadata.GetTypeReference(handle);
            if (type.ResolutionScope.Kind == HandleKind.AssemblyReference
                && metadata.GetString(type.Namespace) == "System"
                && metadata.GetString(type.Name) == "Object")
            {
                return metadata.GetString(metadata.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name);
            }
        }

        // Only corlib itself does not reference System.Object
        return metadata.GetString(metadata.GetAssemblyDefinition().Name);
    }

    private static string PrimitiveFullName(PrimitiveTypeCode typeCode) => typeCode switch
    {
        PrimitiveTypeCode.Boolean => "System.Boolean",
        PrimitiveTypeCode.Byte => "System.Byte",
        PrimitiveTypeCode.SByte => "System.SByte",
        PrimitiveTypeCode.Char => "System.Char",
        PrimitiveTypeCode.Int16 => "System.Int16",
        PrimitiveTypeCode.UInt16 => "System.UInt16",
        PrimitiveTypeCode.Int32 => "System.Int32",
        PrimitiveTypeCode.UInt32 => "System.UInt32",
        PrimitiveTypeCode.Int64 => "System.Int64",
        PrimitiveTypeCode.UInt64 => "System.UInt64",
        PrimitiveTypeCode.Single => "System.Single",
        PrimitiveTypeCode.Double => "System.Double",
        PrimitiveTypeCode.IntPtr => "System.IntPtr",
        PrimitiveTypeCode.UIntPtr => "System.UIntPtr",
        PrimitiveTypeCode.Object => "System.Object",
        PrimitiveTypeCode.String => "System.String",
        PrimitiveTypeCode.TypedReference => "System.TypedReference",
        _ => "System.Void",
    };
}
