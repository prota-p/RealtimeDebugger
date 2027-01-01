using Mono.Cecil.Cil;
using RealtimeDebugger.Governance;
using CecilMethodBody = Mono.Cecil.Cil.MethodBody;

namespace RealtimeDebugger.Transformation.Domain.Services;

/// <summary>Inserts instructions into a method body by relinking neighbors, and rebuilds the instruction list once per step (<see cref="Commit"/>).</summary>
/// <remarks>
/// Cecil's own insertion searches and shifts the whole list on every call (quadratic in the size of a method).
/// Until <see cref="Commit"/>, <c>body.Instructions</c> holds the list as of the last commit: callers use it to visit only the instructions that existed before the step.
/// </remarks>
[DomainRole(DomainRole.DomainService)]
internal static class InstructionChain
{
    public static void InsertBefore(Instruction target, Instruction instruction)
    {
        var previous = target.Previous;
        instruction.Previous = previous;
        instruction.Next = target;
        target.Previous = instruction;
        if (previous != null)
        {
            previous.Next = instruction;
        }
    }

    public static void InsertAfter(Instruction target, Instruction instruction)
    {
        var next = target.Next;
        instruction.Previous = target;
        instruction.Next = next;
        target.Next = instruction;
        if (next != null)
        {
            next.Previous = instruction;
        }
    }

    public static void Append(CecilMethodBody body, Instruction instruction)
    {
        var last = body.Instructions[^1];
        while (last.Next != null)
        {
            last = last.Next;
        }

        InsertAfter(last, instruction);
    }

    /// <summary>The first instruction, including insertions that are not committed yet.</summary>
    public static Instruction First(CecilMethodBody body)
    {
        var first = body.Instructions[0];
        while (first.Previous != null)
        {
            first = first.Previous;
        }

        return first;
    }

    public static void Commit(CecilMethodBody body)
    {
        var ordered = new List<Instruction>(body.Instructions.Count);
        for (var instruction = First(body); instruction != null; instruction = instruction.Next)
        {
            ordered.Add(instruction);
        }

        // Insertions only add, so the same count means nothing is pending
        if (ordered.Count == body.Instructions.Count)
        {
            return;
        }

        body.Instructions.Clear();
        foreach (var instruction in ordered)
        {
            body.Instructions.Add(instruction);
        }
    }
}
