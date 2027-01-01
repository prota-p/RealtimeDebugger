using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;

/// <summary>A lambda written as an argument of a method call. It cannot become an expression tree until the receiving delegate type is decided, so it holds a bound body for each combination of parameter types.</summary>
/// <remarks>As an expression tree node, it is only a container for placing it in the argument list, and does not remain in the tree after the call is bound (it is replaced by <c>Expression.Lambda</c>).</remarks>
[DomainRole(DomainRole.ValueObject)]
internal sealed class TraceValueLambdaArgument : Expression
{
    private readonly List<Binding> _bindings = new List<Binding>();

    public TraceValueLambdaArgument(int parameterCount, int position)
    {
        ParameterCount = parameterCount;
        Position = position;
    }

    public override ExpressionType NodeType => ExpressionType.Extension;

    public override Type Type => typeof(void);

    public int ParameterCount { get; }

    /// <summary>Start position of the lambda (0-based index in the expression string).</summary>
    public int Position { get; }

    public void Add(Type[] parameterTypes, ParameterExpression[] parameters, Expression body) =>
        _bindings.Add(new Binding(parameterTypes, parameters, body));

    /// <summary>The body bound for this combination of parameter types. null if it could not be bound for that combination.</summary>
    public Binding? Find(IReadOnlyList<Type> parameterTypes)
    {
        foreach (var binding in _bindings)
        {
            if (Matches(binding.ParameterTypes, parameterTypes))
            {
                return binding;
            }
        }

        return null;
    }

    /// <summary>If only one combination could be bound, the type of its body (written in error messages).</summary>
    public Type? OnlyBodyType => _bindings.Count == 1 ? _bindings[0].Body.Type : null;

    private static bool Matches(Type[] left, IReadOnlyList<Type> right)
    {
        if (left.Length != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Length; i++)
        {
            if (left[i] != right[i])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>One combination of parameter types, and the body bound with those types.</summary>
    internal sealed class Binding
    {
        public Binding(Type[] parameterTypes, ParameterExpression[] parameters, Expression body)
        {
            ParameterTypes = parameterTypes;
            Parameters = parameters;
            Body = body;
        }

        public Type[] ParameterTypes { get; }

        public ParameterExpression[] Parameters { get; }

        public Expression Body { get; }
    }
}
