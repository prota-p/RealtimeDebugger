using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using RealtimeDebugger.Governance;
using RealtimeDebugger.Transformation.Config;
using RealtimeDebugger.Transformation.Domain.Models.Planning;
using CecilMethodBody = Mono.Cecil.Cil.MethodBody;

namespace RealtimeDebugger.Transformation.Domain.Services;

/// <summary>Injects probes into the IL according to the plan, and embeds the runtime registration type (including the method that returns a static type from a number) and the embedded resources (Instrumentation Map, build snapshot) (Mono.Cecil).</summary>
/// <remarks>
/// Order contract of a probe: record the Execution Activity (Emit) → capture Trace Values (EmitTraceValues only when ShouldCaptureTraceValues) →
/// apply the WaitPoint (ApplyWaitPoint) → the original statement. Rules of injection (all are pitfalls we hit):
/// expand short branches to the long form before injecting, and shrink them again at the end / retarget the branches, switches, exception handler boundaries and PDB scopes that pointed to the original instruction
/// to the start of the probe / move the sequence point of the statement to the start of the probe, and re-sort by offset before writing out (portable PDB is delta-encoded).
/// </remarks>
[DomainRole(DomainRole.DomainService)]
internal sealed class ProbeWeaver
{
    public (byte[] Assembly, byte[] Pdb) Weave(
        byte[] assemblyImage,
        byte[] pdbImage,
        InstrumentationPlan plan,
        string runtimeAssemblyPath,
        IReadOnlyList<string> referenceDirectories,
        IReadOnlyList<(string Name, byte[] Content)> embeddedResources)
    {
        using var resolver = new DefaultAssemblyResolver();
        foreach (var directory in referenceDirectories.Append(Path.GetDirectoryName(runtimeAssemblyPath)!).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            resolver.AddSearchDirectory(directory);
        }

        using var input = new MemoryStream(assemblyImage);
        using var symbols = new MemoryStream(pdbImage);
        using var module = ModuleDefinition.ReadModule(input, new ReaderParameters
        {
            AssemblyResolver = resolver,
            ReadingMode = ReadingMode.Immediate,
            ReadSymbols = true,
            SymbolStream = symbols,
            SymbolReaderProvider = new PortablePdbReaderProvider(),
            MetadataImporterProvider = new RuntimeApiImporterProvider(),
        });
        using var runtime = ModuleDefinition.ReadModule(runtimeAssemblyPath, new ReaderParameters { AssemblyResolver = resolver });

        var api = RuntimeApi.Import(module, runtime);
        var instance = DefineProjectRuntimeInstance(module, api);
        // Number → static type obtained when loading the value of a variable (the type reference of the very code that uses the type)
        var staticTypes = new TypeReference?[plan.StaticTypes.Names.Count];
        var nodeWraps = plan.ExecutionNodeWraps.ToDictionary(wrap => wrap.MethodToken);
        var loops = plan.Loops.ToLookup(loop => loop.MethodToken);

        foreach (var methodSites in plan.Statements
                     .SelectMany(statement => statement.Sites.Select(site => (statement, site)))
                     .GroupBy(pair => pair.site.MethodToken))
        {
            var method = (MethodDefinition)module.LookupToken(methodSites.Key);
            InstrumentMethod(
                method,
                [.. methodSites.Select(pair => (pair.statement, pair.site.IlOffset))],
                nodeWraps.GetValueOrDefault(methodSites.Key),
                loops[methodSites.Key].ToDictionary(loop => loop.HeadStatementId),
                plan.StaticTypes,
                api,
                instance,
                staticTypes);
        }

        DefineStaticTypeResolver(module, instance.DeclaringType, staticTypes);
        foreach (var (name, content) in embeddedResources)
        {
            module.Resources.Add(new EmbeddedResource(name, ManifestResourceAttributes.Public, content));
        }

        using var outputAssembly = new MemoryStream();
        using var outputSymbols = new MemoryStream();
        module.Write(outputAssembly, new WriterParameters
        {
            WriteSymbols = true,
            SymbolStream = outputSymbols,
            SymbolWriterProvider = new PortablePdbWriterProvider(),
        });
        return (outputAssembly.ToArray(), outputSymbols.ToArray());
    }

