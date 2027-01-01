using System.Reflection.Metadata;
using RealtimeDebugger.Governance;
using RealtimeDebugger.Transformation.Domain.Models.Planning;

namespace RealtimeDebugger.Transformation.Domain.Services;

/// <summary>Turns a <see cref="SignatureType"/> into a name: the CLR type name of the Map, and the short C#-style name used in method display names.</summary>
[DomainRole(DomainRole.DomainService)]
internal static class SignatureTypeNames
{
    /// <summary>
    /// Static type name of the Map (reflection format with the assembly name. e.g. "System.Collections.Generic.List`1[[System.Int32, System.Runtime]], System.Collections").
    /// Compiler-generated types (such as anonymous types) keep the generated name. null if it contains a type parameter or a pointer (the instrumented code cannot refer to the type).
    /// </summary>
    public static string? ClrTypeName(SignatureType type) =>
        Qualified(type) is { } qualified ? $"{qualified.FullName}, {qualified.AssemblyName}" : null;

    private static (string FullName, string AssemblyName)? Qualified(SignatureType type)
    {
        switch (type.Kind)
        {
            case SignatureTypeForm.Primitive:
                return type.Primitive is PrimitiveTypeCode.Void or PrimitiveTypeCode.TypedReference ? null : (type.FullName, type.AssemblyName);
            case SignatureTypeForm.Named:
                return (type.FullName, type.AssemblyName);
            case SignatureTypeForm.GenericInstance:
            {
                var generic = Qualified(type.Element!);
                if (generic is null)
                {
                    return null;
                }

                var arguments = new List<string>();
                foreach (var argument in type.Arguments!)
                {
                    if (Qualified(argument) is not { } qualifiedArgument)
                    {
                        return null;
                    }

                    arguments.Add($"[{qualifiedArgument.FullName}, {qualifiedArgument.AssemblyName}]");
                }

                return ($"{generic.Value.FullName}[{string.Join(",", arguments)}]", generic.Value.AssemblyName);
            }
            case SignatureTypeForm.SZArray:
                return Qualified(type.Element!) is { } element ? (element.FullName + "[]", element.AssemblyName) : null;
            case SignatureTypeForm.Array:
                return Qualified(type.Element!) is { } multi
                    ? (multi.FullName + (type.Index == 1 ? "[]" : $"[{new string(',', type.Index - 1)}]"), multi.AssemblyName)
                    : null;
            case SignatureTypeForm.ByReference:
                return Qualified(type.Element!);
            default:
                return null;
        }
    }

    /// <summary>Short C#-style name (no namespace. e.g. "List&lt;int&gt;" / "int?" / "(int, string)"). Used for the parameter types in method display names.</summary>
    /// <param name="typeParameterName">Position of a type parameter → name (`!n`).</param>
    /// <param name="methodTypeParameterName">Position of a method type parameter → name (`!!n`).</param>
    public static string Display(SignatureType type, Func<int, string> typeParameterName, Func<int, string> methodTypeParameterName)
    {
        string Recurse(SignatureType inner) => Display(inner, typeParameterName, methodTypeParameterName);

        switch (type.Kind)
        {
            case SignatureTypeForm.Primitive:
            case SignatureTypeForm.Named:
                return Keyword(type.FullName) ?? StripArity(type.SimpleName);
            case SignatureTypeForm.GenericInstance:
            {
                var generic = type.Element!;
                var arguments = type.Arguments!.Select(Recurse).ToList();
                if (generic.FullName == "System.Nullable`1" && arguments.Count == 1)
                {
                    return arguments[0] + "?";
                }

                if (generic.FullName.StartsWith("System.ValueTuple`", StringComparison.Ordinal) && arguments.Count is >= 2 and <= 7)
                {
                    return $"({string.Join(", ", arguments)})";
                }

                return $"{StripArity(generic.SimpleName)}<{string.Join(", ", arguments)}>";
            }
            case SignatureTypeForm.SZArray:
                return Recurse(type.Element!) + "[]";
            case SignatureTypeForm.Array:
                return Recurse(type.Element!) + $"[{new string(',', type.Index - 1)}]";
            case SignatureTypeForm.ByReference:
                return Recurse(type.Element!);
            case SignatureTypeForm.Pointer:
                return Recurse(type.Element!) + "*";
            case SignatureTypeForm.TypeParameter:
                return typeParameterName(type.Index);
            case SignatureTypeForm.MethodTypeParameter:
                return methodTypeParameterName(type.Index);
            default:
                return "delegate*";
        }
    }

    public static string StripArity(string metadataName)
    {
        var tick = metadataName.IndexOf('`');
        return tick >= 0 ? metadataName[..tick] : metadataName;
    }

    private static string? Keyword(string fullName) => fullName switch
    {
        "System.Boolean" => "bool",
        "System.Byte" => "byte",
        "System.SByte" => "sbyte",
        "System.Char" => "char",
        "System.Int16" => "short",
        "System.UInt16" => "ushort",
        "System.Int32" => "int",
        "System.UInt32" => "uint",
        "System.Int64" => "long",
        "System.UInt64" => "ulong",
        "System.Single" => "float",
        "System.Double" => "double",
        "System.Decimal" => "decimal",
        "System.Object" => "object",
        "System.String" => "string",
        "System.Void" => "void",
        _ => null,
    };
}
