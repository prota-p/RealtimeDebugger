using RealtimeDebugger.Governance;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using DomainCompilationResult = RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions.TraceValueExpressionCompilationResult;
using DomainCompilationStatus = RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions.TraceValueExpressionCompilationStatus;

namespace RealtimeDebugger.Instrumentation.Domain.Services;

/// <summary>Creates an evaluator by "parse → compile" of a Trace Value Expression. Stateless. It does not restrict what the expression does (side effects are the responsibility of whoever wrote the expression).</summary>
/// <remarks>
/// Precompilation is based on static types: the parameter list is built from the static types of the variables (received from the instrumented code itself; <see cref="ExpressionScopeVariable"/>),
/// and it is compiled once when the configuration is received. An expression that refers to a variable with an unresolved type is rejected per entry as not compilable.
/// Types are searched by type name only for type names written by people (the types of new and casts).
/// The evaluator is compiled to a single signature that takes the object?[] in the variable order contract of the Instrumentation Map and casts internally,
/// which avoids the DynamicInvoke / boxing cost per TraceHit.
/// </remarks>
[DomainRole(DomainRole.DomainService)]
internal sealed class TraceValueExpressionCompiler(IClrTypeNameResolver typeNameResolver)
{
    /// <summary>Limit on the length of an expression (characters).</summary>
    public const int MaxExpressionLength = 1000;

    private readonly IClrTypeNameResolver _typeNameResolver = typeNameResolver;

