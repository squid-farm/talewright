using System.Globalization;
using System.Numerics;
using Talewright.Core;
using Talewright.Core.Events;
using Talewright.Core.State;
using Talewright.Narrative.Rendering;
using Talewright.Narrative.Templates;
using Talewright.Rules.Checks;
using Talewright.Rules.Diagnostics;
using Talewright.Rules.Effects;
using Talewright.Rules.Expressions;
using Talewright.Talemark.Model;

namespace Talewright.Runtime;

internal sealed record SceneExecution(IReadOnlyList<RenderedBlock> Blocks,
    IReadOnlyList<VisibleChoice> Choices, DivertTarget? Target, bool AutomaticallyContinue);
internal sealed record CheckExecution(DivertTarget? Target, bool TriggerDiverted);

/// <summary>Executes authored steps; StorySession owns entry, transitions, history and presentation.</summary>
internal sealed class SceneExecutor(StoryDefinition story, EventLog log, TemplateRenderer renderer,
    Func<DivertTarget?> afterBatch, Action<RuleDecision>? observer, bool rememberEntry,
    Action<SceneDefinition, ChoiceStep, LoopChoicePass?, List<RenderedBlock>> makeChoice,
    Func<int, IEnumerable<RenderedBlock>> notesSince)
{
    private readonly ReplayIdentityTable _replayIdentities = story.ReplayIdentities;
    private readonly Dictionary<string, IReadOnlyList<RenderedBlock>> _notes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CheckExecution> _checks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DivertTarget?> _effectDiverts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<RenderedBlock>> _prose = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _branches = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<ItemReference>> _loopSnapshots = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _loopCounts = new(StringComparer.Ordinal);
    private readonly List<string> _visits = [];
    private readonly HashSet<string> _settled = new(StringComparer.Ordinal);
    private readonly List<(ChoiceStep Step, LoopChoicePass? Pass)> _replayChoices = [];
    private readonly Dictionary<ChoiceStep, ChoiceCandidate> _choiceCandidates =
        new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ChoiceStep, Dictionary<string, ChoiceCandidate>> _loopChoiceCandidates =
        new(ReferenceEqualityComparer.Instance);
    private readonly List<AuthorEntryReplayStep> _entryReplay = [];
    private readonly Func<int, IEnumerable<RenderedBlock>> _notesSince = notesSince;
    private string _pass = "";
    private IReadOnlyDictionary<string, string>? _loopItems;
    private int? _loopPassNumber;
    private ItemReference? _loopItem;
    private int _loopGroupIndex;
    private Func<SkillCheckExpr, Value>? _resolveExpressionCheck;
    private Func<SkillCheckExpr, Value> ExpressionCheckResolver => _resolveExpressionCheck ??= ResolveExpressionCheck;
    internal EvaluationContext Context
    {
        get
        {
            var context = renderer.CreateEvaluationContext(log.State, ExpressionCheckResolver);
            return _loopItems is null && _loopPassNumber is null ? context :
                context with { LoopItems = _loopItems, LoopPassNumber = _loopPassNumber };
        }
    }
    public IReadOnlyList<(ChoiceStep Step, LoopChoicePass? Pass)> ReplayChoices => _replayChoices;
    public IReadOnlyList<AuthorEntryReplayStep> EntryReplay => _entryReplay;

    /// <summary>
    /// Runs a scene. A refresh (author live edit) keeps every step up to the scene's last executed effect batch or
    /// check as recorded, and reevaluates only the steps after it, so an edit cannot rewrite text or branch decisions
    /// that ran before that state existed. Reaching an effect or check that never ran is rejected.
    /// </summary>
    public SceneExecution Run(SceneDefinition scene, bool refresh = false)
    {
        if (!refresh)
        {
            ResetEntry();
        }
        var blocks = new List<RenderedBlock>();
        var choices = new List<VisibleChoice>();
        _replayChoices.Clear();
        var target = Execute(scene, scene.Steps, blocks, choices, _replayChoices, refresh, out var stopReason);
        if (!refresh && rememberEntry)
        {
            var lastBatch = _visits.FindLastIndex(id => _notes.ContainsKey(id));
            _settled.UnionWith(_visits.Take(lastBatch + 1));
        }
        return new(new RenderedDocument(blocks).TrimUnboundedBlankLines().Blocks, choices, target,
            target is not null && stopReason == DecisionReason.EarlierDivert);
    }

    public void ResetEntry()
    {
        _notes.Clear();
        _checks.Clear();
        _effectDiverts.Clear();
        _prose.Clear();
        _branches.Clear();
        _loopSnapshots.Clear();
        _loopCounts.Clear();
        _visits.Clear();
        _settled.Clear();
        _replayChoices.Clear();
        _choiceCandidates.Clear();
        _loopChoiceCandidates.Clear();
        _entryReplay.Clear();
        _pass = "";
        _loopItems = null;
        _loopPassNumber = null;
        _loopItem = null;
        _loopGroupIndex = 0;
    }

    private DivertTarget? Execute(SceneDefinition scene, IReadOnlyList<SceneStep> steps, List<RenderedBlock> blocks,
        List<VisibleChoice> choices, List<(ChoiceStep Step, LoopChoicePass? Pass)> replayChoices, bool refresh,
        out DecisionReason stopReason)
    {
        DivertTarget? target = null;
        stopReason = DecisionReason.EarlierDivert;
        foreach (var step in steps)
        {
            if (target is not null)
            {
                Skip(step, stopReason);
                continue;
            }
            var id = Scoped(step);
            var settled = refresh && _settled.Contains(id);
            if (!refresh && rememberEntry)
            {
                _visits.Add(id);
            }
            switch (step)
            {
                case ProseStep prose:
                    if (settled)
                    {
                        if (_notes.TryGetValue(id, out var savedNotes))
                            blocks.AddRange(savedNotes);
                        blocks.AddRange(_prose[id]);
                        break;
                    }
                    var renderMark = log.Events.Count;
                    var rendered = renderer.Render([prose.Block], TemplateContext(id)).Blocks;
                    AppendSkillCheckNotes(id, renderMark, blocks);
                    if (!refresh && rememberEntry) _prose[id] = rendered;
                    blocks.AddRange(rendered);
                    break;
                case EffectStep effect:
                    if (!refresh)
                    {
                        if (rememberEntry) _entryReplay.Add(new("effect", effect.Effects));
                        var mark = log.Events.Count;
                        target = ApplyBatch(effect.Effects, id);
                        if (rememberEntry) _effectDiverts[id] = target;
                        Observe(DecisionKind.EntryEffect, id, DecisionOutcome.Applied,
                            DecisionReason.Unconditional, null, mark);
                        AppendNotes(id, mark, blocks);
                        if (target is not null)
                            stopReason = DecisionReason.EarlierDivert;
                    }
                    else
                    {
                        RequireSettled(settled);
                        blocks.AddRange(_notes[id]);
                        target = _effectDiverts.GetValueOrDefault(id);
                        if (target is not null)
                            stopReason = DecisionReason.EarlierDivert;
                    }
                    break;
                case ConditionalStep branch:
                    bool applies;
                    if (settled)
                    {
                        applies = _branches[id];
                        if (_notes.TryGetValue(id, out var savedNotes))
                            blocks.AddRange(savedNotes);
                    }
                    else
                    {
                        var branchMark = log.Events.Count;
                        applies = Test(branch.Condition, out var trace);
                        AppendSkillCheckNotes(id, branchMark, blocks);
                        if (!refresh && rememberEntry) _branches[id] = applies;
                        Observe(DecisionKind.Branch, id,
                            applies ? DecisionOutcome.Passed : DecisionOutcome.Failed,
                            applies ? DecisionReason.ConditionTrue : DecisionReason.ConditionFalse, trace, branchMark);
                        foreach (var skipped in applies ? branch.Else : branch.Then)
                            Skip(skipped, DecisionReason.ConditionFalse);
                    }
                    var replayMark = _entryReplay.Count;
                    target = Execute(scene, applies ? branch.Then : branch.Else, blocks, choices, replayChoices,
                        refresh, out stopReason);
                    if (!refresh && rememberEntry && _entryReplay.Count > replayMark)
                    {
                        _entryReplay.Insert(replayMark, new("condition", branch.Condition));
                        _entryReplay.Insert(replayMark + 1, new("branch", applies));
                    }
                    break;
                case LoopStep { Collection: InventoryLoopSource source } loop:
                    IReadOnlyList<ItemReference> snapshot;
                    if (refresh)
                    {
                        if (_loopSnapshots.TryGetValue(id, out var savedSnapshot))
                        {
                            snapshot = savedSnapshot;
                        }
                        else
                        {
                            RequireSettled(settled);
                            throw new InvalidOperationException("The saved loop entry snapshot is missing.");
                        }
                    }
                    else
                    {
                        snapshot = ((IGameStateView)log.State).GetHeldItems(source.Character);
                        if (rememberEntry) _loopSnapshots[id] = snapshot;
                        if (rememberEntry)
                            _entryReplay.Add(new("loop", snapshot.Select(item => item.Encode()).ToArray()));
                    }
                    target = ExecuteLoopPasses(scene, loop, snapshot.Count, snapshot, blocks, choices,
                        replayChoices, refresh, out stopReason);
                    break;
                case LoopStep { Collection: CountLoopSource source } loop:
                    int passCount;
                    if (refresh)
                    {
                        if (_loopCounts.TryGetValue(id, out var savedCount))
                        {
                            passCount = savedCount;
                        }
                        else
                        {
                            RequireSettled(settled);
                            throw new InvalidOperationException("The saved counted-loop entry is missing.");
                        }
                    }
                    else
                    {
                        var mark = log.Events.Count;
                        var value = RuleObservation.Evaluate(source.Count, Context, observer is not null, out var trace);
                        if (value.Type != ExprType.Number)
                            throw new InvalidOperationException("A counted-loop expression must evaluate to a number.");

                        if (observer is not null && trace is not null &&
                            RuleObservation.ContainsExecutedDivisionByZero(trace))
                        {
                            observer(new(DecisionKind.RenderedExpression, id, log.State.CurrentScene,
                                DecisionOutcome.Evaluated, DecisionReason.DivisionByZero,
                                trace, mark, log.Events.Count));
                        }

                        var count = value.ExactNumber;
                        if (count.Denominator != BigInteger.One)
                        {
                            passCount = 0;
                            observer?.Invoke(new(DecisionKind.Loop, id, log.State.CurrentScene,
                                DecisionOutcome.NotEvaluated, DecisionReason.InvalidLoopCount,
                                trace, mark, log.Events.Count));
                        }
                        else if (count > ExactNumber.FromInteger(CountLoopSource.MaxPasses))
                        {
                            passCount = CountLoopSource.MaxPasses;
                            observer?.Invoke(new(DecisionKind.Loop, id, log.State.CurrentScene,
                                DecisionOutcome.Evaluated, DecisionReason.LoopPassLimit,
                                trace, mark, log.Events.Count, Limit: passCount));
                        }
                        else
                        {
                            passCount = count <= ExactNumber.Zero ? 0 : count.ToInt32RoundedAwayFromZero();
                        }

                        if (rememberEntry)
                        {
                            _loopCounts[id] = passCount;
                            _entryReplay.Add(new("count-loop", passCount));
                        }
                    }
                    target = ExecuteLoopPasses(scene, loop, passCount, null, blocks, choices,
                        replayChoices, refresh, out stopReason);
                    break;
                case ChoiceStep choice:
                    var pass = CreateLoopChoicePass(choice);
                    replayChoices.Add((choice, pass));
                    var candidate = CreateCandidate(scene, choice, id, pass);
                    var choiceMark = log.Events.Count;
                    if (refresh && _notes.TryGetValue(id, out var priorNotes))
                        blocks.AddRange(priorNotes);
                    var offered = ChoiceAvailability.Evaluate(candidate,
                        Context, observer is not null, out var requirement);
                    AppendSkillCheckNotes(id, choiceMark, blocks);
                    DecisionOutcome choiceOutcome;
                    if (offered is not null)
                    {
                        choiceOutcome = DecisionOutcome.Offered;
                    }
                    else
                    {
                        choiceOutcome = DecisionOutcome.Excluded;
                    }

                    DecisionReason choiceReason;
                    if (choice.Choice.Requires is null)
                    {
                        choiceReason = DecisionReason.Unconditional;
                    }
                    else if (offered?.IsAvailable == true)
                    {
                        choiceReason = DecisionReason.ConditionTrue;
                    }
                    else
                    {
                        choiceReason = DecisionReason.ConditionFalse;
                    }

                    Observe(DecisionKind.Choice, pass?.Key ?? id,
                        choiceOutcome, choiceReason, requirement, choiceMark);
                    if (offered is not null)
                    {
                        choices.Add(offered);
                    }
                    break;
                case DivertStep divert:
                    if (!refresh && rememberEntry) _entryReplay.Add(new("divert", divert.Target));
                    Observe(DecisionKind.Divert, id, DecisionOutcome.Selected,
                        DecisionReason.Unconditional, null, log.Events.Count);
                    target = divert.Target;
                    stopReason = DecisionReason.EarlierDivert;
                    break;
                case CheckStep check:
                    if (!refresh)
                    {
                        if (rememberEntry) _entryReplay.Add(new("check", check.Check));
                        var mark = log.Events.Count;
                        var result = ResolveCheck(check.Check, id);
                        target = result.Target;
                        if (rememberEntry) _checks[id] = result;
                        AppendNotes(id, mark, blocks);
                        stopReason = result.TriggerDiverted
                            ? DecisionReason.EarlierDivert
                            : DecisionReason.EntryCheck;
                    }
                    else
                    {
                        RequireSettled(settled);
                        var result = _checks[id];
                        target = result.Target;
                        blocks.AddRange(_notes[id]);
                        stopReason = result.TriggerDiverted
                            ? DecisionReason.EarlierDivert
                            : DecisionReason.EntryCheck;
                    }
                    break;
                default:
                    throw new NotSupportedException($"Unknown scene step '{step.GetType().Name}'.");
            }
        }
        return target;
    }

    public DivertTarget? ApplyBatch(IReadOnlyList<Effect> effects, string subject)
    {
        var mark = log.Events.Count;
        List<ExpressionTrace>? divisionsByZero = null;
        Action<ExpressionTrace>? observeExpression = null;
        if (observer is not null)
        {
            var capturedTraces = new List<ExpressionTrace>();
            divisionsByZero = capturedTraces;
            observeExpression = trace =>
            {
                if (RuleObservation.ContainsExecutedDivisionByZero(trace))
                    capturedTraces.Add(trace);
            };
        }

        EffectExecutor.ExecuteAll(effects, log, renderer.Predicates, ExpressionCheckResolver, observeExpression,
            loopItems: _loopItems, loopPassNumber: _loopPassNumber);
        if (observer is { } observe && divisionsByZero is { } observedTraces)
        {
            foreach (var trace in observedTraces)
            {
                observe(new(DecisionKind.EffectExpression, subject, log.State.CurrentScene,
                    DecisionOutcome.Evaluated, DecisionReason.DivisionByZero,
                    trace, mark, log.Events.Count));
            }
        }

        return afterBatch();
    }

    public CheckExecution ResolveCheck(CheckBranch check, string stepId)
    {
        var result = SkillCheckResolver.Resolve(check.Check, check.Identity, log, story.Randomness, story.Predicates,
            observer is null ? null : decision => observer(decision with { Subject = stepId }),
            _pass.Length == 0 ? null : _pass, _loopItems, _loopPassNumber);
        var success = result.Success
            ?? throw new InvalidOperationException("A check with no difficulty cannot select a success or failure outcome.");
        var outcome = success ? check.Success : check.Failure;
        var mark = log.Events.Count;
        var triggerDivert = ApplyBatch(outcome.Effects, stepId);
        Observe(DecisionKind.CheckOutcome, stepId, DecisionOutcome.Applied,
            success ? DecisionReason.CheckSucceeded : DecisionReason.CheckFailed, null, mark);
        return new CheckExecution(triggerDivert ?? outcome.Divert, triggerDivert is not null);
    }

    public ChoiceView View(ChoiceStep step) => View(step, pass: null);

    public ChoiceView View(ChoiceStep step, LoopChoicePass? pass)
    {
        if (pass is null)
        {
            return ChoiceAvailability.CreateView(step.Choice.Key, LabelSource(step, Scoped(step)),
                _replayIdentities.For(step.Choice));
        }

        return WithLoopChoicePass(pass, () => ChoiceAvailability.CreateView(pass.Key,
            LabelSource(step, Scoped(step)), pass.ReplayIdentity));
    }

    internal T WithLoopChoicePass<T>(LoopChoicePass? pass, Func<T> action)
    {
        if (pass is null)
        {
            return action();
        }

        var previousPass = _pass;
        var previousItems = _loopItems;
        _pass = pass.Pass;
        _loopItems = pass.LoopItems;
        try
        {
            return action();
        }
        finally
        {
            _pass = previousPass;
            _loopItems = previousItems;
        }
    }

    public IReadOnlyList<RenderedInline> Render(IReadOnlyList<TemplateInline> text) =>
        renderer.RenderInlines(text, Context);

    public IReadOnlyList<RenderedInline> Render(IReadOnlyList<TemplateInline> text, string subject) =>
        renderer.RenderInlines(text, TemplateContext(subject));

    private string Scoped(SceneStep step) => step.Id + _pass;

    private ChoiceCandidate CreateCandidate(SceneDefinition scene, ChoiceStep step, string subject,
        LoopChoicePass? pass)
    {
        if (pass is null)
        {
            if (_choiceCandidates.TryGetValue(step, out var cached))
            {
                return cached;
            }

            var candidate = CreateChoiceCandidate(scene, step, subject, pass);
            _choiceCandidates.Add(step, candidate);
            return candidate;
        }

        if (!_loopChoiceCandidates.TryGetValue(step, out var candidates))
        {
            candidates = new Dictionary<string, ChoiceCandidate>(StringComparer.Ordinal);
            _loopChoiceCandidates.Add(step, candidates);
        }
        if (candidates.TryGetValue(pass.Pass, out var loopCached))
        {
            return loopCached;
        }
        var loopCandidate = CreateChoiceCandidate(scene, step, subject, pass);
        candidates.Add(pass.Pass, loopCandidate);
        return loopCandidate;
    }

    private ChoiceCandidate CreateChoiceCandidate(SceneDefinition scene, ChoiceStep step, string subject,
        LoopChoicePass? pass)
    {
        var label = LabelSource(step, subject);
        var candidate = new ChoiceCandidate(pass?.Key ?? step.Choice.Key, step.Choice.Requires, label,
            observer is null
                ? ChoiceAvailability.ShownLabelSource(step.Choice.Shown, label, Render)
                : ChoiceAvailability.ShownLabelSource(step.Choice.Shown, label, Render, subject),
            notes => makeChoice(scene, step, pass, notes),
            pass?.ReplayIdentity ?? _replayIdentities.For(step.Choice),
            new ChoiceStepExecution(scene, step, pass));
        return candidate;
    }

    private LoopChoicePass? CreateLoopChoicePass(ChoiceStep step)
    {
        if (_loopItem is not { } item)
        {
            return null;
        }

        var key = LoopChoiceKey.For(step.Choice.Key, item.Item.Value, _loopGroupIndex);
        var replayIdentity = ChoiceReplayIdentity.ForLoopPass(_replayIdentities.For(step.Choice), item);
        var loopItems = _loopItems?.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)
            ?? new Dictionary<string, string>(StringComparer.Ordinal);
        return new LoopChoicePass(_pass, loopItems, key, replayIdentity);
    }

    private Func<IReadOnlyList<RenderedInline>> LabelSource(ChoiceStep step, string subject) =>
        observer is null
            ? LabelSource(step.Choice)
            : LabelSource(step.Choice, subject);

    private Func<IReadOnlyList<RenderedInline>> LabelSource(ChoiceDefinition choice)
    {
        if (choice.Label is { } label)
        {
            return () => renderer.RenderInlines(label, Context);
        }

        if (choice.Check is null && choice.Divert?.Scene is { } target &&
            story.GetScene(target).ChoiceLabel is { } choiceLabel)
        {
            return () => renderer.RenderInlines(choiceLabel, Context);
        }

        return static () => ChoiceView.ContinueLabel;
    }

    private Func<IReadOnlyList<RenderedInline>> LabelSource(ChoiceDefinition choice, string subject)
    {
        if (choice.Label is { } label)
        {
            return () => renderer.RenderInlines(label, TemplateContext(subject));
        }

        if (choice.Check is null && choice.Divert?.Scene is { } target &&
            story.GetScene(target).ChoiceLabel is { } choiceLabel)
        {
            return () => renderer.RenderInlines(choiceLabel, TemplateContext(subject));
        }

        return static () => ChoiceView.ContinueLabel;
    }

    private static void RequireSettled(bool settled)
    {
        if (!settled)
        {
            throw new InvalidOperationException("This edit reaches an effect or check that did not run in this passage. Start a fresh scene with prerequisite overrides instead.");
        }
    }

    private bool Test(Expr? expression, out ExpressionTrace? trace) =>
        RuleObservation.Test(expression, Context, observer is not null, out trace);

    private DivertTarget? ExecuteLoopPasses(SceneDefinition scene, LoopStep loop, int passCount,
        IReadOnlyList<ItemReference>? snapshot, List<RenderedBlock> blocks, List<VisibleChoice> choices,
        List<(ChoiceStep Step, LoopChoicePass? Pass)> replayChoices, bool refresh, out DecisionReason stopReason)
    {
        DivertTarget? target = null;
        stopReason = DecisionReason.EarlierDivert;
        var groupIndices = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var pass = 0; pass < passCount; pass++)
        {
            var previousPass = _pass;
            var previousItems = _loopItems;
            var previousNumber = _loopPassNumber;
            var previousItem = _loopItem;
            var previousGroupIndex = _loopGroupIndex;
            _pass = previousPass + "[" + pass.ToString(CultureInfo.InvariantCulture) + "]";
            try
            {
                if (snapshot is not null)
                {
                    _loopItem = snapshot[pass];
                    _loopGroupIndex = groupIndices.GetValueOrDefault(_loopItem.Item.Value);
                    groupIndices[_loopItem.Item.Value] = _loopGroupIndex + 1;
                    _loopItems = LoopItemBindings.ForPass(previousItems, loop.Name, snapshot[pass]);
                }
                else
                {
                    if (loop.Name is not null)
                        _loopPassNumber = pass + 1;
                    _loopItem = null;
                    _loopGroupIndex = 0;
                }
                target = Execute(scene, loop.Body, blocks, choices, replayChoices, refresh, out stopReason);
            }
            finally
            {
                _pass = previousPass;
                _loopItems = previousItems;
                _loopPassNumber = previousNumber;
                _loopItem = previousItem;
                _loopGroupIndex = previousGroupIndex;
            }
            if (target is not null)
                break;
        }
        return target;
    }

    private EvaluationContext TemplateContext(string subject)
    {
        var context = Context;
        if (observer is null)
            return context;

        return context with
        {
            Trace = trace =>
            {
                if (RuleObservation.ContainsExecutedDivisionByZero(trace))
                {
                    observer(new(DecisionKind.RenderedExpression, subject, log.State.CurrentScene,
                        DecisionOutcome.Evaluated, DecisionReason.DivisionByZero,
                        trace, log.Events.Count, log.Events.Count));
                }
            },
        };
    }

    internal Value ResolveExpressionCheck(SkillCheckExpr expression)
    {
        var check = new SkillCheck(expression.Actor, expression.Skill, expression.Difficulty, expression.IsHidden);
        var result = SkillCheckResolver.Resolve(check, expression.Identity, log, story.Randomness, story.Predicates,
            observer, _pass.Length == 0 ? null : _pass, _loopItems, _loopPassNumber);
        return expression.Type == ExprType.Number
            ? Value.Of(result.Total)
            : Value.Of(result.Success
                ?? throw new InvalidOperationException("A check with a difficulty must produce a success result."));
    }

    private void AppendSkillCheckNotes(string stepId, int mark, List<RenderedBlock> blocks)
    {
        for (var index = mark; index < log.Events.Count; index++)
        {
            if (log.Events[index] is SkillCheckResolved)
            {
                AppendNotes(stepId, mark, blocks);
                return;
            }
        }
    }

    private void Observe(DecisionKind kind, string subject, DecisionOutcome outcome, DecisionReason reason,
        ExpressionTrace? expression, int mark) =>
        observer?.Invoke(new(kind, subject, log.State.CurrentScene, outcome, reason, expression, mark, log.Events.Count));

    private void Skip(SceneStep step, DecisionReason reason)
    {
        if (observer is null) return;
        var id = Scoped(step);
        var kind = step switch
        {
            EffectStep => DecisionKind.EntryEffect,
            ConditionalStep => DecisionKind.Branch,
            ChoiceStep => DecisionKind.Choice,
            DivertStep => DecisionKind.Divert,
            CheckStep => DecisionKind.Check,
            ProseStep or LoopStep => (DecisionKind?)null,
            _ => throw new NotSupportedException($"Unknown scene step '{step.GetType().Name}'."),
        };
        var condition = step switch
        {
            ConditionalStep branch => branch.Condition,
            ChoiceStep choice => choice.Choice.Requires,
            _ => null,
        };
        if (kind is { } value)
            Observe(value, id, DecisionOutcome.NotEvaluated, reason,
                condition is null ? null : ExpressionTrace.NotEvaluated(condition), log.Events.Count);
        if (step is ConditionalStep nested)
            foreach (var child in nested.Then.Concat(nested.Else)) Skip(child, reason);
        else if (step is LoopStep loop)
            foreach (var child in loop.Body) Skip(child, reason);
    }

    private void AppendNotes(string stepId, int mark, List<RenderedBlock> blocks)
    {
        var notes = _notesSince(mark).ToArray();
        if (rememberEntry) _notes[stepId] = notes;
        blocks.AddRange(notes);
    }
}
