using System.Security.Cryptography;
using System.Text;

namespace RealtimeDebugger.Protocol.InstrumentationMap;

/// <summary>Single owner of the source content hash format (SHA-256 / lowercase hex).</summary>
/// <remarks>
/// The writer is Transformation (bakes it into <see cref="FileMapping"/> at build time);
/// the reader is Observation (detects drift from the current disk). The input is **the raw bytes of the file** (including the BOM and line endings;
/// the snapshot is written as a byte-identical copy, so one hash verifies both the original and the snapshot).
/// </remarks>
public static class SourceContentHash
{
    public static string Compute(byte[] content)
    {
        using var sha256 = SHA256.Create();
        var hash = sha256.ComputeHash(content);

        var builder = new StringBuilder(hash.Length * 2);
        foreach (var value in hash)
        {
            builder.Append(value.ToString("x2"));
        }

        return builder.ToString();
    }
}
