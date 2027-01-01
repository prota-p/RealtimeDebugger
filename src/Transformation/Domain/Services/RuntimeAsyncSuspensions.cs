using Mono.Cecil;
using Mono.Cecil.Cil;
using RealtimeDebugger.Governance;
using CecilMethodBody = Mono.Cecil.Cil.MethodBody;

namespace RealtimeDebugger.Transformation.Domain.Services;

/// <summary>Restores and swaps the current Execution Node before and after the suspension markers and at the start of handlers in a runtime async method (for the form and the reason, see the runtime async item of code-transformation.md「コード変換方式」).</summary>
[DomainRole(DomainRole.DomainService)]
internal static class RuntimeAsyncSuspensions
{
    private const string AsyncHelpersTypeName = "System.Runtime.CompilerServices.AsyncHelpers";

    /// <param name="wrapHandler">finally of the wrap (no swap is inserted at its start).</param>
    public static void Weave(
        MethodDefinition method,
        VariableDefinition token,
        ExceptionHandler wrapHandler,
        MethodReference exitExecutionNode,
        ResumeCall resume)
    {
        var body = method.Body;
        var markers = body.Instructions.Where(IsSuspensionMarker).ToList();
        if (markers.Count == 0)
        {
            return;
        }

        var il = body.GetILProcessor();
        var targeted = TargetedInstructions(body);
        // Marker → start of the exit inserted before it
        var exitStarts = new Dictionary<Instruction, Instruction>();
        foreach (var marker in markers)
        {
            var join = InsertResume(il, marker.Next, resume);
            if (CanSplitPaths(marker, targeted))
            {
                InsertTwoPaths(il, marker, join, token, exitExecutionNode);
            }
            else
            {
                exitStarts.Add(marker, InsertExitBefore(il, marker, token, exitExecutionNode));
            }
        }

        // Our own branch that jumps to the marker is among the inserted instructions, so it is not retargeted
        ProbeWeaver.RetargetBranches(body, exitStarts);

        foreach (var handler in body.ExceptionHandlers.Where(handler => handler != wrapHandler).ToList())
        {
            ResumeAtHandlerStart(body, il, handler.HandlerStart, token, resume);
            if (handler.FilterStart != null)
            {
                ResumeAtHandlerStart(body, il, handler.FilterStart, token, resume);
            }
        }

        InstructionChain.Commit(body);
    }

    /// <summary>Material for making <c>token = ResumeExecutionNode(ref own, entry statement, registration type)</c>.</summary>
    public sealed record ResumeCall(VariableDefinition Token, VariableDefinition OwnNode, int EntryStatementId, FieldReference Instance, MethodReference Method)
    {
        public Instruction[] Create(ILProcessor il) =>
        [
            il.Create(OpCodes.Ldloca, OwnNode),
            il.Create(OpCodes.Ldc_I4, EntryStatementId),
            il.Create(OpCodes.Ldsfld, Instance),
            il.Create(OpCodes.Call, Method),
            il.Create(OpCodes.Stloc, Token),
        ];
    }

    private static bool IsSuspensionMarker(Instruction instruction) =>
        instruction.OpCode == OpCodes.Call
        && instruction.Operand is MethodReference callee
        && callee.DeclaringType.FullName == AsyncHelpersTypeName
        && callee.Name is "Await" or "AwaitAwaiter" or "UnsafeAwaitAwaiter";

    /// <remarks>Branches that point to <paramref name="next"/> are not retargeted (branches joining from other paths have not passed the marker).</remarks>
    private static Instruction InsertResume(ILProcessor il, Instruction next, ResumeCall resume)
    {
        var call = resume.Create(il);
        foreach (var instruction in call)
        {
            InstructionChain.InsertBefore(next, instruction);
        }

        return call[0];
    }

