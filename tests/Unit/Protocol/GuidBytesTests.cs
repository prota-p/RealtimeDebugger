using Google.Protobuf;
using RealtimeDebugger.Protocol.Messages;

namespace RealtimeDebugger.Tests.Unit.Protocol;

public sealed class GuidBytesTests
{
    [Theory]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("01234567-89ab-cdef-0123-456789abcdef")]
    [InlineData("ffffffff-ffff-ffff-ffff-ffffffffffff")]
    [InlineData("80000000-8000-8000-8000-800000000000")]
    public void Read_ShouldRestoreGuid_WrittenByToByteArray(string text)
    {
        var guid = Guid.Parse(text);

        Assert.Equal(guid, GuidBytes.Read(ByteString.CopyFrom(guid.ToByteArray())));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    [InlineData(17)]
    public void Read_ShouldThrow_WhenNot16Bytes(int length)
    {
        Assert.Throws<ArgumentException>(() => GuidBytes.Read(ByteString.CopyFrom(new byte[length])));
    }
}
