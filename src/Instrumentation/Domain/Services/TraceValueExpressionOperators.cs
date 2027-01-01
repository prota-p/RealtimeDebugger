using RealtimeDebugger.Governance;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;

namespace RealtimeDebugger.Instrumentation.Domain.Services;

/// <summary>Binds the operators of Trace Value Expressions into expression trees by the C# rules (numeric promotion, lifting to T?, operators defined by types, reference comparison). Stateless.</summary>
/// <remarks>
/// Combinations that are errors in C# are rejected (never let through with a different meaning). For the accepted operators and types, see observation-values.md「Watch Expression による変数展開」.
/// Arithmetic does not check for overflow (the C# default).
/// </remarks>
[DomainRole(DomainRole.DomainService)]
internal static class TraceValueExpressionOperators
{
    private static readonly MethodInfo ConcatMethod = typeof(string).GetMethod(nameof(string.Concat), [typeof(object), typeof(object)])!;

    /// <summary>Unary <c>-</c>, <c>+</c>, <c>!</c>.</summary>
    public static Expression Unary(string op, Expression operand, int position)
    {
        var type = Strip(operand.Type);
        if (op == "!")
        {
            if (type == typeof(bool))
            {
                return Expression.Not(operand);
            }

            var not = FindUnaryOperator(type, "op_LogicalNot", operand);
            return not != null ? Expression.Not(operand, not) : throw CannotApply(op, operand, position);
        }

        if (IsNumeric(operand.Type))
        {
            // Unary promotion in C#: types smaller than int become int. -uint is long, and -ulong does not exist.
            var promoted = PromotedType(type, typeof(int));
            if (op == "-" && type == typeof(uint))
            {
                promoted = typeof(long);
            }

            if (promoted == null || (op == "-" && type == typeof(ulong)))
            {
                throw CannotApply(op, operand, position);
            }

            var converted = To(operand, Lift(promoted, IsNullable(operand.Type)));
            return op == "-" ? Expression.Negate(converted) : converted;
        }

        var method = FindUnaryOperator(type, op == "-" ? "op_UnaryNegation" : "op_UnaryPlus", operand);
        if (method == null)
        {
            throw CannotApply(op, operand, position);
        }

        return op == "-" ? Expression.Negate(operand, method) : Expression.UnaryPlus(operand, method);
    }

    /// <summary>Binary arithmetic, comparison, and logic.</summary>
    public static Expression Binary(string op, Expression left, Expression right, int position)
    {
        switch (op)
        {
            case "+": return Arithmetic(op, ExpressionType.Add, "op_Addition", left, right, position);
            case "-": return Arithmetic(op, ExpressionType.Subtract, "op_Subtraction", left, right, position);
            case "*": return Arithmetic(op, ExpressionType.Multiply, "op_Multiply", left, right, position);
            case "/": return Arithmetic(op, ExpressionType.Divide, "op_Division", left, right, position);
            case "%": return Arithmetic(op, ExpressionType.Modulo, "op_Modulus", left, right, position);
            case "==": return Equality(op, ExpressionType.Equal, "op_Equality", left, right, position);
            case "!=": return Equality(op, ExpressionType.NotEqual, "op_Inequality", left, right, position);
            case "<": return Relational(op, ExpressionType.LessThan, "op_LessThan", left, right, position);
            case ">": return Relational(op, ExpressionType.GreaterThan, "op_GreaterThan", left, right, position);
            case "<=": return Relational(op, ExpressionType.LessThanOrEqual, "op_LessThanOrEqual", left, right, position);
            case ">=": return Relational(op, ExpressionType.GreaterThanOrEqual, "op_GreaterThanOrEqual", left, right, position);
            case "&&":
            case "||":
                if (left.Type != typeof(bool) || right.Type != typeof(bool))
                {
                    throw CannotApply(op, left, right, position);
                }

                return op == "&&" ? Expression.AndAlso(left, right) : Expression.OrElse(left, right);
            default:
                throw new ArgumentException($"Unsupported operator: {op}", nameof(op));
        }
    }

