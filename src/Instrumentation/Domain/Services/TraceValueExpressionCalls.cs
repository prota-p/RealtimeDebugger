using RealtimeDebugger.Governance;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace RealtimeDebugger.Instrumentation.Domain.Services;

/// <summary>Binds a method call in a Trace Value Expression to one method, with a subset of the C# rules. Stateless.</summary>
/// <remarks>
/// It has selection of candidates applicable by implicit conversions, optional arguments, <c>params</c>, inference of type arguments decided in one step from the argument types,
/// lambdas written as arguments (parameter types only as far as decided from the left; the return type from the body), and the extension form of <c>System.Linq.Enumerable</c>.
/// <c>ref</c> / <c>out</c> and named arguments are not accepted. If it cannot be narrowed to one, the call is rejected with the candidates listed (never chosen arbitrarily).
/// </remarks>
[DomainRole(DomainRole.DomainService)]
internal static class TraceValueExpressionCalls
{
    private const int MaxListedCandidates = 5;

    /// <summary>Creates an expression that calls a static method of type if instance is null, and otherwise a method of instance.</summary>
    /// <remarks>
    /// If no method of instance is applicable, extension methods of the same name in <c>System.Linq.Enumerable</c> are searched with instance as the first argument (the same order as C#).
    /// arguments may contain lambdas written as arguments (<see cref="TraceValueLambdaArgument"/>).
    /// </remarks>
    public static Expression Call(
        Expression? instance,
        Type type,
        string name,
        IReadOnlyList<Type>? typeArguments,
        IReadOnlyList<Expression> arguments,
        int position)
    {
        var methods = instance == null ? StaticMethods(type, name) : InstanceMethods(type, name);
        var call = TryBind(instance, methods, type, name, typeArguments, arguments, out var failure);
        if (call != null)
        {
            return call;
        }

        if (instance != null)
        {
            var extensions = ExtensionMethods(name);
            if (extensions.Count > 0)
            {
                var extended = Prepend(instance, arguments);
                var extensionCall = TryBind(null, extensions, typeof(Enumerable), name, typeArguments, extended, out var extensionFailure);
                if (extensionCall != null)
                {
                    return extensionCall;
                }

                if (methods.Count == 0)
                {
                    throw new TraceValueExpressionParseException(
                        $"No method '{name}' exists in type '{type.Name}', and the extension method System.Linq.Enumerable.{name} does not apply: {extensionFailure}",
                        position);
                }
            }
        }

        throw new TraceValueExpressionParseException(failure, position);
    }

    /// <summary>
    /// Produces the candidates for the parameter types of a lambda written as an argument. For each candidate method, collects them as combinations of types, only when the parameter at the position of the lambda is a delegate
    /// and its parameter types are decided by "the receiver, the arguments to the left, and the written type arguments" (the same combination once).
    /// </summary>
    public static List<Type[]> LambdaParameterTypes(
        Expression? instance,
        Type type,
        string name,
        IReadOnlyList<Type>? typeArguments,
        IReadOnlyList<Expression> argumentsSoFar,
        int parameterCount)
    {
        var found = new List<Type[]>();
        CollectLambdaParameterTypes(instance == null ? StaticMethods(type, name) : InstanceMethods(type, name), typeArguments, argumentsSoFar, parameterCount, found);
        if (instance != null)
        {
            CollectLambdaParameterTypes(ExtensionMethods(name), typeArguments, Prepend(instance, argumentsSoFar), parameterCount, found);
        }

        return found;
    }

    /// <summary>Whether <c>System.Linq.Enumerable</c> has a method called name that can be called in the extension form.</summary>
    public static bool IsExtensionName(string name) => ExtensionMethods(name).Count > 0;

    private static void CollectLambdaParameterTypes(
        List<MethodInfo> methods,
        IReadOnlyList<Type>? typeArguments,
        IReadOnlyList<Expression> arguments,
        int parameterCount,
        List<Type[]> found)
    {
        var index = arguments.Count;
        foreach (var method in methods)
        {
            var parameters = method.GetParameters();
            if (index >= parameters.Length)
            {
                continue;
            }

            Dictionary<Type, Type>? inferred = null;
            if (method.IsGenericMethodDefinition)
            {
                inferred = Candidate.InferMap(method, typeArguments, arguments);
                if (inferred == null)
                {
                    continue;
                }
            }
            else if (typeArguments != null)
            {
                continue;
            }

            if (!TryGetDelegateSignature(parameters[index].ParameterType, out var types, out _) || types.Length != parameterCount)
            {
                continue;
            }

            var isClosed = true;
            for (var i = 0; i < types.Length; i++)
            {
                types[i] = inferred == null ? types[i] : Substitute(types[i], inferred);
                isClosed &= !types[i].ContainsGenericParameters && !types[i].IsByRef;
            }

            if (isClosed && !ContainsSequence(found, types))
            {
                found.Add(types);
            }
        }
    }

