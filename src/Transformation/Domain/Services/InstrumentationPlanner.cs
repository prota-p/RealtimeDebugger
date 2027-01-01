using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using RealtimeDebugger.Governance;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Transformation.Domain.Models.Planning;

namespace RealtimeDebugger.Transformation.Domain.Services;

/// <summary>Makes the instrumentation plan from a compiled assembly (DLL + PDB): selection of statements, numbering, Locals.</summary>
/// <remarks>
/// Statement = one sequence point of the PDB (except hidden). Points of excluded documents (<see cref="SourceDocumentPolicy"/> and presence on disk) do not become statements.
/// Synthesized members (accessors of auto properties, accessors and copy ctor of positional records) also become statements if they have points (VS can also set breakpoints there).
/// When points of the same span appear in multiple methods, initializers (which go into multiple ctors) are merged into one statement injected at all sites (shared statement),
/// and others (get and init of positional records) become a statement per IL method. An initializer belongs to no method (methodId -1. Same as top-level statements).
/// Numbering is in order of document path, and in order of source position within a document. Statements of a lambda go into the containing method, and those of a state machine into the kickoff method.
/// </remarks>
[DomainRole(DomainRole.DomainService)]
internal sealed class InstrumentationPlanner(ISourceFileSystem sourceFiles, IReferencedTypeInspector referencedTypes)
{
    private const int Nop = 0x00;
    private const int Ret = 0x2A;

    public InstrumentationPlan Plan(CompiledAssembly assembly, SourceDocumentPolicy policy, bool executionNodes = true)
    {
        var metadata = assembly.Metadata;
        var decoder = new SignatureTypeDecoder(metadata);
        var locator = new LocalsLocator(assembly, decoder, referencedTypes);
        var owners = new UserMethodResolver(assembly, new MethodDisplayNameFormatter(metadata, decoder));

        // One statement = points of the same original span. For initializers, the points of each ctor are merged (shared statement. The first point represents them); others are per IL method
        var groups = TrimToOwnCode(CollectPoints(assembly, policy), method => IsLambdaBody(assembly, method))
            .GroupBy(point => (point.Document, point.Original, Method: point.Initializer ? default : point.Method))
            .Select(group => group.OrderBy(point => MetadataTokens.GetRowNumber(point.Method)).ThenBy(point => point.Offset).ToList())
            .ToList();
        var documents = groups.Select(group => group[0].Document).Distinct()
            .OrderBy(path => Path.GetRelativePath(policy.ProjectDirectory, path), StringComparer.OrdinalIgnoreCase)
            .ToList();
        var documentIndex = documents.Select((path, index) => (path, index)).ToDictionary(pair => pair.path, pair => pair.index, StringComparer.Ordinal);

        var ordered = groups
            .OrderBy(group => documentIndex[group[0].Document])
            .ThenBy(group => group[0].Span.StartLine).ThenBy(group => group[0].Span.StartColumn)
            .ThenBy(group => group[0].Span.EndLine).ThenBy(group => group[0].Span.EndColumn)
            .ThenBy(group => MetadataTokens.GetRowNumber(group[0].Method)).ThenBy(group => group[0].Offset)
            .ToList();

        // Methods per document (methods as seen by the user). In order of their first statement. The same name (static ctor and instance ctor, overloads differing in ref) is separated by body
        var methodsByDocument = documents.Select(_ => new List<(string Name, List<int> Statements, MethodDefinitionHandle Primary)>()).ToList();
        var methodIndexes = new Dictionary<(int Document, string Name, MethodDefinitionHandle Primary), int>();
        var statements = new List<PlannedStatement>();
        foreach (var group in ordered)
        {
            var point = group[0];
            var statementId = statements.Count;
            var docIndex = documentIndex[point.Document];
            var methodIndex = -1;
            if (group.Count == 1 && !point.Initializer && owners.Resolve(point.Method) is { Name: { } name } owner)
            {
                var methods = methodsByDocument[docIndex];
                if (!methodIndexes.TryGetValue((docIndex, name, owner.Primary), out methodIndex))
                {
                    methods.Add((name, [], owner.Primary));
                    methodIndex = methods.Count - 1;
                    methodIndexes.Add((docIndex, name, owner.Primary), methodIndex);
                }

                methods[methodIndex].Statements.Add(statementId);
            }

            statements.Add(new PlannedStatement(
                statementId,
                docIndex,
                methodIndex,
                point.Span,
                [.. group.Select(site => new InjectionSite(MetadataTokens.GetToken(site.Method), site.Offset))],
                CommonVariables(group, locator),
                ExecutionNodeEntryStatementId: -1));
        }

        var wraps = executionNodes ? PlanExecutionNodeWraps(assembly, statements) : [];
        var wrapByMethod = wraps.ToDictionary(wrap => wrap.MethodToken);
        for (var index = 0; index < statements.Count; index++)
        {
            // A shared statement (the same span appears in multiple IL methods) is decided by the wrap of the representative site. Statements up to the base call of a ctor are outside the wrap
            var site = statements[index].Sites[0];
            if (wrapByMethod.TryGetValue(site.MethodToken, out var wrap) && site.IlOffset > wrap.AfterCallOffset)
            {
                statements[index] = statements[index] with { ExecutionNodeEntryStatementId = wrap.EntryStatementId };
            }
        }

        var (loops, loopUnanalyzed) = PlanLoops(assembly, statements, wraps);

        var plannedDocuments = documents.Select((path, index) => new PlannedDocument(
            path,
            groups.First(group => group[0].Document == path)[0].Sha256,
            [.. methodsByDocument[index].Select(method => new PlannedMethod(method.Name, EntryStatement(method.Statements, method.Primary, ordered)))]))
            .ToList();

        return new InstrumentationPlan(plannedDocuments, statements, wraps, loops, loopUnanalyzed, PlannedStaticTypes.Number(statements), locator.DroppedVariableCount);
    }