    private static bool CanSplitPaths(Instruction marker, HashSet<Instruction> targeted)
    {
        var call = marker.Previous;
        return ((MethodReference)marker.Operand).Name == "Await"
            && call != null
            && (call.OpCode == OpCodes.Call || call.OpCode == OpCodes.Callvirt)
            && call.Previous?.OpCode.OpCodeType != OpCodeType.Prefix
            && !targeted.Contains(call)
            && !targeted.Contains(marker);
    }

    private static void InsertTwoPaths(ILProcessor il, Instruction marker, Instruction join, VariableDefinition token, MethodReference exitExecutionNode)
    {
        var call = marker.Previous;
        var nodePath = il.Create(call.OpCode, (MethodReference)call.Operand);
        InstructionChain.InsertBefore(call, il.Create(OpCodes.Ldloc, token));
        InstructionChain.InsertBefore(call, il.Create(OpCodes.Brtrue, nodePath));
        InstructionChain.InsertBefore(join, il.Create(OpCodes.Br, join));
        InstructionChain.InsertBefore(join, nodePath);
        foreach (var instruction in Exit(il, token, exitExecutionNode))
        {
            InstructionChain.InsertBefore(join, instruction);
        }

        InstructionChain.InsertBefore(join, il.Create(OpCodes.Call, (MethodReference)marker.Operand));
    }

    /// <returns>Start of the inserted exit (where the branches that pointed to the marker go).</returns>
    private static Instruction InsertExitBefore(ILProcessor il, Instruction marker, VariableDefinition token, MethodReference exitExecutionNode)
    {
        var start = il.Create(OpCodes.Ldloc, token);
        InstructionChain.InsertBefore(marker, start);
        InstructionChain.InsertBefore(marker, il.Create(OpCodes.Brfalse, marker));
        foreach (var instruction in Exit(il, token, exitExecutionNode))
        {
            InstructionChain.InsertBefore(marker, instruction);
        }

        return start;
    }

    private static Instruction[] Exit(ILProcessor il, VariableDefinition token, MethodReference exitExecutionNode) =>
    [
        il.Create(OpCodes.Ldloc, token),
        il.Create(OpCodes.Call, exitExecutionNode),
        il.Create(OpCodes.Ldnull),
        il.Create(OpCodes.Stloc, token),
    ];

    /// <remarks>The start of a try is not moved (inserted before an inner try that starts at the start of a finally).</remarks>
    private static void ResumeAtHandlerStart(CecilMethodBody body, ILProcessor il, Instruction start, VariableDefinition token, ResumeCall call)
    {
        Instruction[] resume = [il.Create(OpCodes.Ldloc, token), il.Create(OpCodes.Brtrue, start), .. call.Create(il)];
        foreach (var instruction in resume)
        {
            InstructionChain.InsertBefore(start, instruction);
        }

        foreach (var handler in body.ExceptionHandlers)
        {
            if (handler.HandlerStart == start)
            {
                handler.HandlerStart = resume[0];
            }

            if (handler.FilterStart == start)
            {
                handler.FilterStart = resume[0];
            }

            if (handler.TryEnd == start)
            {
                handler.TryEnd = resume[0];
            }

            if (handler.HandlerEnd == start)
            {
                handler.HandlerEnd = resume[0];
            }
        }
    }

    private static HashSet<Instruction> TargetedInstructions(CecilMethodBody body)
    {
        var targeted = new HashSet<Instruction>();
        foreach (var instruction in body.Instructions)
        {
            if (instruction.Operand is Instruction target)
            {
                targeted.Add(target);
            }
            else if (instruction.Operand is Instruction[] cases)
            {
                targeted.UnionWith(cases);
            }
        }

        foreach (var handler in body.ExceptionHandlers)
        {
            foreach (var boundary in new[] { handler.TryStart, handler.TryEnd, handler.HandlerStart, handler.HandlerEnd, handler.FilterStart })
            {
                if (boundary != null)
                {
                    targeted.Add(boundary);
                }
            }
        }

        return targeted;
    }
}
