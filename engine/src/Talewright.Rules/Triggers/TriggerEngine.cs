using Talewright.Core.Events;
using Talewright.Core.Identity;
using Talewright.Core.State;
using Talewright.Rules.Diagnostics;
using Talewright.Rules.Effects;
using Talewright.Rules.Expressions;

namespace Talewright.Rules.Triggers;

/// <summary>A trigger's destination. A null scene means END.</summary>
public sealed record TriggerDestination(SceneId? Scene)
{
    public static TriggerDestination End { get; } = new((SceneId?)null);
}

/// <summary>The destination requested by the last fired trigger that redirects during a settlement.</summary>
public sealed record TriggerRedirect(string TriggerId, TriggerDestination Destination);

/// <summary>The triggers fired and the final redirect requested during one cascade settlement.</summary>
public sealed record TriggerRunResult(IReadOnlyList<string> Fired, TriggerRedirect? Redirect);

/// <summary>
/// A reactive rule: when <see cref="When"/> becomes true, run <see cref="Effects"/>.
/// Triggers fire on the rising edge (false → true); <see cref="Once"/> triggers fire at most once per playthrough.
/// </summary>
public sealed record TriggerDefinition(string Id, Expr When, IReadOnlyList<Effect> Effects, bool Once)
{
    public bool Save { get; init; }
    public TriggerDestination? Divert { get; init; }
}

/// <summary>
/// Evaluates triggers after every state change. Cascades (a trigger's effects firing another trigger)
/// are allowed but bounded by <see cref="MaxPasses"/> to prevent infinite loops.
/// </summary>
public sealed class TriggerEngine
{
    public const int MaxPasses = 32;

    private readonly IReadOnlyList<TriggerDefinition> _triggers;
    private readonly NamedPredicateRegistry _predicates;
    private readonly Action<RuleDecision>? _observer;
    private readonly Func<SkillCheckExpr, Value>? _resolveSkillCheck;
    private readonly Func<PlainTextTemplate, EvaluationContext, string>? _renderPlainText;
    private readonly HashSet<string> _currentlyTrue = [];

    /// <summary>Snapshot of rising-edge memory, without evaluating conditions again.</summary>
    public IReadOnlyList<string> CaptureEdgeMemory() =>
        _currentlyTrue.Count == 0 ? [] : Array.AsReadOnly(_currentlyTrue.Order(StringComparer.Ordinal).ToArray());

    public TriggerEngine(IReadOnlyList<TriggerDefinition> triggers, NamedPredicateRegistry predicates, IGameStateView initialState)
        : this(triggers, predicates, initialState, observer: null)
    {
    }

    public TriggerEngine(IReadOnlyList<TriggerDefinition> triggers, NamedPredicateRegistry predicates,
        IGameStateView initialState, Action<RuleDecision>? observer, int? eventIndex = null,
        Func<SkillCheckExpr, Value>? resolveSkillCheck = null, IReadOnlyList<string>? edgeMemory = null,
        Func<PlainTextTemplate, EvaluationContext, string>? renderPlainText = null)
        : this(triggers, predicates, initialState, observer, eventIndex, resolveSkillCheck, edgeMemory,
            renderPlainText, prime: true)
    {
    }

    private TriggerEngine(IReadOnlyList<TriggerDefinition> triggers, NamedPredicateRegistry predicates,
        IGameStateView initialState, Action<RuleDecision>? observer, int? eventIndex,
        Func<SkillCheckExpr, Value>? resolveSkillCheck, IReadOnlyList<string>? edgeMemory,
        Func<PlainTextTemplate, EvaluationContext, string>? renderPlainText, bool prime)
    {
        _triggers = triggers;
        _predicates = predicates;
        _observer = observer;
        _resolveSkillCheck = resolveSkillCheck;
        _renderPlainText = renderPlainText;
        if (prime)
        {
            Prime(initialState, eventIndex);
        }
        if (edgeMemory is not null)
        {
            var triggerIds = triggers.Select(trigger => trigger.Id).ToHashSet(StringComparer.Ordinal);
            if (edgeMemory.Any(id => !triggerIds.Contains(id)))
            {
                throw new ArgumentException("Trigger edge memory contains an unknown trigger.", nameof(edgeMemory));
            }
            _currentlyTrue.Clear();
            _currentlyTrue.UnionWith(edgeMemory);
        }
    }

    internal TriggerEngine Fork(IGameStateView state, Func<SkillCheckExpr, Value>? resolveSkillCheck,
        Func<PlainTextTemplate, EvaluationContext, string>? renderPlainText = null) =>
        new(_triggers, _predicates, state, _observer, eventIndex: null, resolveSkillCheck,
            CaptureEdgeMemory(), renderPlainText ?? _renderPlainText, prime: false);

