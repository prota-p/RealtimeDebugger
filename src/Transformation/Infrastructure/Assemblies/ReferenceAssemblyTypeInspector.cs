using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using RealtimeDebugger.Transformation.Domain.Services;

namespace RealtimeDebugger.Transformation.Infrastructure.Assemblies;

/// <remarks>
/// Opens only the assemblies for which a value type variable appeared (lazy). Follows type forwarding (ExportedType. Implementation assemblies and the netstandard facade).
/// </remarks>
internal sealed class ReferenceAssemblyTypeInspector(IReadOnlyList<string> referencePaths) : IReferencedTypeInspector, IDisposable
{
    private const int MaxForwardingDepth = 8;

    private readonly Dictionary<string, string> _pathsByName = referencePaths
        .GroupBy(path => Path.GetFileNameWithoutExtension(path), StringComparer.OrdinalIgnoreCase)
        .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, PEReader?> _readers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string, string), bool?> _answers = [];

    public bool? IsByRefLike(string assemblyName, string fullName)
    {
        if (!_answers.TryGetValue((assemblyName, fullName), out var answer))
        {
            answer = Inspect(assemblyName, fullName, depth: 0);
            _answers[(assemblyName, fullName)] = answer;
        }

        return answer;
    }

    private bool? Inspect(string assemblyName, string fullName, int depth)
    {
        if (depth > MaxForwardingDepth || Open(assemblyName) is not { } reader)
        {
            return null;
        }

        var metadata = reader.GetMetadataReader();
        foreach (var handle in metadata.TypeDefinitions)
        {
            if (SignatureTypeDecoder.DefinitionFullName(metadata, handle) == fullName)
            {
                return InstrumentationPlanner.HasAttribute(metadata, metadata.GetTypeDefinition(handle).GetCustomAttributes(), "IsByRefLikeAttribute");
            }
        }

        var outermost = fullName.Split('+')[0];
        foreach (var handle in metadata.ExportedTypes)
        {
            var exported = metadata.GetExportedType(handle);
            var ns = metadata.GetString(exported.Namespace);
            var name = metadata.GetString(exported.Name);
            if ((ns.Length == 0 ? name : $"{ns}.{name}") == outermost && exported.Implementation.Kind == HandleKind.AssemblyReference)
            {
                var target = metadata.GetString(metadata.GetAssemblyReference((AssemblyReferenceHandle)exported.Implementation).Name);
                return Inspect(target, fullName, depth + 1);
            }
        }

        return null;
    }

    private PEReader? Open(string assemblyName)
    {
        if (!_readers.TryGetValue(assemblyName, out var reader))
        {
            reader = _pathsByName.TryGetValue(assemblyName, out var path) && File.Exists(path)
                ? new PEReader(File.OpenRead(path))
                : null;
            _readers[assemblyName] = reader;
        }

        return reader;
    }

    public void Dispose()
    {
        foreach (var reader in _readers.Values)
        {
            reader?.Dispose();
        }
    }
}