    private static bool ContainsSequence(List<Type[]> found, Type[] types)
    {
        foreach (var existing in found)
        {
            var same = existing.Length == types.Length;
            for (var i = 0; same && i < types.Length; i++)
            {
                same = existing[i] == types[i];
            }

            if (same)
            {
                return true;
            }
        }

        return false;
    }

    private static Expression[] Prepend(Expression first, IReadOnlyList<Expression> rest)
    {
        var all = new Expression[rest.Count + 1];
        all[0] = first;
        for (var i = 0; i < rest.Count; i++)
        {
            all[i + 1] = rest[i];
        }

        return all;
    }

    /// <summary>Binds to one of methods. If it cannot, null, and failure is the reason.</summary>
    private static Expression? TryBind(
        Expression? instance,
        List<MethodInfo> methods,
        Type type,
        string name,
        IReadOnlyList<Type>? typeArguments,
        IReadOnlyList<Expression> arguments,
        out string failure)
    {
        failure = string.Empty;
        if (methods.Count == 0)
        {
            failure = $"No {(instance == null ? "static " : string.Empty)}method '{name}' exists in type '{type.Name}' (a method nothing calls may have been stripped from the build)."
                + (instance == null ? string.Empty : " Extension methods other than System.Linq.Enumerable are written in the static form: Namespace.Type.Method(x, ...).");
            return null;
        }

        var candidates = new List<Candidate>();
        foreach (var method in methods)
        {
            var candidate = Candidate.TryCreate(method, typeArguments, arguments);
            if (candidate != null)
            {
                candidates.Add(candidate);
            }
        }

        if (candidates.Count == 0)
        {
            failure = $"No overload of '{type.Name}.{name}' accepts {DescribeArguments(arguments)}. 'ref', 'out', named arguments and ref struct types (Span<T>) are not supported. Candidates: {Describe(methods)}";
            return null;
        }

        var best = SelectBest(candidates, arguments);
        if (best == null)
        {
            var applicable = new List<MethodInfo>();
            foreach (var candidate in candidates)
            {
                applicable.Add(candidate.Method);
            }

            failure = $"The call to '{type.Name}.{name}' is ambiguous. Cast the arguments or write the type arguments. Candidates: {Describe(applicable)}";
            return null;
        }

        return Expression.Call(instance, best.Method, best.BuildArguments(arguments));
    }

    // Only System.Linq.Enumerable is searched in the extension form (there is no using where an expression is written).
    private static List<MethodInfo> ExtensionMethods(string name)
    {
        var methods = new List<MethodInfo>();
        foreach (var method in typeof(Enumerable).GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            if (method.Name == name && method.IsDefined(typeof(ExtensionAttribute), inherit: false))
            {
                methods.Add(method);
            }
        }

        return methods;
    }

    /// <summary>Parameter types and return type of a delegate type. Can be read even if open places (type parameters of the method) remain in the type arguments. false if not a delegate.</summary>
    private static bool TryGetDelegateSignature(Type type, out Type[] parameterTypes, out Type returnType)
    {
        parameterTypes = Type.EmptyTypes;
        returnType = typeof(void);
        if (type.BaseType != typeof(MulticastDelegate))
        {
            return false;
        }

        // Do not look up Invoke on a type whose type arguments contain type parameters of the method (Func<TSource, bool>); look it up on the definition and substitute again (readable regardless of the runtime).
        var definition = type.IsGenericType ? type.GetGenericTypeDefinition() : type;
        var invoke = definition.GetMethod("Invoke");
        if (invoke == null)
        {
            return false;
        }

        Dictionary<Type, Type>? map = null;
        if (type.IsGenericType)
        {
            map = new Dictionary<Type, Type>();
            var formals = definition.GetGenericArguments();
            var actuals = type.GetGenericArguments();
            for (var i = 0; i < formals.Length; i++)
            {
                map[formals[i]] = actuals[i];
            }
        }

        var parameters = invoke.GetParameters();
        parameterTypes = new Type[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            parameterTypes[i] = map == null ? parameters[i].ParameterType : Substitute(parameters[i].ParameterType, map);
        }

        returnType = map == null ? invoke.ReturnType : Substitute(invoke.ReturnType, map);
        return true;
    }

