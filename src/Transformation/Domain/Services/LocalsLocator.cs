using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using RealtimeDebugger.Governance;
using RealtimeDebugger.Transformation.Domain.Models.Planning;

namespace RealtimeDebugger.Transformation.Domain.Services;

/// <summary>Decides from PDB + IL the variables that can be read just before a statement (IL offset), and the routes for loading their values (Locals).</summary>
/// <remarks>
/// Rule: those in a local scope of the PDB whose first assignment (stloc / ldloca / stfld) is before this statement. The order is this → parameters (signature order) →
/// primary constructor parameters → locals (order of first assignment). For the same name, the route through a display class takes priority (it is authoritative after capture).
/// Where a variable is located is followed by compiler-generated names (`&lt;name&gt;5__N` / `&lt;&gt;4__this` / `&lt;name&gt;P` / `CS$&lt;&gt;8__locals` / display class).
/// Generated names are not a public contract, so a variable that cannot be followed is only dropped, and the statement (Layer 1) is not dropped.
/// A stateful part confined to the plan of one assembly (<see cref="CompiledAssembly"/> caches the scan results).
/// </remarks>
[DomainRole(DomainRole.DomainService)]
internal sealed class LocalsLocator(CompiledAssembly assembly, SignatureTypeDecoder decoder, IReferencedTypeInspector referencedTypes)
{
    private const GenericParameterAttributes AllowByRefLike = (GenericParameterAttributes)0x20;

    private readonly MetadataReader _metadata = assembly.Metadata;

    // Read once per method / field: Locate is called for every statement, so decoding these again each time is quadratic in the size of a method
    private readonly Dictionary<MethodDefinitionHandle, ScopedLocals?> _scopedLocals = [];
    private readonly Dictionary<MethodDefinitionHandle, IReadOnlyList<(int Start, int Length)>> _hoistedScopes = [];
    private readonly Dictionary<FieldDefinitionHandle, FieldFacts> _fields = [];

    /// <summary>Total number of variables dropped to be on the safe side because it could not be confirmed whether they are byref-like.</summary>
    public int DroppedVariableCount { get; private set; }

    public IReadOnlyList<PlannedVariable> Locate(MethodDefinitionHandle method, int offset)
    {
        var candidates = new Candidates(this, method, offset);
        var definition = _metadata.GetMethodDefinition(method);
        var owner = definition.GetDeclaringType();
        var ownerName = TypeName(owner);
        var isStatic = (definition.Attributes & MethodAttributes.Static) != 0;
        var isMoveNext = CompilerGeneratedNames.StateMachine.IsMatch(ownerName) && _metadata.GetString(definition.Name) == "MoveNext";

        if (isMoveNext)
        {
            AddStateMachine(candidates, owner);
        }
        else
        {
            if (!isStatic)
            {
                AddThisChain(candidates, owner, VariableRoute.ThisRoot);
            }

            AddParameters(candidates, definition);
        }

        AddScopedLocals(candidates, method);
        return candidates.Build();
    }

    /// <summary>Follows according to the type of this: display class (captured variables) / `&lt;&gt;c` (static lambda. Nothing there) / user type (this and primary constructor parameters).</summary>
    private void AddThisChain(Candidates candidates, TypeDefinitionHandle type, VariableRoute route)
    {
        var name = TypeName(type);
        if (CompilerGeneratedNames.IsDisplayClass(name))
        {
            AddDisplayClassFields(candidates, type, route);
        }
        else if (!CompilerGeneratedNames.IsLambdaHolder(name))
        {
            AddUserThis(candidates, type, route, SelfType(type));
        }
    }

    private void AddUserThis(Candidates candidates, TypeDefinitionHandle type, VariableRoute route, SignatureType thisType)
    {
        candidates.Add(Group.This, "this", thisType, route, order: 0);
        foreach (var field in _metadata.GetTypeDefinition(type).GetFields())
        {
            var match = CompilerGeneratedNames.PrimaryConstructorParameter.Match(FieldName(field));
            if (match.Success)
            {
                candidates.Add(Group.PrimaryConstructorParameter, match.Groups["name"].Value, FieldType(field), route.Then(Token(field)), order: 0);
            }
        }
    }

