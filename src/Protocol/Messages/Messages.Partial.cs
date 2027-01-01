using System;
using Google.Protobuf;

namespace RealtimeDebugger.Protocol.Messages;

// Adjustments that make the protobuf-generated types work as the wire contract of Protocol (adding the marker, and typed accessors that bridge to the wire representation).
// For why the generated types are used as message DTOs as is, without an interface per message, see protocol.md「データシリアライゼーション」.
// Types carried in the oneof of Envelope get IProtocolMessage. When adding a message to the proto, add a partial here (ProtobufEnvelopeCodec detects a forgotten one with an exception).

/// <summary>Adds typed accessors to the generated <see cref="ProcessRegistrationMessage"/>.</summary>
public sealed partial class ProcessRegistrationMessage : IProtocolMessage
{
    /// <summary>Accessor for handling the start time of the run (UNIX milliseconds) as a DateTimeOffset. null if the field is absent or out of range (the receiver rejects the registration).</summary>
    public DateTimeOffset? RunStartedAt
    {
        get => HasRunStartedUnixMs && RunStartedUnixMs is >= MinUnixTimeMilliseconds and <= MaxUnixTimeMilliseconds
            ? DateTimeOffset.FromUnixTimeMilliseconds(RunStartedUnixMs)
            : null;
        set
        {
            if (value is { } runStartedAt)
            {
                RunStartedUnixMs = runStartedAt.ToUnixTimeMilliseconds();
            }
            else
            {
                ClearRunStartedUnixMs();
            }
        }
    }

    // The range that DateTimeOffset.FromUnixTimeMilliseconds accepts (0001-01-01 to 9999-12-31).
    private const long MinUnixTimeMilliseconds = -62_135_596_800_000;
    private const long MaxUnixTimeMilliseconds = 253_402_300_799_999;

    /// <summary>The pid. null on platforms where it cannot be read (WebAssembly).</summary>
    public int? ProcessIdOrNull
    {
        get => HasProcessId ? ProcessId : null;
        set
        {
            if (value is { } processId)
            {
                ProcessId = processId;
            }
            else
            {
                ClearProcessId();
            }
        }
    }

    /// <summary>Accessor for handling the RunId bytes as a Guid. Unset (empty bytes) reads as Guid.Empty (for the receiver to check that it is missing).</summary>
    public Guid RunIdGuid
    {
        get => RunId.IsEmpty ? Guid.Empty : GuidBytes.Read(RunId);
        set => RunId = ByteString.CopyFrom(value.ToByteArray());
    }
}

/// <summary>Adds typed accessors to the generated <see cref="ProjectRegistrationMessage"/>.</summary>
public sealed partial class ProjectRegistrationMessage : IProtocolMessage
{
    /// <summary>Whether BuildId has a length that can be read as a Guid (16 bytes). Used to decide to discard records from a broken peer without throwing.</summary>
    public bool HasValidBuildId => BuildId.Length == 16;

    /// <summary>Accessor for handling the BuildId bytes as a Guid.</summary>
    public Guid BuildIdGuid
    {
        get => GuidBytes.Read(BuildId);
        set => BuildId = ByteString.CopyFrom(value.ToByteArray());
    }

    /// <summary>Bytes of the gzipped Map (0 bytes if empty).</summary>
    public byte[] InstrumentationMapBytes
    {
        get => InstrumentationMap.ToByteArray();
        set => InstrumentationMap = ByteString.CopyFrom(value);
    }

    /// <summary>The zip of the source. null means that it did not arrive (when reading) / that it is not included (when writing).</summary>
    public byte[]? SourceSnapshotBytes
    {
        get => SourceSnapshot.IsEmpty ? null : SourceSnapshot.ToByteArray();
        set => SourceSnapshot = value is null ? ByteString.Empty : ByteString.CopyFrom(value);
    }
}

public sealed partial class ObservationTickMessage : IProtocolMessage
{
}

public sealed partial class RunEndMessage : IProtocolMessage
{
}

public sealed partial class ObservationConfigurationMessage : IProtocolMessage
{
}

/// <summary>Adds typed accessors to the generated <see cref="ObservationConfigurationAppliedMessage"/>.</summary>
public sealed partial class ObservationConfigurationAppliedMessage : IProtocolMessage
{
    /// <summary>Accessor for handling the BuildId bytes as a Guid.</summary>
    public Guid BuildIdGuid
    {
        get => GuidBytes.Read(BuildId);
        set => BuildId = ByteString.CopyFrom(value.ToByteArray());
    }
}

/// <summary>Adds typed accessors to the generated <see cref="ProjectCaptureTime"/>.</summary>
public sealed partial class ProjectCaptureTime
{
    /// <summary>Whether BuildId has a length that can be read as a Guid (16 bytes).</summary>
    public bool HasValidBuildId => BuildId.Length == 16;

    /// <summary>Accessor for handling the BuildId bytes as a Guid.</summary>
    public Guid BuildIdGuid
    {
        get => GuidBytes.Read(BuildId);
        set => BuildId = ByteString.CopyFrom(value.ToByteArray());
    }
}

/// <summary>Adds typed accessors to the generated <see cref="InspectRequestMessage"/>.</summary>
public sealed partial class InspectRequestMessage : IProtocolMessage
{
    /// <summary>Accessor for handling the BuildId bytes as a Guid.</summary>
    public Guid BuildIdGuid
    {
        get => GuidBytes.Read(BuildId);
        set => BuildId = ByteString.CopyFrom(value.ToByteArray());
    }
}

