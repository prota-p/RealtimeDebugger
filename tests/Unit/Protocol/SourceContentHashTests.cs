using System.Text;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Tests.Unit.Protocol;

/// <summary>Pins the format of the source content hash (SHA-256 / lowercase hex) with a known vector.</summary>
public sealed class SourceContentHashTests
{
    [Fact]
    public void Compute_ShouldMatchKnownSha256Vector_InLowercaseHex()
    {
        // The official test vector of SHA-256("abc") (FIPS 180-2).
        Assert.Equal(
            "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
            SourceContentHash.Compute(Encoding.ASCII.GetBytes("abc")));
    }

    [Fact]
    public void Compute_ShouldHashRawBytes_IncludingBom()
    {
        var withoutBom = Encoding.UTF8.GetBytes("class C {}");
        var withBom = Encoding.UTF8.GetPreamble().Concat(withoutBom).ToArray();

        // The target is the raw bytes (including the BOM). Text is not normalized (to correspond 1:1 with the byte-identical copy in the snapshot).
        Assert.NotEqual(SourceContentHash.Compute(withoutBom), SourceContentHash.Compute(withBom));
    }
}