    /// <summary>Fields of a display class = captured variables. Also follows the this beyond `&lt;&gt;4__this`, and the outer display class (`CS$&lt;&gt;8__locals`).</summary>
    private void AddDisplayClassFields(Candidates candidates, TypeDefinitionHandle displayClass, VariableRoute route)
    {
        foreach (var field in _metadata.GetTypeDefinition(displayClass).GetFields())
        {
            var name = FieldName(field);
            var fieldType = FieldType(field);
            var next = route.Then(Token(field)) with { ThroughDisplayClass = true };
            if (name == CompilerGeneratedNames.ThisField)
            {
                if (DefinitionOf(fieldType) is { } thisType)
                {
                    AddUserThis(candidates, thisType, next, fieldType);
                }
            }
            else if (CompilerGeneratedNames.IsOuterDisplayClassField(name))
            {
                if (DefinitionOf(fieldType) is { } outer)
                {
                    AddDisplayClassFields(candidates, outer, next);
                }
            }
            else if (!CompilerGeneratedNames.IsGenerated(name))
            {
                // If this method assigns it, only after that assignment. Always shown in a lambda that does not assign it (only reads the value already captured outside)
                var store = candidates.Scan.FirstFieldStore(Token(field));
                if (store is null || store < candidates.Offset)
                {
                    candidates.Add(Group.Local, name, fieldType, next, order: store ?? -1);
                }
            }
        }
    }

    private void AddParameters(Candidates candidates, MethodDefinition definition)
    {
        var signature = definition.DecodeSignature(decoder, null);
        var isStatic = (definition.Attributes & MethodAttributes.Static) != 0;
        // Param rows exist only for parameters with a name or attributes (the closure parameter of a local function has no row), so iterate by position in the signature
        var rows = definition.GetParameters()
            .Select(handle => _metadata.GetParameter(handle))
            .Where(parameter => parameter.SequenceNumber > 0)
            .ToDictionary(parameter => parameter.SequenceNumber - 1);
        for (var index = 0; index < signature.ParameterTypes.Length; index++)
        {
            var type = signature.ParameterTypes[index];
            var route = new VariableRoute(VariableRouteRoot.Argument, index, []);
            // Closure of a local function: receives the display class struct by byref. The variables are its fields
            if (type.Kind == SignatureTypeForm.ByReference && DefinitionOf(type.Element!) is { } closure && CompilerGeneratedNames.IsDisplayClass(TypeName(closure)))
            {
                AddDisplayClassFields(candidates, closure, route);
                continue;
            }

            if (!rows.TryGetValue(index, out var parameter) || _metadata.GetString(parameter.Name) is not { Length: > 0 } name)
            {
                continue;
            }

            var isOut = (parameter.Attributes & ParameterAttributes.Out) != 0 && type.Kind == SignatureTypeForm.ByReference;
            if (isOut && candidates.Scan.FirstArgumentUse(index + (isStatic ? 0 : 1)) >= candidates.Offset)
            {
                continue; // an out parameter is unassigned until first touched
            }

            candidates.Add(Group.Parameter, name, type, route, order: index);
        }
    }

