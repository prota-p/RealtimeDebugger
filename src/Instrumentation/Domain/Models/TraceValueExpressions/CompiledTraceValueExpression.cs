using System;
using System.Collections.Generic;
using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;

/// <summary>Compiled Trace Value Expression. On the TraceHit hot path, only the delegate is executed.</summary>
/// <remarks>
/// The evaluator has a single signature that takes the captured local variable values (the object?[] in the variable order contract of the Instrumentation Map).
/// An intermediate null, a missing key, or an out-of-range index is absorbed as "unevaluable (with a reason)", not an exception, because these happen routinely when observing a program that keeps running.
/// </remarks>
[DomainRole(DomainRole.ValueObject)]
internal sealed class CompiledTraceValueExpression
{
    private readonly Func<object?[], object?> _evaluator;

    /// <param name="localIndex"><see cref="LocalIndex"/>.</param>
    public CompiledTraceValueExpression(int statementId, string expression, Func<object?[], object?> evaluator, Type resultType, int localIndex = NotALocal)
    {
        StatementId = statementId;
        Expression = expression ?? throw new ArgumentNullException(nameof(expression));
        _evaluator = evaluator ?? throw new ArgumentNullException(nameof(evaluator));
        ResultType = resultType ?? throw new ArgumentNullException(nameof(resultType));
        LocalIndex = localIndex;
    }

    /// <summary>Value of <see cref="LocalIndex"/> for "not a Locals variable itself".</summary>
    public const int NotALocal = -1;

    public int StatementId { get; }

    public string Expression { get; }

    /// <summary>Static type of the result of the expression (its type when written in C#). Compared with the actual type of the evaluated value to decide whether the expressions of expanded children need a cast.</summary>
    public Type ResultType { get; }

    /// <summary>
    /// If the expression is exactly one Locals variable (its text is the same as the variable name), the number of that variable within Locals. Otherwise <see cref="NotALocal"/>.
    /// </summary>
    /// <remarks>The value of this expression is the same one recorded in Locals, so a hit does not evaluate it again but points to that number (the user's ToString is not called twice, and the same value is not sent twice).</remarks>
    public int LocalIndex { get; }

    public TraceValueEvaluation Evaluate(object?[] locals)
    {
        try
        {
            return TraceValueEvaluation.Ok(_evaluator(locals));
        }
        catch (NullReferenceException)
        {
            return TraceValueEvaluation.Unevaluable(
                TraceValueEvaluationStatus.IntermediateNull,
                "An intermediate value in the expression path was null.");
        }
        catch (TraceValueStepLimitException ex)
        {
            return TraceValueEvaluation.Unevaluable(TraceValueEvaluationStatus.StepLimitReached, ex.Message);
        }
        catch (KeyNotFoundException ex)
        {
            return TraceValueEvaluation.Unevaluable(TraceValueEvaluationStatus.KeyNotFound, ex.Message);
        }
        catch (IndexOutOfRangeException ex)
        {
            return TraceValueEvaluation.Unevaluable(TraceValueEvaluationStatus.IndexOutOfRange, ex.Message);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            return TraceValueEvaluation.Unevaluable(TraceValueEvaluationStatus.IndexOutOfRange, ex.Message);
        }
        catch (Exception ex)
        {
            return TraceValueEvaluation.Unevaluable(
                TraceValueEvaluationStatus.EvaluationThrew,
                ex.GetType().Name + ": " + ex.Message);
        }
    }
}
