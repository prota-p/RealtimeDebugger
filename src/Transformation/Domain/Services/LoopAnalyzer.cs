using System.Reflection.Metadata;
using RealtimeDebugger.Governance;
using RealtimeDebugger.Transformation.Domain.Models.Planning;

namespace RealtimeDebugger.Transformation.Domain.Services;

/// <summary>Extracts loops and their nesting from the control flow of the IL of a method body (looks at neither the PDB nor the source).</summary>
/// <remarks>
/// Splits into basic blocks and draws edges; a strongly connected component that has a cycle is a loop. The target of the edges entering from outside is the head, and inner loops are searched recursively with the edges into the head dropped.
/// Exception edges are drawn from the blocks in a try to the start of the handler (a loop that retries by going back from a catch is a cycle only through this edge). <c>leave</c> becomes an edge to its target.
/// If there is a loop whose head is not determined to be one, or loops whose textual ranges cut into each other, the method is regarded as not analyzable (how to count is not determined).
/// </remarks>
[DomainRole(DomainRole.DomainService)]
internal static class LoopAnalyzer
{
    private const int Ret = 0x2A;
    private const int Jmp = 0x27;
    private const int BrS = 0x2B;
    private const int Br = 0x38;
    private const int Switch = 0x45;
    private const int Throw = 0x7A;
    private const int EndFinally = 0xDC;
    private const int Leave = 0xDD;
    private const int LeaveS = 0xDE;
    private const int EndFilter = 0xFE11;
    private const int Rethrow = 0xFE1A;
    private const int Dup = 0x25;
    private const int Ldfld = 0x7B;
    private const int Stfld = 0x7D;

    /// <summary>Returns the loops, outer first, and in order of IL position at the same depth. null if they cannot be analyzed.</summary>
    /// <param name="isStateField">
    /// For <c>MoveNext</c> of a state machine, answers whether a field token is the state field. If passed, the dispatch is converted to the logical control flow before analysis
    /// (without the conversion, a loop with <c>await</c> / <c>yield</c> in its body has 2 or more heads or is not a cycle).
    /// </param>
    public static IReadOnlyList<MethodLoop>? Analyze(MethodBodyBlock body, Func<int, bool>? isStateField = null)
    {
        if (BuildGraph(body, isStateField) is not { } graph)
        {
            return null;
        }

        var found = new List<FoundLoop>();
        if (!FindLoops(graph, [.. Enumerable.Range(0, graph.Starts.Count)], removedHead: -1, parent: -1, found))
        {
            return null;
        }

        return Order(graph, found);
    }

