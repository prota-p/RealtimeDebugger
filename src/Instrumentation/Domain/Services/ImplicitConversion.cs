using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Instrumentation.Domain.Services;

/// <summary>C# implicit conversions needed for indexer and ctor arguments, and overload selection.</summary>
/// <remarks>
/// The conversions handled are identity, reference / boxing, implicit numeric conversions, narrowing of int constants (when the value fits), the null literal, T → T?, and implicit conversion operators defined by types (those whose parameter and return types match exactly).
/// </remarks>
[DomainRole(DomainRole.DomainService)]
internal static class ImplicitConversion
{
    // "Implicit numeric conversions" in the C# specification.
    private static readonly Dictionary<Type, Type[]> NumericWidening = new Dictionary<Type, Type[]>
    {
        [typeof(sbyte)] = [typeof(short), typeof(int), typeof(long), typeof(float), typeof(double), typeof(decimal)],
        [typeof(byte)] = [typeof(short), typeof(ushort), typeof(int), typeof(uint), typeof(long), typeof(ulong), typeof(float), typeof(double), typeof(decimal)],
        [typeof(short)] = [typeof(int), typeof(long), typeof(float), typeof(double), typeof(decimal)],
        [typeof(ushort)] = [typeof(int), typeof(uint), typeof(long), typeof(ulong), typeof(float), typeof(double), typeof(decimal)],
        [typeof(int)] = [typeof(long), typeof(float), typeof(double), typeof(decimal)],
        [typeof(uint)] = [typeof(long), typeof(ulong), typeof(float), typeof(double), typeof(decimal)],
        [typeof(long)] = [typeof(float), typeof(double), typeof(decimal)],
        [typeof(ulong)] = [typeof(float), typeof(double), typeof(decimal)],
        [typeof(char)] = [typeof(ushort), typeof(int), typeof(uint), typeof(long), typeof(ulong), typeof(float), typeof(double), typeof(decimal)],
        [typeof(float)] = [typeof(double)],
    };

    public static bool CanConvert(Expression argument, Type target)
    {
        if (IsNullLiteral(argument))
        {
            return !target.IsValueType || Nullable.GetUnderlyingType(target) != null;
        }

        if (argument is ConstantExpression { Value: int constant } && FitsIntConstant(constant, target))
        {
            return true;
        }

        return CanConvertType(argument.Type, target);
    }

    /// <summary>Turns argument into an expression of type target. Assumes <see cref="CanConvert"/> is true.</summary>
    public static Expression Convert(Expression argument, Type target)
    {
        if (argument.Type == target)
        {
            return argument;
        }

        if (IsNullLiteral(argument))
        {
            return Expression.Constant(null, target);
        }

        return Expression.Convert(argument, target);
    }

    /// <summary>Selects the single most specific candidate among those the arguments are applicable to. null if no candidate is applicable; if it is not decided uniquely, sets ambiguous and returns null.</summary>
    public static TMember? SelectBest<TMember>(IReadOnlyList<TMember> candidates, IReadOnlyList<Expression> arguments, out bool ambiguous)
        where TMember : class
    {
        ambiguous = false;
        var applicable = new List<(TMember Member, ParameterInfo[] Parameters)>();
        foreach (var candidate in candidates)
        {
            var parameters = ParametersOf(candidate);
            if (IsApplicable(parameters, arguments))
            {
                applicable.Add((candidate, parameters));
            }
        }

        if (applicable.Count == 0)
        {
            return null;
        }

        for (var i = 0; i < applicable.Count; i++)
        {
            var isBest = true;
            for (var j = 0; j < applicable.Count && isBest; j++)
            {
                if (i != j && !IsBetterOrEqual(applicable[i].Parameters, applicable[j].Parameters, arguments))
                {
                    isBest = false;
                }
            }

            // Adopt it only when it is not worse than any other candidate and no other candidate has the same shape (the same type for each parameter).
            if (isBest && !HasTwin(applicable, i))
            {
                return applicable[i].Member;
            }
        }

        ambiguous = true;
        return null;
    }

    private static ParameterInfo[] ParametersOf<TMember>(TMember member) => member switch
    {
        PropertyInfo property => property.GetIndexParameters(),
        MethodBase method => method.GetParameters(),
        _ => throw new ArgumentException($"Unsupported member kind: {typeof(TMember).Name}", nameof(member)),
    };

