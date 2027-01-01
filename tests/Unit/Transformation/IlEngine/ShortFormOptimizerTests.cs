using Mono.Cecil;
using Mono.Cecil.Cil;
using RealtimeDebugger.Transformation.Domain.Services;

namespace RealtimeDebugger.Tests.Unit.Transformation.IlEngine;

/// <summary>The short forms after weaving: a branch becomes short exactly when its target is within a signed byte, counted from the end of the branch.</summary>
public sealed class ShortFormOptimizerTests
{
    [Theory]
    [InlineData(127, true)]
    [InlineData(128, false)]
    public void Optimize_ShouldShortenForwardBranch_OnlyWhenTargetIsWithin127Bytes(int bytesBetween, bool expectShort)
    {
        var (body, il) = NewBody();
        var target = il.Create(OpCodes.Ret);
        var branch = il.Create(OpCodes.Br, target);
        il.Append(branch);
        AppendNops(il, bytesBetween);
        il.Append(target);

        ShortFormOptimizer.Optimize(body);

        Assert.Equal(expectShort ? OpCodes.Br_S : OpCodes.Br, branch.OpCode);
        Assert.Equal(bytesBetween, target.Offset - (branch.Offset + branch.GetSize()));
    }

    [Theory]
    [InlineData(126, true)]
    [InlineData(127, false)]
    public void Optimize_ShouldShortenBackwardBranch_OnlyWhenTargetIsWithin128Bytes(int bytesBetween, bool expectShort)
    {
        var (body, il) = NewBody();
        var target = il.Create(OpCodes.Nop);
        var branch = il.Create(OpCodes.Brtrue, target);
        il.Append(il.Create(OpCodes.Ldc_I4, 0));
        il.Append(target);
        AppendNops(il, bytesBetween - 1);
        il.Append(branch);
        il.Append(il.Create(OpCodes.Ret));

        ShortFormOptimizer.Optimize(body);

        // From the end of a short branch (2 bytes) back over the bytes between: -(bytesBetween + 2) must be >= -128
        Assert.Equal(expectShort ? OpCodes.Brtrue_S : OpCodes.Brtrue, branch.OpCode);
    }

    [Fact]
    public void Optimize_ShouldShortenBranch_WhenAnotherBranchInsideItBecomesShort()
    {
        var (body, il) = NewBody();
        var end = il.Create(OpCodes.Ret);
        var innerTarget = il.Create(OpCodes.Nop);
        var outer = il.Create(OpCodes.Br, end);
        var inner = il.Create(OpCodes.Br, innerTarget);
        il.Append(outer);
        AppendNops(il, 122);
        // In the long form the inner branch is 5 bytes: 122 + 5 + 1 = 128 between, out of reach. In the short form it is 2 bytes: 125, within reach
        il.Append(inner);
        il.Append(innerTarget);
        il.Append(end);

        ShortFormOptimizer.Optimize(body);

        Assert.Equal(OpCodes.Br_S, inner.OpCode);
        Assert.Equal(OpCodes.Br_S, outer.OpCode);
    }

    [Fact]
    public void Optimize_ShouldUseShortFormsOfLocalsArgumentsAndConstants()
    {
        var (body, il) = NewBody();
        var module = body.Method.Module;
        for (var index = 0; index < 300; index++)
        {
            body.Variables.Add(new VariableDefinition(module.TypeSystem.Int32));
        }

        var first = il.Create(OpCodes.Ldloc, body.Variables[1]);
        var oneByte = il.Create(OpCodes.Stloc, body.Variables[255]);
        var twoBytes = il.Create(OpCodes.Ldloc, body.Variables[256]);
        var argument = il.Create(OpCodes.Ldarg, body.Method.Parameters[0]);
        var small = il.Create(OpCodes.Ldc_I4, 8);
        var signedByte = il.Create(OpCodes.Ldc_I4, -128);
        var large = il.Create(OpCodes.Ldc_I4, 128);
        foreach (var instruction in new[] { first, oneByte, twoBytes, argument, small, signedByte, large })
        {
            il.Append(instruction);
        }

        il.Append(il.Create(OpCodes.Ret));

        ShortFormOptimizer.Optimize(body);

        Assert.Equal(OpCodes.Ldloc_1, first.OpCode);
        Assert.Equal(OpCodes.Stloc_S, oneByte.OpCode);
        Assert.Equal(OpCodes.Ldloc, twoBytes.OpCode);
        // A static method: the first parameter is argument 0
        Assert.Equal(OpCodes.Ldarg_0, argument.OpCode);
        Assert.Equal(OpCodes.Ldc_I4_8, small.OpCode);
        Assert.Equal(OpCodes.Ldc_I4_S, signedByte.OpCode);
        Assert.Equal((sbyte)-128, signedByte.Operand);
        Assert.Equal(OpCodes.Ldc_I4, large.OpCode);
    }

    private static (MethodBody Body, ILProcessor Il) NewBody()
    {
        var module = ModuleDefinition.CreateModule("ShortForms", ModuleKind.Dll);
        var type = new TypeDefinition("", "Holder", TypeAttributes.Class | TypeAttributes.Public, module.TypeSystem.Object);
        module.Types.Add(type);
        var method = new MethodDefinition("Run", MethodAttributes.Public | MethodAttributes.Static, module.TypeSystem.Void);
        method.Parameters.Add(new ParameterDefinition("value", ParameterAttributes.None, module.TypeSystem.Int32));
        type.Methods.Add(method);
        return (method.Body, method.Body.GetILProcessor());
    }

    private static void AppendNops(ILProcessor il, int count)
    {
        for (var index = 0; index < count; index++)
        {
            il.Append(il.Create(OpCodes.Nop));
        }
    }
}