    /// <summary>MoveNext of a state machine: parameters and hoisted locals are fields. this is `&lt;&gt;4__this` (the display class for an async lambda).</summary>
    private void AddStateMachine(Candidates candidates, TypeDefinitionHandle stateMachine)
    {
        if (!_hoistedScopes.TryGetValue(candidates.Method, out var hoistedScopes))
        {
            _hoistedScopes[candidates.Method] = hoistedScopes = assembly.HoistedLocalScopes(candidates.Method);
        }

        foreach (var field in _metadata.GetTypeDefinition(stateMachine).GetFields())
        {
            var name = FieldName(field);
            var fieldType = FieldType(field);
            var route = VariableRoute.ThisRoot.Then(Token(field));
            var store = candidates.Scan.FirstFieldStore(Token(field));
            var assigned = store is { } stored && stored < candidates.Offset;

            if (name == CompilerGeneratedNames.ThisField)
            {
                if (DefinitionOf(fieldType) is { } thisType)
                {
                    AddThisChain(candidates, thisType, route with { ThroughDisplayClass = CompilerGeneratedNames.IsDisplayClass(TypeName(thisType)) });
                }
            }
            else if (CompilerGeneratedNames.HoistedDisplayClass.IsMatch(name))
            {
                if (assigned && DefinitionOf(fieldType) is { } displayClass)
                {
                    AddDisplayClassFields(candidates, displayClass, route);
                }
            }
            else if (Facts(field).Hoisted is { } hoisted)
            {
                var slot = hoisted.Slot;
                var inScope = slot >= hoistedScopes.Count
                    || (candidates.Offset >= hoistedScopes[slot].Start && candidates.Offset < hoistedScopes[slot].Start + hoistedScopes[slot].Length);
                if (!inScope || !assigned)
                {
                    continue;
                }

                if (DefinitionOf(fieldType) is { } hoistedClosure && CompilerGeneratedNames.IsDisplayClass(TypeName(hoistedClosure)))
                {
                    AddDisplayClassFields(candidates, hoistedClosure, route);
                }
                else
                {
                    candidates.Add(Group.Local, hoisted.Name, fieldType, route, order: store!.Value);
                }
            }
            else if (!CompilerGeneratedNames.IsGeneratedVariable(name))
            {
                candidates.Add(Group.Parameter, name, fieldType, route, order: MetadataTokens.GetRowNumber(field));
            }
        }
    }

    /// <summary>Locals in the local scopes of the PDB. Among compiler-generated locals, for instances of a display class, follows their fields.</summary>
    private void AddScopedLocals(Candidates candidates, MethodDefinitionHandle method)
    {
        if (!_scopedLocals.TryGetValue(method, out var scoped))
        {
            _scopedLocals[method] = scoped = ReadScopedLocals(method);
        }

        if (scoped is null)
        {
            return;
        }

        var localTypes = scoped.Types;
        foreach (var scope in scoped.Scopes)
        {
            if (candidates.Offset < scope.Start || candidates.Offset >= scope.End)
            {
                continue;
            }

            foreach (var local in scope.Locals)
            {
                var name = local.Name;
                var type = localTypes[local.Index];
                var route = new VariableRoute(VariableRouteRoot.Local, local.Index, []);
                var store = candidates.Scan.FirstLocalStore(local.Index);
                var isCompilerLocal = local.Hidden || CompilerGeneratedNames.IsGeneratedVariable(name);
                if (isCompilerLocal)
                {
                    // Instance of a display class. For a class it is null if followed before creation, so only after creation (assignment)
                    if (DefinitionOf(type) is { } displayClass && CompilerGeneratedNames.IsDisplayClass(TypeName(displayClass)) && (type.IsValueType || store < candidates.Offset))
                    {
                        AddDisplayClassFields(candidates, displayClass, route);
                    }

                    continue;
                }

                if (store < candidates.Offset)
                {
                    candidates.Add(Group.Local, name, type, route, order: store);
                }
            }
        }
    }

    private ScopedLocals? ReadScopedLocals(MethodDefinitionHandle method)
    {
        var body = assembly.Body(method);
        if (body is null || body.LocalSignature.IsNil)
        {
            return null;
        }

        var types = _metadata.GetStandaloneSignature(body.LocalSignature).DecodeLocalSignature(decoder, null);
        var scopes = new List<(int Start, int End, IReadOnlyList<(string Name, int Index, bool Hidden)> Locals)>();
        foreach (var scopeHandle in assembly.Pdb.GetLocalScopes(method))
        {
            var scope = assembly.Pdb.GetLocalScope(scopeHandle);
            var locals = new List<(string Name, int Index, bool Hidden)>();
            foreach (var localHandle in scope.GetLocalVariables())
            {
                var local = assembly.Pdb.GetLocalVariable(localHandle);
                if (local.Index < types.Length)
                {
                    locals.Add((assembly.Pdb.GetString(local.Name), local.Index, (local.Attributes & LocalVariableAttributes.DebuggerHidden) != 0));
                }
            }

            scopes.Add((scope.StartOffset, scope.EndOffset, locals));
        }

        return new ScopedLocals(types, scopes);
    }