    private static void InstrumentMethod(
        MethodDefinition method,
        IReadOnlyList<(PlannedStatement Statement, int Offset)> sites,
        PlannedExecutionNodeWrap? nodeWrap,
        IReadOnlyDictionary<int, PlannedLoop> loopsByHead,
        PlannedStaticTypes staticTypeIds,
        RuntimeApi api,
        FieldDefinition instance,
        TypeReference?[] staticTypes)
    {
        var body = method.Body;
        // Offsets change by injection. The mapping of original instructions, sequence points and scopes is looked up by original offset before touching anything
        var targets = body.Instructions.ToDictionary(instruction => instruction.Offset);
        var retargets = DebugRetargets.Capture(method);

        body.SimplifyMacros();
        var decision = new VariableDefinition(api.Decision);
        body.Variables.Add(decision);
        var il = body.GetILProcessor();

        // Methods with loops and runtime async methods (which need a place to swap on resume) hold their own node in a local
        // (set only when the entry of the wrap created it. In a method that could not be wrapped it stays null, and iterations are not counted).
        // A state machine holds its own node in a field of the type (across resumes), so that is read
        var runtimeAsync = IsRuntimeAsync(method);
        VariableDefinition? ownNode = null;
        FieldReference? ownNodeField = null;
        if (nodeWrap != null && (loopsByHead.Count > 0 || runtimeAsync))
        {
            if (nodeWrap.Kind == ExecutionNodeWrapKind.StateMachine)
            {
                ownNodeField = StateMachineNodeField(method.DeclaringType, api.EnterExecutionNode.ReturnType);
            }
            else
            {
                ownNode = new VariableDefinition(api.EnterExecutionNode.ReturnType);
                body.Variables.Add(ownNode);
                body.InitLocals = true;
            }
        }

        // Original instruction → start of the first probe inserted before it
        var probeStarts = new Dictionary<Instruction, Instruction>();
        foreach (var (statement, offset) in sites)
        {
            var target = targets[offset];
            var probe = BuildProbe(il, method, statement, staticTypeIds, api, instance, decision, staticTypes);
            if ((ownNode != null || ownNodeField != null) && loopsByHead.Count > 0)
            {
                loopsByHead.TryGetValue(statement.StatementId, out var headOf);
                probe.InsertRange(0, BuildLoopTracking(il, statement.LoopId, headOf, ownNode, ownNodeField, api, probe[0]));
            }

            foreach (var instruction in probe)
            {
                InstructionChain.InsertBefore(target, instruction);
            }

            probeStarts.TryAdd(target, probe[0]);
            retargets.Apply(offset, probe[0]);
        }

        RetargetBranches(body, probeStarts);
        InstructionChain.Commit(body);

        if (nodeWrap != null)
        {
            // For a ctor, from the instruction next to the base / this ctor call ("next" after the probes were injected)
            var first = nodeWrap.Kind == ExecutionNodeWrapKind.Constructor ? targets.GetValueOrDefault(nodeWrap.AfterCallOffset)?.Next : body.Instructions[0];
            if (first != null && CanStartTryAt(body, first))
            {
                var (token, wrapHandler) = WrapInExecutionNode(method, nodeWrap, first, ownNode, api, instance, retargets);
                if (runtimeAsync && ownNode != null)
                {
                    RuntimeAsyncSuspensions.Weave(method, token, wrapHandler, api.ExitExecutionNode, new(token, ownNode, nodeWrap.EntryStatementId, instance, api.ResumeExecutionNode));
                }
            }
        }

        ShortFormOptimizer.Optimize(body);
        // After the offsets are fixed: the moved sequence points are sorted by offset before writing out
        retargets.RewriteSequencePoints(method);
    }

