using System.Reflection.Metadata;
using RealtimeDebugger.Governance;
using RealtimeDebugger.Transformation.Domain.Models.Planning;

namespace RealtimeDebugger.Transformation.Domain.Services;

/// <summary>
/// Builds the C#-style display name for <c>MethodMapping.MethodName</c> from a method in the metadata.
/// </summary>
/// <remarks>
/// Format: namespace + chain of containing types + member name + type parameters + parameter types (short names).
///   e.g. MyApp.Services.OrderService.Add(int, string) / ….Count.get / ….this[int].get / ….OrderService(int) / ….Process.Helper(int)
/// This name is for display and AI context, and methodId is responsible for uniqueness.
/// Confined to one assembly (the lookup table of property / event accessors is made once at the start).
/// </remarks>
[DomainRole(DomainRole.DomainService)]
internal sealed class MethodDisplayNameFormatter
{
    private readonly MetadataReader _metadata;
    private readonly SignatureTypeDecoder _decoder;
    private readonly Dictionary<MethodDefinitionHandle, string> _accessorNames = [];

    public MethodDisplayNameFormatter(MetadataReader metadata, SignatureTypeDecoder decoder)
    {
        _metadata = metadata;
        _decoder = decoder;
        IndexAccessors();
    }

    public string Format(MethodDefinitionHandle method)
    {
        var definition = _metadata.GetMethodDefinition(method);
        return $"{Container(definition.GetDeclaringType())}.{Member(method)}";
    }

    /// <summary>Local function (`&lt;Outer&gt;g__Name|x_y`): chained including the name of the containing method (e.g. MyApp.OrderService.Process.Helper(int)).</summary>
    public string FormatLocalFunction(MethodDefinitionHandle method, TypeDefinitionHandle userType, string outerName, string localName)
    {
        var definition = _metadata.GetMethodDefinition(method);
        return $"{Container(userType)}.{outerName}.{localName}{MethodTypeParameters(definition)}({Parameters(method, skipClosures: true)})";
    }

    public string Container(TypeDefinitionHandle type)
    {
        var definition = _metadata.GetTypeDefinition(type);
        var name = SignatureTypeNames.StripArity(_metadata.GetString(definition.Name));
        var parameters = definition.GetGenericParameters();
        var inherited = definition.IsNested ? _metadata.GetTypeDefinition(definition.GetDeclaringType()).GetGenericParameters().Count : 0;
        if (parameters.Count > inherited)
        {
            name += $"<{string.Join(", ", parameters.Skip(inherited).Select(p => _metadata.GetString(_metadata.GetGenericParameter(p).Name)))}>";
        }

        if (definition.IsNested)
        {
            return $"{Container(definition.GetDeclaringType())}.{name}";
        }

        var ns = _metadata.GetString(definition.Namespace);
        return ns.Length == 0 ? name : $"{ns}.{name}";
    }

    private string Member(MethodDefinitionHandle method)
    {
        if (_accessorNames.TryGetValue(method, out var accessor))
        {
            return accessor;
        }

        var definition = _metadata.GetMethodDefinition(method);
        var name = _metadata.GetString(definition.Name);
        if (name is ".ctor" or ".cctor")
        {
            // A static ctor gets static, as in the C# declaration, so that it can be told from an instance ctor
            var typeName = SignatureTypeNames.StripArity(_metadata.GetString(_metadata.GetTypeDefinition(definition.GetDeclaringType()).Name));
            name = name == ".cctor" ? $"static {typeName}" : typeName;
        }

        return $"{name}{MethodTypeParameters(definition)}({Parameters(method, skipClosures: false)})";
    }

    private string MethodTypeParameters(MethodDefinition definition)
    {
        var parameters = definition.GetGenericParameters();
        return parameters.Count == 0
            ? ""
            : $"<{string.Join(", ", parameters.Select(p => _metadata.GetString(_metadata.GetGenericParameter(p).Name)))}>";
    }