    /// <summary>
    /// Extracts the loops of the IL methods that get a wrap, names them by the head statement and numbers them. The directly enclosing loop is written to each statement (rewrites <paramref name="statements"/>).
    /// </summary>
    /// <remarks>
    /// A loop can be named if the start of its head block is the start of a statement in the wrap. Other loops (loops made by the compiler, not in the source) are not handled.
    /// Methods not counted (their entry statement is returned): cannot be analyzed / a loop that cannot be named encloses one that can (no place to reset the inner iteration) / has a shared statement (the same head statement appears in multiple IL methods).
    /// Which loop a statement is in is decided by the textual range (<c>Log()</c> in <c>if (x) { Log(); break; }</c> does not belong to the cycle, but is in the body).
    /// For a state machine type, only <c>MoveNext</c> is looked at, after converting the dispatch to the logical control flow (<see cref="LoopAnalyzer.Analyze"/>).
    /// </remarks>
    private static (List<PlannedLoop> Loops, List<int> Unanalyzed) PlanLoops(CompiledAssembly assembly, List<PlannedStatement> statements, List<PlannedExecutionNodeWrap> wraps)
    {
        var loops = new List<PlannedLoop>();
        var unanalyzed = new SortedSet<int>();
        var sitesByMethod = statements
            .SelectMany(statement => statement.Sites.Select(site => (statement.StatementId, Shared: statement.Sites.Count > 1, site)))
            .ToLookup(pair => pair.site.MethodToken);
        var metadata = assembly.Metadata;
        foreach (var wrap in wraps.OrderBy(wrap => wrap.EntryStatementId).ThenBy(wrap => wrap.MethodToken))
        {
            var method = (MethodDefinitionHandle)MetadataTokens.EntityHandle(wrap.MethodToken);
            Func<int, bool>? isStateField = null;
            if (wrap.Kind == ExecutionNodeWrapKind.StateMachine)
            {
                // Only MoveNext for a state machine (the body of an iterator's finally is a separate method and cannot share the slot positions of the same node)
                if (metadata.GetString(metadata.GetMethodDefinition(method).Name) != "MoveNext")
                {
                    continue;
                }

                isStateField = token => FieldName(metadata, token) == CompilerGeneratedNames.StateField;
            }

            if (assembly.Body(method) is not { } body)
            {
                continue;
            }

            var found = LoopAnalyzer.Analyze(body, isStateField);
            if (found == null)
            {
                unanalyzed.Add(wrap.EntryStatementId);
                continue;
            }

            var inWrap = sitesByMethod[wrap.MethodToken].Where(pair => pair.site.IlOffset > wrap.AfterCallOffset).ToList();
            var headOf = inWrap.GroupBy(pair => pair.site.IlOffset).ToDictionary(group => group.Key, group => group.First().StatementId);
            var named = found.Select(loop => headOf.ContainsKey(loop.HeadOffset)).ToArray();
            if (!named.Contains(true))
            {
                continue;
            }

            if (Enumerable.Range(0, found.Count).Any(index => named[index] && found[index].Parent >= 0 && !named[found[index].Parent])
                || inWrap.Any(pair => pair.Shared))
            {
                unanalyzed.Add(wrap.EntryStatementId);
                continue;
            }

            // Keep only the loops that can be named (only those whose parent is kept remain, so the outer-first order is unchanged)
            var kept = Enumerable.Range(0, found.Count).Where(index => named[index]).ToList();
            var slotOf = kept.Select((index, slot) => (index, slot)).ToDictionary(pair => pair.index, pair => pair.slot);
            var first = loops.Count;
            for (var slot = 0; slot < kept.Count; slot++)
            {
                var loop = found[kept[slot]];
                var descendants = 0;
                for (var later = slot + 1; later < kept.Count && IsInside(found, kept[later], kept[slot]); later++)
                {
                    descendants++;
                }

                loops.Add(new PlannedLoop(
                    wrap.MethodToken,
                    headOf[loop.HeadOffset],
                    loop.Parent < 0 ? -1 : first + slotOf[loop.Parent],
                    slot,
                    kept.Count,
                    descendants));
            }

            foreach (var (statementId, _, site) in inWrap)
            {
                if (InnermostLoop(found, kept, site.IlOffset) is { } innermost)
                {
                    statements[statementId] = statements[statementId] with { LoopId = first + slotOf[innermost] };
                }
            }

            // A head statement belongs to its own loop regardless of how the ranges overlap
            for (var slot = 0; slot < kept.Count; slot++)
            {
                var head = loops[first + slot].HeadStatementId;
                statements[head] = statements[head] with { LoopId = first + slot };
            }
        }

        return (loops, [.. unanalyzed]);

        // A state machine with type arguments refers to its own fields through the closed type (by MemberRef)
        static string? FieldName(MetadataReader metadata, int token)
        {
            var handle = MetadataTokens.EntityHandle(token);
            return handle.Kind switch
            {
                HandleKind.FieldDefinition => metadata.GetString(metadata.GetFieldDefinition((FieldDefinitionHandle)handle).Name),
                HandleKind.MemberReference => metadata.GetString(metadata.GetMemberReference((MemberReferenceHandle)handle).Name),
                _ => null,
            };
        }

        static bool IsInside(IReadOnlyList<MethodLoop> found, int index, int ancestor)
        {
            for (var parent = found[index].Parent; parent >= 0; parent = found[parent].Parent)
            {
                if (parent == ancestor)
                {
                    return true;
                }
            }

            return false;
        }

        // Loop with the smallest textual range. For loops with the same range (a layout where the outer head is in the middle of the inner range), take the one whose cycle the position belongs to
        static int? InnermostLoop(IReadOnlyList<MethodLoop> found, List<int> kept, int offset)
        {
            int? best = null;
            foreach (var index in kept)
            {
                var loop = found[index];
                if (offset < loop.Start || offset >= loop.End)
                {
                    continue;
                }

                if (best is not { } current
                    || loop.End - loop.Start < found[current].End - found[current].Start
                    || (loop.End - loop.Start == found[current].End - found[current].Start && loop.Blocks.Any(block => block.Start <= offset && offset < block.End)))
                {
                    best = index;
                }
            }

            return best;
        }
    }