    /// <summary>
    /// <c>d = Emit(id, Instance); if (d.ShouldCaptureTraceValues) EmitTraceValues(id, Instance, new object[] { ... }); ApplyWaitPoint(id, Instance, d);</c>
    /// </summary>
    /// <remarks>Of the static types obtained when loading values, picks up only the first one per number into <paramref name="staticTypes"/>.</remarks>
    private static List<Instruction> BuildProbe(
        ILProcessor il,
        MethodDefinition method,
        PlannedStatement statement,
        PlannedStaticTypes staticTypeIds,
        RuntimeApi api,
        FieldDefinition instance,
        VariableDefinition decision,
        TypeReference?[] staticTypes)
    {
        var probe = new List<Instruction>();
        var applyWait = il.Create(OpCodes.Ldc_I4, statement.StatementId);

        probe.Add(il.Create(OpCodes.Ldc_I4, statement.StatementId));
        probe.Add(il.Create(OpCodes.Ldsfld, instance));
        probe.Add(il.Create(OpCodes.Call, api.Emit));
        probe.Add(il.Create(OpCodes.Stloc, decision));
        probe.Add(il.Create(OpCodes.Ldloca, decision));
        probe.Add(il.Create(OpCodes.Call, api.ShouldCaptureTraceValues));
        probe.Add(il.Create(OpCodes.Brfalse, applyWait));

        probe.Add(il.Create(OpCodes.Ldc_I4, statement.StatementId));
        probe.Add(il.Create(OpCodes.Ldsfld, instance));
        probe.Add(il.Create(OpCodes.Ldc_I4, statement.Locals.Count));
        probe.Add(il.Create(OpCodes.Newarr, method.Module.TypeSystem.Object));
        for (var index = 0; index < statement.Locals.Count; index++)
        {
            var store = il.Create(OpCodes.Stelem_Ref);
            probe.Add(il.Create(OpCodes.Dup));
            probe.Add(il.Create(OpCodes.Ldc_I4, index));
            var variable = statement.Locals[index];
            var staticType = ValueLoader.Emit(probe, il, method, variable.Route, store);
            if (staticTypeIds.IdOf(variable) is { } staticTypeId)
            {
                staticTypes[staticTypeId] ??= staticType;
            }

            probe.Add(store);
        }

        probe.Add(il.Create(OpCodes.Call, api.EmitTraceValues));

        probe.Add(applyWait);
        probe.Add(il.Create(OpCodes.Ldsfld, instance));
        probe.Add(il.Create(OpCodes.Ldloc, decision));
        probe.Add(il.Create(OpCodes.Call, api.ApplyWaitPoint));
        return probe;
    }

    /// <summary>
    /// Inserted before the probe of a statement in a method with loops: <c>if (own != null) { AdvanceLoop(own, slot, loopCount, descendantCount); SetCurrentLoop(own, loopId); }</c>
    /// (<c>AdvanceLoop</c> only for the head statement of a loop. The head statement uses <c>SetCurrentLoopAtHead</c>)
    /// </summary>
    /// <remarks>Branches back to the head statement are retargeted to the start of the probe, so this is passed on every iteration. A call without a node gets out with only the check of the local.</remarks>
    private static List<Instruction> BuildLoopTracking(
        ILProcessor il, int loopId, PlannedLoop? headOf, VariableDefinition? ownNode, FieldReference? ownNodeField, RuntimeApi api, Instruction probeStart)
    {
        var advance = new List<Instruction>();
        LoadOwnNode();
        advance.Add(il.Create(OpCodes.Brfalse, probeStart));
        if (headOf != null)
        {
            LoadOwnNode();
            advance.Add(il.Create(OpCodes.Ldc_I4, headOf.Slot));
            advance.Add(il.Create(OpCodes.Ldc_I4, headOf.MethodLoopCount));
            advance.Add(il.Create(OpCodes.Ldc_I4, headOf.DescendantCount));
            advance.Add(il.Create(OpCodes.Call, api.AdvanceLoop));
        }

        LoadOwnNode();
        advance.Add(il.Create(OpCodes.Ldc_I4, loopId));
        // The head statement is remembered with a mark (to attach the node of an iterator created in the head statement outside the loop)
        advance.Add(il.Create(OpCodes.Call, headOf != null ? api.SetCurrentLoopAtHead : api.SetCurrentLoop));
        return advance;

        void LoadOwnNode()
        {
            if (ownNode != null)
            {
                advance.Add(il.Create(OpCodes.Ldloc, ownNode));
            }
            else
            {
                advance.Add(il.Create(OpCodes.Ldarg_0));
                advance.Add(il.Create(OpCodes.Ldfld, ownNodeField!));
            }
        }
    }

