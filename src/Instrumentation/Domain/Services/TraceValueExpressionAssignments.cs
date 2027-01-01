using RealtimeDebugger.Governance;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;

namespace RealtimeDebugger.Instrumentation.Domain.Services;

/// <summary>Builds assignments, compound assignments, and <c>++</c> <c>--</c> of Trace Value Expressions into expression trees. Stateless.</summary>
/// <remarks>
/// What can be changed is fields, properties, and what an index points to (arrays, indexers). The local variables and parameters an expression sees are copies of the values taken at the hit,
/// so allowing an assignment would result in "meant to change it, but it did not change". Members of a value of a value type are the same (only the copy is changed). Both are rejected with a reason.
/// A compound assignment is <c>x = (T)(x op y)</c>, the same as C#, and the left side (instance and indexes) is evaluated only once.
/// </remarks>
[DomainRole(DomainRole.DomainService)]
internal static class TraceValueExpressionAssignments
{
    private const BindingFlags DeclaredInstanceAndStatic =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    /// <summary>Whether it is an assignment operator (<c>=</c>, arithmetic compound assignments, <c>??=</c>).</summary>
    public static bool IsAssignmentOperator(string op)
    {
        switch (op)
        {
            case "=":
            case "+=":
            case "-=":
            case "*=":
            case "/=":
            case "%=":
            case "??=":
                return true;
            default:
                return false;
        }
    }

    /// <summary>Checks that the left side is an assignable location. If not, rejects it with a reason (call before reading the right side: the first error in reading order is returned).</summary>
    public static void RequireAssignable(Expression target, int position) => Location.Of(target, position);

    /// <summary><c>target op value</c>. The value of the expression is the assigned value (for <c>??=</c>, the left side if it is not null).</summary>
    public static Expression Assign(string op, Expression target, Expression value, int position)
    {
        var location = Location.Of(target, position);
        switch (op)
        {
            case "=":
                return Expression.Assign(location.Access(), ConvertValue(value, location.Type, position));

            case "??=":
                if (location.Type.IsValueType && Nullable.GetUnderlyingType(location.Type) == null)
                {
                    throw new TraceValueExpressionParseException(
                        $"Operator '??=' cannot be applied to an operand of type '{location.Type.Name}' (it is never null).", position);
                }

                var fallback = ConvertValue(value, location.Type, position);
                return location.ReadThenWrite(access => Expression.Coalesce(access, Expression.Assign(access, fallback)));

            default:
                // x op= y is x = (T)(x op y).
                var binary = op.Substring(0, op.Length - 1);
                return location.ReadThenWrite(access => Expression.Assign(
                    access,
                    ConvertComputed(TraceValueExpressionOperators.Binary(binary, access, value, position), value, location.Type, position)));
        }
    }

    /// <summary><c>++</c>, <c>--</c>. The value of the prefix form is after adding; the value of the postfix form is before adding.</summary>
    public static Expression Step(string op, bool postfix, Expression target, int position)
    {
        var location = Location.Of(target, position);
        if (!IsSteppable(location.Type))
        {
            // Only numbers and char (+ 1 on a string becomes concatenation, so do not leave it to addition).
            throw new TraceValueExpressionParseException(
                $"Operator '{op}' cannot be applied to an operand of type '{TraceValueExpressionOperators.Describe(target)}'.", position);
        }

        var one = Expression.Constant(1);
        Expression Next(Expression current)
            => ConvertComputed(TraceValueExpressionOperators.Binary(op == "++" ? "+" : "-", current, one, position), one, location.Type, position);

        return postfix
            ? location.ReadThenWrite(access => Expression.Assign(access, Next(access)), resultIsOld: true, Next)
            : location.ReadThenWrite(access => Expression.Assign(access, Next(access)));
    }

    private static bool IsSteppable(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        if (underlying.IsEnum)
        {
            return false;
        }

        var code = Type.GetTypeCode(underlying);
        return code == TypeCode.Char || (code >= TypeCode.SByte && code <= TypeCode.Decimal);
    }

    private static Expression ConvertValue(Expression value, Type target, int position)
    {
        if (value.Type == typeof(void) || !ImplicitConversion.CanConvert(value, target))
        {
            throw CannotConvert(value, target, position);
        }

        return ImplicitConversion.Convert(value, target);
    }

    /// <summary>Converts the computed result of a compound assignment back to the type of the left side. As in C#, if the right side converts implicitly to the type of the left side, the result may be converted back with an explicit numeric conversion (<c>byte b; b += 1</c>).</summary>
    private static Expression ConvertComputed(Expression computed, Expression right, Type target, int position)
    {
        if (ImplicitConversion.CanConvert(computed, target))
        {
            return ImplicitConversion.Convert(computed, target);
        }

        if (ImplicitConversion.CanConvert(right, target) && TraceValueExpressionOperators.IsNumericOrEnumConversion(computed.Type, target))
        {
            return Expression.Convert(computed, target);
        }

        throw CannotConvert(computed, target, position);
    }

    private static TraceValueExpressionParseException CannotConvert(Expression value, Type target, int position)
        => new TraceValueExpressionParseException(
            $"Cannot implicitly convert type '{TraceValueExpressionOperators.Describe(value)}' to '{target.Name}'.", position);

    /// <summary>Assignable location: the instance (null if static), the indexes, and how to build the expression for it.</summary>
    private sealed class Location
    {
        private readonly Expression? _instance;
        private readonly IReadOnlyList<Expression> _arguments;
        private readonly Func<Expression?, IReadOnlyList<Expression>, Expression> _make;

