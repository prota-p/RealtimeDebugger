using RealtimeDebugger.Governance;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;

namespace RealtimeDebugger.Instrumentation.Domain.Services;

/// <summary>Rewrites a parsed expression tree into a form where the step limit takes effect. Wraps the sequences passed to <c>System.Linq.Enumerable</c> calls in a counting wrapper. Stateless.</summary>
/// <remarks>
/// The iteration inside <c>Enumerable.Count</c> and the like cannot be counted or aborted from outside. If the source sequence is wrapped, the steps walked inside are counted.
/// When the previous stage is a result of <c>Enumerable</c> and its source is already wrapped, it is not wrapped (<c>a.Where(…).Select(…).Count()</c> counts only the steps of <c>a</c>).
/// An expression that does not call <c>Enumerable</c> is returned as is (nothing for counting is created).
/// </remarks>
[DomainRole(DomainRole.DomainService)]
internal static class TraceValueStepCounting
{
    // Look up the methods by static reference (if looked up by name, the IL2CPP linker regards them as "unused" and strips them).
    private static readonly MethodInfo WrapMethod =
        ((Func<IEnumerable<object>, TraceValueStepBudget, IEnumerable<object>>)TraceValueStepCounter.Wrap).Method.GetGenericMethodDefinition();

    private static readonly MethodInfo TakeLastMethod =
        ((Func<IEnumerable<object>, int, bool, TraceValueStepBudget, IEnumerable<object>>)TraceValueStepCounter.TakeLast).Method.GetGenericMethodDefinition();

    private static readonly MethodInfo WrapUntypedMethod =
        ((Func<IEnumerable, TraceValueStepBudget, IEnumerable>)TraceValueStepCounter.WrapUntyped).Method;

    private static readonly ConstructorInfo BudgetConstructor = typeof(TraceValueStepBudget).GetConstructor(new[] { typeof(int) })!;

    /// <summary>Wraps the sequences inside body. If there is nothing to wrap, returns body as is.</summary>
    public static Expression Rewrite(Expression body, int limit)
    {
        var budget = Expression.Variable(typeof(TraceValueStepBudget), "steps");
        var rewriter = new Rewriter(budget);
        var rewritten = rewriter.Visit(body)!;
        if (!rewriter.HasWrapped)
        {
            return body;
        }

        // Steps are per evaluation: created at the start of the evaluation, and wrappers inside lambdas also point to the same one.
        return Expression.Block(
            rewritten.Type,
            new[] { budget },
            Expression.Assign(budget, Expression.New(BudgetConstructor, Expression.Constant(limit))),
            rewritten);
    }

    private sealed class Rewriter : ExpressionVisitor
    {
        private readonly ParameterExpression _budget;

        public Rewriter(ParameterExpression budget)
        {
            _budget = budget;
        }

        public bool HasWrapped { get; private set; }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            var visited = (MethodCallExpression)base.VisitMethodCall(node);
            if (!IsCountedCall(visited.Method))
            {
                return visited;
            }

            var parameters = visited.Method.GetParameters();
            if (visited.Method.Name == "TakeLast" && parameters.Length == 2)
            {
                // The end of a sequence that can be read by index is taken by index regardless of the platform (TraceValueStepCounter.TakeLast).
                HasWrapped = true;
                return Expression.Call(
                    TakeLastMethod.MakeGenericMethod(visited.Method.GetGenericArguments()),
                    visited.Arguments[0],
                    visited.Arguments[1],
                    Expression.Constant(IsCounted(visited.Arguments[0])),
                    _budget);
            }

            Expression[]? arguments = null;
            for (var i = 0; i < parameters.Length; i++)
            {
                if (!IsSequence(parameters[i].ParameterType, out var elementType) || IsCounted(visited.Arguments[i]))
                {
                    continue;
                }

                arguments ??= visited.Arguments.ToArray();
                arguments[i] = elementType == null
                    ? Expression.Call(WrapUntypedMethod, visited.Arguments[i], _budget)
                    : Expression.Call(WrapMethod.MakeGenericMethod(elementType), visited.Arguments[i], _budget);
                HasWrapped = true;
            }

            return arguments == null ? visited : visited.Update(null, arguments);
        }

        // AsEnumerable returns the source as is without enumerating. If wrapped, the wrapper would come out as the result of the expression.
        private static bool IsCountedCall(MethodInfo method) =>
            method.DeclaringType == typeof(Enumerable) && method.Name != nameof(Enumerable.AsEnumerable);

        /// <summary>Whether the steps of enumerating this argument are already counted (the result of an <c>Enumerable</c> call whose source was wrapped).</summary>
        private static bool IsCounted(Expression argument)
        {
            while (argument.NodeType == ExpressionType.Convert)
            {
                argument = ((UnaryExpression)argument).Operand;
            }

            if (argument is MethodCallExpression { Method: { DeclaringType: var owner } } replaced && owner == typeof(TraceValueStepCounter))
            {
                return true;
            }

            if (!(argument is MethodCallExpression call) || !IsCountedCall(call.Method))
            {
                return false;
            }

            foreach (var parameter in call.Method.GetParameters())
            {
                if (IsSequence(parameter.ParameterType, out _))
                {
                    return true;
                }
            }

            // A sequence without a source (Range, Repeat) is counted on the enumerating side.
            return false;
        }

        /// <summary>Whether the parameter is a sequence read by enumeration (<c>IEnumerable&lt;T&gt;</c> or <c>IEnumerable</c>). elementType is T (null for a sequence without a type).</summary>
        private static bool IsSequence(Type parameterType, out Type? elementType)
        {
            elementType = null;
            if (parameterType == typeof(IEnumerable))
            {
                return true;
            }

            if (parameterType.IsGenericType && parameterType.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            {
                elementType = parameterType.GetGenericArguments()[0];
                return true;
            }

            return false;
        }
    }
}