    /// <summary>
    /// IL methods to put an Execution Node wrap in, and their entry statements (the statement whose IL position is first in the wrap). Wraps every IL method that has statements.
    /// </summary>
    /// <remarks>
    /// Methods of a state machine type (MoveNext, finally of an iterator) refer to one entry statement per type (the first statement of MoveNext) (the same node across resumes).
    /// For the ctor of a class, only what follows the base / this ctor call is wrapped (it cannot be put in a try while this is under construction). A ctor whose call cannot be found,
    /// or that has no statements after it, is not wrapped (the statements in it are attached to the outer node).
    /// </remarks>
    private static List<PlannedExecutionNodeWrap> PlanExecutionNodeWraps(CompiledAssembly assembly, List<PlannedStatement> statements)
    {
        var metadata = assembly.Metadata;
        var wraps = new List<PlannedExecutionNodeWrap>();
        var stateMachines = new Dictionary<TypeDefinitionHandle, List<(int MethodToken, bool IsMoveNext, int Offset, int StatementId)>>();
        foreach (var sites in statements
                     .SelectMany(statement => statement.Sites.Select(site => (statement.StatementId, site)))
                     .GroupBy(pair => pair.site.MethodToken)
                     .OrderBy(group => group.Key))
        {
            var handle = (MethodDefinitionHandle)MetadataTokens.EntityHandle(sites.Key);
            var definition = metadata.GetMethodDefinition(handle);
            var name = metadata.GetString(definition.Name);
            var declaringType = definition.GetDeclaringType();
            if (CompilerGeneratedNames.StateMachine.IsMatch(metadata.GetString(metadata.GetTypeDefinition(declaringType).Name)))
            {
                if (!stateMachines.TryGetValue(declaringType, out var members))
                {
                    stateMachines[declaringType] = members = [];
                }

                members.AddRange(sites.Select(pair => (sites.Key, name == "MoveNext", pair.site.IlOffset, pair.StatementId)));
            }
            else if (name == ".ctor" && !IsValueType(metadata, declaringType))
            {
                var call = InitializerEnd(assembly, handle);
                var body = sites.Where(pair => pair.site.IlOffset > call).ToList();
                if (call >= 0 && body.Count > 0)
                {
                    wraps.Add(new PlannedExecutionNodeWrap(sites.Key, body.MinBy(pair => pair.site.IlOffset).StatementId, ExecutionNodeWrapKind.Constructor, call));
                }
            }
            else
            {
                wraps.Add(new PlannedExecutionNodeWrap(sites.Key, sites.MinBy(pair => pair.site.IlOffset).StatementId, ExecutionNodeWrapKind.Method));
            }
        }

        foreach (var members in stateMachines.Values)
        {
            // For a type with no statements in MoveNext (only the body of finally has statements), the first statement in the type is the entry
            var entry = members.OrderByDescending(member => member.IsMoveNext).ThenBy(member => member.MethodToken).ThenBy(member => member.Offset).First().StatementId;
            wraps.AddRange(members.Select(member => member.MethodToken).Distinct()
                .Select(token => new PlannedExecutionNodeWrap(token, entry, ExecutionNodeWrapKind.StateMachine)));
        }

        return [.. wraps.OrderBy(wrap => wrap.MethodToken)];
    }