    /// <summary>Conditional operator. The two branches have the same type, or types where one converts implicitly to the other.</summary>
    public static Expression Conditional(Expression test, Expression whenTrue, Expression whenFalse, int position)
    {
        if (test.Type != typeof(bool))
        {
            throw new TraceValueExpressionParseException($"The condition of '?:' must be bool (got '{Describe(test)}').", position);
        }

        var trueIsNull = ImplicitConversion.IsNullLiteral(whenTrue);
        var falseIsNull = ImplicitConversion.IsNullLiteral(whenFalse);
        Type? type = null;
        if (trueIsNull && falseIsNull)
        {
            type = typeof(object);
        }
        else if (trueIsNull || falseIsNull)
        {
            var other = trueIsNull ? whenFalse.Type : whenTrue.Type;
            type = !other.IsValueType || IsNullable(other) ? other : null;
        }
        else if (whenTrue.Type == whenFalse.Type)
        {
            type = whenTrue.Type;
        }
        else if (ImplicitConversion.CanConvert(whenTrue, whenFalse.Type) && !ImplicitConversion.CanConvertType(whenFalse.Type, whenTrue.Type))
        {
            type = whenFalse.Type;
        }
        else if (ImplicitConversion.CanConvert(whenFalse, whenTrue.Type))
        {
            type = whenTrue.Type;
        }

        if (type == null)
        {
            throw new TraceValueExpressionParseException(
                $"The branches of '?:' have no common type ('{Describe(whenTrue)}' and '{Describe(whenFalse)}'). Cast one of them.", position);
        }

        return Expression.Condition(test, ImplicitConversion.Convert(whenTrue, type), ImplicitConversion.Convert(whenFalse, type), type);
    }

    /// <summary><c>??</c>. The left side is a reference type or T?. The type of the result is the same as C# (T if the left is T? and the right is T).</summary>
    public static Expression Coalesce(Expression left, Expression right, int position)
    {
        var leftType = left.Type;
        if (ImplicitConversion.IsNullLiteral(left) || (leftType.IsValueType && !IsNullable(leftType)))
        {
            throw CannotApply("??", left, right, position);
        }

        var underlying = Nullable.GetUnderlyingType(leftType);
        if (underlying != null && ImplicitConversion.CanConvert(right, underlying))
        {
            return Expression.Coalesce(left, ImplicitConversion.Convert(right, underlying));
        }

        if (ImplicitConversion.CanConvert(right, leftType))
        {
            return Expression.Coalesce(left, ImplicitConversion.Convert(right, leftType));
        }

        if (ImplicitConversion.CanConvertType(leftType, right.Type))
        {
            return Expression.Coalesce(Expression.Convert(left, right.Type), right);
        }

        throw CannotApply("??", left, right, position);
    }

    /// <summary><c>x is Type</c>, <c>x is not Type</c>.</summary>
    public static Expression IsType(Expression operand, Type type, bool negated)
    {
        Expression test = ImplicitConversion.IsNullLiteral(operand)
            ? Expression.Constant(false)
            : Expression.TypeIs(operand, type);
        return negated ? Expression.Not(test) : test;
    }

    /// <summary><c>x is null</c>, <c>x is not null</c>. Does not go through a <c>==</c> defined by the type.</summary>
    public static Expression IsNull(Expression operand, bool negated, int position)
    {
        if (ImplicitConversion.IsNullLiteral(operand))
        {
            return Expression.Constant(!negated);
        }

        if (IsNullable(operand.Type))
        {
            return HasNoValue(operand, negated);
        }

        if (operand.Type.IsValueType)
        {
            throw new TraceValueExpressionParseException($"A value of type '{Describe(operand)}' is never null.", position);
        }

        return ReferenceComparison(operand, Expression.Constant(null), negated);
    }

    /// <summary>Whether it is a numeric or enum conversion that can be written as a cast (both implicit and explicit).</summary>
    public static bool IsNumericOrEnumConversion(Type source, Type target)
    {
        var from = Strip(source);
        var to = Strip(target);
        if (!(IsNumeric(from) || from.IsEnum) || !(IsNumeric(to) || to.IsEnum))
        {
            return false;
        }

        // Expression trees have no conversion between enum and decimal (it can be written in C#, but is not accepted).
        return !((from.IsEnum && to == typeof(decimal)) || (to.IsEnum && from == typeof(decimal)));
    }

    /// <summary>Type name shown in error messages (the <c>null</c> literal and T? in C# notation).</summary>
    public static string Describe(Expression expression)
    {
        if (ImplicitConversion.IsNullLiteral(expression))
        {
            return "<null>";
        }

        var underlying = Nullable.GetUnderlyingType(expression.Type);
        return underlying != null ? underlying.Name + "?" : expression.Type.Name;
    }

