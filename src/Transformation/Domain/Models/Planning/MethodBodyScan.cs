using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Transformation.Domain.Models.Planning;

/// <summary>Result of scanning the IL of a method body linearly once (no flow analysis).</summary>
/// <remarks>
/// Used to look up "the first assignment is before this statement" for Locals (stloc / ldloca of locals, stfld of fields),
/// the first use of an out parameter, the position of the base / this call of a ctor, and the instruction sequence for telling initializers apart.
/// Fields are held normalized to the FieldDefinition token even when accessed through an instance of a generic type (MemberRef).
/// </remarks>
[DomainRole(DomainRole.ValueObject)]
internal sealed class MethodBodyScan
{
    private readonly Dictionary<int, int> _firstLocalStore = [];
    private readonly Dictionary<int, int> _firstFieldStore = [];
    private readonly Dictionary<int, int> _firstArgumentUse = [];

    private MethodBodyScan()
    {
    }

    /// <summary>call instructions (offset and callee token).</summary>
    public List<(int Offset, int Token)> Calls { get; } = [];

    /// <summary>stfld instructions (offset and FieldDefinition token. Fields outside the own module are not included).</summary>
    public List<(int Offset, int FieldToken)> FieldStores { get; } = [];

    /// <summary>All instructions (offset and opcode. A 2-byte opcode is 0xFE00 | the second byte).</summary>
    public List<(int Offset, int Code)> Instructions { get; } = [];

    /// <summary>Whether all instructions in the IL range [start, end) are one of <paramref name="codes"/> (false if the range has no instructions).</summary>
    public bool OnlyOpcodesIn(int start, int end, params int[] codes)
    {
        var any = false;
        foreach (var (offset, code) in Instructions)
        {
            if (offset < start || offset >= end)
            {
                continue;
            }

            if (!codes.Contains(code))
            {
                return false;
            }

            any = true;
        }

        return any;
    }

    public static MethodBodyScan Of(MethodBodyBlock? body, MetadataReader metadata)
    {
        var scan = new MethodBodyScan();
        if (body is null)
        {
            return scan;
        }

        var reader = body.GetILReader();
        while (reader.RemainingBytes > 0)
        {
            var offset = reader.Offset;
            int code = reader.ReadByte();
            if (code == 0xFE)
            {
                code = 0xFE00 | reader.ReadByte();
            }

            scan.Instructions.Add((offset, code));
            switch (code)
            {
                case 0x0A: case 0x0B: case 0x0C: case 0x0D: // stloc.0-3
                    Keep(scan._firstLocalStore, code - 0x0A, offset);
                    break;
                case 0x13: case 0x12: // stloc.s / ldloca.s (passing as an out argument, struct initialization = equivalent to assignment)
                    Keep(scan._firstLocalStore, reader.ReadByte(), offset);
                    break;
                case 0xFE0E: case 0xFE0D: // stloc / ldloca
                    Keep(scan._firstLocalStore, reader.ReadUInt16(), offset);
                    break;
                case 0x02: case 0x03: case 0x04: case 0x05: // ldarg.0-3
                    Keep(scan._firstArgumentUse, code - 0x02, offset);
                    break;
                case 0x0E: case 0x0F: case 0x10: // ldarg.s / ldarga.s / starg.s
                    Keep(scan._firstArgumentUse, reader.ReadByte(), offset);
                    break;
                case 0xFE09: case 0xFE0A: case 0xFE0B: // ldarg / ldarga / starg
                    Keep(scan._firstArgumentUse, reader.ReadUInt16(), offset);
                    break;
                case 0x7D: // stfld
                    var field = NormalizeField(metadata, reader.ReadInt32());
                    if (field != 0)
                    {
                        Keep(scan._firstFieldStore, field, offset);
                        scan.FieldStores.Add((offset, field));
                    }

                    break;
                case 0x28: // call
                    scan.Calls.Add((offset, reader.ReadInt32()));
                    break;
                default:
                    SkipOperand(ref reader, code);
                    break;
            }
        }

        return scan;
    }