    /// <summary>Entry of a method = the first point of the method's own body (MoveNext for async / iterator). `{` in Debug, the first statement in Release. The base / this call for a ctor.</summary>
    private static int EntryStatement(List<int> statementIds, MethodDefinitionHandle primary, List<List<Point>> ordered)
    {
        var own = statementIds.Where(id => ordered[id][0].Method == primary).OrderBy(id => ordered[id][0].Offset).ToList();
        return own.Count > 0 ? own[0] : statementIds[0];
    }

    /// <summary>
    /// Locals of a shared statement are the part common to all sites (variables whose name, type and route are all the same). In the order of the representative site.
    /// For statements up to the base / this call, this is excluded (reading the value of an object under construction would run user getters / ToString that assume the state of base).
    /// </summary>
    private static IReadOnlyList<PlannedVariable> CommonVariables(List<Point> sites, LocalsLocator locator)
    {
        var first = locator.Locate(sites[0].Method, sites[0].Offset);
        var others = sites.Skip(1).Select(site => locator.Locate(site.Method, site.Offset)).ToList();
        var common = others.Count == 0 ? first : [.. first.Where(variable => others.All(other => other.Contains(variable)))];
        return sites[0].BeforeBaseCall ? [.. common.Where(variable => variable.Route != VariableRoute.ThisRoot)] : common;
    }