    /// <summary>Whether <paramref name="first"/> to the end can be made one try. When starting midway (ctor), only if no branch or exception handler crosses between before and after.</summary>
    private static bool CanStartTryAt(CecilMethodBody body, Instruction first)
    {
        if (first == body.Instructions[0])
        {
            return true;
        }

        var positions = new Dictionary<Instruction, int>(body.Instructions.Count);
        for (var index = 0; index < body.Instructions.Count; index++)
        {
            positions[body.Instructions[index]] = index;
        }

        var start = positions[first];
        bool Before(Instruction? instruction) => instruction != null && positions[instruction] < start;
        if (body.ExceptionHandlers.Any(handler => Before(handler.TryStart) || Before(handler.HandlerStart) || Before(handler.FilterStart)))
        {
            return false;
        }

        for (var index = 0; index < body.Instructions.Count; index++)
        {
            var instruction = body.Instructions[index];
            var targets = instruction.Operand switch
            {
                Instruction target => [target],
                Instruction[] cases => cases,
                _ => Array.Empty<Instruction>(),
            };
            // A branch into the start of the try (first) may come from before or after
            if (targets.Any(target => target != first && Before(target) != index < start))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Puts <paramref name="first"/> to the end (including probes) in an Execution Node wrap:
    /// <c>token = EnterExecutionNode(entry, Instance); try { body } finally { if (token != null) ExitExecutionNode(token); }</c>
    /// </summary>
    /// <remarks>
    /// The call of the entry is placed outside the try (a call that could not create a node at the entry restores nothing at the exit). The finally does only "restore if entered".
    /// <c>ret</c> cannot be placed in a try, so it is rewritten to put the return value in a local and <c>leave</c>. The original <c>ret</c> instruction is rewritten in place, so
    /// branches that pointed to <c>ret</c> work as they are. The handler is added at the end of the table (outermost).
    /// </remarks>
    /// <param name="ownNode">Local for the "own node" of a method with loops or a runtime async method. Receives the node created by the entry. null for others.</param>
    private static (VariableDefinition Token, ExceptionHandler Handler) WrapInExecutionNode(MethodDefinition method, PlannedExecutionNodeWrap wrap, Instruction first, VariableDefinition? ownNode, RuntimeApi api, FieldDefinition instance, DebugRetargets retargets)
    {
        var body = method.Body;
        var il = body.GetILProcessor();
        var token = new VariableDefinition(api.EnterExecutionNode.ReturnType);
        body.Variables.Add(token);

        var returnType = method.ReturnType;
        // The return value of an init-only setter is void modreq(IsExternalInit). Modifiers are not brought into the type of the local
        while (returnType is IModifierType modifier)
        {
            returnType = modifier.ElementType;
        }

        // The IL of runtime async does ret of the content, not of the declared Task / ValueTask (one without a type argument returns nothing)
        if (IsRuntimeAsync(method))
        {
            returnType = returnType is GenericInstanceType generic ? generic.GenericArguments[0] : method.Module.TypeSystem.Void;
        }

        var result =returnType.MetadataType == MetadataType.Void ? null : new VariableDefinition(returnType);
        if (result != null)
        {
            body.Variables.Add(result);
        }

        var handlerStart = il.Create(OpCodes.Ldloc, token);
        var endFinally = il.Create(OpCodes.Endfinally);
        var exit = result != null ? il.Create(OpCodes.Ldloc, result) : il.Create(OpCodes.Ret);

        // A handler that reached the end of the method (its end is "end of method") is closed before the added instructions
        foreach (var handler in body.ExceptionHandlers)
        {
            handler.HandlerEnd ??= handlerStart;
        }

        foreach (var instruction in body.Instructions.ToList())
        {
            if (instruction.OpCode == OpCodes.Tail)
            {
                // A call in a try cannot be a tail call
                instruction.OpCode = OpCodes.Nop;
            }
            else if (instruction.OpCode == OpCodes.Ret)
            {
                if (result == null)
                {
                    instruction.OpCode = OpCodes.Leave;
                    instruction.Operand = exit;
                }
                else
                {
                    instruction.OpCode = OpCodes.Stloc;
                    instruction.Operand = result;
                    InstructionChain.InsertAfter(instruction, il.Create(OpCodes.Leave, exit));
                }
            }
        }

        Instruction[] ending = [handlerStart, il.Create(OpCodes.Brfalse, endFinally), il.Create(OpCodes.Ldloc, token), il.Create(OpCodes.Call, api.ExitExecutionNode), endFinally, exit];
        foreach (var instruction in result != null ? [.. ending, il.Create(OpCodes.Ret)] : ending)
        {
            InstructionChain.Append(body, instruction);
        }

        // The entry is only added before the original first instruction, and branches are not retargeted (so that a loop back to the start does not pass the entry again)
        var loadEntry = il.Create(OpCodes.Ldc_I4, wrap.EntryStatementId);
        var enter = loadEntry;
        if (wrap.Kind == ExecutionNodeWrapKind.StateMachine)
        {
            enter = il.Create(OpCodes.Ldarg_0);
            InstructionChain.InsertBefore(first, enter);
            InstructionChain.InsertBefore(first, il.Create(OpCodes.Ldflda, StateMachineNodeField(method.DeclaringType, token.VariableType)));
        }

        InstructionChain.InsertBefore(first, loadEntry);
        InstructionChain.InsertBefore(first, il.Create(OpCodes.Ldsfld, instance));
        if (ownNode != null)
        {
            InstructionChain.InsertBefore(first, il.Create(OpCodes.Ldloca, ownNode));
        }

        var enterMethod = wrap.Kind == ExecutionNodeWrapKind.StateMachine
                ? IsIterator(method.DeclaringType) ? api.EnterExecutionNodeOfIterator : api.EnterExecutionNodeOfStateMachine
            : ownNode != null ? api.EnterExecutionNodeWithOwnNode
            : api.EnterExecutionNode;
        InstructionChain.InsertBefore(first, il.Create(OpCodes.Call, enterMethod));
        InstructionChain.InsertBefore(first, il.Create(OpCodes.Stloc, token));
        InstructionChain.Commit(body);

        var wrapHandler = new ExceptionHandler(ExceptionHandlerType.Finally)
        {
            TryStart = first,
            TryEnd = handlerStart,
            HandlerStart = handlerStart,
            HandlerEnd = exit,
        };
        body.ExceptionHandlers.Add(wrapHandler);
        if (wrap.Kind != ExecutionNodeWrapKind.Constructor)
        {
            retargets.MoveMethodStart(enter);
        }

        return (token, wrapHandler);
    }

    /// <summary>Implementation flag Async (0x2000).</summary>
    private static bool IsRuntimeAsync(MethodDefinition method) => ((int)method.ImplAttributes & 0x2000) != 0;

    /// <summary>Whether a state machine type is an iterator (including async iterators). A type that the iterating side advances many times with <c>MoveNext</c> / <c>MoveNextAsync</c>.</summary>
    private static bool IsIterator(TypeDefinition stateMachine) =>
        stateMachine.Interfaces.Any(implemented => implemented.InterfaceType.GetElementType().FullName
            is "System.Collections.IEnumerator" or "System.Collections.Generic.IAsyncEnumerator`1");

    /// <summary>Field for the "own node" of a state machine type (added if absent). A type with type arguments is referred to through the closed type.</summary>
    private static FieldReference StateMachineNodeField(TypeDefinition stateMachine, TypeReference nodeType)
    {
        var field = stateMachine.Fields.FirstOrDefault(candidate => candidate.Name == Constants.StateMachineExecutionNodeFieldName);
        if (field == null)
        {
            field = new FieldDefinition(Constants.StateMachineExecutionNodeFieldName, FieldAttributes.Private, nodeType);
            stateMachine.Fields.Add(field);
        }

        if (!stateMachine.HasGenericParameters)
        {
            return field;
        }

        var closed = new GenericInstanceType(stateMachine);
        foreach (var parameter in stateMachine.GenericParameters)
        {
            closed.GenericArguments.Add(parameter);
        }

        return new FieldReference(field.Name, field.FieldType, closed);
    }

    /// <summary>Points branches, switches and exception handler boundaries that pointed to an original instruction to the start of what was inserted before it (so that the probe is not skipped at a loop's return target or a resume target).</summary>
    /// <remarks>Called before <see cref="InstructionChain.Commit"/>: the branches inside the inserted instructions are not visited and keep their targets.</remarks>
    internal static void RetargetBranches(CecilMethodBody body, IReadOnlyDictionary<Instruction, Instruction> replacements)
    {
        if (replacements.Count == 0)
        {
            return;
        }

        Instruction? Replaced(Instruction? target) => target != null && replacements.TryGetValue(target, out var replacement) ? replacement : target;

        foreach (var instruction in body.Instructions)
        {
            if (instruction.Operand is Instruction target)
            {
                instruction.Operand = Replaced(target);
            }
            else if (instruction.Operand is Instruction[] cases)
            {
                for (var index = 0; index < cases.Length; index++)
                {
                    cases[index] = Replaced(cases[index])!;
                }
            }
        }

        foreach (var handler in body.ExceptionHandlers)
        {
            handler.TryStart = Replaced(handler.TryStart);
            handler.TryEnd = Replaced(handler.TryEnd);
            handler.HandlerStart = Replaced(handler.HandlerStart);
            handler.HandlerEnd = Replaced(handler.HandlerEnd);
            handler.FilterStart = Replaced(handler.FilterStart);
        }
    }

    /// <summary>Makes a type derived from the base class of the runtime (Instrumentation). The static ctor registers itself.</summary>
    private static FieldDefinition DefineProjectRuntimeInstance(ModuleDefinition module, RuntimeApi api)
    {
        var type = new TypeDefinition("", Constants.ProjectRuntimeInstanceClassName,
            TypeAttributes.NotPublic | TypeAttributes.Class | TypeAttributes.AutoLayout | TypeAttributes.AnsiClass, api.InstanceBase);
        var field = new FieldDefinition(Constants.ProjectRuntimeInstanceFieldName, FieldAttributes.Public | FieldAttributes.Static, type);
        type.Fields.Add(field);

        var constructor = new MethodDefinition(".ctor",
            MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, module.TypeSystem.Void);
        var ctorIl = constructor.Body.GetILProcessor();
        ctorIl.Emit(OpCodes.Ldarg_0);
        ctorIl.Emit(OpCodes.Call, api.InstanceBaseConstructor);
        ctorIl.Emit(OpCodes.Ret);
        type.Methods.Add(constructor);

        var typeInitializer = new MethodDefinition(".cctor",
            MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, module.TypeSystem.Void);
        var cctorIl = typeInitializer.Body.GetILProcessor();
        cctorIl.Emit(OpCodes.Newobj, constructor);
        cctorIl.Emit(OpCodes.Stsfld, field);
        cctorIl.Emit(OpCodes.Ldsfld, field);
        cctorIl.Emit(OpCodes.Call, api.RegisterProjectRuntimeInstance);
        cctorIl.Emit(OpCodes.Ret);
        type.Methods.Add(typeInitializer);

        module.Types.Add(type);
        return field;
    }

    /// <summary>
    /// Overrides <c>ResolveStaticType(int)</c> of the base: number of the static type → type that the instrumented code itself returns with <c>typeof</c> (ldtoken).
    /// </summary>
    /// <remarks>
    /// Split into a small NoInlining method per type, and the entry calls them by a switch on the number. If ldtokens were lined up in one method,
    /// the JIT would resolve all the types at compile time, and one assembly that cannot be loaded at run time would make the resolution of all numbers fail (Mono inlines small methods, with the same result).
    /// </remarks>
    private static void DefineStaticTypeResolver(ModuleDefinition module, TypeDefinition instanceType, TypeReference?[] staticTypes)
    {
        // Written with the corlib reference of the instrumented target, the same as when typeof is compiled
        var corlib = module.TypeSystem.CoreLibrary;
        var systemType = new TypeReference("System", "Type", module, corlib);
        var getTypeFromHandle = new MethodReference("GetTypeFromHandle", systemType, systemType);
        getTypeFromHandle.Parameters.Add(new ParameterDefinition(new TypeReference("System", "RuntimeTypeHandle", module, corlib, valueType: true)));

        var resolver = new MethodDefinition(Constants.ResolveStaticTypeMethodName,
            MethodAttributes.Family | MethodAttributes.Virtual | MethodAttributes.HideBySig, systemType);
        resolver.Parameters.Add(new ParameterDefinition("staticTypeId", ParameterAttributes.None, module.TypeSystem.Int32));
        var il = resolver.Body.GetILProcessor();

        var calls = new Instruction[staticTypes.Length];
        for (var id = 0; id < staticTypes.Length; id++)
        {
            var type = staticTypes[id] ?? throw new InvalidOperationException($"Static type {id} is not loaded by any probe.");
            var loader = new MethodDefinition($"StaticType{id}", MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig, systemType)
            {
                ImplAttributes = MethodImplAttributes.NoInlining,
            };
            var loaderIl = loader.Body.GetILProcessor();
            loaderIl.Emit(OpCodes.Ldtoken, type);
            loaderIl.Emit(OpCodes.Call, getTypeFromHandle);
            loaderIl.Emit(OpCodes.Ret);
            instanceType.Methods.Add(loader);
            calls[id] = il.Create(OpCodes.Call, loader);
        }

        if (calls.Length > 0)
        {
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Switch, calls);
        }

        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Ret);
        foreach (var call in calls)
        {
            il.Append(call);
            il.Emit(OpCodes.Ret);
        }

        instanceType.Methods.Add(resolver);
    }