    private static bool IsApplicable(ParameterInfo[] parameters, IReadOnlyList<Expression> arguments)
    {
        if (parameters.Length != arguments.Count)
        {
            return false;
        }

        for (var i = 0; i < parameters.Length; i++)
        {
            if (parameters[i].ParameterType.IsByRef || !CanConvert(arguments[i], parameters[i].ParameterType))
            {
                return false;
            }
        }

        return true;
    }

    // Simplified version of "better function member" in C#: for each argument, the type of a converts implicitly to the type of b (a is more specific), or the types are the same.
    private static bool IsBetterOrEqual(ParameterInfo[] a, ParameterInfo[] b, IReadOnlyList<Expression> arguments)
    {
        for (var i = 0; i < a.Length; i++)
        {
            var aType = a[i].ParameterType;
            var bType = b[i].ParameterType;
            if (aType == bType)
            {
                continue;
            }

            // Prefer the one that matches the argument type (the identity conversion is better than any other conversion). The null literal has no type, so it is not regarded as a match.
            var argumentType = IsNullLiteral(arguments[i]) ? null : arguments[i].Type;
            if (argumentType == bType)
            {
                return false;
            }

            if (argumentType != aType && !CanConvertType(aType, bType))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasTwin<TMember>(List<(TMember Member, ParameterInfo[] Parameters)> applicable, int index)
    {
        for (var j = 0; j < applicable.Count; j++)
        {
            if (j != index && SameShape(applicable[index].Parameters, applicable[j].Parameters))
            {
                return true;
            }
        }

        return false;
    }

    private static bool SameShape(ParameterInfo[] a, ParameterInfo[] b)
    {
        for (var i = 0; i < a.Length; i++)
        {
            if (a[i].ParameterType != b[i].ParameterType)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether a value of type source converts implicitly to type target (decided by types only, excluding constant narrowing and the null literal).</summary>
    public static bool CanConvertType(Type source, Type target)
    {
        if (source == target || target.IsAssignableFrom(source))
        {
            return true;
        }

        var targetUnderlying = Nullable.GetUnderlyingType(target);
        if (targetUnderlying != null && Nullable.GetUnderlyingType(source) == null)
        {
            return CanConvertType(source, targetUnderlying);
        }

        if (NumericWidening.TryGetValue(source, out var widened) && Array.IndexOf(widened, target) >= 0)
        {
            return true;
        }

        return HasConversionOperator(source, target, includeExplicit: false);
    }

    /// <summary>Whether a conversion operator defined by a type (implicit; also explicit if includeExplicit) exists for source → target. The operator belongs to the source or target type.</summary>
    public static bool HasConversionOperator(Type source, Type target, bool includeExplicit)
    {
        var from = Nullable.GetUnderlyingType(source) ?? source;
        var to = Nullable.GetUnderlyingType(target) ?? target;
        return DeclaresConversion(from, from, to, includeExplicit) || DeclaresConversion(to, from, to, includeExplicit);
    }

    private static bool DeclaresConversion(Type declaring, Type from, Type to, bool includeExplicit)
    {
        foreach (var method in declaring.GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            if (!method.IsSpecialName || (method.Name != "op_Implicit" && !(includeExplicit && method.Name == "op_Explicit")))
            {
                continue;
            }

            var parameters = method.GetParameters();
            if (parameters.Length == 1 && parameters[0].ParameterType == from && method.ReturnType == to)
            {
                return true;
            }
        }

        return false;
    }

    // "Implicit constant expression conversions" in the C# specification: an int constant converts to sbyte / byte / short / ushort / uint / ulong if the value fits.
    private static bool FitsIntConstant(int value, Type target)
    {
        var underlying = Nullable.GetUnderlyingType(target) ?? target;
        if (underlying == typeof(sbyte))
        {
            return value >= sbyte.MinValue && value <= sbyte.MaxValue;
        }

        if (underlying == typeof(byte))
        {
            return value >= byte.MinValue && value <= byte.MaxValue;
        }

        if (underlying == typeof(short))
        {
            return value >= short.MinValue && value <= short.MaxValue;
        }

        if (underlying == typeof(ushort))
        {
            return value >= ushort.MinValue && value <= ushort.MaxValue;
        }

        if (underlying == typeof(uint) || underlying == typeof(ulong))
        {
            return value >= 0;
        }

        return false;
    }

    /// <summary>Whether it is the null literal (the parser represents an untyped null as a constant of type object).</summary>
    public static bool IsNullLiteral(Expression expression) =>
        expression is ConstantExpression { Value: null } && expression.Type == typeof(object);
}