    /// <summary>Replaces the type parameters inside type, only those in map.</summary>
    private static Type Substitute(Type type, Dictionary<Type, Type> map)
    {
        if (type.IsGenericParameter)
        {
            return map.TryGetValue(type, out var substituted) ? substituted : type;
        }

        if (type.IsByRef)
        {
            return Substitute(type.GetElementType()!, map).MakeByRefType();
        }

        if (type.IsArray)
        {
            var element = Substitute(type.GetElementType()!, map);
            return type.GetArrayRank() == 1 ? element.MakeArrayType() : element.MakeArrayType(type.GetArrayRank());
        }

        if (!type.IsGenericType || !type.ContainsGenericParameters)
        {
            return type;
        }

        var arguments = type.GetGenericArguments();
        for (var i = 0; i < arguments.Length; i++)
        {
            arguments[i] = Substitute(arguments[i], map);
        }

        return type.GetGenericTypeDefinition().MakeGenericType(arguments);
    }

    /// <summary>Applies the lambda to delegateType. true if the number of parameters matches, the body is bound for that combination of types, and the type of the body converts to the return type.</summary>
    private static bool TryBindLambda(TraceValueLambdaArgument lambda, Type delegateType, out TraceValueLambdaArgument.Binding binding, out Type returnType)
    {
        binding = null!;
        if (!TryGetDelegateSignature(delegateType, out var types, out returnType) || types.Length != lambda.ParameterCount)
        {
            return false;
        }

        var found = lambda.Find(types);
        if (found == null)
        {
            return false;
        }

        binding = found;
        return returnType == typeof(void) || (found.Body.Type != typeof(void) && ImplicitConversion.CanConvert(found.Body, returnType));
    }

    private static bool Accepts(Expression argument, Type parameterType) =>
        argument is TraceValueLambdaArgument lambda
            ? TryBindLambda(lambda, parameterType, out _, out _)
            : ImplicitConversion.CanConvert(argument, parameterType);

    private static Expression ConvertArgument(Expression argument, Type parameterType)
    {
        if (!(argument is TraceValueLambdaArgument lambda))
        {
            return ImplicitConversion.Convert(argument, parameterType);
        }

        TryBindLambda(lambda, parameterType, out var binding, out var returnType);
        // For a delegate that returns no value (Action), pass the body with its value discarded (an expression tree lambda accepts any body type if the return is void).
        var body = returnType == typeof(void) ? binding.Body : ImplicitConversion.Convert(binding.Body, returnType);
        return Expression.Lambda(parameterType, body, binding.Parameters);
    }

    /// <summary>Whether type has a static method called name (to give a separate reason when it is written as a member).</summary>
    public static bool HasStaticMethod(Type type, string name) => StaticMethods(type, name).Count > 0;

    public static bool HasInstanceMethod(Type type, string name) => InstanceMethods(type, name).Count > 0;