    /// <summary>The runtime API to be called by the injected code (the Public surface of Instrumentation), imported into the module being instrumented.</summary>
    private sealed record RuntimeApi(
        MethodReference Emit,
        MethodReference EmitTraceValues,
        MethodReference ApplyWaitPoint,
        MethodReference EnterExecutionNode,
        MethodReference EnterExecutionNodeOfStateMachine,
        MethodReference EnterExecutionNodeOfIterator,
        MethodReference EnterExecutionNodeWithOwnNode,
        MethodReference AdvanceLoop,
        MethodReference SetCurrentLoop,
        MethodReference SetCurrentLoopAtHead,
        MethodReference ExitExecutionNode,
        MethodReference ResumeExecutionNode,
        MethodReference RegisterProjectRuntimeInstance,
        MethodReference ShouldCaptureTraceValues,
        TypeReference Decision,
        TypeReference InstanceBase,
        MethodReference InstanceBaseConstructor)
    {
        public static RuntimeApi Import(ModuleDefinition module, ModuleDefinition runtime)
        {
            var facade = FindType(runtime, $"{Constants.InstrumentationPublicNamespace}.{Constants.InstrumentationFacadeClassName}");
            var decision = FindType(runtime, $"{Constants.InstrumentationPublicNamespace}.{Constants.StatementObservationDecisionClassName}");
            var instanceBase = FindType(runtime, $"{Constants.InstrumentationPublicInstrumentationNamespace}.{Constants.ProjectRuntimeInstanceBaseClassName}");
            MethodReference Method(TypeDefinition type, string name) =>
                module.ImportReference(type.Methods.Single(method => method.Name == name));

            // The overriding side (DefineStaticTypeResolver) is bound by name and signature, so only check that the runtime has it
            if (!instanceBase.Methods.Any(method => method.Name == Constants.ResolveStaticTypeMethodName && method.IsAbstract))
            {
                throw new InvalidOperationException($"Instrumentation runtime '{runtime.Assembly.Name.Name}' does not define abstract '{instanceBase.FullName}.{Constants.ResolveStaticTypeMethodName}'.");
            }

            return new RuntimeApi(
                Method(facade, "Emit"),
                Method(facade, "EmitTraceValues"),
                Method(facade, "ApplyWaitPoint"),
                Method(facade, "EnterExecutionNode"),
                Method(facade, "EnterExecutionNodeOfStateMachine"),
                Method(facade, "EnterExecutionNodeOfIterator"),
                Method(facade, "EnterExecutionNodeWithOwnNode"),
                Method(facade, "AdvanceLoop"),
                Method(facade, "SetCurrentLoop"),
                Method(facade, "SetCurrentLoopAtHead"),
                Method(facade, "ExitExecutionNode"),
                Method(facade, "ResumeExecutionNode"),
                Method(facade, "RegisterProjectRuntimeInstance"),
                Method(decision, "get_ShouldCaptureTraceValues"),
                module.ImportReference(decision),
                module.ImportReference(instanceBase),
                module.ImportReference(instanceBase.Methods.Single(method => method.IsConstructor && !method.IsStatic && !method.HasParameters)));
        }

        private static TypeDefinition FindType(ModuleDefinition runtime, string fullName) =>
            runtime.GetType(fullName) ?? throw new InvalidOperationException($"Instrumentation runtime '{runtime.Assembly.Name.Name}' does not define '{fullName}'.");
    }