    private List<Point> CollectPoints(CompiledAssembly assembly, SourceDocumentPolicy policy)
    {
        var metadata = assembly.Metadata;
        var admitted = new Dictionary<DocumentHandle, (bool Admitted, string Path, byte[]? Sha256)>();
        var points = new List<Point>();
        foreach (var method in metadata.MethodDefinitions)
        {
            var (initializers, beforeBaseCall) = InitializerOffsets(assembly, method);
            foreach (var point in assembly.SequencePoints(method))
            {
                if (point.IsHidden)
                {
                    continue;
                }

                if (!admitted.TryGetValue(point.Document, out var document))
                {
                    var path = assembly.DocumentPath(point.Document);
                    document = (policy.Admits(path) && sourceFiles.Exists(path), path, Sha256Of(assembly.Pdb, point.Document));
                    admitted[point.Document] = document;
                }

                if (document.Admitted)
                {
                    var span = new StatementSpan
                    {
                        StartLine = point.StartLine,
                        StartColumn = point.StartColumn,
                        EndLine = point.EndLine,
                        EndColumn = point.EndColumn,
                    };
                    points.Add(new Point(
                        method,
                        point.Offset,
                        document.Path,
                        document.Sha256,
                        span,
                        (point.StartLine, point.StartColumn, point.EndLine, point.EndColumn),
                        initializers.Contains(point.Offset),
                        beforeBaseCall.Contains(point.Offset)));
                }
            }
        }

        // The body of a lambda in an initializer is also an initializer (even with one ctor, the lambda is a method separate from the ctor)
        var initializerSpans = points.Where(point => point.Initializer).ToLookup(point => point.Document);
        points = [.. points.Select(point => !point.Initializer && initializerSpans[point.Document].Any(outer =>
                outer.Method != point.Method && Contains(outer.Span, point.Span))
            ? point with { Initializer = true }
            : point)];

        // When the same method has 2 points of the same span (a statement with a switch expression, the dispose side of `}` for a using declaration), only the first point becomes a statement (1 span = 1 statement).
        // Points of the same span in different methods are kept (Plan merges initializers into one shared statement, and others are statements per method)
        var repeated = points
            .GroupBy(point => (point.Document, point.Original, point.Method))
            .SelectMany(sameMethod => sameMethod.OrderBy(point => point.Offset).Skip(1))
            .ToHashSet();
        return [.. points.Where(point => !repeated.Contains(point))];
    }

    private static bool Contains(StatementSpan outer, StatementSpan inner) =>
        (inner.StartLine > outer.StartLine || (inner.StartLine == outer.StartLine && inner.StartColumn >= outer.StartColumn))
        && (inner.EndLine < outer.EndLine || (inner.EndLine == outer.EndLine && inner.EndColumn <= outer.EndColumn));

    /// <summary>
    /// In a ctor / static ctor, the IL offsets of the points of initializers (field and property initializers), and of the points up to the base / this call
    /// of a class ctor (initializers and the statement of the base call. this is under construction). Empty for anything but a ctor.
    /// </summary>
    /// <remarks>
    /// ctor of a class: points before the point of the base / this call. For an implicit default ctor without a point for the base call, if the point containing the call
    /// does stfld to a field of its own type, that is also an initializer (base arguments cannot assign to its own instance fields).
    /// ctor of a struct / static ctor (no base call): points outside `{` (a point with only nop) and `}` (a point with only ret) of the body.
    /// If there is neither `{` nor `}` (implicit static ctor, primary constructor of a struct), all are initializers. In Release there is no `{`, and if fields are above the ctor,
    /// initializers cannot be told from the first statement of the body, so they are left as statements of the ctor.
    /// </remarks>
    private static (HashSet<int> Initializers, HashSet<int> BeforeBaseCall) InitializerOffsets(CompiledAssembly assembly, MethodDefinitionHandle method)
    {
        var metadata = assembly.Metadata;
        var definition = metadata.GetMethodDefinition(method);
        var name = metadata.GetString(definition.Name);
        if (name is not (".ctor" or ".cctor"))
        {
            return ([], []);
        }

        var all = assembly.SequencePoints(method).OrderBy(point => point.Offset).ToList();
        var visible = all.Where(point => !point.IsHidden).ToList();
        var scan = assembly.Scan(method);
        var codeSize = assembly.Body(method)?.GetILBytes()?.Length ?? 0;
        int EndOf(SequencePoint point) => all.FirstOrDefault(next => next.Offset > point.Offset) is { Document.IsNil: false } next ? next.Offset : codeSize;

        var ownType = definition.GetDeclaringType();
        if (name == ".ctor" && !IsValueType(metadata, ownType))
        {
            var call = InitializerEnd(assembly, method);
            var before = visible.Where(point => point.Offset <= call).ToList();
            if (call < 0 || before.Count == 0)
            {
                return ([], []);
            }

            var last = before[^1];
            var lastIsInitializer = scan.FieldStores.Any(store => store.Offset >= last.Offset && store.Offset < call
                && metadata.GetFieldDefinition((FieldDefinitionHandle)MetadataTokens.EntityHandle(store.FieldToken)).GetDeclaringType() == ownType);
            return ([.. (lastIsInitializer ? before : before[..^1]).Select(point => point.Offset)], [.. before.Select(point => point.Offset)]);
        }

        var open = visible.FirstOrDefault(point => scan.OnlyOpcodesIn(point.Offset, EndOf(point), Nop));
        var close = visible.Count > 0 && scan.OnlyOpcodesIn(visible[^1].Offset, EndOf(visible[^1]), Ret) ? visible[^1] : (SequencePoint?)null;
        if (open.Document.IsNil && close is null)
        {
            return ([.. visible.Select(point => point.Offset)], []);
        }

        if (close is not { } end)
        {
            return ([], []);
        }

        return ([.. visible.Where(point =>
            After(point.StartLine, point.StartColumn, end.EndLine, end.EndColumn)
            || (!open.Document.IsNil && Before(point.EndLine, point.EndColumn, open.StartLine, open.StartColumn)))
            .Select(point => point.Offset)], []);

        static bool After(int line, int column, int endLine, int endColumn) => line > endLine || (line == endLine && column >= endColumn);

        static bool Before(int line, int column, int startLine, int startColumn) => line < startLine || (line == startLine && column <= startColumn);
    }