    private static Expression Arithmetic(string op, ExpressionType nodeType, string operatorName, Expression left, Expression right, int position)
    {
        if (op == "+" && (left.Type == typeof(string) || right.Type == typeof(string)))
        {
            // String concatenation in C#: the other side can be anything, and null becomes an empty string (the same as string.Concat(object, object)).
            return Expression.Add(Box(left), Box(right), ConcatMethod);
        }

        if (IsNumeric(left.Type) && IsNumeric(right.Type) && !ImplicitConversion.IsNullLiteral(left) && !ImplicitConversion.IsNullLiteral(right))
        {
            var (promotedLeft, promotedRight) = PromoteNumeric(left, right) ?? throw CannotApply(op, left, right, position);
            return Expression.MakeBinary(nodeType, promotedLeft, promotedRight);
        }

        return UserBinary(nodeType, operatorName, left, right, liftToNull: true, op, position) ?? throw CannotApply(op, left, right, position);
    }

    private static Expression Equality(string op, ExpressionType nodeType, string operatorName, Expression left, Expression right, int position)
    {
        var negated = nodeType == ExpressionType.NotEqual;
        var leftIsNull = ImplicitConversion.IsNullLiteral(left);
        var rightIsNull = ImplicitConversion.IsNullLiteral(right);

        if (!leftIsNull && !rightIsNull)
        {
            if (IsNumeric(left.Type) && IsNumeric(right.Type))
            {
                var (promotedLeft, promotedRight) = PromoteNumeric(left, right) ?? throw CannotApply(op, left, right, position);
                return Expression.MakeBinary(nodeType, promotedLeft, promotedRight);
            }

            if (Strip(left.Type) == typeof(bool) && Strip(right.Type) == typeof(bool))
            {
                var target = Lift(typeof(bool), IsNullable(left.Type) || IsNullable(right.Type));
                return Expression.MakeBinary(nodeType, To(left, target), To(right, target));
            }

            var enumOperands = EnumOperands(left, right, allowZero: true);
            if (enumOperands != null)
            {
                return Expression.MakeBinary(nodeType, enumOperands.Value.Left, enumOperands.Value.Right);
            }
        }

        var user = UserBinary(nodeType, operatorName, left, right, liftToNull: false, op, position);
        if (user != null)
        {
            return user;
        }

        if (leftIsNull && IsNullable(right.Type))
        {
            return HasNoValue(right, negated);
        }

        if (rightIsNull && IsNullable(left.Type))
        {
            return HasNoValue(left, negated);
        }

        if (IsReferenceComparable(left, right))
        {
            return ReferenceComparison(left, right, negated);
        }

        throw CannotApply(op, left, right, position);
    }

    private static Expression Relational(string op, ExpressionType nodeType, string operatorName, Expression left, Expression right, int position)
    {
        if (!ImplicitConversion.IsNullLiteral(left) && !ImplicitConversion.IsNullLiteral(right))
        {
            if (IsNumeric(left.Type) && IsNumeric(right.Type))
            {
                var (promotedLeft, promotedRight) = PromoteNumeric(left, right) ?? throw CannotApply(op, left, right, position);
                return Expression.MakeBinary(nodeType, promotedLeft, promotedRight);
            }

            var enumOperands = EnumOperands(left, right, allowZero: false);
            if (enumOperands != null)
            {
                return Expression.MakeBinary(nodeType, enumOperands.Value.Left, enumOperands.Value.Right);
            }
        }

        return UserBinary(nodeType, operatorName, left, right, liftToNull: false, op, position) ?? throw CannotApply(op, left, right, position);
    }

    /// <summary>If both are the same enum (for equality, also with the constant 0), returns the two aligned to the underlying integer type.</summary>
    private static (Expression Left, Expression Right)? EnumOperands(Expression left, Expression right, bool allowZero)
    {
        var leftType = Strip(left.Type);
        var rightType = Strip(right.Type);
        Type enumType;
        if (leftType.IsEnum && (rightType == leftType || (allowZero && IsZeroConstant(right))))
        {
            enumType = leftType;
        }
        else if (rightType.IsEnum && allowZero && IsZeroConstant(left))
        {
            enumType = rightType;
        }
        else
        {
            return null;
        }

        var target = Lift(Enum.GetUnderlyingType(enumType), IsNullable(left.Type) || IsNullable(right.Type));
        return (Expression.Convert(left, target), Expression.Convert(right, target));
    }