    /// <summary>Compiles one entry. A rejection is returned as the status of the result (plus a summary of the reason), not as an exception.</summary>
    /// <param name="steps">Step limit (<see cref="TraceValueStepBudget"/>). The number of steps one evaluation may walk through the sequences passed to <c>System.Linq.Enumerable</c>.</param>
    public DomainCompilationResult Compile(
        int statementId,
        string expression,
        IReadOnlyList<ExpressionScopeVariable> scopeVariables,
        int steps = TraceValueStepBudget.DefaultLimit)
    {
        if (scopeVariables == null)
        {
            throw new ArgumentNullException(nameof(scopeVariables));
        }

        if (string.IsNullOrWhiteSpace(expression))
        {
            return DomainCompilationResult.Rejected(
                statementId, expression ?? string.Empty, DomainCompilationStatus.ParseError, "Expression is empty.");
        }

        if (expression.Length > MaxExpressionLength)
        {
            // Bounding the length also bounds the tree depth of left-deep expressions (a + a + …), so the recursion of parsing and compiling does not exhaust the stack.
            return DomainCompilationResult.Rejected(
                statementId,
                expression,
                DomainCompilationStatus.ParseError,
                $"Expression is too long ({expression.Length} characters; the limit is {MaxExpressionLength}).");
        }

        var scope = BuildScope(scopeVariables);

        LambdaExpression lambda;
        try
        {
            lambda = TraceValueExpressionParser.Parse(expression, scope.Parameters, scope.UnresolvedReasons, _typeNameResolver);
        }
        catch (TraceValueExpressionParseException ex)
        {
            // The kind (ParseError / UnknownVariable / TypeUnresolved) is decided by the parser, which reads including binding.
            return DomainCompilationResult.Rejected(statementId, expression, ex.Status, ex.Message);
        }
        catch (Exception ex) when (!(ex is OutOfMemoryException))
        {
            // Exceptions thrown by expression tree construction or reflection (forms that slipped past the parser's checks) are also returned as a per-entry rejection.
            // If one escapes here, applying the whole configuration message fails, and even the other expressions and WaitPoints stop taking effect.
            return DomainCompilationResult.Rejected(
                statementId, expression, DomainCompilationStatus.Error, ex.GetType().Name + ": " + ex.Message);
        }

        try
        {
            var evaluator = CompileEvaluator(lambda, scope, steps);
            return DomainCompilationResult.Accepted(
                new CompiledTraceValueExpression(statementId, expression, evaluator, lambda.Body.Type, LocalIndexOf(expression, lambda.Body, scope)));
        }
        catch (Exception ex)
        {
            return DomainCompilationResult.Rejected(
                statementId, expression, DomainCompilationStatus.Error, ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static StatementScope BuildScope(IReadOnlyList<ExpressionScopeVariable> scopeVariables)
    {
        var parameters = new List<ParameterExpression>(scopeVariables.Count);
        var argumentIndexes = new List<int>(scopeVariables.Count);
        var unresolvedReasons = new Dictionary<string, string>(StringComparer.Ordinal);

        for (var i = 0; i < scopeVariables.Count; i++)
        {
            var variable = scopeVariables[i];
            if (string.IsNullOrEmpty(variable?.Name))
            {
                continue;
            }

            if (variable!.StaticType == null)
            {
                unresolvedReasons[variable.Name] = variable.UnresolvedReason;
                continue;
            }

            parameters.Add(Expression.Parameter(variable.StaticType, variable.Name));
            argumentIndexes.Add(i);
        }

        return new StatementScope(parameters, argumentIndexes, unresolvedReasons);
    }

    /// <summary>If the expression is exactly one Locals variable, its number. An expression whose text differs from the variable name (such as with parentheses) becomes a value with a different name, so it is not matched.</summary>
    private static int LocalIndexOf(string expression, Expression body, StatementScope scope)
    {
        if (body is ParameterExpression parameter && string.Equals(parameter.Name, expression, StringComparison.Ordinal))
        {
            var index = scope.Parameters.IndexOf(parameter);
            if (index >= 0)
            {
                return scope.ArgumentIndexes[index];
            }
        }

        return CompiledTraceValueExpression.NotALocal;
    }

    /// <summary>Rewrites parameter references to "take from object?[] + cast", and compiles to an evaluator with a single signature.</summary>
    private static Func<object?[], object?> CompileEvaluator(LambdaExpression lambda, StatementScope scope, int steps)
    {
        var localsParameter = Expression.Parameter(typeof(object[]), "locals");
        var replacements = new Dictionary<ParameterExpression, Expression>(scope.Parameters.Count);

        for (var i = 0; i < scope.Parameters.Count; i++)
        {
            var parameter = scope.Parameters[i];
            replacements[parameter] = Expression.Convert(
                Expression.ArrayIndex(localsParameter, Expression.Constant(scope.ArgumentIndexes[i])),
                parameter.Type);
        }

        var rewrittenBody = new ParameterReplacementVisitor(replacements).Visit(TraceValueStepCounting.Rewrite(lambda.Body, steps))
            ?? throw new InvalidOperationException("Rewriting the expression body returned null.");
        Expression boxedBody;
        if (rewrittenBody.Type == typeof(void))
        {
            // An expression that returns no value: after running it, return the "no value" mark.
            boxedBody = Expression.Block(rewrittenBody, Expression.Constant(TraceValueNoValue.Instance, typeof(object)));
        }
        else
        {
            boxedBody = rewrittenBody.Type == typeof(object) ? rewrittenBody : Expression.Convert(rewrittenBody, typeof(object));
        }

        return Expression.Lambda<Func<object?[], object?>>(boxedBody, localsParameter).Compile();
    }

    private sealed class StatementScope
    {
        public StatementScope(
            List<ParameterExpression> parameters,
            List<int> argumentIndexes,
            Dictionary<string, string> unresolvedReasons)
        {
            Parameters = parameters;
            ArgumentIndexes = argumentIndexes;
            UnresolvedReasons = unresolvedReasons;
        }

        public List<ParameterExpression> Parameters { get; }

        /// <summary>Position in the captured local variable values (object?[]) that each parameter corresponds to. The variable order contract of the Instrumentation Map.</summary>
        public List<int> ArgumentIndexes { get; }

        /// <summary>Variables whose type could not be resolved (name → reason). Rejected as TypeUnresolved only when referred to.</summary>
        public Dictionary<string, string> UnresolvedReasons { get; }
    }

    private sealed class ParameterReplacementVisitor : ExpressionVisitor
    {
        private readonly Dictionary<ParameterExpression, Expression> _replacements;

        public ParameterReplacementVisitor(Dictionary<ParameterExpression, Expression> replacements)
        {
            _replacements = replacements;
        }

        protected override Expression VisitParameter(ParameterExpression node)
            => _replacements.TryGetValue(node, out var replacement) ? replacement : base.VisitParameter(node);
    }
}