    /// <remarks>The default importer leaves an unused reference to netstandard 2.0. The compilation of a .NET app sees 2.1, and Hot Reload refuses every edit when the versions differ.</remarks>
    private sealed class RuntimeApiImporterProvider : IMetadataImporterProvider
    {
        public IMetadataImporter GetMetadataImporter(ModuleDefinition module) => new RuntimeApiImporter(module);
    }

    private sealed class RuntimeApiImporter(ModuleDefinition target) : DefaultMetadataImporter(target)
    {
        protected override IMetadataScope ImportScope(TypeReference type)
        {
            if (type.IsPrimitive || type.MetadataType is MetadataType.Void or MetadataType.Object or MetadataType.String)
            {
                return module.TypeSystem.CoreLibrary;
            }

            // In which assembly any other type lives differs by target
            return type.Scope != type.Module.TypeSystem.CoreLibrary
                ? base.ImportScope(type)
                : throw new InvalidOperationException($"The runtime API called by injected code uses '{type.FullName}'. Only primitive types and types of the runtime itself can be imported.");
        }
    }

    /// <summary>Retargeting of the scopes and the like in the PDB (local scopes, hoisted scopes of state machines, resume points of async) that pointed to original instructions.</summary>
    private sealed class DebugRetargets
    {
        private readonly List<(ScopeDebugInformation Scope, int Start, int End)> _scopes = [];
        private readonly List<(StateMachineScope Scope, int Start, int End)> _stateMachineScopes = [];
        private readonly List<(AsyncMethodBodyDebugInformation Async, int Index, int Offset)> _resumes = [];
        private readonly Dictionary<int, SequencePoint> _sequencePoints = [];
        // Original offset → what to do when a probe is inserted at that offset (looked up per statement, so not a scan of all scopes)
        private readonly Dictionary<int, List<Action<Instruction>>> _moves = [];
        private readonly HashSet<SequencePoint> _replacedSequencePoints = [];
        private readonly List<SequencePoint> _movedSequencePoints = [];