    private static bool IsZeroConstant(Expression expression) => expression is ConstantExpression { Value: int and 0 };

    /// <summary>Searches both types (and their bases) for a binary operator defined by the type and binds it. null if none is applicable.</summary>
    private static Expression? UserBinary(ExpressionType nodeType, string operatorName, Expression left, Expression right, bool liftToNull, string op, int position)
    {
        var candidates = new List<MethodInfo>();
        AddOperators(candidates, left, operatorName, parameterCount: 2);
        AddOperators(candidates, right, operatorName, parameterCount: 2);
        if (candidates.Count == 0)
        {
            return null;
        }

        var method = ImplicitConversion.SelectBest(candidates, [left, right], out var ambiguous);
        if (ambiguous)
        {
            throw new TraceValueExpressionParseException($"The call to operator '{op}' is ambiguous for '{Describe(left)}' and '{Describe(right)}'.", position);
        }

        if (method != null)
        {
            var parameters = method.GetParameters();
            return Expression.MakeBinary(
                nodeType,
                ImplicitConversion.Convert(left, parameters[0].ParameterType),
                ImplicitConversion.Convert(right, parameters[1].ParameterType),
                liftToNull: false,
                method);
        }

        if (!IsNullable(left.Type) && !IsNullable(right.Type))
        {
            return null;
        }

        // Lifting of T?: select the operator by the underlying types, align both to T?, and call it (it is not called when null).
        var lifted = ImplicitConversion.SelectBest(candidates, [Unlifted(left), Unlifted(right)], out ambiguous);
        if (lifted == null)
        {
            return null;
        }

        var liftedParameters = lifted.GetParameters();
        if (!IsNonNullableValueType(liftedParameters[0].ParameterType) || !IsNonNullableValueType(liftedParameters[1].ParameterType))
        {
            return null;
        }

        return Expression.MakeBinary(
            nodeType,
            To(left, Lift(liftedParameters[0].ParameterType, true)),
            To(right, Lift(liftedParameters[1].ParameterType, true)),
            liftToNull,
            lifted);
    }

    private static MethodInfo? FindUnaryOperator(Type type, string operatorName, Expression operand)
    {
        var candidates = new List<MethodInfo>();
        AddOperators(candidates, operand, operatorName, parameterCount: 1);
        return ImplicitConversion.SelectBest(candidates, [Unlifted(operand)], out _) is { } method
            && (!IsNullable(operand.Type) || IsNonNullableValueType(method.GetParameters()[0].ParameterType))
            && (IsNullable(operand.Type) || method.GetParameters()[0].ParameterType == type)
                ? method
                : null;
    }

