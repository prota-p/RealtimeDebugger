using RealtimeDebugger.Instrumentation.Domain.Services;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Text;

namespace RealtimeDebugger.Instrumentation.Infrastructure.Expressions;

/// <summary><see cref="IClrTypeNameResolver"/> implementation that resolves CLR type names with an assembly name, and C# qualified names, to a Type of the running process.</summary>
/// <remarks>
/// Nested types (+) and generics (backtick, nested assembly-qualified names) are left to the syntax parsing of Type.GetType.
/// Loaded assemblies take priority; if not loaded, Assembly.Load is tried. The caller treats a failure to resolve (null)
/// as a per-entry rejection and never brings down the Debuggee. Results for CLR type names are cached, including negatives (for C# qualified names, not-found results are not remembered).
/// The assembly of a type name may point to a facade referenced at compile time (<c>System.Runtime</c>, <c>netstandard</c>),
/// which cannot be loaded in environments without facades at run time (such as IL2CPP in Unity). In that case, a type of the same name is searched in the loaded assemblies
/// and adopted only when exactly one is found (if several types have the same name, it is not resolved, to avoid a mix-up).
/// </remarks>
internal sealed class ClrTypeNameResolver : IClrTypeNameResolver
{
    private readonly ConcurrentDictionary<string, Type?> _cache = new ConcurrentDictionary<string, Type?>(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (Type?, bool)> _qualifiedCache = new ConcurrentDictionary<string, (Type?, bool)>(StringComparer.Ordinal);
    private readonly Func<Assembly[]> _loadedAssemblies;
    private readonly Func<AssemblyName, Assembly?> _loadAssembly;

    public ClrTypeNameResolver()
        : this(AppDomain.CurrentDomain.GetAssemblies, LoadAssembly)
    {
    }

    /// <summary>Injection point to reproduce a runtime without facades (IL2CPP in Unity) and duplicate types of the same name.</summary>
    internal ClrTypeNameResolver(Func<Assembly[]> loadedAssemblies, Func<AssemblyName, Assembly?> loadAssembly)
    {
        _loadedAssemblies = loadedAssemblies;
        _loadAssembly = loadAssembly;
    }

    public Type? Resolve(string clrTypeName)
    {
        if (string.IsNullOrWhiteSpace(clrTypeName))
        {
            return null;
        }

        return _cache.GetOrAdd(clrTypeName, ResolveCore);
    }

    public Type? ResolveQualified(IReadOnlyList<string> names, IReadOnlyList<int> arities, out bool ambiguous)
    {
        if (names == null)
        {
            throw new ArgumentNullException(nameof(names));
        }

        if (arities == null || arities.Count != names.Count)
        {
            throw new ArgumentException("Arities must match names.", nameof(arities));
        }

        var key = new StringBuilder();
        for (var i = 0; i < names.Count; i++)
        {
            key.Append(names[i]).Append('`').Append(arities[i]).Append('.');
        }

        // Never cache a not-found result (it may be in an assembly loaded later). Found and ambiguous do not change even if assemblies are added.
        var cacheKey = key.ToString();
        if (!_qualifiedCache.TryGetValue(cacheKey, out var resolved))
        {
            resolved = ResolveQualifiedCore(names, arities);
            if (resolved.Item1 != null || resolved.Item2)
            {
                _qualifiedCache.TryAdd(cacheKey, resolved);
            }
        }

        ambiguous = resolved.Item2;
        return resolved.Item1;
    }

    // C# names do not distinguish namespace and type separators (A.B.C is C in namespace A.B, or C nested in B of A, …), so try all candidate ways of separating.
    private (Type? Type, bool Ambiguous) ResolveQualifiedCore(IReadOnlyList<string> names, IReadOnlyList<int> arities)
    {
        Type? found = null;
        for (var namespaceLength = 0; namespaceLength < names.Count; namespaceLength++)
        {
            var clrName = new StringBuilder();
            for (var i = 0; i < names.Count; i++)
            {
                if (i > 0)
                {
                    clrName.Append(i <= namespaceLength ? '.' : '+');
                }

                clrName.Append(names[i]);
                if (i >= namespaceLength && arities[i] > 0)
                {
                    clrName.Append('`').Append(arities[i]);
                }
            }

            foreach (var assembly in _loadedAssemblies())
            {
                Type? type;
                try
                {
                    type = assembly.GetType(clrName.ToString(), throwOnError: false);
                }
#pragma warning disable RTD1801 // An unreadable assembly is excluded from the candidates (if it cannot be resolved, the caller puts it in the response as TypeUnresolved)
                catch
#pragma warning restore RTD1801
                {
                    continue;
                }

                // A facade (such as System.Runtime) returns the same type by forwarding, so count the same Type as one.
                if (type == null || type == found)
                {
                    continue;
                }

                if (found != null)
                {
                    return (null, true);
                }

                found = type;
            }
        }

        return (found, false);
    }

    private Type? ResolveCore(string clrTypeName)
    {
        try
        {
            // In place of an assembly that cannot be loaded, pass corlib provisionally, and search all loaded assemblies on the type side
            // (because Type.GetType does not proceed to type resolution if assembly resolution is null)
            var assemblyMissing = false;
            return Type.GetType(
                clrTypeName,
                assemblyName =>
                {
                    var assembly = ResolveAssembly(assemblyName);
                    if (assembly == null)
                    {
                        assemblyMissing = true;
                        return typeof(object).Assembly;
                    }

                    return assembly;
                },
                (assembly, typeName, ignoreCase) =>
                    assemblyMissing && assembly == typeof(object).Assembly
                        ? FindUniqueInLoadedAssemblies(typeName, ignoreCase)
                        : ResolveType(assembly, typeName, ignoreCase),
                throwOnError: false);
        }
#pragma warning disable RTD1801 // Errors in the type name and failures to load an assembly are treated as "cannot be resolved", and the caller puts it in the response as TypeUnresolved
        catch
#pragma warning restore RTD1801
        {
            // Normalize invalid type name syntax and assembly load failures to "cannot be resolved".
            return null;
        }
    }

    private Assembly? ResolveAssembly(AssemblyName assemblyName)
    {
        foreach (var assembly in _loadedAssemblies())
        {
            if (string.Equals(assembly.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase))
            {
                return assembly;
            }
        }

        return _loadAssembly(assemblyName);
    }

    private Type? FindUniqueInLoadedAssemblies(string typeName, bool ignoreCase)
    {
        Type? found = null;
        foreach (var assembly in _loadedAssemblies())
        {
            var type = assembly.GetType(typeName, throwOnError: false, ignoreCase: ignoreCase);
            if (type == null)
            {
                continue;
            }

            if (found != null)
            {
                return null;
            }

            found = type;
        }

        return found;
    }

    private static Assembly? LoadAssembly(AssemblyName assemblyName)
    {
        try
        {
            return Assembly.Load(assemblyName);
        }
#pragma warning disable RTD1801 // An unreadable assembly is treated as "does not exist", and type resolution puts it in the response as TypeUnresolved
        catch
#pragma warning restore RTD1801
        {
            return null;
        }
    }

    private static Type? ResolveType(Assembly? assembly, string typeName, bool ignoreCase)
    {
        return assembly != null
            ? assembly.GetType(typeName, throwOnError: false, ignoreCase: ignoreCase)
            : Type.GetType(typeName, throwOnError: false, ignoreCase: ignoreCase);
    }
}