        public static DebugRetargets Capture(MethodDefinition method)
        {
            var retargets = new DebugRetargets();
            var debug = method.DebugInformation;
            foreach (var point in debug.SequencePoints)
            {
                retargets._sequencePoints.TryAdd(point.Offset, point);
            }

            if (debug.Scope is { } root)
            {
                retargets.CaptureScope(root);
            }

            foreach (var information in method.CustomDebugInformations)
            {
                switch (information)
                {
                    case StateMachineScopeDebugInformation stateMachine:
                        foreach (var scope in stateMachine.Scopes)
                        {
                            retargets._stateMachineScopes.Add((scope, scope.Start.Offset, scope.End.IsEndOfMethod ? -1 : scope.End.Offset));
                        }

                        break;
                    case AsyncMethodBodyDebugInformation async:
                        for (var index = 0; index < async.Resumes.Count; index++)
                        {
                            retargets._resumes.Add((async, index, async.Resumes[index].Offset));
                        }

                        break;
                }
            }

            foreach (var (scope, start, end) in retargets._scopes)
            {
                retargets.OnProbeAt(start, probeStart => scope.Start = new InstructionOffset(probeStart));
                retargets.OnProbeAt(end, probeStart => scope.End = new InstructionOffset(probeStart));
            }

            foreach (var (scope, start, end) in retargets._stateMachineScopes)
            {
                retargets.OnProbeAt(start, probeStart => scope.Start = new InstructionOffset(probeStart));
                retargets.OnProbeAt(end, probeStart => scope.End = new InstructionOffset(probeStart));
            }

            foreach (var (async, index, resume) in retargets._resumes)
            {
                retargets.OnProbeAt(resume, probeStart => async.Resumes[index] = new InstructionOffset(probeStart));
            }

            return retargets;
        }