    private static List<MethodInfo> StaticMethods(Type type, string name)
    {
        var methods = new List<MethodInfo>();
        foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.FlattenHierarchy))
        {
            if (method.Name == name)
            {
                methods.Add(method);
            }
        }

        return methods;
    }

    /// <summary>Collects from the most derived to the base. For overrides, only the most derived one (base definitions are not added as duplicate candidates).</summary>
    private static List<MethodInfo> InstanceMethods(Type type, string name)
    {
        var methods = new List<MethodInfo>();
        var seen = new HashSet<MethodInfo>();
        foreach (var declaring in SearchOrder(type))
        {
            foreach (var method in declaring.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (method.Name == name && seen.Add(method.GetBaseDefinition()))
                {
                    methods.Add(method);
                }
            }
        }

        return methods;
    }

    private static IEnumerable<Type> SearchOrder(Type type)
    {
        foreach (var declaring in InspectableMemberCatalog.SearchOrder(type))
        {
            yield return declaring;
        }

        // Methods of object (such as ToString) can also be called on a value of an interface type.
        if (type.IsInterface)
        {
            yield return typeof(object);
        }
    }

    private static Candidate? SelectBest(List<Candidate> candidates, IReadOnlyList<Expression> arguments)
    {
        Candidate? best = null;
        var tied = false;
        foreach (var candidate in candidates)
        {
            var dominatesAll = true;
            foreach (var other in candidates)
            {
                if (!ReferenceEquals(candidate, other) && !candidate.IsBetterOrEqual(other, arguments))
                {
                    dominatesAll = false;
                    break;
                }
            }

            if (!dominatesAll)
            {
                continue;
            }

            if (best == null)
            {
                best = candidate;
                continue;
            }

            // Between candidates that argument conversions do not separate: compare by the C# tie-breakers (not generic, params not expanded, fewer omitted, defined in a more derived type).
            var order = candidate.CompareTieBreakers(best);
            if (order == 0)
            {
                tied = true;
            }
            else if (order < 0)
            {
                best = candidate;
                tied = false;
            }
        }

        return tied ? null : best;
    }

    private static string Describe(List<MethodInfo> methods)
    {
        var parts = new List<string>();
        for (var i = 0; i < methods.Count && i < MaxListedCandidates; i++)
        {
            parts.Add(methods[i].ToString() ?? methods[i].Name);
        }

        if (methods.Count > MaxListedCandidates)
        {
            parts.Add($"… ({methods.Count - MaxListedCandidates} more)");
        }

        return string.Join("; ", parts);
    }

    private static string DescribeArguments(IReadOnlyList<Expression> arguments)
    {
        var types = new string[arguments.Count];
        for (var i = 0; i < arguments.Count; i++)
        {
            types[i] = arguments[i] is TraceValueLambdaArgument lambda
                ? (lambda.OnlyBodyType == null ? "lambda" : "lambda returning " + lambda.OnlyBodyType.Name)
                : TraceValueExpressionOperators.Describe(arguments[i]);
        }

        return "(" + string.Join(", ", types) + ")";
    }

    /// <summary>One candidate to which the arguments are applicable (the method after type arguments are applied, and the receiving type for each argument).</summary>
    private sealed class Candidate
    {
        private readonly ParameterInfo[] _parameters;
        private readonly Type[] _argumentTargets;
        private readonly bool _isExpanded;
        private readonly int _genericArity;

        private Candidate(MethodInfo method, ParameterInfo[] parameters, Type[] argumentTargets, bool isExpanded, int genericArity)
        {
            Method = method;
            _parameters = parameters;
            _argumentTargets = argumentTargets;
            _isExpanded = isExpanded;
            _genericArity = genericArity;
        }

        public MethodInfo Method { get; }

        public static Candidate? TryCreate(MethodInfo method, IReadOnlyList<Type>? typeArguments, IReadOnlyList<Expression> arguments)
        {
            var genericArity = method.IsGenericMethodDefinition ? method.GetGenericArguments().Length : 0;
            MethodInfo? closed = method;
            if (genericArity > 0)
            {
                var inferred = InferMap(method, typeArguments, arguments);
                closed = inferred == null ? null : Close(method, inferred);
            }
            else if (typeArguments != null)
            {
                return null;
            }

            if (closed == null)
            {
                return null;
            }

            // ref / out, pointers, and ref structs (such as Span<T>) cannot be boxed as values.
            if (!IsBoxable(closed.ReturnType))
            {
                return null;
            }

            var parameters = closed.GetParameters();
            foreach (var parameter in parameters)
            {
                if (!IsBoxable(parameter.ParameterType))
                {
                    return null;
                }
            }

            var normal = NormalForm(parameters, arguments);
            if (normal != null)
            {
                return new Candidate(closed, parameters, normal, isExpanded: false, genericArity);
            }

            var expanded = ExpandedForm(parameters, arguments);
            return expanded != null ? new Candidate(closed, parameters, expanded, isExpanded: true, genericArity) : null;
        }

        private static bool IsBoxable(Type type)
        {
            if (type.IsByRef || type.IsPointer)
            {
                return false;
            }

            if (!type.IsValueType)
            {
                return true;
            }

            // Type.IsByRefLike does not exist in netstandard2.0, so look at the attribute name.
            foreach (var attribute in type.GetCustomAttributesData())
            {
                if (attribute.AttributeType.FullName == "System.Runtime.CompilerServices.IsByRefLikeAttribute")
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Simplified version of "better function member" in C#: for each argument, the receiving type of this one is more specific than the other's, or the same.</summary>
        public bool IsBetterOrEqual(Candidate other, IReadOnlyList<Expression> arguments)
        {
            for (var i = 0; i < arguments.Count; i++)
            {
                var mine = _argumentTargets[i];
                var theirs = other._argumentTargets[i];
                if (mine == theirs)
                {
                    continue;
                }

                // Compare lambdas by the return type: a return type equal to the type of the body is better, then the narrower one by implicit conversion.
                Type? argumentType;
                if (arguments[i] is TraceValueLambdaArgument lambda)
                {
                    if (!TryBindLambda(lambda, mine, out var binding, out mine) || !TryBindLambda(lambda, theirs, out _, out theirs) || mine == theirs)
                    {
                        continue;
                    }

                    argumentType = ImplicitConversion.IsNullLiteral(binding.Body) ? null : binding.Body.Type;
                }
                else
                {
                    // The one that matches the argument type is better (identity conversion). The null literal has no type.
                    argumentType = ImplicitConversion.IsNullLiteral(arguments[i]) ? null : arguments[i].Type;
                }

                if (argumentType == theirs)
                {
                    return false;
                }

                if (argumentType != mine && !ImplicitConversion.CanConvertType(mine, theirs))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>If negative, this one is better; if 0, it is not decided.</summary>
        public int CompareTieBreakers(Candidate other)
        {
            // Non-generic is better; between generics, the one with fewer type parameters (Func<T, int> and Func<T, TResult> of Max).
            if (_genericArity != other._genericArity)
            {
                return _genericArity < other._genericArity ? -1 : 1;
            }

            if (_isExpanded != other._isExpanded)
            {
                return _isExpanded ? 1 : -1;
            }

            if (_parameters.Length != other._parameters.Length)
            {
                return _parameters.Length < other._parameters.Length ? -1 : 1;
            }

            var mine = Method.DeclaringType;
            var theirs = other.Method.DeclaringType;
            if (mine != null && theirs != null && mine != theirs)
            {
                if (theirs.IsAssignableFrom(mine))
                {
                    return -1;
                }

                if (mine.IsAssignableFrom(theirs))
                {
                    return 1;
                }
            }

            return 0;
        }

        public Expression[] BuildArguments(IReadOnlyList<Expression> arguments)
        {
            var built = new Expression[_parameters.Length];
            var fixedCount = _isExpanded ? _parameters.Length - 1 : _parameters.Length;
            for (var i = 0; i < fixedCount; i++)
            {
                built[i] = i < arguments.Count
                    ? ConvertArgument(arguments[i], _parameters[i].ParameterType)
                    : DefaultOf(_parameters[i]);
            }

            if (_isExpanded)
            {
                var elementType = _parameters[fixedCount].ParameterType.GetElementType()!;
                var elements = new List<Expression>();
                for (var i = fixedCount; i < arguments.Count; i++)
                {
                    elements.Add(ConvertArgument(arguments[i], elementType));
                }

                built[fixedCount] = Expression.NewArrayInit(elementType, elements);
            }

            return built;
        }

        private static Expression DefaultOf(ParameterInfo parameter)
        {
            var value = parameter.HasDefaultValue ? parameter.DefaultValue : null;
            return value == null || value == DBNull.Value || value == Type.Missing
                ? Expression.Default(parameter.ParameterType)
                : Expression.Convert(Expression.Constant(value), parameter.ParameterType);
        }

        // The written arguments are applicable in order from the start, and all remaining parameters are optional.
        private static Type[]? NormalForm(ParameterInfo[] parameters, IReadOnlyList<Expression> arguments)
        {
            if (arguments.Count > parameters.Length)
            {
                return null;
            }

            var targets = new Type[arguments.Count];
            for (var i = 0; i < parameters.Length; i++)
            {
                if (i >= arguments.Count)
                {
                    if (!parameters[i].IsOptional)
                    {
                        return null;
                    }

                    continue;
                }

                if (!Accepts(arguments[i], parameters[i].ParameterType))
                {
                    return null;
                }

                targets[i] = parameters[i].ParameterType;
            }

            return targets;
        }

        // The last one is a params array, and all surplus arguments are applicable to the element type.
        private static Type[]? ExpandedForm(ParameterInfo[] parameters, IReadOnlyList<Expression> arguments)
        {
            if (parameters.Length == 0)
            {
                return null;
            }

            var last = parameters[parameters.Length - 1];
            if (!last.ParameterType.IsArray || !last.IsDefined(typeof(ParamArrayAttribute), inherit: false) || arguments.Count < parameters.Length - 1)
            {
                return null;
            }

            var elementType = last.ParameterType.GetElementType()!;
            var targets = new Type[arguments.Count];
            for (var i = 0; i < arguments.Count; i++)
            {
                var target = i < parameters.Length - 1 ? parameters[i].ParameterType : elementType;
                if (!Accepts(arguments[i], target))
                {
                    return null;
                }

                targets[i] = target;
            }

            return targets;
        }

        private static MethodInfo? Close(MethodInfo definition, Dictionary<Type, Type> inferred)
        {
            var genericParameters = definition.GetGenericArguments();
            var arguments = new Type[genericParameters.Length];
            for (var i = 0; i < arguments.Length; i++)
            {
                if (!inferred.TryGetValue(genericParameters[i], out var argument))
                {
                    return null;
                }

                arguments[i] = argument;
            }

            try
            {
                return definition.MakeGenericMethod(arguments);
            }
#pragma warning disable RTD1801 // No fact is discarded: this only excludes a candidate whose type arguments do not meet the constraints, and if no candidate is applicable the caller rejects with a reason.
            catch (ArgumentException)
            {
                return null;
            }
#pragma warning restore RTD1801
        }

        /// <summary>
        /// Decides the type arguments. If written, applies them (null if the number differs); otherwise decides them from the argument types, in order from the left, in one step. Those not decided are not included.
        /// For a lambda, if its parameter types are decided by that point, the type arguments in the return type are decided from the type of the body (the result type of <c>Select</c>).
        /// </summary>
        public static Dictionary<Type, Type>? InferMap(MethodInfo definition, IReadOnlyList<Type>? typeArguments, IReadOnlyList<Expression> arguments)
        {
            var inferred = new Dictionary<Type, Type>();
            if (typeArguments != null)
            {
                var genericParameters = definition.GetGenericArguments();
                if (typeArguments.Count != genericParameters.Length)
                {
                    return null;
                }

                for (var i = 0; i < genericParameters.Length; i++)
                {
                    inferred[genericParameters[i]] = typeArguments[i];
                }

                return inferred;
            }

            var parameters = definition.GetParameters();
            for (var i = 0; i < parameters.Length && i < arguments.Count; i++)
            {
                if (arguments[i] is TraceValueLambdaArgument lambda)
                {
                    InferFromLambda(parameters[i].ParameterType, lambda, inferred);
                }
                else if (!ImplicitConversion.IsNullLiteral(arguments[i]))
                {
                    Infer(parameters[i].ParameterType, arguments[i].Type, inferred);
                }
            }

            return inferred;
        }

        private static void InferFromLambda(Type parameterType, TraceValueLambdaArgument lambda, Dictionary<Type, Type> inferred)
        {
            if (!TryGetDelegateSignature(parameterType, out var types, out var returnType) || types.Length != lambda.ParameterCount)
            {
                return;
            }

            for (var i = 0; i < types.Length; i++)
            {
                types[i] = Substitute(types[i], inferred);
            }

            var binding = lambda.Find(types);
            if (binding != null && binding.Body.Type != typeof(void) && !ImplicitConversion.IsNullLiteral(binding.Body))
            {
                Infer(returnType, binding.Body.Type, inferred);
            }
        }

        private static void Infer(Type parameterType, Type argumentType, Dictionary<Type, Type> inferred)
        {
            if (parameterType.IsGenericParameter)
            {
                if (parameterType.DeclaringMethod != null && !inferred.ContainsKey(parameterType))
                {
                    inferred[parameterType] = argumentType;
                }

                return;
            }

            if (parameterType.IsArray)
            {
                if (argumentType.IsArray && argumentType.GetArrayRank() == parameterType.GetArrayRank())
                {
                    Infer(parameterType.GetElementType()!, argumentType.GetElementType()!, inferred);
                }

                return;
            }

            if (!parameterType.IsGenericType)
            {
                return;
            }

            var definition = parameterType.GetGenericTypeDefinition();
            var match = FindConstructed(argumentType, definition);
            if (match == null)
            {
                return;
            }

            var parameterArguments = parameterType.GetGenericArguments();
            var matchArguments = match.GetGenericArguments();
            for (var i = 0; i < parameterArguments.Length; i++)
            {
                Infer(parameterArguments[i], matchArguments[i], inferred);
            }
        }

        // Among the argument type (and its bases and interfaces), the type that closes definition.
        private static Type? FindConstructed(Type type, Type definition)
        {
            for (var current = type; current != null; current = current.BaseType)
            {
                if (current.IsGenericType && current.GetGenericTypeDefinition() == definition)
                {
                    return current;
                }
            }

            foreach (var implemented in type.GetInterfaces())
            {
                if (implemented.IsGenericType && implemented.GetGenericTypeDefinition() == definition)
                {
                    return implemented;
                }
            }

            return null;
        }
    }
}
