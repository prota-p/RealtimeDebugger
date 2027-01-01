using Mono.Cecil;
using Mono.Cecil.Cil;
using RealtimeDebugger.Transformation.Domain.Services;

namespace RealtimeDebugger.Tests.Unit.Transformation.IlEngine;

/// <summary>Insertions by relinking: the instruction list keeps the order as of the last commit until <see cref="InstructionChain.Commit"/> rebuilds it.</summary>
public sealed class InstructionChainTests
{
    [Fact]
    public void Commit_ShouldRebuildTheList_InTheOrderOfTheInsertions()
    {
        var (body, il) = NewBody();
        var load = il.Create(OpCodes.Ldc_I4, 1);
        var pop = il.Create(OpCodes.Pop);
        var ret = il.Create(OpCodes.Ret);
        il.Append(load);
        il.Append(pop);
        il.Append(ret);

        var beforeFirst = il.Create(OpCodes.Nop);
        var beforePop = il.Create(OpCodes.Dup);
        var afterPop = il.Create(OpCodes.Pop);
        var atEnd = il.Create(OpCodes.Ret);
        InstructionChain.InsertBefore(load, beforeFirst);
        InstructionChain.InsertBefore(pop, beforePop);
        InstructionChain.InsertAfter(pop, afterPop);
        InstructionChain.Append(body, atEnd);

        Assert.Equal(new[] { load, pop, ret }, body.Instructions);
        Assert.Same(beforeFirst, InstructionChain.First(body));

        InstructionChain.Commit(body);

        Assert.Equal(new[] { beforeFirst, load, beforePop, pop, afterPop, ret, atEnd }, body.Instructions);
        Assert.Null(body.Instructions[0].Previous);
        Assert.Null(body.Instructions[^1].Next);
        for (var index = 1; index < body.Instructions.Count; index++)
        {
            Assert.Same(body.Instructions[index - 1], body.Instructions[index].Previous);
            Assert.Same(body.Instructions[index], body.Instructions[index - 1].Next);
        }
    }

    [Fact]
    public void Commit_ShouldKeepTheList_WhenNothingWasInserted()
    {
        var (body, il) = NewBody();
        var ret = il.Create(OpCodes.Ret);
        il.Append(ret);

        InstructionChain.Commit(body);

        Assert.Equal(new[] { ret }, body.Instructions);
    }

    private static (MethodBody Body, ILProcessor Il) NewBody()
    {
        var module = ModuleDefinition.CreateModule("Chain", ModuleKind.Dll);
        var type = new TypeDefinition("", "Holder", TypeAttributes.Class | TypeAttributes.Public, module.TypeSystem.Object);
        module.Types.Add(type);
        var method = new MethodDefinition("Run", MethodAttributes.Public | MethodAttributes.Static, module.TypeSystem.Void);
        type.Methods.Add(method);
        return (method.Body, method.Body.GetILProcessor());
    }
}