    /// <summary>Whether it can be boxed into object?[]. Pointers, function pointers, byref-like types and type parameters with `allows ref struct` cannot.</summary>
    private bool IsBoxable(SignatureType type, MethodDefinitionHandle method, out bool unknown)
    {
        unknown = false;
        switch (type.Kind)
        {
            case SignatureTypeForm.Pointer:
            case SignatureTypeForm.FunctionPointer:
                return false;
            case SignatureTypeForm.Primitive:
                return type.Primitive != PrimitiveTypeCode.TypedReference;
            case SignatureTypeForm.ByReference:
                return IsBoxable(type.Element!, method, out unknown);
            case SignatureTypeForm.GenericInstance:
                return !type.IsValueType || IsBoxable(type.Element!, method, out unknown);
            case SignatureTypeForm.Named:
                if (!type.IsValueType)
                {
                    return true;
                }

                if (type.Handle.Kind == HandleKind.TypeDefinition)
                {
                    return !HasByRefLikeAttribute(_metadata.GetTypeDefinition((TypeDefinitionHandle)type.Handle).GetCustomAttributes());
                }

                var byRefLike = referencedTypes.IsByRefLike(type.AssemblyName, type.FullName);
                unknown = byRefLike is null;
                return byRefLike == false;
            case SignatureTypeForm.TypeParameter:
            {
                var definition = _metadata.GetMethodDefinition(method);
                var parameters = _metadata.GetTypeDefinition(definition.GetDeclaringType()).GetGenericParameters();
                return type.Index >= parameters.Count || (_metadata.GetGenericParameter(parameters[type.Index]).Attributes & AllowByRefLike) == 0;
            }
            case SignatureTypeForm.MethodTypeParameter:
            {
                var parameters = _metadata.GetMethodDefinition(method).GetGenericParameters();
                return type.Index >= parameters.Count || (_metadata.GetGenericParameter(parameters[type.Index]).Attributes & AllowByRefLike) == 0;
            }
            default:
                return true;
        }
    }

