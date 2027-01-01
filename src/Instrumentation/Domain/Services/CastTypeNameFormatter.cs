using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;
using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Instrumentation.Domain.Services;

/// <summary>Turns the actual type into expression text for the cast type inserted into the expressions of expanded children. Cached per type.</summary>
/// <remarks>
/// Builds a C# type name (<c>Game.Laser</c>, <c>System.Collections.Generic.List&lt;int&gt;</c>) and uses it only when resolving it back with the same resolver as the parser gives the same type.
/// When it does not (names that cannot be written as C# identifiers, such as anonymous types and compiler-generated types; types with the same full name in several assemblies),
/// the CLR type name with the assembly name becomes a string literal. Both are returned in a form that goes directly into the cast parentheses.
/// </remarks>
[DomainRole(DomainRole.DomainService)]
internal sealed class CastTypeNameFormatter(IClrTypeNameResolver typeNames)
{
    private static readonly Dictionary<Type, string> Keywords = new Dictionary<Type, string>
    {
        [typeof(bool)] = "bool",
        [typeof(byte)] = "byte",
        [typeof(sbyte)] = "sbyte",
        [typeof(char)] = "char",
        [typeof(decimal)] = "decimal",
        [typeof(double)] = "double",
        [typeof(float)] = "float",
        [typeof(int)] = "int",
        [typeof(uint)] = "uint",
        [typeof(long)] = "long",
        [typeof(ulong)] = "ulong",
        [typeof(short)] = "short",
        [typeof(ushort)] = "ushort",
        [typeof(object)] = "object",
        [typeof(string)] = "string",
    };

    private readonly IClrTypeNameResolver _typeNames = typeNames;
    private readonly ConcurrentDictionary<Type, string> _cache = new ConcurrentDictionary<Type, string>();

    public string Format(Type type) => _cache.GetOrAdd(type, FormatCore);

    private string FormatCore(Type type) => CSharpName(type) ?? ClrNameLiteral(type);

    /// <summary>C# type name. null if even one part cannot be written or cannot be resolved back.</summary>
    private string? CSharpName(Type type)
    {
        if (Keywords.TryGetValue(type, out var keyword))
        {
            return keyword;
        }

        if (type.IsArray)
        {
            return ArrayName(type);
        }

        if (type.IsPointer || type.IsByRef || type.IsGenericParameter)
        {
            return null;
        }

        var definition = type.IsGenericType ? type.GetGenericTypeDefinition() : type;
        var arguments = type.IsGenericType ? type.GetGenericArguments() : Type.EmptyTypes;

        // Nesting goes from the outside. Type arguments are ordered starting with those of the outer level (Outer<int>.Inner<string> is [int, string]).
        var chain = new List<Type>();
        for (var current = definition; current != null; current = current.IsNested ? current.DeclaringType : null)
        {
            chain.Insert(0, current);
        }

        var names = new List<string>();
        var arities = new List<int>();
        if (!string.IsNullOrEmpty(chain[0].Namespace))
        {
            foreach (var part in chain[0].Namespace!.Split('.'))
            {
                if (!IsWritableIdentifier(part))
                {
                    return null;
                }

                names.Add(part);
                arities.Add(0);
            }
        }

        var text = new StringBuilder(string.Join(".", names));
        var consumed = 0;
        foreach (var segment in chain)
        {
            var arity = segment.GetGenericArguments().Length - consumed;
            var name = StripArity(segment.Name);
            if (!IsWritableIdentifier(name))
            {
                return null;
            }

            names.Add(name);
            arities.Add(arity);
            text.Append(text.Length > 0 ? "." : string.Empty).Append(name);
            if (arity > 0)
            {
                text.Append('<');
                for (var i = 0; i < arity; i++)
                {
                    var argument = CSharpName(arguments[consumed + i]);
                    if (argument == null)
                    {
                        return null;
                    }

                    text.Append(i > 0 ? ", " : string.Empty).Append(argument);
                }

                text.Append('>');
                consumed += arity;
            }
        }

        // Resolve it back with the same resolver as the parser; if it does not give the same type definition, it cannot be written as a C# type name (ambiguous, not found).
        return _typeNames.ResolveQualified(names, arities, out _) == definition ? text.ToString() : null;
    }

    // int[][,] in C# is "an array of int[,]": the further left a rank is, the further outside it is.
    private string? ArrayName(Type type)
    {
        var ranks = new StringBuilder();
        var current = type;
        while (current.IsArray)
        {
            var element = current.GetElementType()!;
            var rank = current.GetArrayRank();
            if (rank == 1 && current != element.MakeArrayType())
            {
                // A one-dimensional array whose lower bound is not 0 ([*] in the CLR) cannot be written in C#.
                return null;
            }

            ranks.Append('[').Append(',', rank - 1).Append(']');
            current = element;
        }

        var elementName = CSharpName(current);
        return elementName == null ? null : elementName + ranks;
    }

    private string ClrNameLiteral(Type type)
    {
        var name = ClrName(type, withAssembly: true);
        if (_typeNames.Resolve(name) != type)
        {
            name = type.AssemblyQualifiedName ?? name;
        }

        return "\"" + name.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    /// <summary>Type name in the syntax of <c>Type.GetType</c>. Only the short name of the assembly is written (the resolver searches loaded assemblies by short name).</summary>
    private static string ClrName(Type type, bool withAssembly)
    {
        string name;
        var innermost = type;
        if (type.IsArray)
        {
            var element = type.GetElementType()!;
            var rank = type.GetArrayRank();
            var suffix = type == element.MakeArrayType() ? "[]" : rank == 1 ? "[*]" : "[" + new string(',', rank - 1) + "]";
            name = ClrName(element, withAssembly: false) + suffix;
            while (innermost.IsArray)
            {
                innermost = innermost.GetElementType()!;
            }
        }
        else if (type.IsGenericType && !type.IsGenericTypeDefinition)
        {
            var arguments = type.GetGenericArguments();
            var parts = new string[arguments.Length];
            for (var i = 0; i < arguments.Length; i++)
            {
                parts[i] = "[" + ClrName(arguments[i], withAssembly: true) + "]";
            }

            name = type.GetGenericTypeDefinition().FullName + "[" + string.Join(",", parts) + "]";
        }
        else
        {
            name = type.FullName ?? type.Name;
        }

        return withAssembly ? name + ", " + innermost.Assembly.GetName().Name : name;
    }

    private static string StripArity(string name)
    {
        var tick = name.IndexOf('`');
        return tick < 0 ? name : name.Substring(0, tick);
    }

    // A name that the lexer reads as an identifier and that does not become a keyword or literal (the lexer reads true / false / null / new separately).
    private static bool IsWritableIdentifier(string name)
    {
        if (name.Length == 0 || !(char.IsLetter(name[0]) || name[0] == '_'))
        {
            return false;
        }

        for (var i = 1; i < name.Length; i++)
        {
            if (!(char.IsLetterOrDigit(name[i]) || name[i] == '_'))
            {
                return false;
            }
        }

        return name != "true" && name != "false" && name != "null" && name != "new";
    }
}
