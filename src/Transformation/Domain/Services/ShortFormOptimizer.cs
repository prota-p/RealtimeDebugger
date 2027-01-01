using Mono.Cecil;
using Mono.Cecil.Cil;
using RealtimeDebugger.Governance;
using CecilMethodBody = Mono.Cecil.Cil.MethodBody;

namespace RealtimeDebugger.Transformation.Domain.Services;

/// <summary>Puts the instructions of a method body back into their short forms after weaving, and fixes the offsets.</summary>
/// <remarks>Cecil's <c>OptimizeMacros</c> recomputes the offsets of the whole body for every branch it shortens. Here they are computed once per pass.</remarks>
[DomainRole(DomainRole.DomainService)]
internal static class ShortFormOptimizer
{
    private const int LongOperandSize = 4;

    public static void Optimize(CecilMethodBody body)
    {
        foreach (var instruction in body.Instructions)
        {
            ShortenOperand(body, instruction);
        }

        // Shortening only brings instructions closer, so a branch that fits now still fits after the others shrink (and can bring another one into range)
        bool shortened;
        do
        {
            ComputeOffsets(body);
            shortened = false;
            foreach (var instruction in body.Instructions)
            {
                if (instruction.OpCode.OperandType == OperandType.InlineBrTarget
                    && ShortBranch(instruction.OpCode.Code) is { } shortForm
                    && FitsShortForm(DistanceWhenShort(instruction)))
                {
                    instruction.OpCode = shortForm;
                    shortened = true;
                }
            }
        }
        while (shortened);

        // A short branch that does not reach its target would be written as a jump to somewhere else, so stop here
        foreach (var instruction in body.Instructions)
        {
            if (instruction.OpCode.OperandType == OperandType.ShortInlineBrTarget && !FitsShortForm(Distance(instruction, operandSize: 1)))
            {
                throw new InvalidOperationException(
                    $"Short branch at IL_{instruction.Offset:x4} of '{body.Method.FullName}' does not reach its target.");
            }
        }
    }

    private static void ComputeOffsets(CecilMethodBody body)
    {
        var offset = 0;
        foreach (var instruction in body.Instructions)
        {
            instruction.Offset = offset;
            offset += instruction.GetSize();
        }
    }

    /// <summary>Distance from the end of the branch instruction to its target (what the operand encodes).</summary>
    private static int Distance(Instruction branch, int operandSize) =>
        ((Instruction)branch.Operand).Offset - (branch.Offset + branch.OpCode.Size + operandSize);

    /// <summary>Distance the branch would have in the short form: a target after the branch moves closer together with the end of the branch, a target before it does not move.</summary>
    private static int DistanceWhenShort(Instruction branch) =>
        Distance(branch, ((Instruction)branch.Operand).Offset > branch.Offset ? LongOperandSize : 1);

    private static bool FitsShortForm(int distance) => distance is >= sbyte.MinValue and <= sbyte.MaxValue;

    private static OpCode? ShortBranch(Code code) => code switch
    {
        Code.Br => OpCodes.Br_S,
        Code.Brfalse => OpCodes.Brfalse_S,
        Code.Brtrue => OpCodes.Brtrue_S,
        Code.Beq => OpCodes.Beq_S,
        Code.Bge => OpCodes.Bge_S,
        Code.Bgt => OpCodes.Bgt_S,
        Code.Ble => OpCodes.Ble_S,
        Code.Blt => OpCodes.Blt_S,
        Code.Bne_Un => OpCodes.Bne_Un_S,
        Code.Bge_Un => OpCodes.Bge_Un_S,
        Code.Bgt_Un => OpCodes.Bgt_Un_S,
        Code.Ble_Un => OpCodes.Ble_Un_S,
        Code.Blt_Un => OpCodes.Blt_Un_S,
        Code.Leave => OpCodes.Leave_S,
        _ => null,
    };

    private static void ShortenOperand(CecilMethodBody body, Instruction instruction)
    {
        switch (instruction.OpCode.Code)
        {
            case Code.Ldarg:
                Shorten(instruction, ArgumentIndex(body, instruction), [OpCodes.Ldarg_0, OpCodes.Ldarg_1, OpCodes.Ldarg_2, OpCodes.Ldarg_3], OpCodes.Ldarg_S);
                break;
            case Code.Ldarga:
                Shorten(instruction, ArgumentIndex(body, instruction), [], OpCodes.Ldarga_S);
                break;
            case Code.Starg:
                Shorten(instruction, ArgumentIndex(body, instruction), [], OpCodes.Starg_S);
                break;
            case Code.Ldloc:
                Shorten(instruction, ((VariableDefinition)instruction.Operand).Index, [OpCodes.Ldloc_0, OpCodes.Ldloc_1, OpCodes.Ldloc_2, OpCodes.Ldloc_3], OpCodes.Ldloc_S);
                break;
            case Code.Stloc:
                Shorten(instruction, ((VariableDefinition)instruction.Operand).Index, [OpCodes.Stloc_0, OpCodes.Stloc_1, OpCodes.Stloc_2, OpCodes.Stloc_3], OpCodes.Stloc_S);
                break;
            case Code.Ldloca:
                Shorten(instruction, ((VariableDefinition)instruction.Operand).Index, [], OpCodes.Ldloca_S);
                break;
            case Code.Ldc_I4:
                ShortenConstant(instruction, (int)instruction.Operand);
                break;
        }
    }

    private static void Shorten(Instruction instruction, int index, ReadOnlySpan<OpCode> withoutOperand, OpCode oneByteOperand)
    {
        if (index < withoutOperand.Length)
        {
            instruction.OpCode = withoutOperand[index];
            instruction.Operand = null;
        }
        else if (index <= byte.MaxValue)
        {
            instruction.OpCode = oneByteOperand;
        }
    }

    private static void ShortenConstant(Instruction instruction, int value)
    {
        ReadOnlySpan<OpCode> withoutOperand =
        [
            OpCodes.Ldc_I4_M1, OpCodes.Ldc_I4_0, OpCodes.Ldc_I4_1, OpCodes.Ldc_I4_2, OpCodes.Ldc_I4_3,
            OpCodes.Ldc_I4_4, OpCodes.Ldc_I4_5, OpCodes.Ldc_I4_6, OpCodes.Ldc_I4_7, OpCodes.Ldc_I4_8,
        ];
        if (value >= -1 && value <= 8)
        {
            instruction.OpCode = withoutOperand[value + 1];
            instruction.Operand = null;
        }
        else if (value is >= sbyte.MinValue and <= sbyte.MaxValue)
        {
            instruction.OpCode = OpCodes.Ldc_I4_S;
            instruction.Operand = (sbyte)value;
        }
    }

    /// <summary><c>this</c> is argument 0 of an instance method.</summary>
    private static int ArgumentIndex(CecilMethodBody body, Instruction instruction)
    {
        var parameter = (ParameterDefinition)instruction.Operand;
        if (parameter == body.ThisParameter)
        {
            return 0;
        }

        return body.Method.HasThis ? parameter.Index + 1 : parameter.Index;
    }
}