    private static bool IsValueType(MetadataReader metadata, TypeDefinitionHandle type)
    {
        var baseType = metadata.GetTypeDefinition(type).BaseType;
        return baseType.Kind == HandleKind.TypeReference
            && metadata.GetTypeReference((TypeReferenceHandle)baseType) is var reference
            && metadata.GetString(reference.Namespace) == "System"
            && metadata.GetString(reference.Name) is "ValueType" or "Enum";
    }

    /// <summary>
    /// Trims a span to "the statement's own code": if another statement starts within the span, cuts just before the inner statement that starts first
    /// (contract of `StatementSpan`: "does not contain inner statements").
    /// </summary>
    /// <remarks>
    /// A sequence point takes the span of a statement containing a lambda / switch expression to the end of the body. As is, blanks not covered by the body's statements would be painted in the outer statement's color,
    /// and would look lit even when the body is not running. When the inner statement starts on a later line, cut at column 1 of that line (a span that closes at the start of a line has no characters on it).
    /// Cut only when the inner statement is in the same IL method or in the body of a lambda. Any other method (getter / init within the primary ctor of a positional record)
    /// is a sibling method made from the same declaration, not code within the outer statement, so it is not cut (left as nesting).
    /// The sequence points of the PDB are not changed (the step ranges of VS stay as they are).
    /// </remarks>
    private static List<Point> TrimToOwnCode(List<Point> points, Func<MethodDefinitionHandle, bool> isLambdaBody)
    {
        var trimmed = new List<Point>(points.Count);
        foreach (var document in points.GroupBy(point => point.Document))
        {
            var ordered = document.OrderBy(point => point.Span.StartLine).ThenBy(point => point.Span.StartColumn).ToList();
            for (var index = 0; index < ordered.Count; index++)
            {
                var point = ordered[index];
                var span = point.Span;
                StatementSpan? inner = null;
                // Ordered by start, so once a point starts at or after the end of this span, no later point is inside it
                for (var next = index + 1; next < ordered.Count && Before(ordered[next].Span, span.EndLine, span.EndColumn); next++)
                {
                    var other = ordered[next];
                    if (After(other.Span, span.StartLine, span.StartColumn) && (other.Method == point.Method || isLambdaBody(other.Method)))
                    {
                        inner = other.Span;
                        break;
                    }
                }

                if (inner is null)
                {
                    trimmed.Add(point);
                    continue;
                }

                var sameLine = inner.StartLine == span.StartLine;
                trimmed.Add(point with
                {
                    Span = new StatementSpan
                    {
                        StartLine = span.StartLine,
                        StartColumn = span.StartColumn,
                        EndLine = inner.StartLine,
                        EndColumn = sameLine ? inner.StartColumn : 1,
                    },
                });
            }
        }

        return trimmed;

        static bool After(StatementSpan other, int line, int column) =>
            other.StartLine > line || (other.StartLine == line && other.StartColumn > column);

        static bool Before(StatementSpan other, int line, int column) =>
            other.StartLine < line || (other.StartLine == line && other.StartColumn < column);
    }

    /// <summary>IL method of the body of a lambda (for an async lambda, also MoveNext of the state machine).</summary>
    private static bool IsLambdaBody(CompiledAssembly assembly, MethodDefinitionHandle method)
    {
        var metadata = assembly.Metadata;
        var name = metadata.GetString(metadata.GetMethodDefinition(method).Name);
        if (name == "MoveNext" && assembly.KickoffMethod(method) is { IsNil: false } kickoff)
        {
            name = metadata.GetString(metadata.GetMethodDefinition(kickoff).Name);
        }

        return CompilerGeneratedNames.Lambda.IsMatch(name);
    }

