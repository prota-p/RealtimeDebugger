using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Transformation.Domain.Models.Planning;

/// <summary>Input of planning: the reader of a compiled assembly (DLL + portable PDB).</summary>
/// <remarks>Receives only byte arrays and does not open files (the ILPostProcessor of Unity also passes byte arrays).</remarks>
[DomainRole(DomainRole.ValueObject)]
internal sealed class CompiledAssembly : IDisposable
{
    private static readonly Guid StateMachineHoistedLocalScopesKind = new("6DA9A61E-F8C7-4874-BE62-68BC5630DF71");

    private readonly PEReader _peReader;
    private readonly MetadataReaderProvider _pdbProvider;
    private readonly Dictionary<MethodDefinitionHandle, MethodBodyScan> _scans = [];

    public CompiledAssembly(byte[] assemblyImage, byte[] pdbImage)
    {
        _peReader = new PEReader(ImmutableArray.Create(assemblyImage));
        _pdbProvider = MetadataReaderProvider.FromPortablePdbImage(ImmutableArray.Create(pdbImage));
        Metadata = _peReader.GetMetadataReader();
        Pdb = _pdbProvider.GetMetadataReader();
    }

    public MetadataReader Metadata { get; }

    public MetadataReader Pdb { get; }

    public MethodBodyBlock? Body(MethodDefinitionHandle method)
    {
        var definition = Metadata.GetMethodDefinition(method);
        return definition.RelativeVirtualAddress == 0 ? null : _peReader.GetMethodBody(definition.RelativeVirtualAddress);
    }

    public MethodBodyScan Scan(MethodDefinitionHandle method)
    {
        if (!_scans.TryGetValue(method, out var scan))
        {
            scan = MethodBodyScan.Of(Body(method), Metadata);
            _scans[method] = scan;
        }

        return scan;
    }

    public IEnumerable<SequencePoint> SequencePoints(MethodDefinitionHandle method)
    {
        var debug = Pdb.GetMethodDebugInformation(method);
        return debug.SequencePointsBlob.IsNil ? [] : debug.GetSequencePoints();
    }

    /// <summary>The kickoff method corresponding to MoveNext of a state machine (recorded in the PDB). nil if there is none.</summary>
    public MethodDefinitionHandle KickoffMethod(MethodDefinitionHandle moveNext) =>
        Pdb.GetMethodDebugInformation(moveNext).GetStateMachineKickoffMethod();

    /// <summary>Scopes of the hoisted locals of MoveNext (CDI). The position corresponds to N - 1 of the hoisted field `&lt;name&gt;5__N`.</summary>
    public IReadOnlyList<(int Start, int Length)> HoistedLocalScopes(MethodDefinitionHandle moveNext)
    {
        var scopes = new List<(int, int)>();
        foreach (var handle in Pdb.GetCustomDebugInformation(moveNext))
        {
            var information = Pdb.GetCustomDebugInformation(handle);
            if (Pdb.GetGuid(information.Kind) != StateMachineHoistedLocalScopesKind)
            {
                continue;
            }

            var blob = Pdb.GetBlobReader(information.Value);
            while (blob.RemainingBytes >= 8)
            {
                scopes.Add((blob.ReadInt32(), blob.ReadInt32()));
            }
        }

        return scopes;
    }

    public string DocumentPath(DocumentHandle document) => Pdb.GetString(Pdb.GetDocument(document).Name);

    /// <summary>Whether it is strong-name signed (rewriting breaks the signature).</summary>
    public bool IsStrongNameSigned =>
        _peReader.PEHeaders.CorHeader is { } header && (header.Flags & CorFlags.StrongNameSigned) != 0;

    /// <summary>Whether it has an embedded resource of that name (having an Instrumentation Map is the mark of being instrumented).</summary>
    public bool HasManifestResource(string name) =>
        Metadata.ManifestResources.Any(handle => Metadata.GetString(Metadata.GetManifestResource(handle).Name) == name);

    public void Dispose()
    {
        _pdbProvider.Dispose();
        _peReader.Dispose();
    }
}