    private static void AddOperators(List<MethodInfo> candidates, Expression operand, string operatorName, int parameterCount)
    {
        if (ImplicitConversion.IsNullLiteral(operand))
        {
            return;
        }

        for (var type = Strip(operand.Type); type != null; type = type.BaseType)
        {
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (method.IsSpecialName && method.Name == operatorName && method.GetParameters().Length == parameterCount && !candidates.Contains(method))
                {
                    candidates.Add(method);
                }
            }
        }
    }

    /// <summary>Expression of the underlying type used for overload selection in place of a T? expression.</summary>
    private static Expression Unlifted(Expression expression) =>
        IsNullable(expression.Type) ? Expression.Parameter(Strip(expression.Type)) : expression;

    private static bool IsNonNullableValueType(Type type) => type.IsValueType && !IsNullable(type);

    private static (Expression Left, Expression Right)? PromoteNumeric(Expression left, Expression right)
    {
        left = AdaptConstant(left, Strip(right.Type));
        right = AdaptConstant(right, Strip(left.Type));
        var promoted = PromotedType(Strip(left.Type), Strip(right.Type));
        if (promoted == null)
        {
            return null;
        }

        var target = Lift(promoted, IsNullable(left.Type) || IsNullable(right.Type));
        return (To(left, target), To(right, target));
    }

    // "Implicit constant expression conversions" in the C# specification: a non-negative int / long constant is treated as uint / ulong if the other side is that type (ulongValue > 0).
    private static Expression AdaptConstant(Expression expression, Type other)
    {
        if (expression is ConstantExpression { Value: int value } && value >= 0)
        {
            if (other == typeof(uint))
            {
                return Expression.Constant((uint)value);
            }

            if (other == typeof(ulong))
            {
                return Expression.Constant((ulong)value);
            }
        }

        if (expression is ConstantExpression { Value: long longValue } && longValue >= 0 && other == typeof(ulong))
        {
            return Expression.Constant((ulong)longValue);
        }

        return expression;
    }

    // "Binary numeric promotions" in the C# specification. null when there is no combination (ulong and signed, decimal and float / double).
    private static Type? PromotedType(Type a, Type b)
    {
        if (a == typeof(decimal) || b == typeof(decimal))
        {
            var other = a == typeof(decimal) ? b : a;
            return other == typeof(float) || other == typeof(double) ? null : typeof(decimal);
        }

        if (a == typeof(double) || b == typeof(double))
        {
            return typeof(double);
        }

        if (a == typeof(float) || b == typeof(float))
        {
            return typeof(float);
        }

        if (a == typeof(ulong) || b == typeof(ulong))
        {
            var other = a == typeof(ulong) ? b : a;
            return other == typeof(sbyte) || other == typeof(short) || other == typeof(int) || other == typeof(long) ? null : typeof(ulong);
        }

        if (a == typeof(long) || b == typeof(long))
        {
            return typeof(long);
        }

        if (a == typeof(uint) || b == typeof(uint))
        {
            var other = a == typeof(uint) ? b : a;
            return other == typeof(sbyte) || other == typeof(short) || other == typeof(int) ? typeof(long) : typeof(uint);
        }

        return typeof(int);
    }

    private static bool IsNumeric(Type type)
    {
        var underlying = Strip(type);
        if (underlying.IsEnum)
        {
            return false;
        }

        switch (Type.GetTypeCode(underlying))
        {
            case TypeCode.SByte:
            case TypeCode.Byte:
            case TypeCode.Int16:
            case TypeCode.UInt16:
            case TypeCode.Int32:
            case TypeCode.UInt32:
            case TypeCode.Int64:
            case TypeCode.UInt64:
            case TypeCode.Char:
            case TypeCode.Single:
            case TypeCode.Double:
            case TypeCode.Decimal:
                return true;
            default:
                return false;
        }
    }

    private static bool IsReferenceComparable(Expression left, Expression right)
    {
        var leftIsNull = ImplicitConversion.IsNullLiteral(left);
        var rightIsNull = ImplicitConversion.IsNullLiteral(right);
        if ((!leftIsNull && left.Type.IsValueType) || (!rightIsNull && right.Type.IsValueType))
        {
            return false;
        }

        return leftIsNull || rightIsNull
            || left.Type.IsAssignableFrom(right.Type) || right.Type.IsAssignableFrom(left.Type)
            || left.Type.IsInterface || right.Type.IsInterface;
    }

    private static Expression ReferenceComparison(Expression left, Expression right, bool negated) =>
        negated ? Expression.ReferenceNotEqual(Box(left), Box(right)) : Expression.ReferenceEqual(Box(left), Box(right));

    private static Expression HasNoValue(Expression nullable, bool negated)
    {
        var hasValue = Expression.Property(nullable, nameof(Nullable<int>.HasValue));
        return negated ? hasValue : Expression.Not(hasValue);
    }

    private static Expression Box(Expression expression) =>
        expression.Type == typeof(object) ? expression : Expression.Convert(expression, typeof(object));

    private static Expression To(Expression expression, Type target) =>
        expression.Type == target ? expression : Expression.Convert(expression, target);

    private static Type Lift(Type type, bool nullable) => nullable ? typeof(Nullable<>).MakeGenericType(type) : type;

    private static Type Strip(Type type) => Nullable.GetUnderlyingType(type) ?? type;

    private static bool IsNullable(Type type) => Nullable.GetUnderlyingType(type) != null;

    private static TraceValueExpressionParseException CannotApply(string op, Expression operand, int position) =>
        new TraceValueExpressionParseException($"Operator '{op}' cannot be applied to an operand of type '{Describe(operand)}'.", position);

    private static TraceValueExpressionParseException CannotApply(string op, Expression left, Expression right, int position) =>
        new TraceValueExpressionParseException(
            $"Operator '{op}' cannot be applied to operands of type '{Describe(left)}' and '{Describe(right)}'.", position);
}