        private Location(Expression? instance, IReadOnlyList<Expression> arguments, Func<Expression?, IReadOnlyList<Expression>, Expression> make)
        {
            _instance = instance;
            _arguments = arguments;
            _make = make;
            Type = make(instance, arguments).Type;
        }

        public Type Type { get; }

        public Expression Access() => _make(_instance, _arguments);

        /// <summary>
        /// Builds an expression that reads and then writes. The instance and indexes are evaluated only once into temporary variables (getters and index expressions are not run twice).
        /// If resultIsOld, the value of the expression is the value before writing (postfix <c>++</c>).
        /// </summary>
        public Expression ReadThenWrite(Func<Expression, Expression> write, bool resultIsOld = false, Func<Expression, Expression>? next = null)
        {
            var variables = new List<ParameterExpression>();
            var body = new List<Expression>();
            Expression? Hold(Expression? expression)
            {
                if (expression == null || expression is ParameterExpression || expression is ConstantExpression)
                {
                    return expression;
                }

                var variable = Expression.Variable(expression.Type);
                variables.Add(variable);
                body.Add(Expression.Assign(variable, expression));
                return variable;
            }

            var instance = Hold(_instance);
            var arguments = new Expression[_arguments.Count];
            for (var i = 0; i < arguments.Length; i++)
            {
                arguments[i] = Hold(_arguments[i])!;
            }

            var access = _make(instance, arguments);
            if (resultIsOld)
            {
                var old = Expression.Variable(Type);
                variables.Add(old);
                body.Add(Expression.Assign(old, access));
                body.Add(Expression.Assign(access, next!(old)));
                body.Add(old);
            }
            else
            {
                body.Add(write(access));
            }

            return variables.Count == 0 ? body[0] : Expression.Block(Type, variables, body);
        }

        public static Location Of(Expression target, int position)
        {
            switch (target)
            {
                case ParameterExpression variable:
                    throw new TraceValueExpressionParseException(
                        $"'{variable.Name}' cannot be assigned: an expression sees a copy of local variables and parameters, taken at the hit. " +
                        "Assign a field, a property or an element instead.",
                        position);

                case MemberExpression { Member: FieldInfo field } member:
                    RequireReferenceInstance(member.Expression, position);
                    if (field.IsInitOnly)
                    {
                        throw new TraceValueExpressionParseException($"The readonly field '{field.Name}' cannot be assigned.", position);
                    }

                    return new Location(member.Expression, Array.Empty<Expression>(), (instance, _) => Expression.Field(instance, field));

                case MemberExpression { Member: PropertyInfo property } member:
                    RequireReferenceInstance(member.Expression, position);
                    var writable = Writable(property, position);
                    return new Location(member.Expression, Array.Empty<Expression>(), (instance, _) => Expression.Property(instance, writable));

                case BinaryExpression { NodeType: ExpressionType.ArrayIndex } element:
                    return new Location(element.Left, new[] { element.Right }, (array, indexes) => Expression.ArrayAccess(array!, indexes));

                case IndexExpression { Indexer: null } element:
                    return new Location(element.Object, element.Arguments, (array, indexes) => Expression.ArrayAccess(array!, indexes));

                case MethodCallExpression { Object: not null } call when IndexerOf(call.Method) is { } indexer:
                    RequireReferenceInstance(call.Object, position);
                    var writableIndexer = Writable(indexer, position);
                    return new Location(call.Object, call.Arguments, (instance, indexes) => Expression.Property(instance, writableIndexer, indexes));

                case ConstantExpression:
                    throw new TraceValueExpressionParseException("A constant cannot be assigned.", position);

                default:
                    throw new TraceValueExpressionParseException(
                        "The left-hand side of an assignment must be a field, a property or an element (array or indexer).", position);
            }
        }

        /// <summary>Never write to a member of a value of a value type: the expression tree makes a copy of the value and writes to it, so the original location does not change.</summary>
        private static void RequireReferenceInstance(Expression? instance, int position)
        {
            if (instance != null && instance.Type.IsValueType)
            {
                throw new TraceValueExpressionParseException(
                    $"A member of a value of type '{instance.Type.Name}' cannot be assigned: the expression would change a copy. " +
                    "Assign the whole value where it is stored instead (owner.Position = new ...).",
                    position);
            }
        }

        /// <summary>Returns the declaration that has a setter. A type that overrides only the getter uses the setter of the base declaration (the same as C#).</summary>
        private static PropertyInfo Writable(PropertyInfo property, int position)
        {
            var parameters = Array.ConvertAll(property.GetIndexParameters(), parameter => parameter.ParameterType);
            for (var type = property.DeclaringType; type != null; type = type.BaseType)
            {
                var declared = type.GetProperty(property.Name, DeclaredInstanceAndStatic, null, property.PropertyType, parameters, null);
                if (declared?.GetSetMethod(nonPublic: true) != null)
                {
                    return declared;
                }
            }

            throw new TraceValueExpressionParseException(
                parameters.Length > 0
                    ? $"The indexer of '{property.DeclaringType?.Name}' has no setter."
                    : $"The property '{property.Name}' has no setter.",
                position);
        }

        /// <summary>If the method is the getter of an indexer, that indexer. An index expression (<c>x[i]</c>) is bound as a call to the getter.</summary>
        private static PropertyInfo? IndexerOf(MethodInfo method)
        {
            if (!method.IsSpecialName || method.DeclaringType == null)
            {
                return null;
            }

            foreach (var property in method.DeclaringType.GetProperties(DeclaredInstanceAndStatic))
            {
                if (property.GetIndexParameters().Length > 0 && property.GetGetMethod(nonPublic: true) == method)
                {
                    return property;
                }
            }

            return null;
        }
    }
}