    private string Parameters(MethodDefinitionHandle method, bool skipClosures)
    {
        var definition = _metadata.GetMethodDefinition(method);
        var signature = definition.DecodeSignature(_decoder, null);
        var types = signature.ParameterTypes.AsEnumerable();
        if (skipClosures)
        {
            // The closure of a local function (byref of a display class struct) is not a parameter of the user
            types = types.Where(type => !(type.Kind == SignatureTypeForm.ByReference && CompilerGeneratedNames.IsDisplayClassFullName(type.Element!.FullName)));
        }

        return string.Join(", ", types.Select(type => Display(type, definition)));
    }

    private string Display(SignatureType type, MethodDefinition context)
    {
        var typeParameters = _metadata.GetTypeDefinition(context.GetDeclaringType()).GetGenericParameters();
        var methodParameters = context.GetGenericParameters();
        return SignatureTypeNames.Display(
            type,
            index => index < typeParameters.Count ? _metadata.GetString(_metadata.GetGenericParameter(typeParameters[index]).Name) : $"T{index}",
            index => index < methodParameters.Count ? _metadata.GetString(_metadata.GetGenericParameter(methodParameters[index]).Name) : $"M{index}");
    }

    private void IndexAccessors()
    {
        foreach (var typeHandle in _metadata.TypeDefinitions)
        {
            var type = _metadata.GetTypeDefinition(typeHandle);
            foreach (var propertyHandle in type.GetProperties())
            {
                var property = _metadata.GetPropertyDefinition(propertyHandle);
                var accessors = property.GetAccessors();
                var name = _metadata.GetString(property.Name);
                var signature = property.DecodeSignature(_decoder, null);
                if (signature.ParameterTypes.Length > 0 && (!accessors.Getter.IsNil || !accessors.Setter.IsNil))
                {
                    var context = _metadata.GetMethodDefinition(accessors.Getter.IsNil ? accessors.Setter : accessors.Getter);
                    name = $"this[{string.Join(", ", signature.ParameterTypes.Select(t => Display(t, context)))}]";
                }

                if (!accessors.Getter.IsNil)
                {
                    _accessorNames[accessors.Getter] = $"{name}.get";
                }

                if (!accessors.Setter.IsNil)
                {
                    _accessorNames[accessors.Setter] = $"{name}.{(IsInitOnly(accessors.Setter) ? "init" : "set")}";
                }
            }

            foreach (var eventHandle in type.GetEvents())
            {
                var @event = _metadata.GetEventDefinition(eventHandle);
                var accessors = @event.GetAccessors();
                var name = _metadata.GetString(@event.Name);
                if (!accessors.Adder.IsNil)
                {
                    _accessorNames[accessors.Adder] = $"{name}.add";
                }

                if (!accessors.Remover.IsNil)
                {
                    _accessorNames[accessors.Remover] = $"{name}.remove";
                }
            }
        }
    }

    /// <summary>init accessor (<c>modreq(IsExternalInit)</c> on the return value).</summary>
    private bool IsInitOnly(MethodDefinitionHandle setter)
    {
        var blob = _metadata.GetBlobReader(_metadata.GetMethodDefinition(setter).Signature);
        blob.ReadSignatureHeader();
        blob.ReadCompressedInteger(); // number of parameters
        while (blob.RemainingBytes > 0)
        {
            var code = blob.ReadSignatureTypeCode();
            if (code != SignatureTypeCode.RequiredModifier && code != SignatureTypeCode.OptionalModifier)
            {
                return false;
            }

            var modifier = blob.ReadTypeHandle();
            if (code == SignatureTypeCode.RequiredModifier
                && modifier.Kind == HandleKind.TypeReference
                && _metadata.GetString(_metadata.GetTypeReference((TypeReferenceHandle)modifier).Name) == "IsExternalInit")
            {
                return true;
            }
        }

        return false;
    }
}