    /// <summary>Searches one level of strongly connected components that have a cycle, and recurses inward. false if the head is not determined to be one.</summary>
    private static bool FindLoops(Graph graph, List<int> nodes, int removedHead, int parent, List<FoundLoop> found)
    {
        foreach (var component in StronglyConnectedComponents(graph, nodes, removedHead))
        {
            var members = component.ToHashSet();
            var hasCycle = component.Count > 1 || graph.Successors[component[0]].Contains(component[0]);
            if (!hasCycle || (component.Count == 1 && component[0] == removedHead))
            {
                continue;
            }

            // Head = the target of the edges entering from outside the component. For the first block of the method, the call enters from outside
            var heads = component
                .Where(block => block == 0 || graph.Predecessors[block].Any(predecessor => !members.Contains(predecessor)))
                .ToList();
            if (heads.Count != 1)
            {
                return false;
            }

            var index = found.Count;
            found.Add(new FoundLoop(heads[0], members, parent));
            if (!FindLoops(graph, component, heads[0], index, found))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Decides the textual ranges and parents, and puts them in outer-first order (pre-order). null if there are loops whose ranges cut into each other.</summary>
    private static IReadOnlyList<MethodLoop>? Order(Graph graph, List<FoundLoop> found)
    {
        var spans = found.Select(loop => (Start: loop.Blocks.Min(block => graph.Starts[block]), End: loop.Blocks.Max(block => graph.Ends[block]))).ToList();
        var parents = found.Select(loop => loop.Parent).ToArray();
        for (var index = 0; index < found.Count; index++)
        {
            for (var other = 0; other < found.Count; other++)
            {
                var (a, b) = (spans[index], spans[other]);
                if (a.Start < b.Start && b.Start < a.End && a.End < b.End)
                {
                    return null;
                }
            }

            if (parents[index] >= 0)
            {
                continue;
            }

            // A loop that is outside in terms of cycles but textually inside another loop (such as a loop in a finally in a loop) takes the smallest textually enclosing loop as its parent
            var enclosing = -1;
            for (var other = 0; other < found.Count; other++)
            {
                if (other != index
                    && spans[other].Start <= spans[index].Start && spans[index].End <= spans[other].End
                    && spans[other] != spans[index]
                    && (enclosing < 0 || spans[other].End - spans[other].Start < spans[enclosing].End - spans[enclosing].Start))
                {
                    enclosing = other;
                }
            }

            parents[index] = enclosing;
        }

        var ordered = new List<MethodLoop>(found.Count);
        void Append(int parentOld, int parentNew)
        {
            foreach (var index in Enumerable.Range(0, found.Count).Where(index => parents[index] == parentOld).OrderBy(index => spans[index].Start).ThenBy(index => graph.Starts[found[index].Head]))
            {
                var position = ordered.Count;
                ordered.Add(new MethodLoop(
                    graph.Starts[found[index].Head],
                    spans[index].Start,
                    spans[index].End,
                    parentNew,
                    [.. found[index].Blocks.Select(block => (graph.Starts[block], graph.Ends[block])).OrderBy(range => range.Item1)]));
                Append(index, position);
            }
        }

        Append(-1, -1);
        return ordered;
    }

    private static Graph? BuildGraph(MethodBodyBlock body, Func<int, bool>? isStateField)
    {
        var instructions = Decode(body);
        var codeSize = body.GetILBytes()?.Length ?? 0;
        var leaders = new SortedSet<int> { 0 };
        StateMachineFlow? flow = null;
        if (isStateField != null)
        {
            flow = FindStateMachineFlow(instructions, isStateField);
            if (flow == null)
            {
                return null;
            }

            foreach (var (_, resume) in flow.Added)
            {
                leaders.Add(resume);
            }
        }

        foreach (var instruction in instructions)
        {
            foreach (var target in instruction.Targets)
            {
                leaders.Add(target);
            }

            if (instruction.Targets.Length > 0 || !instruction.FallsThrough)
            {
                leaders.Add(instruction.Next);
            }
        }

        foreach (var region in body.ExceptionRegions)
        {
            leaders.Add(region.TryOffset);
            leaders.Add(region.TryOffset + region.TryLength);
            leaders.Add(region.HandlerOffset);
            leaders.Add(region.HandlerOffset + region.HandlerLength);
            if (region.Kind == ExceptionRegionKind.Filter)
            {
                leaders.Add(region.FilterOffset);
            }
        }

        var starts = leaders.Where(offset => offset < codeSize).ToList();
        var ends = starts.Skip(1).Append(codeSize).ToList();
        var blockOf = new Dictionary<int, int>();
        for (var block = 0; block < starts.Count; block++)
        {
            blockOf[starts[block]] = block;
        }

        var successors = starts.Select(_ => new HashSet<int>()).ToList();
        var blockIndex = 0;
        foreach (var instruction in instructions)
        {
            while (instruction.Offset >= ends[blockIndex])
            {
                blockIndex++;
            }

            // Only the last instruction of a block has edges out of the block
            if (instruction.Next != ends[blockIndex])
            {
                continue;
            }

            foreach (var target in instruction.Targets)
            {
                if (blockOf.TryGetValue(target, out var targetBlock))
                {
                    successors[blockIndex].Add(targetBlock);
                }
            }

            if (instruction.FallsThrough && blockOf.TryGetValue(instruction.Next, out var next))
            {
                successors[blockIndex].Add(next);
            }
        }

        foreach (var region in body.ExceptionRegions)
        {
            for (var block = 0; block < starts.Count; block++)
            {
                if (starts[block] < region.TryOffset || starts[block] >= region.TryOffset + region.TryLength)
                {
                    continue;
                }

                if (blockOf.TryGetValue(region.HandlerOffset, out var handler))
                {
                    successors[block].Add(handler);
                }

                if (region.Kind == ExceptionRegionKind.Filter && blockOf.TryGetValue(region.FilterOffset, out var filter))
                {
                    successors[block].Add(filter);
                }
            }
        }

        if (flow != null)
        {
            int BlockContaining(int offset)
            {
                var position = starts.BinarySearch(offset);
                return position >= 0 ? position : ~position - 1;
            }

            foreach (var (from, to) in flow.Dropped)
            {
                if (blockOf.TryGetValue(to, out var target))
                {
                    successors[BlockContaining(from)].Remove(target);
                }
            }

            foreach (var (from, to) in flow.Added)
            {
                successors[BlockContaining(from)].Add(blockOf[to]);
            }

            // The relays beyond the dropped branches (blocks that only jump to the resume point) are no longer passed by anyone. If left, they would be counted as edges entering the loop from outside
            var reachable = new HashSet<int> { 0 };
            var pending = new Stack<int>([0]);
            while (pending.Count > 0)
            {
                foreach (var successor in successors[pending.Pop()])
                {
                    if (reachable.Add(successor))
                    {
                        pending.Push(successor);
                    }
                }
            }

            for (var block = 0; block < starts.Count; block++)
            {
                if (!reachable.Contains(block))
                {
                    successors[block].Clear();
                }
            }
        }

        var predecessors = starts.Select(_ => new HashSet<int>()).ToList();
        for (var block = 0; block < starts.Count; block++)
        {
            foreach (var successor in successors[block])
            {
                predecessors[successor].Add(block);
            }
        }

        return new Graph(starts, ends, successors, predecessors);
    }

    /// <summary>
    /// Conversion of <c>MoveNext</c> of a state machine to the logical control flow: the dispatch branches passed only in a suspended state, and the edges suspend point → resume point.
    /// null if the dispatch cannot be read completely.
    /// </summary>
    /// <remarks>
    /// Suspend point = an instruction that puts a constant (other than -1 and -2) into the state field. Resume point = the non-dispatch instruction reached by executing only the dispatch from the start in that state.
    /// A state that goes the same way as a "non-suspended state" at every branch (such as a state representing the inside of an iterator's try) is not a suspension, so nothing is added.
    /// </remarks>
    private static StateMachineFlow? FindStateMachineFlow(List<Instruction> instructions, Func<int, bool> isStateField)
    {
        var byOffset = instructions.ToDictionary(instruction => instruction.Offset);
        var suspends = new List<(int Offset, int State)>();
        for (var index = 1; index < instructions.Count; index++)
        {
            if (instructions[index].Code == Stfld && isStateField(instructions[index].Operand)
                && ConstantBefore(instructions, index) is { } state && state is not (-1 or -2))
            {
                suspends.Add((instructions[index].Offset, state));
            }
        }

        var dropped = new HashSet<(int From, int To)>();
        var added = new List<(int From, int To)>();
        foreach (var group in suspends.GroupBy(suspend => suspend.State))
        {
            if (TraceDispatch(byOffset, instructions.Count, group.Key, isStateField) is not { } trace)
            {
                return null;
            }

            if (trace.Dropped.Count == 0)
            {
                continue;
            }

            dropped.UnionWith(trace.Dropped);
            added.AddRange(group.Select(suspend => (suspend.Offset, trace.Resume)));
        }

        return new StateMachineFlow(dropped, added);
    }

    /// <summary>Constant put into the state: <c>ldc k; stfld</c> or <c>ldc k; dup; stloc; stfld</c>. null if it is not a constant.</summary>
    private static int? ConstantBefore(List<Instruction> instructions, int index)
    {
        if (LoadedConstant(instructions[index - 1]) is { } direct)
        {
            return direct;
        }

        return index >= 3 && IsStloc(instructions[index - 1].Code) && instructions[index - 2].Code == Dup
            ? LoadedConstant(instructions[index - 3])
            : null;
    }

    private static int? LoadedConstant(Instruction instruction) => instruction.Code switch
    {
        >= 0x15 and <= 0x1E => instruction.Code - 0x16,
        0x1F or 0x20 => instruction.Operand,
        _ => null,
    };

    private static bool IsStloc(int code) => code is (>= 0x0A and <= 0x0D) or 0x13 or 0xFE0E;

    /// <summary>
    /// Executes only the dispatch from the start, with the state as <paramref name="state"/>. Returns where it arrived (the resume point) and the branches that went a different way from a "non-suspended state".
    /// null if a branch of an unreadable form uses the value of the state.
    /// </summary>
    /// <remarks>
    /// What is read: reads of the state and copies to locals, constants, subtraction, <c>switch</c>, <c>brfalse</c> / <c>brtrue</c>, <c>beq</c> / <c>bne.un</c>,
    /// ordering comparisons with a constant (<c>ble.un</c> etc. With 2 or more suspensions in a try, the range of the state is checked with these), <c>br</c>, <c>nop</c>.
    /// Instructions before the first branch that "copy other fields to locals" (the start of <c>MoveNext</c> in Release) are skipped.
    /// Where a "non-suspended state" goes: <c>switch</c> does not jump anywhere, and comparison with 0 or a constant goes the not-equal way. An ordering comparison goes the way of the same computation in the running state (-1).
    /// </remarks>
    private static (int Resume, List<(int From, int To)> Dropped)? TraceDispatch(Dictionary<int, Instruction> byOffset, int stepLimit, int state, Func<int, bool> isStateField)
    {
        const int This = 0, State = 1, Constant = 2, Other = 3;
        const int Running = -1;
        // Idle is the value of the same computation in the running state (-1) (only state values have it. Used for where a "non-suspended state" goes in an ordering comparison)
        var stack = new List<(int Kind, int Value, int Idle)>();
        var stateLocals = new HashSet<int>();
        var dropped = new List<(int From, int To)>();
        var (pc, lastEmpty, decided) = (0, 0, false);
        for (var step = 0; step < stepLimit * 4; step++)
        {
            if (!byOffset.TryGetValue(pc, out var instruction))
            {
                return null;
            }

            if (stack.Count == 0)
            {
                lastEmpty = pc;
            }

            var code = instruction.Code;
            var top = stack.Count > 0 ? stack[^1] : (Kind: -1, Value: 0, Idle: 0);
            int? jump = null;
            if (code == 0x00)
            {
            }
            else if (code == 0x02)
            {
                stack.Add((This, 0, 0));
            }
            else if (code == Ldfld && top.Kind == This && isStateField(instruction.Operand))
            {
                stack[^1] = (State, state, Running);
            }
            else if (code == Ldfld && top.Kind == This && !decided)
            {
                stack[^1] = (Other, 0, 0);
            }
            else if (IsStloc(code) && top.Kind is State or Other && (top.Kind == State || !decided))
            {
                stack.RemoveAt(stack.Count - 1);
                var local = LocalIndex(instruction, 0x0A, 0x13, 0xFE0E);
                if (top.Kind == State && top.Value == state)
                {
                    stateLocals.Add(local);
                }
                else
                {
                    stateLocals.Remove(local);
                }
            }
            else if (code is (>= 0x06 and <= 0x09) or 0x11 or 0xFE0C && stateLocals.Contains(LocalIndex(instruction, 0x06, 0x11, 0xFE0C)))
            {
                stack.Add((State, state, Running));
            }
            else if (LoadedConstant(instruction) is { } constant)
            {
                stack.Add((Constant, constant, constant));
            }
            else if (code == 0x59 && stack.Count >= 2 && stack[^2].Kind == State && top.Kind == Constant)
            {
                stack.RemoveAt(stack.Count - 1);
                stack[^1] = (State, stack[^1].Value - top.Value, stack[^1].Idle - top.Value);
            }
            else if (code == Switch && top.Kind == State && instruction.SwitchTargets is { } cases)
            {
                stack.RemoveAt(stack.Count - 1);
                jump = Decide((uint)top.Value < (uint)cases.Length ? cases[top.Value] : instruction.Next, instruction.Next);
            }
            else if (code is 0x39 or 0x2C or 0x3A or 0x2D && top.Kind == State)
            {
                stack.RemoveAt(stack.Count - 1);
                var whenZero = code is 0x39 or 0x2C;
                jump = Decide((top.Value == 0) == whenZero ? instruction.Targets[0] : instruction.Next, whenZero ? instruction.Next : instruction.Targets[0]);
            }
            else if (code is 0x3B or 0x2E or 0x40 or 0x33 && stack.Count >= 2
                     && ((stack[^2].Kind == State && top.Kind == Constant) || (stack[^2].Kind == Constant && top.Kind == State)))
            {
                var equal = stack[^2].Value == top.Value;
                stack.RemoveRange(stack.Count - 2, 2);
                var whenEqual = code is 0x3B or 0x2E;
                jump = Decide(equal == whenEqual ? instruction.Targets[0] : instruction.Next, whenEqual ? instruction.Next : instruction.Targets[0]);
            }
            else if (OrderingOf(code) is { } ordering && stack.Count >= 2
                     && ((stack[^2].Kind == State && top.Kind == Constant) || (stack[^2].Kind == Constant && top.Kind == State)))
            {
                var taken = Holds(ordering, stack[^2].Value, top.Value);
                var takenWhenRunning = Holds(ordering, stack[^2].Idle, top.Idle);
                stack.RemoveRange(stack.Count - 2, 2);
                jump = Decide(taken ? instruction.Targets[0] : instruction.Next, takenWhenRunning ? instruction.Targets[0] : instruction.Next);
            }
            else if (code is Br or BrS && stack.Count == 0)
            {
                jump = instruction.Targets[0];
            }
            else
            {
                // Arrived at a non-dispatch instruction. If a state value is still held, it is a dispatch of an unreadable form
                return stack.Any(value => value.Kind == State) ? null : (lastEmpty, dropped);
            }

            pc = jump ?? instruction.Next;

            int Decide(int chosen, int otherwise)
            {
                decided = true;
                if (chosen != otherwise)
                {
                    dropped.Add((instruction.Offset, chosen));
                }

                return chosen;
            }
        }

        return null;

        // Aligns ordering comparison branches to the numbers of the long-form instructions (bge 0x3C, bgt 0x3D, ble 0x3E, blt 0x3F, bge.un 0x41, bgt.un 0x42, ble.un 0x43, blt.un 0x44)
        static int? OrderingOf(int code) => code switch
        {
            (>= 0x2F and <= 0x32) or (>= 0x34 and <= 0x37) => code + 0x0D,
            (>= 0x3C and <= 0x3F) or (>= 0x41 and <= 0x44) => code,
            _ => null,
        };

        static bool Holds(int ordering, int left, int right) => ordering switch
        {
            0x3C => left >= right,
            0x3D => left > right,
            0x3E => left <= right,
            0x3F => left < right,
            0x41 => (uint)left >= (uint)right,
            0x42 => (uint)left > (uint)right,
            0x43 => (uint)left <= (uint)right,
            _ => (uint)left < (uint)right,
        };

        static int LocalIndex(Instruction instruction, int shortBase, int byteForm, int wideForm)
            => instruction.Code == byteForm || instruction.Code == wideForm ? instruction.Operand : instruction.Code - shortBase;
    }

    private static List<Instruction> Decode(MethodBodyBlock body)
    {
        var instructions = new List<Instruction>();
        var reader = body.GetILReader();
        while (reader.RemainingBytes > 0)
        {
            var offset = reader.Offset;
            int code = reader.ReadByte();
            if (code == 0xFE)
            {
                code = 0xFE00 | reader.ReadByte();
            }

            int[] targets = [];
            int[]? switchTargets = null;
            var operand = 0;
            var fallsThrough = true;
            switch (code)
            {
                case Switch:
                    var count = reader.ReadInt32();
                    var relative = new int[count];
                    for (var index = 0; index < count; index++)
                    {
                        relative[index] = reader.ReadInt32();
                    }

                    switchTargets = [.. relative.Select(delta => reader.Offset + delta)];
                    targets = [.. switchTargets.Distinct()];
                    break;
                // Operands used to read the dispatch of a state machine (constants, fields, local numbers)
                case 0x1F:
                    operand = reader.ReadSByte();
                    break;
                case 0x20 or Ldfld or Stfld:
                    operand = reader.ReadInt32();
                    break;
                case 0x11 or 0x13:
                    operand = reader.ReadByte();
                    break;
                case 0xFE0C or 0xFE0E:
                    operand = reader.ReadUInt16();
                    break;
                case >= BrS and <= 0x37 or LeaveS:
                    var shortDelta = reader.ReadSByte();
                    targets = [reader.Offset + shortDelta];
                    fallsThrough = code is not (BrS or LeaveS);
                    break;
                case >= Br and <= 0x44 or Leave:
                    var delta = reader.ReadInt32();
                    targets = [reader.Offset + delta];
                    fallsThrough = code is not (Br or Leave);
                    break;
                case Ret or Jmp or Throw or EndFinally or EndFilter or Rethrow:
                    reader.Offset += MethodBodyScan.OperandSize(code);
                    fallsThrough = false;
                    break;
                default:
                    reader.Offset += MethodBodyScan.OperandSize(code);
                    break;
            }

            instructions.Add(new Instruction(offset, reader.Offset, targets, fallsThrough, code, operand, switchTargets));
        }

        return instructions;
    }

    /// <summary>Tarjan's strongly connected components (without recursion, so that a large method does not exhaust the stack). Edges into <paramref name="removedHead"/> are treated as absent.</summary>
    private static List<List<int>> StronglyConnectedComponents(Graph graph, List<int> nodes, int removedHead)
    {
        var inScope = nodes.ToHashSet();
        var index = new Dictionary<int, int>();
        var low = new Dictionary<int, int>();
        var onStack = new HashSet<int>();
        var stack = new Stack<int>();
        var components = new List<List<int>>();
        var work = new Stack<(int Node, IEnumerator<int> Successors)>();
        var next = 0;

        foreach (var root in nodes)
        {
            if (index.ContainsKey(root))
            {
                continue;
            }

            Visit(root);
            while (work.Count > 0)
            {
                var (node, successors) = work.Peek();
                if (successors.MoveNext())
                {
                    var successor = successors.Current;
                    if (!inScope.Contains(successor) || successor == removedHead)
                    {
                        continue;
                    }

                    if (!index.ContainsKey(successor))
                    {
                        Visit(successor);
                    }
                    else if (onStack.Contains(successor))
                    {
                        low[node] = Math.Min(low[node], index[successor]);
                    }

                    continue;
                }

                work.Pop();
                if (work.Count > 0)
                {
                    var caller = work.Peek().Node;
                    low[caller] = Math.Min(low[caller], low[node]);
                }

                if (low[node] != index[node])
                {
                    continue;
                }

                var component = new List<int>();
                int member;
                do
                {
                    member = stack.Pop();
                    onStack.Remove(member);
                    component.Add(member);
                }
                while (member != node);
                component.Sort();
                components.Add(component);
            }
        }

        return components;

        void Visit(int node)
        {
            index[node] = low[node] = next++;
            stack.Push(node);
            onStack.Add(node);
            work.Push((node, graph.Successors[node].OrderBy(successor => successor).GetEnumerator()));
        }
    }

    private sealed record Instruction(int Offset, int Next, int[] Targets, bool FallsThrough, int Code, int Operand, int[]? SwitchTargets);

    /// <summary>Conversion of the dispatch of a state machine. Dropped edges are "branch instruction → target", and added edges are "suspend point → resume point" (all IL positions).</summary>
    private sealed record StateMachineFlow(HashSet<(int From, int To)> Dropped, List<(int From, int To)> Added);

    private sealed record Graph(List<int> Starts, List<int> Ends, List<HashSet<int>> Successors, List<HashSet<int>> Predecessors);

    private sealed record FoundLoop(int Head, HashSet<int> Blocks, int Parent);
}