/// <summary>Adds typed accessors to the generated <see cref="InspectResponseMessage"/>.</summary>
public sealed partial class InspectResponseMessage : IProtocolMessage
{
    /// <summary>Accessor for handling the BuildId bytes as a Guid.</summary>
    public Guid BuildIdGuid
    {
        get => GuidBytes.Read(BuildId);
        set => BuildId = ByteString.CopyFrom(value.ToByteArray());
    }
}

/// <summary>Adds typed accessors to the generated <see cref="TraceEvent"/>.</summary>
public sealed partial class TraceEvent
{
    /// <summary>Whether BuildId has a length that can be read as a Guid (16 bytes). Used to decide to discard records from a broken peer without throwing.</summary>
    public bool HasValidBuildId => BuildId.Length == 16;

    /// <summary>Accessor for handling the BuildId bytes as a Guid.</summary>
    public Guid BuildIdGuid
    {
        get => GuidBytes.Read(BuildId);
        set => BuildId = ByteString.CopyFrom(value.ToByteArray());
    }
}

/// <summary>Adds typed accessors to the generated <see cref="ExecutionNode"/>.</summary>
public sealed partial class ExecutionNode
{
    /// <summary>Width (in ticks) of the interval for resending nodes. When the interval changes, the debuggee includes the nodes that hits point to once more, together with their ancestors. If the receiver keeps nodes for the window length plus this width, it does not lose the node of any hit in the window.</summary>
    /// <remarks>With 1, all ancestors are included in every tick that has a hit. The measurements behind this value are in inspect-and-waitpoint.md「Execution Node の実行時の構造」.</remarks>
    public const ulong ResendIntervalTicks = 10;

    /// <summary>Whether BuildId has a length that can be read as a Guid (16 bytes). Used to decide to discard records from a broken peer without throwing.</summary>
    public bool HasValidBuildId => BuildId.Length == 16;

    /// <summary>Accessor for handling the BuildId bytes as a Guid.</summary>
    public Guid BuildIdGuid
    {
        get => GuidBytes.Read(BuildId);
        set => BuildId = ByteString.CopyFrom(value.ToByteArray());
    }
}

/// <summary>Adds typed accessors to the generated <see cref="StoppedThread"/>.</summary>
public sealed partial class StoppedThread
{
    /// <summary>Whether BuildId has a length that can be read as a Guid (16 bytes). Used to decide to discard records from a broken peer without throwing.</summary>
    public bool HasValidBuildId => BuildId.Length == 16;

    /// <summary>Accessor for handling the BuildId bytes as a Guid.</summary>
    public Guid BuildIdGuid
    {
        get => GuidBytes.Read(BuildId);
        set => BuildId = ByteString.CopyFrom(value.ToByteArray());
    }
}

/// <summary>Adds typed accessors to the generated <see cref="SourceLoss"/>.</summary>
public sealed partial class SourceLoss
{
    /// <summary>Whether BuildId has a length that can be read as a Guid (16 bytes). Used to decide to discard records from a broken peer without throwing.</summary>
    public bool HasValidBuildId => BuildId.Length == 16;

    /// <summary>Accessor for handling the BuildId bytes as a Guid.</summary>
    public Guid BuildIdGuid
    {
        get => GuidBytes.Read(BuildId);
        set => BuildId = ByteString.CopyFrom(value.ToByteArray());
    }
}

/// <summary>Adds typed accessors to the generated <see cref="ProjectExecutionActivitySnapshot"/>.</summary>
public sealed partial class ProjectExecutionActivitySnapshot
{
    /// <summary>Whether BuildId has a length that can be read as a Guid (16 bytes). Used to decide to discard records from a broken peer without throwing.</summary>
    public bool HasValidBuildId => BuildId.Length == 16;

    /// <summary>Accessor for handling the BuildId bytes as a Guid.</summary>
    public Guid BuildIdGuid
    {
        get => GuidBytes.Read(BuildId);
        set => BuildId = ByteString.CopyFrom(value.ToByteArray());
    }
}

/// <summary>Adds typed accessors to the generated <see cref="ProjectObservationConfigurationSnapshot"/>.</summary>
public sealed partial class ProjectObservationConfigurationSnapshot
{
    /// <summary>Accessor for handling the BuildId bytes as a Guid.</summary>
    public Guid BuildIdGuid
    {
        get => GuidBytes.Read(BuildId);
        set => BuildId = ByteString.CopyFrom(value.ToByteArray());
    }
}

/// <summary>Converts the 16 bytes on the wire back to a Guid (same order as <see cref="Guid.ToByteArray"/>).</summary>
internal static class GuidBytes
{
    // netstandard2.0 has no Guid constructor that takes a Span. Copying with ToByteArray would allocate on every read, so build it from the byte order (the first three are little endian).
    public static Guid Read(ByteString bytes)
    {
        var b = bytes.Span;
        if (b.Length != 16) throw new ArgumentException($"A Guid needs 16 bytes, but got {b.Length}.", nameof(bytes));
        return new Guid(
            b[0] | b[1] << 8 | b[2] << 16 | b[3] << 24,
            (short)(b[4] | b[5] << 8),
            (short)(b[6] | b[7] << 8),
            b[8], b[9], b[10], b[11], b[12], b[13], b[14], b[15]);
    }
}
