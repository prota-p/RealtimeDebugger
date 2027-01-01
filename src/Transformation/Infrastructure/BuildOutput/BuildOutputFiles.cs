namespace RealtimeDebugger.Transformation.Infrastructure.BuildOutput;

/// <summary>Reading and writing of the intermediate build output (DLL / PDB / reference list).</summary>
internal static class BuildOutputFiles
{
    // A portable PDB is ECMA-335 metadata itself, and starts with the metadata signature "BSJB". A Windows PDB (MSF) starts with a different signature
    private static ReadOnlySpan<byte> PortablePdbSignature => "BSJB"u8;

    /// <summary>Reads a portable PDB. null if there is no file (DebugType is embedded / none) or it is not portable.</summary>
    public static byte[]? ReadPortablePdb(string pdbPath)
    {
        if (!File.Exists(pdbPath))
        {
            return null;
        }

        var image = File.ReadAllBytes(pdbPath);
        return image.AsSpan().StartsWith(PortablePdbSignature) ? image : null;
    }

    /// <summary>Reference list written by the MSBuild targets (one path per line).</summary>
    public static IReadOnlyList<string> ReadReferenceList(string referenceListPath) =>
        [.. File.ReadAllLines(referenceListPath).Where(line => !string.IsNullOrWhiteSpace(line)).Select(line => line.Trim())];

    /// <summary>Replaces a file in place (written next to it and then swapped in. A half-written DLL is never passed to the later copy).</summary>
    public static void ReplaceInPlace(string path, byte[] content)
    {
        var temporary = path + ".rtdg.tmp";
        File.WriteAllBytes(temporary, content);
        File.Move(temporary, path, overwrite: true);
    }
}