    /// <summary>
    /// Records which conditions are already true so they do not fire immediately (e.g. after loading a save).
    /// Edge memory is derived state, so it is recomputed rather than stored in events.
    /// </summary>
    public void Prime(IGameStateView state) => Prime(state, eventIndex: null);

    private void Prime(IGameStateView state, int? eventIndex)
    {
        _currentlyTrue.Clear();
        var context = new EvaluationContext(state, _predicates) { RenderPlainText = _renderPlainText };
        foreach (var trigger in _triggers)
        {
            if (RuleObservation.Test(trigger.When, context, _observer is not null, out var trace))
            {
                _currentlyTrue.Add(trigger.Id);
            }
            _observer?.Invoke(new RuleDecision(DecisionKind.Trigger, trigger.Id, state.CurrentScene,
                DecisionOutcome.Primed, DecisionReason.InitialCondition, trace, eventIndex, eventIndex));
        }
    }

    /// <summary>Fires every trigger whose condition has newly become true. Returns the ids fired, in order.</summary>
    public IReadOnlyList<string> Run(EventLog log) => RunWithResult(log).Fired;

    /// <summary>Fires eligible triggers and returns the last divert requested during the complete cascade.</summary>
    public TriggerRunResult RunWithResult(EventLog log)
    {
        if (_triggers.Count == 0)
        {
            return new([], null);
        }

        var fired = new List<string>();
        TriggerRedirect? redirect = null;
        for (var pass = 0; pass <= MaxPasses; pass++)
        {
            var firedThisPass = false;
            var pending = new List<string>();
            foreach (var trigger in _triggers)
            {
                var start = log.Events.Count;
                var isTrue = RuleObservation.Test(trigger.When,
                    new EvaluationContext(log.State, _predicates) { RenderPlainText = _renderPlainText },
                    _observer is not null, out var trace);
                var wasTrue = _currentlyTrue.Contains(trigger.Id);
                if (!isTrue)
                {
                    _currentlyTrue.Remove(trigger.Id);
                    Observe(DecisionOutcome.Suppressed, DecisionReason.ConditionFalse);
                    continue;
                }

                _currentlyTrue.Add(trigger.Id);
                if (wasTrue || (trigger.Once && log.State.HasFiredTrigger(trigger.Id)))
                {
                    Observe(DecisionOutcome.Suppressed, wasTrue ? DecisionReason.NotRising : DecisionReason.AlreadyFired);
                    continue;
                }

                if (pass == MaxPasses)
                {
                    pending.Add(trigger.Id);
                    Observe(DecisionOutcome.Suppressed, DecisionReason.CascadeLimit);
                    continue;
                }

                log.Append(new TriggerFired(trigger.Id));
                var effectStart = log.Events.Count;
                List<ExpressionTrace>? divisionsByZero = null;
                Action<ExpressionTrace>? observeExpression = null;
                if (_observer is not null)
                {
                    var capturedTraces = new List<ExpressionTrace>();
                    divisionsByZero = capturedTraces;
                    observeExpression = effectTrace =>
                    {
                        if (RuleObservation.ContainsExecutedDivisionByZero(effectTrace))
                            capturedTraces.Add(effectTrace);
                    };
                }

                EffectExecutor.ExecuteAll(trigger.Effects, log, _predicates, _resolveSkillCheck, observeExpression,
                    _renderPlainText);
                if (_observer is { } observe && divisionsByZero is { } observedTraces)
                {
                    foreach (var effectTrace in observedTraces)
                    {
                        observe(new RuleDecision(DecisionKind.EffectExpression, trigger.Id,
                            log.State.CurrentScene, DecisionOutcome.Evaluated, DecisionReason.DivisionByZero,
                            effectTrace, effectStart, log.Events.Count, Pass: pass));
                    }
                }
                fired.Add(trigger.Id);
                if (trigger.Divert is { } destination)
                {
                    redirect = new TriggerRedirect(trigger.Id, destination);
                }
                firedThisPass = true;
                Observe(DecisionOutcome.Fired, DecisionReason.RisingEdge);

                void Observe(DecisionOutcome outcome, DecisionReason reason) => _observer?.Invoke(
                    new RuleDecision(DecisionKind.Trigger, trigger.Id, log.State.CurrentScene, outcome, reason,
                        trace, start, log.Events.Count, Pass: pass));
            }

            if (pass == MaxPasses)
            {
                if (pending.Count > 0)
                {
                    var firedIds = string.Join(", ", fired.Distinct(StringComparer.Ordinal));
                    throw new InvalidOperationException(
                        $"Trigger cascade did not settle after {MaxPasses} passes. " +
                        $"Fired: {firedIds}. Still eligible: {string.Join(", ", pending)}.");
                }

                return new(fired, redirect);
            }

            if (!firedThisPass)
            {
                return new(fired, redirect);
            }
        }

        throw new InvalidOperationException("Trigger cascade pass accounting failed.");
    }
}