    /// <summary>Offset of the base / this call of a ctor (points up to it are field initializers and arguments of the base call). -1 if not a ctor.</summary>
    private static int InitializerEnd(CompiledAssembly assembly, MethodDefinitionHandle method)
    {
        var metadata = assembly.Metadata;
        var definition = metadata.GetMethodDefinition(method);
        if (metadata.GetString(definition.Name) != ".ctor")
        {
            return -1;
        }

        var ownType = definition.GetDeclaringType();
        var baseType = metadata.GetTypeDefinition(ownType).BaseType;
        foreach (var (offset, token) in assembly.Scan(method).Calls)
        {
            var callee = MetadataTokens.EntityHandle(token);
            var (name, parent) = callee.Kind switch
            {
                HandleKind.MethodDefinition => (metadata.GetString(metadata.GetMethodDefinition((MethodDefinitionHandle)callee).Name),
                    (EntityHandle)metadata.GetMethodDefinition((MethodDefinitionHandle)callee).GetDeclaringType()),
                HandleKind.MemberReference => (metadata.GetString(metadata.GetMemberReference((MemberReferenceHandle)callee).Name),
                    metadata.GetMemberReference((MemberReferenceHandle)callee).Parent),
                _ => ("", default),
            };
            if (name == ".ctor" && (parent == (EntityHandle)ownType || parent == baseType || IsInstantiationOf(metadata, parent, baseType)))
            {
                return offset;
            }
        }

        return -1;
    }

    private static bool IsInstantiationOf(MetadataReader metadata, EntityHandle parent, EntityHandle baseType)
    {
        if (parent.Kind != HandleKind.TypeSpecification || baseType.Kind != HandleKind.TypeSpecification)
        {
            return false;
        }

        return metadata.GetBlobContent(metadata.GetTypeSpecification((TypeSpecificationHandle)parent).Signature)
            .SequenceEqual(metadata.GetBlobContent(metadata.GetTypeSpecification((TypeSpecificationHandle)baseType).Signature));
    }

