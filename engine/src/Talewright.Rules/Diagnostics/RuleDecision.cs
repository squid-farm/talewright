using Talewright.Core;
using Talewright.Core.Identity;
using Talewright.Rules.Expressions;

namespace Talewright.Rules.Diagnostics;

public enum DecisionKind
{
    Branch,
    EntryEffect,
    Choice,
    Storylet,
    Divert,
    Check,
    CheckOutcome,
    Trigger,
    RenderedExpression,
    EffectExpression,
    Loop,
}

public enum DecisionOutcome
{
    Applied,
    Offered,
    Selected,
    Excluded,
    NotEvaluated,
    Passed,
    Failed,
    Primed,
    Fired,
    Suppressed,
    Evaluated,
}

public enum DecisionReason
{
    Unconditional,
    ConditionTrue,
    ConditionFalse,
    SelfExcluded,
    TagMismatch,
    AlreadyVisited,
    Duplicate,
    PriorityOrder,
    HubLimit,
    EarlierDivert,
    ChoicesAvailable,
    EntryCheck,
    ExplicitTarget,
    CheckSucceeded,
    CheckFailed,
    InitialCondition,
    NotRising,
    AlreadyFired,
    RisingEdge,
    CascadeLimit,
    DivisionByZero,
    InvalidLoopCount,
    LoopPassLimit,
}

/// <summary>
/// An actual execution decision or rendered-expression diagnostic. Event offsets refer to the observing run,
/// not a later state.
/// Null offsets mean the caller did not supply an event-log position.
/// Effects/results occupy [EventStart, EventEnd); a condition-only decision has an empty range.
/// </summary>
public sealed record RuleDecision(
    DecisionKind Kind,
    string Subject,
    SceneId? Scene,
    DecisionOutcome Outcome,
    DecisionReason Reason,
    ExpressionTrace? Expression,
    int? EventStart,
    int? EventEnd,
    int? Pass = null,
    int? Priority = null,
    int? Rank = null,
    int? Limit = null);

public static class RuleObservation
{
    /// <summary>Evaluates once, optionally retaining the evaluator's actual expression tree results.</summary>
    public static bool Test(Expr? expression, EvaluationContext context, bool capture, out ExpressionTrace? trace)
    {
        if (expression is null)
        {
            trace = null;
            return true;
        }
        return Evaluate(expression, context, capture, out trace).Bool;
    }

    public static Value Evaluate(Expr expression, EvaluationContext context, bool capture, out ExpressionTrace? trace)
    {
        if (!capture)
        {
            trace = null;
            return ExpressionEvaluator.Evaluate(expression, context);
        }
        return Capture(expression, context, out trace);
    }

    public static bool ContainsExecutedDivisionByZero(ExpressionTrace trace)
    {
        var pending = new Stack<ExpressionTrace>();
        pending.Push(trace);
        while (pending.TryPop(out var current))
        {
            if (current.Expression is BinaryExpr { Op: BinaryOp.Divide } &&
                current.Children.Count >= 2 &&
                current.Children[1].Result is { Type: ExprType.Number } divisor &&
                divisor.ExactNumber == ExactNumber.Zero)
            {
                return true;
            }

            foreach (var child in current.Children)
                pending.Push(child);
        }

        return false;
    }

    private static Value Capture(Expr expression, EvaluationContext context, out ExpressionTrace? trace)
    {
        ExpressionTrace? result = null;
        var value = ExpressionEvaluator.Evaluate(expression, context with { Trace = observed => result = observed });
        trace = result;
        return value;
    }
}