    /// <summary>First assignment to a local slot (int.MaxValue if there is none).</summary>
    public int FirstLocalStore(int slot) => _firstLocalStore.TryGetValue(slot, out var offset) ? offset : int.MaxValue;

    /// <summary>First stfld to a field (FieldDefinition token) (null if this method does not assign it).</summary>
    public int? FirstFieldStore(int fieldToken) => _firstFieldStore.TryGetValue(fieldToken, out var offset) ? offset : null;

    /// <summary>First use of an argument (ldarg number. this is 0 for an instance method) (int.MaxValue if there is none).</summary>
    public int FirstArgumentUse(int ordinal) => _firstArgumentUse.TryGetValue(ordinal, out var offset) ? offset : int.MaxValue;

    /// <summary>Converts a field reference token to the FieldDefinition token of the own module. 0 if outside the own module.</summary>
    public static int NormalizeField(MetadataReader metadata, int token)
    {
        var handle = MetadataTokens.EntityHandle(token);
        if (handle.Kind == HandleKind.FieldDefinition)
        {
            return token;
        }

        if (handle.Kind != HandleKind.MemberReference)
        {
            return 0;
        }

        var reference = metadata.GetMemberReference((MemberReferenceHandle)handle);
        var owner = reference.Parent;
        if (owner.Kind == HandleKind.TypeSpecification)
        {
            // Field of a generic type instance (GENERICINST + TypeDef)
            var blob = metadata.GetBlobReader(metadata.GetTypeSpecification((TypeSpecificationHandle)owner).Signature);
            if (blob.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance)
            {
                return 0;
            }

            blob.ReadCompressedInteger(); // CLASS / VALUETYPE
            owner = blob.ReadTypeHandle();
        }

        if (owner.Kind != HandleKind.TypeDefinition)
        {
            return 0;
        }

        var name = metadata.GetString(reference.Name);
        foreach (var fieldHandle in metadata.GetTypeDefinition((TypeDefinitionHandle)owner).GetFields())
        {
            if (metadata.GetString(metadata.GetFieldDefinition(fieldHandle).Name) == name)
            {
                return MetadataTokens.GetToken(fieldHandle);
            }
        }

        return 0;
    }

    private static void Keep(Dictionary<int, int> firsts, int key, int offset) => firsts.TryAdd(key, offset);

    private static void SkipOperand(ref BlobReader reader, int code)
    {
        switch (OperandSize(code))
        {
            case -1: // switch
                var count = reader.ReadInt32();
                reader.Offset += 4 * count;
                break;
            case var size:
                reader.Offset += size;
                break;
        }
    }

    /// <summary>Operand size in bytes according to the instruction table of ECMA-335 III (-1 for switch).</summary>
    internal static int OperandSize(int code) => code switch
    {
        // 1 byte: short branches (br.s to blt.un.s) / ldarg.s etc. / ldc.i4.s / unaligned.
        >= 0x2B and <= 0x37 => 1,
        0x0E or 0x0F or 0x10 or 0x11 or 0x12 or 0x13 or 0x1F or 0xDE or 0xFE12 or 0xFE19 => 1,
        // 2 bytes: ldarg / ldarga / starg / ldloc / ldloca / stloc
        >= 0xFE09 and <= 0xFE0E => 2,
        // 8 bytes: ldc.i8 / ldc.r8
        0x21 or 0x23 => 8,
        0x45 => -1,
        // 4 bytes: long branches, tokens, ldc.i4, ldc.r4, leave
        0x20 or 0x22 or 0x27 or 0x28 or 0x29 or 0x6F or 0x70 or 0x71 or 0x72 or 0x73 or 0x74 or 0x75 or 0x79
            or 0x7B or 0x7C or 0x7D or 0x7E or 0x7F or 0x80 or 0x81 or 0x8C or 0x8D or 0x8F or 0xA3 or 0xA4 or 0xA5
            or 0xC2 or 0xC6 or 0xD0 or 0xDD or 0xFE06 or 0xFE07 or 0xFE15 or 0xFE16 or 0xFE1C => 4,
        >= 0x38 and <= 0x44 => 4,
        _ => 0,
    };
}