    private bool HasByRefLikeAttribute(CustomAttributeHandleCollection attributes)
    {
        foreach (var handle in attributes)
        {
            var constructor = _metadata.GetCustomAttribute(handle).Constructor;
            var attributeType = constructor.Kind switch
            {
                HandleKind.MemberReference => _metadata.GetMemberReference((MemberReferenceHandle)constructor).Parent,
                HandleKind.MethodDefinition => _metadata.GetMethodDefinition((MethodDefinitionHandle)constructor).GetDeclaringType(),
                _ => default,
            };
            var name = attributeType.Kind switch
            {
                HandleKind.TypeReference => _metadata.GetString(_metadata.GetTypeReference((TypeReferenceHandle)attributeType).Name),
                HandleKind.TypeDefinition => _metadata.GetString(_metadata.GetTypeDefinition((TypeDefinitionHandle)attributeType).Name),
                _ => "",
            };
            if (name == "IsByRefLikeAttribute")
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Type of this for the user type itself (for a generic type, the form instantiated with its own type parameters).</summary>
    private SignatureType SelfType(TypeDefinitionHandle type)
    {
        var definition = _metadata.GetTypeDefinition(type);
        var isValueType = IsValueTypeDefinition(definition);
        var named = new SignatureType(SignatureTypeForm.Named, SignatureTypeDecoder.DefinitionFullName(_metadata, type),
            _metadata.GetString(_metadata.GetAssemblyDefinition().Name), isValueType, type);
        var genericParameters = definition.GetGenericParameters();
        var self = genericParameters.Count == 0
            ? named
            : new SignatureType(SignatureTypeForm.GenericInstance, IsValueType: isValueType, Element: named,
                Arguments: [.. Enumerable.Range(0, genericParameters.Count).Select(index => new SignatureType(SignatureTypeForm.TypeParameter, Index: index))]);
        // this of a struct is byref (ldarg.0 is T&)
        return isValueType ? new SignatureType(SignatureTypeForm.ByReference, Element: self) : self;
    }

    private bool IsValueTypeDefinition(TypeDefinition definition)
    {
        var baseType = definition.BaseType;
        if (baseType.Kind != HandleKind.TypeReference)
        {
            return false;
        }

        var reference = _metadata.GetTypeReference((TypeReferenceHandle)baseType);
        return _metadata.GetString(reference.Namespace) == "System"
            && _metadata.GetString(reference.Name) is "ValueType" or "Enum";
    }

    /// <summary>If a named type (or a generic instance of it) is a type of the own module, its definition.</summary>
    private static TypeDefinitionHandle? DefinitionOf(SignatureType type) => type.Kind switch
    {
        SignatureTypeForm.Named when type.Handle.Kind == HandleKind.TypeDefinition => (TypeDefinitionHandle)type.Handle,
        SignatureTypeForm.GenericInstance => DefinitionOf(type.Element!),
        SignatureTypeForm.ByReference => DefinitionOf(type.Element!),
        _ => null,
    };


    private string TypeName(TypeDefinitionHandle type) => _metadata.GetString(_metadata.GetTypeDefinition(type).Name);

    private string FieldName(FieldDefinitionHandle field) => Facts(field).Name;

    private SignatureType FieldType(FieldDefinitionHandle field) => Facts(field).Type;

    private FieldFacts Facts(FieldDefinitionHandle field)
    {
        if (!_fields.TryGetValue(field, out var facts))
        {
            var definition = _metadata.GetFieldDefinition(field);
            var name = _metadata.GetString(definition.Name);
            var hoisted = CompilerGeneratedNames.HoistedLocal.Match(name);
            _fields[field] = facts = new FieldFacts(
                name,
                definition.DecodeSignature(decoder, null),
                hoisted.Success ? (int.Parse(hoisted.Groups["n"].Value) - 1, hoisted.Groups["name"].Value) : null);
        }

        return facts;
    }

    /// <param name="Hoisted">For a hoisted local of a state machine (`&lt;name&gt;5__N`): the position N - 1 and the name.</param>
    private sealed record FieldFacts(string Name, SignatureType Type, (int Slot, string Name)? Hoisted);

    /// <summary>The local signature and the local scopes of the PDB of one method.</summary>
    private sealed record ScopedLocals(
        System.Collections.Immutable.ImmutableArray<SignatureType> Types,
        IReadOnlyList<(int Start, int End, IReadOnlyList<(string Name, int Index, bool Hidden)> Locals)> Scopes);

    private static int Token(FieldDefinitionHandle field) => MetadataTokens.GetToken(field);

    private enum Group
    {
        This,
        Parameter,
        PrimaryConstructorParameter,
        Local,
    }

    /// <summary>Place to collect the candidates of one statement. Sorting and resolving the same name are done here.</summary>
    private sealed class Candidates(LocalsLocator locator, MethodDefinitionHandle method, int offset)
    {
        private readonly List<(Group Group, int Order, int Sequence, string Name, SignatureType Type, VariableRoute Route)> _items = [];

        public MethodDefinitionHandle Method { get; } = method;

        public int Offset { get; } = offset;

        public MethodBodyScan Scan { get; } = locator.ScanOf(method);

        public void Add(Group group, string name, SignatureType type, VariableRoute route, int order) =>
            _items.Add((group, order, _items.Count, name, type, route));

        public IReadOnlyList<PlannedVariable> Build()
        {
            var ordered = _items.OrderBy(item => item.Group).ThenBy(item => item.Order).ThenBy(item => item.Sequence).ToList();
            var byName = new Dictionary<string, int>(StringComparer.Ordinal);
            var result = new List<(string Name, SignatureType Type, VariableRoute Route)>();
            foreach (var item in ordered)
            {
                if (byName.TryGetValue(item.Name, out var existing))
                {
                    // The same variable is visible by 2 routes, directly and through a display class (such as a captured parameter). The first position wins, and the route is the display class side
                    if (item.Route.ThroughDisplayClass && !result[existing].Route.ThroughDisplayClass)
                    {
                        result[existing] = (item.Name, item.Type, item.Route);
                    }

                    continue;
                }

                byName[item.Name] = result.Count;
                result.Add((item.Name, item.Type, item.Route));
            }

            var variables = new List<PlannedVariable>();
            foreach (var (name, type, route) in result)
            {
                if (!locator.IsBoxable(type, Method, out var unknown))
                {
                    if (unknown)
                    {
                        locator.DroppedVariableCount++;
                    }

                    continue;
                }

                variables.Add(new PlannedVariable(name, SignatureTypeNames.ClrTypeName(type), route));
            }

            return variables;
        }
    }

    private MethodBodyScan ScanOf(MethodDefinitionHandle method) => assembly.Scan(method);
}