    public static bool HasAttribute(MetadataReader metadata, CustomAttributeHandleCollection attributes, string attributeName)
    {
        foreach (var handle in attributes)
        {
            var constructor = metadata.GetCustomAttribute(handle).Constructor;
            var type = constructor.Kind switch
            {
                HandleKind.MemberReference => metadata.GetMemberReference((MemberReferenceHandle)constructor).Parent,
                HandleKind.MethodDefinition => metadata.GetMethodDefinition((MethodDefinitionHandle)constructor).GetDeclaringType(),
                _ => default,
            };
            var name = type.Kind switch
            {
                HandleKind.TypeReference => metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)type).Name),
                HandleKind.TypeDefinition => metadata.GetString(metadata.GetTypeDefinition((TypeDefinitionHandle)type).Name),
                _ => "",
            };
            if (name == attributeName)
            {
                return true;
            }
        }

        return false;
    }

    private static byte[]? Sha256Of(MetadataReader pdb, DocumentHandle handle)
    {
        var document = pdb.GetDocument(handle);
        return !document.HashAlgorithm.IsNil && pdb.GetGuid(document.HashAlgorithm) == Sha256Algorithm && !document.Hash.IsNil
            ? pdb.GetBlobBytes(document.Hash)
            : null;
    }

    private static readonly Guid Sha256Algorithm = new("8829d00f-11b8-4213-878b-770e8597ac16");

    /// <param name="Span">Span of the statement (trimmed by <see cref="TrimToOwnCode"/>).</param>
    /// <param name="Original">Span in the PDB (start line / column, end line / column). Key for grouping the points of the same statement.</param>
    /// <param name="Initializer">Point of an initializer (belongs to no method).</param>
    /// <param name="BeforeBaseCall">Point up to the base / this call of a class ctor (this is under construction, so it is not put in Locals).</param>
    private sealed record Point(
        MethodDefinitionHandle Method,
        int Offset,
        string Document,
        byte[]? Sha256,
        StatementSpan Span,
        (int, int, int, int) Original,
        bool Initializer,
        bool BeforeBaseCall);

    /// <summary>IL method → method as seen by the user (display name, and the method of the body that decides the entry). A null display name means top-level statements.</summary>
    private sealed class UserMethodResolver(CompiledAssembly assembly, MethodDisplayNameFormatter formatter)
    {
        private readonly MetadataReader _metadata = assembly.Metadata;
        private readonly Dictionary<MethodDefinitionHandle, (string? Name, MethodDefinitionHandle Primary)> _resolved = [];

        public (string? Name, MethodDefinitionHandle Primary) Resolve(MethodDefinitionHandle method)
        {
            if (!_resolved.TryGetValue(method, out var owner))
            {
                owner = ResolveCore(method);
                _resolved[method] = owner;
            }

            return owner;
        }

        private (string? Name, MethodDefinitionHandle Primary) ResolveCore(MethodDefinitionHandle method)
        {
            var definition = _metadata.GetMethodDefinition(method);
            var name = _metadata.GetString(definition.Name);
            var declaringName = _metadata.GetString(_metadata.GetTypeDefinition(definition.GetDeclaringType()).Name);

            if (name == "MoveNext" && CompilerGeneratedNames.StateMachine.IsMatch(declaringName) && assembly.KickoffMethod(method) is { IsNil: false } kickoff)
            {
                var kicked = Resolve(kickoff);
                // The kickoff itself has no points, so the entry is the first point of MoveNext
                return kicked.Primary == kickoff ? (kicked.Name, method) : kicked;
            }

            if (name == CompilerGeneratedNames.TopLevelEntryPoint)
            {
                return (null, method);
            }

            var userType = UserTypeOf(definition.GetDeclaringType());
            if (CompilerGeneratedNames.LocalFunction.Match(name) is { Success: true } localFunction)
            {
                return (formatter.FormatLocalFunction(method, userType, localFunction.Groups["outer"].Value, localFunction.Groups["name"].Value), method);
            }

            if (CompilerGeneratedNames.Lambda.Match(name) is { Success: true } lambda)
            {
                var outer = lambda.Groups["outer"].Value;
                if (outer == CompilerGeneratedNames.TopLevelEntryPoint)
                {
                    return (null, method);
                }

                var enclosing = FindEnclosing(userType, outer, method);
                // If the containing method is async / iterator, resolve through the body (MoveNext) (going directly to the kickoff would give a different entry body, and it would be treated as a separate method)
                return enclosing.IsNil ? (formatter.Format(method), method) : Resolve(BodyOf(enclosing));
            }

            return (formatter.Format(method), method);
        }

        /// <summary>User type outside the display class / `&lt;&gt;c` / state machine.</summary>
        private TypeDefinitionHandle UserTypeOf(TypeDefinitionHandle type)
        {
            var definition = _metadata.GetTypeDefinition(type);
            while (CompilerGeneratedNames.IsGenerated(_metadata.GetString(definition.Name)) && definition.IsNested)
            {
                type = definition.GetDeclaringType();
                definition = _metadata.GetTypeDefinition(type);
            }

            return type;
        }

        /// <summary>Containing method of a lambda. Among overloads of the same name, the one whose range of point lines contains the line of the lambda's point.</summary>
        private MethodDefinitionHandle FindEnclosing(TypeDefinitionHandle userType, string outerName, MethodDefinitionHandle lambda)
        {
            var candidates = _metadata.GetTypeDefinition(userType).GetMethods()
                .Where(handle => _metadata.GetString(_metadata.GetMethodDefinition(handle).Name) == outerName)
                .ToList();
            if (candidates.Count <= 1)
            {
                return candidates.FirstOrDefault();
            }

            var lambdaLine = assembly.SequencePoints(lambda).Where(point => !point.IsHidden).Select(point => point.StartLine).DefaultIfEmpty(0).First();
            foreach (var candidate in candidates)
            {
                var body = BodyOf(candidate);
                var lines = assembly.SequencePoints(body).Where(point => !point.IsHidden).Select(point => point.StartLine).ToList();
                if (lines.Count > 0 && lambdaLine >= lines.Min() && lambdaLine <= lines.Max())
                {
                    return candidate;
                }
            }

            return candidates[0];
        }

        /// <summary>MoveNext for the kickoff of async / iterator (the points are there).</summary>
        private MethodDefinitionHandle BodyOf(MethodDefinitionHandle method)
        {
            foreach (var type in _metadata.TypeDefinitions)
            {
                var definition = _metadata.GetTypeDefinition(type);
                if (!CompilerGeneratedNames.StateMachine.IsMatch(_metadata.GetString(definition.Name)))
                {
                    continue;
                }

                foreach (var candidate in definition.GetMethods())
                {
                    if (_metadata.GetString(_metadata.GetMethodDefinition(candidate).Name) == "MoveNext" && assembly.KickoffMethod(candidate) == method)
                    {
                        return candidate;
                    }
                }
            }

            return method;
        }
    }
}