        private void OnProbeAt(int offset, Action<Instruction> move)
        {
            if (!_moves.TryGetValue(offset, out var moves))
            {
                _moves[offset] = moves = [];
            }

            moves.Add(move);
        }

        private void CaptureScope(ScopeDebugInformation scope)
        {
            _scopes.Add((scope, scope.Start.Offset, scope.End.IsEndOfMethod ? -1 : scope.End.Offset));
            if (scope.HasScopes)
            {
                foreach (var child in scope.Scopes)
                {
                    CaptureScope(child);
                }
            }
        }

        /// <summary>Retargeting after instructions were added at the start of the method. Scopes that started at the start of the method now start from the added instruction (sequence points are not moved).</summary>
        public void MoveMethodStart(Instruction start)
        {
            foreach (var (scope, scopeStart, _) in _scopes)
            {
                if (scopeStart == 0) scope.Start = new InstructionOffset(start);
            }

            foreach (var (scope, scopeStart, _) in _stateMachineScopes)
            {
                if (scopeStart == 0) scope.Start = new InstructionOffset(start);
            }
        }

        /// <summary>Retargeting after a probe was inserted just before the instruction at the original offset <paramref name="offset"/>. The sequence point of the statement is moved to the start of the probe.</summary>
        public void Apply(int offset, Instruction probeStart)
        {
            if (_moves.TryGetValue(offset, out var moves))
            {
                foreach (var move in moves)
                {
                    move(probeStart);
                }
            }

            if (_sequencePoints.TryGetValue(offset, out var point))
            {
                _replacedSequencePoints.Add(point);
                _movedSequencePoints.Add(new SequencePoint(probeStart, point.Document)
                {
                    StartLine = point.StartLine,
                    StartColumn = point.StartColumn,
                    EndLine = point.EndLine,
                    EndColumn = point.EndColumn,
                });
            }
        }

        /// <summary>Replaces the sequence points of the statements with the moved ones, sorted by offset (a portable PDB is delta-encoded). Called after the offsets are fixed.</summary>
        public void RewriteSequencePoints(MethodDefinition method)
        {
            var points = method.DebugInformation.SequencePoints;
            var sorted = points.Where(point => !_replacedSequencePoints.Contains(point)).Concat(_movedSequencePoints).OrderBy(point => point.Offset).ToList();
            points.Clear();
            foreach (var point in sorted)
            {
                points.Add(point);
            }
        }
    }
}
