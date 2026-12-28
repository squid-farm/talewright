using Talewright.Core.Events;
using Talewright.Core.Identity;
using Talewright.Core.Randomness;
using Talewright.Core.State;
using Talewright.Core.World;
using Talewright.Rules.Checks;
using Talewright.Rules.Diagnostics;
using Talewright.Rules.Effects;
using Talewright.Rules.Expressions;
using Talewright.Rules.Storylets;
using Talewright.Rules.Triggers;
using Talewright.Rulesets.Generic;

namespace Talewright.Rules.Tests;

public class RulesTests
{
    private static readonly FactionId Guild = new("guild");
    private static readonly ItemId Rope = new("rope");
    private static readonly StatId Athletics = new("athletics");

    private static EventLog NewLog(ulong seed = 7, IReadOnlyDictionary<VarId, string>? textVariables = null) => new(
        new WorldDefinition(
            GenericRuleset.Create(),
            [new CharacterDefinition(EntityId.Player, "Mara", "Burns", Pronouns.She,
                new Dictionary<StatId, int> { [GenericRuleset.Strength] = 14, [Athletics] = 2 },
                new Dictionary<ItemId, int> { [Rope] = 1 })],
            [new ItemDefinition(Rope, "coil of rope", new Dictionary<StatId, int>())],
            [new FactionDefinition(Guild, "Explorers' Guild", 0)],
            [new FlagId("door-open")],
            new Dictionary<VarId, int>(),
            textVariables),
        seed);

    private static Value Eval(Expr expr, EventLog log) => ExpressionEvaluator.Evaluate(expr, EvaluationContext.For(log.State));

    [Fact]
    public void Evaluates_references_arithmetic_and_logic()
    {
        var log = NewLog();
        var expr = new BinaryExpr(BinaryOp.And,
            new BinaryExpr(BinaryOp.GreaterOrEqual,
                new BinaryExpr(BinaryOp.Add, new StatRef(EntityId.Player, GenericRuleset.Strength), new NumberLiteral(1)),
                new NumberLiteral(15)),
            new HasItem(EntityId.Player, Rope));

        Assert.True(Eval(expr, log).Bool);
        Assert.Equal("her", Eval(new PronounRef(EntityId.Player, PronounForm.Possessive), log).Text);
        Assert.Equal("Mara Burns", Eval(new NameRef(EntityId.Player, NamePart.Full), log).Text);
    }

    [Fact]
    public void Evaluates_long_left_deep_expressions_without_recursion()
    {
        Expr expression = new NumberLiteral(0);
        for (var index = 0; index < 20_000; index++)
            expression = new BinaryExpr(BinaryOp.Add, expression, new NumberLiteral(1));

        Assert.Equal(20_000, Eval(expression, NewLog()).Number);
    }

    [Fact]
    public void Traces_deep_short_circuited_expressions_without_recursion()
    {
        Expr skipped = new BoolLiteral(true);
        for (var index = 0; index < 10_000; index++)
            skipped = new BinaryExpr(BinaryOp.Or, new BoolLiteral(false), skipped);
        var expression = new BinaryExpr(BinaryOp.And, new BoolLiteral(false), skipped);
        ExpressionTrace? trace = null;
        var context = EvaluationContext.For(NewLog().State) with { Trace = result => trace = result };

        Assert.False(ExpressionEvaluator.IsTrue(expression, context));

        var skippedTrace = Assert.Single(Assert.IsType<ExpressionTrace>(trace).Children.Skip(1));
        var pending = new Stack<ExpressionTrace>();
        pending.Push(skippedTrace);
        var count = 0;
        while (pending.TryPop(out var current))
        {
            Assert.Null(current.Result);
            count++;
            foreach (var child in current.Children)
                pending.Push(child);
        }
        Assert.Equal(20_001, count);
    }

    [Fact]
    public void Traces_a_standalone_literal()
    {
        ExpressionTrace? trace = null;
        var context = EvaluationContext.For(NewLog().State) with { Trace = result => trace = result };

        Assert.True(ExpressionEvaluator.IsTrue(new BoolLiteral(true), context));

        Assert.Equal(Value.Of(true), Assert.IsType<ExpressionTrace>(trace).Result);
    }

    [Fact]
    public void Traces_runtime_item_operands_as_children_of_item_references()
    {
        var selectedItem = new VarId("selected-item");
        var log = NewLog(textVariables: new Dictionary<VarId, string> { [selectedItem] = Rope.Value });
        var expressions = new Expr[]
        {
            new ItemNameRef(new TextVarRef(selectedItem)),
            new HasItem(EntityId.Player, new TextVarRef(selectedItem)),
            new InventoryCountRef(EntityId.Player, new TextVarRef(selectedItem)),
        };
        var context = EvaluationContext.For(log.State);

        foreach (var expression in expressions)
        {
            var result = RuleObservation.Evaluate(expression, context, capture: true, out var trace);
            var root = Assert.IsType<ExpressionTrace>(trace);

            Assert.Equal(result, root.Result);
            var operand = Assert.Single(root.Children);
            Assert.Equal(new TextVarRef(selectedItem), operand.Expression);
            Assert.Equal(Value.Of(Rope.Value), operand.Result);
        }
    }

    [Fact]
    public void Quantity_check_evaluates_and_traces_both_the_amount_and_item_operand()
    {
        var selectedItem = new VarId("selected-item");
        var log = NewLog(textVariables: new Dictionary<VarId, string> { [selectedItem] = Rope.Value });
        var amount = new BinaryExpr(BinaryOp.Subtract, new NumberLiteral(3), new NumberLiteral(2));
        var expression = new HasItem(EntityId.Player, new TextVarRef(selectedItem), amount);
        ExpressionTrace? trace = null;
        var context = EvaluationContext.For(log.State) with { Trace = result => trace = result };

        Assert.True(ExpressionEvaluator.IsTrue(expression, context));
        Assert.Equal([amount, new TextVarRef(selectedItem)],
            Assert.IsType<ExpressionTrace>(trace).Children.Select(child => child.Expression));
        Assert.False(Eval(new HasItem(EntityId.Player, Rope, new NumberLiteral(2)), log).Bool);
        Assert.True(Eval(new HasItem(EntityId.Player, Rope, new NumberLiteral(0)), log).Bool);
        Assert.Throws<ArgumentException>(() => new HasItem(EntityId.Player, Rope, new BoolLiteral(true)));

        var skipped = ExpressionTrace.NotEvaluated(expression);
        Assert.Equal(amount, Assert.Single(skipped.Children).Expression);
    }

    [Fact]
    public void Tier_comparisons_use_tier_order()
    {
        var log = NewLog();
        var friendly = log.State.Ruleset.FindTier("friendly")!;
        var atLeastFriendly = new BinaryExpr(BinaryOp.GreaterOrEqual, new StandingTierRef(Guild), new TierLiteral(friendly));

        Assert.False(Eval(atLeastFriendly, log).Bool);
        EffectExecutor.Execute(new ChangeStanding(Guild, AssignOp.Add, new NumberLiteral(60)), log, NamedPredicateRegistry.Empty);
        Assert.True(Eval(atLeastFriendly, log).Bool);
        Assert.Equal("Allied", Eval(new StandingTierRef(Guild), log).ToString());
    }

    [Theory]
    [InlineData(BinaryOp.Add, int.MaxValue, 1, int.MaxValue)]
    [InlineData(BinaryOp.Add, int.MinValue, -1, int.MinValue)]
    [InlineData(BinaryOp.Subtract, int.MinValue, 1, int.MinValue)]
    [InlineData(BinaryOp.Subtract, int.MaxValue, -1, int.MaxValue)]
    [InlineData(BinaryOp.Multiply, int.MaxValue, int.MaxValue, int.MaxValue)]
    [InlineData(BinaryOp.Multiply, int.MinValue, int.MaxValue, int.MinValue)]
    [InlineData(BinaryOp.Multiply, int.MinValue, -1, int.MaxValue)]
    [InlineData(BinaryOp.Divide, int.MinValue, -1, int.MaxValue)]
    [InlineData(BinaryOp.Divide, 12, 0, 0)]
    [InlineData(BinaryOp.Divide, -5, 2, -3)]
    [InlineData(BinaryOp.Add, 12, 3, 15)]
    [InlineData(BinaryOp.Subtract, 12, 3, 9)]
    [InlineData(BinaryOp.Multiply, -12, 3, -36)]
    [InlineData(BinaryOp.Divide, -12, 3, -4)]
    public void Integer_projection_rounds_and_saturates_arithmetic_results(BinaryOp op, int left, int right, int expected)
    {
        Assert.Equal(expected, Eval(new BinaryExpr(op, new NumberLiteral(left), new NumberLiteral(right)), NewLog()).Number);
    }

    [Fact]
    public void Arithmetic_preserves_intermediate_values_beyond_int32()
    {
        var expression = new BinaryExpr(
            BinaryOp.Subtract,
            new BinaryExpr(BinaryOp.Add,
                new NumberLiteral(int.MaxValue),
                new NumberLiteral(1)),
            new NumberLiteral(1));

        Assert.Equal(int.MaxValue, Eval(expression, NewLog()).Number);
    }

    [Theory]
    [InlineData(int.MinValue, int.MaxValue)]
    [InlineData(int.MaxValue, -int.MaxValue)]
    [InlineData(7, -7)]
    public void Negation_saturates(int value, int expected)
    {
        Assert.Equal(expected, Eval(new UnaryExpr(UnaryOp.Negate, new NumberLiteral(value)), NewLog()).Number);
    }

    [Theory]
    [InlineData(AssignOp.Add, int.MaxValue, int.MaxValue)]
    [InlineData(AssignOp.Subtract, int.MinValue, int.MaxValue)]
    [InlineData(AssignOp.Add, int.MinValue, int.MinValue)]
    [InlineData(AssignOp.Subtract, int.MaxValue, int.MinValue)]
    public void Variable_and_standing_effects_saturate(AssignOp op, int amount, int expected)
    {
        var log = NewLog();
        var variable = new VarId("counter");
        var initial = expected > 0 ? 10 : -10;
        EffectExecutor.ExecuteAll(
        [
            new ChangeVariable(variable, AssignOp.Set, new NumberLiteral(initial)),
            new ChangeStanding(Guild, AssignOp.Set, new NumberLiteral(initial)),
            new ChangeVariable(variable, op, new NumberLiteral(amount)),
            new ChangeStanding(Guild, op, new NumberLiteral(amount)),
        ], log, NamedPredicateRegistry.Empty);

        Assert.Equal(expected, log.State.GetVariable(variable));
        Assert.Equal(expected, log.State.GetStanding(Guild));
    }

    [Fact]
    public void Stat_effects_saturate_before_applying_ruleset_bounds()
    {
        var log = NewLog();
        EffectExecutor.Execute(new ChangeStat(EntityId.Player, GenericRuleset.Strength, AssignOp.Add,
            new NumberLiteral(int.MaxValue)), log, NamedPredicateRegistry.Empty);

        Assert.Equal(log.State.Ruleset.StatsById[GenericRuleset.Strength].Max,
            log.State.GetBaseStat(EntityId.Player, GenericRuleset.Strength));

        EffectExecutor.Execute(new ChangeStat(EntityId.Player, GenericRuleset.Strength, AssignOp.Subtract,
            new NumberLiteral(int.MaxValue)), log, NamedPredicateRegistry.Empty);

        Assert.Equal(log.State.Ruleset.StatsById[GenericRuleset.Strength].Min,
            log.State.GetBaseStat(EntityId.Player, GenericRuleset.Strength));
    }

    [Fact]
    public void Named_predicates_call_registered_csharp()
    {
        var log = NewLog();
        var registry = new NamedPredicateRegistry().Register("IsStrong", s => s.GetStat(EntityId.Player, GenericRuleset.Strength) > 12);

        Assert.True(ExpressionEvaluator.IsTrue(new NamedPredicate("IsStrong"), new EvaluationContext(log.State, registry)));
    }

    [Fact]
    public void Effects_run_sequentially_and_emit_events()
    {
        var log = NewLog();

        EffectExecutor.ExecuteAll(
        [
            new ChangeStat(EntityId.Player, GenericRuleset.HitPoints, AssignOp.Subtract, new NumberLiteral(3)),
            new ChangeStat(EntityId.Player, GenericRuleset.HitPoints, AssignOp.Subtract, new NumberLiteral(3)),
            new TakeItem(EntityId.Player, Rope, new NumberLiteral(1)),
            new SetFlag(new FlagId("door-open"), true),
        ], log, NamedPredicateRegistry.Empty);

        Assert.Equal(4, log.State.GetStat(EntityId.Player, GenericRuleset.HitPoints));
        Assert.False(log.State.GetItemCount(EntityId.Player, Rope) > 0);
        Assert.True(log.State.GetFlag(new FlagId("door-open")));
        Assert.Equal(4, log.Events.Count);
    }

    [Fact]
    public void Runtime_item_operands_resolve_for_item_references_and_effects()
    {
        var log = NewLog();

        Assert.Equal("coil of rope", Eval(new ItemNameRef(new TextLiteral("rope")), log).Text);
        Assert.True(Eval(new HasItem(EntityId.Player, new TextLiteral("rope")), log).Bool);
        Assert.Equal(1, Eval(new InventoryCountRef(EntityId.Player, new TextLiteral("rope")), log).Number);

        EffectExecutor.Execute(
            new GiveItem(EntityId.Player, new TextLiteral("rope"), new NumberLiteral(2)),
            log,
            NamedPredicateRegistry.Empty);
        Assert.Equal(3, log.State.GetItemCount(EntityId.Player, Rope));

        EffectExecutor.Execute(
            new TakeItem(EntityId.Player, new TextLiteral("rope"), new NumberLiteral(2)),
            log,
            NamedPredicateRegistry.Empty);
        Assert.Equal(1, log.State.GetItemCount(EntityId.Player, Rope));
    }

    [Fact]
    public void Runtime_item_operands_that_resolve_to_nothing_are_treated_as_nothing()
    {
        var log = NewLog();
        var missing = new TextLiteral("missing");

        Assert.Equal(string.Empty, Eval(new ItemNameRef(missing), log).Text);
        Assert.False(Eval(new HasItem(EntityId.Player, missing), log).Bool);
        Assert.Equal(0, Eval(new InventoryCountRef(EntityId.Player, missing), log).Number);

        var eventCount = log.Events.Count;
        EffectExecutor.Execute(new GiveItem(EntityId.Player, missing, new NumberLiteral(2)),
            log, NamedPredicateRegistry.Empty);
        EffectExecutor.Execute(new TakeItem(EntityId.Player, missing, new NumberLiteral(2)),
            log, NamedPredicateRegistry.Empty);

        Assert.Equal(eventCount, log.Events.Count);
        Assert.Equal(1, log.State.GetItemCount(EntityId.Player, Rope));
    }

    [Fact]
    public void Runtime_item_operands_reject_non_text_expressions()
    {
        var invalidItem = new NumberLiteral(1);

        Assert.Throws<ArgumentException>(() => new ItemNameRef(invalidItem));
        Assert.Throws<ArgumentException>(() => new HasItem(EntityId.Player, invalidItem));
        Assert.Throws<ArgumentException>(() => new InventoryCountRef(EntityId.Player, invalidItem));
        Assert.Throws<ArgumentException>(() => new GiveItem(EntityId.Player, invalidItem, new NumberLiteral(1)));
        Assert.Throws<ArgumentException>(() => new TakeItem(EntityId.Player, invalidItem, new NumberLiteral(1)));
    }

    private sealed record TestStorylet(string Name, Expr? Requires, int Priority = 0, bool Once = false) : IStorylet
    {
        public SceneId Id => new(Name);
        public IReadOnlySet<string> Tags { get; } = new HashSet<string> { "hub" };
    }

    [Fact]
    public void Storylets_are_filtered_by_requirements_once_and_sorted_by_priority()
    {
        var log = NewLog();
        TestStorylet[] storylets =
        [
            new("low", null),
            new("high", null, Priority: 5),
            new("blocked", new BoolLiteral(false)),
            new("one-shot", null, Once: true),
        ];
        log.Append(new SceneEntered(new SceneId("one-shot")));

        var eligible = StoryletSelector.SelectEligible(storylets, new StoryletTags(["hub"]), EvaluationContext.For(log.State));

        Assert.Equal(["high", "low"], eligible.Select(s => s.Name));
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(false, true, false, true)]
    [InlineData(false, false, true, true)]
    [InlineData(false, true, true, true)]
    [InlineData(true, false, false, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, true, true)]
    public void Storylet_tag_queries_match_any_or_all(bool matchAll, bool first, bool second, bool expected)
    {
        var tags = new HashSet<string>();
        if (first) tags.Add("first");
        if (second) tags.Add("second");
        Assert.Equal(expected, new StoryletTags(["first", "second"], matchAll).Matches(tags));
    }

    [Fact]
    public void Triggers_fire_on_rising_edge_and_once_triggers_fire_once()
    {
        var log = NewLog();
        var hurt = new BinaryExpr(BinaryOp.Less, new StatRef(EntityId.Player, GenericRuleset.HitPoints), new NumberLiteral(5));
        var engine = new TriggerEngine(
        [
            new TriggerDefinition("wounded", hurt, [new ChangeVariable(new VarId("wounds"), AssignOp.Add, new NumberLiteral(1))], Once: false),
            new TriggerDefinition("first-blood", hurt, [new SetFlag(new FlagId("bloodied"), true)], Once: true),
        ], NamedPredicateRegistry.Empty, log.State);

        void SetHp(int hp)
        {
            EffectExecutor.Execute(new ChangeStat(EntityId.Player, GenericRuleset.HitPoints, AssignOp.Set, new NumberLiteral(hp)), log, NamedPredicateRegistry.Empty);
            engine.Run(log);
        }

        SetHp(3);
        SetHp(2); // still true: no new edge
        SetHp(9);
        SetHp(1); // new edge

        Assert.Equal(2, log.State.GetVariable(new VarId("wounds")));
        Assert.Single(log.Events.OfType<TriggerFired>(), e => e.TriggerId == "first-blood");
    }

    [Fact]
    public void Triggers_cascade_within_a_single_run()
    {
        var log = NewLog();
        var alarm = new FlagId("alarm");
        var engine = new TriggerEngine(
        [
            new TriggerDefinition("guards-alerted", new FlagRef(alarm), [new ChangeStanding(Guild, AssignOp.Subtract, new NumberLiteral(50))], Once: true),
            new TriggerDefinition("noisy", new BinaryExpr(BinaryOp.Less, new StatRef(EntityId.Player, GenericRuleset.HitPoints), new NumberLiteral(5)), [new SetFlag(alarm, true)], Once: true),
        ], NamedPredicateRegistry.Empty, log.State);
        EffectExecutor.Execute(new ChangeStat(EntityId.Player, GenericRuleset.HitPoints, AssignOp.Set, new NumberLiteral(1)), log, NamedPredicateRegistry.Empty);

        var fired = engine.Run(log);

        Assert.Equal(["noisy", "guards-alerted"], fired);
        Assert.Equal(-50, log.State.GetStanding(Guild));
    }

    [Fact]
    public void Triggers_cascade_through_more_than_eight_passes()
    {
        var (engine, log, flags) = CreateTriggerChain(32);

        var fired = engine.Run(log);

        Assert.Equal(32, fired.Count);
        Assert.True(log.State.GetFlag(flags[^1]));
    }

    [Fact]
    public void Trigger_cascade_throws_when_it_does_not_settle_within_the_limit()
    {
        var (engine, log, _) = CreateTriggerChain(40);

        var error = Assert.Throws<InvalidOperationException>(() => engine.Run(log));

        Assert.Contains($"did not settle after {TriggerEngine.MaxPasses} passes", error.Message);
        Assert.Contains("chain-32", error.Message);
    }

    [Fact]
    public void Skill_checks_roll_seeded_dice_and_record_events()
    {
        var check = new SkillCheck(EntityId.Player, Athletics, new NumberLiteral(14));
        var identity = new SkillCheckIdentity(new("start"), EntityId.Player, Athletics, 0);
        var first = NewLog(seed: 123);
        var second = NewLog(seed: 123);

        var a = SkillCheckResolver.Resolve(check, identity, first, RandomnessMode.ChecksOnly, NamedPredicateRegistry.Empty);
        var b = SkillCheckResolver.Resolve(check, identity, second, RandomnessMode.ChecksOnly, NamedPredicateRegistry.Empty);

        Assert.Equal(a, b);
        Assert.Equal(4, a.Modifier); // +2 STR mod, +2 ranks
        Assert.IsType<DiceRolled>(first.Events[0]);
        Assert.IsType<SkillCheckResolved>(first.Events[1]);
        Assert.Equal(1, first.State.RollCount);
    }

    [Fact]
    public void Repeating_a_check_within_a_visit_reuses_its_recorded_result()
    {
        var check = new SkillCheck(EntityId.Player, Athletics, new NumberLiteral(14));
        var identity = new SkillCheckIdentity(new("start"), EntityId.Player, Athletics, 0);
        var log = NewLog(seed: 123);
        var first = SkillCheckResolver.Resolve(check, identity, log, RandomnessMode.ChecksOnly, NamedPredicateRegistry.Empty);
        var events = log.Events.ToArray();

        var repeated = SkillCheckResolver.Resolve(check, identity, log, RandomnessMode.ChecksOnly, NamedPredicateRegistry.Empty);

        Assert.Equal(first, repeated);
        Assert.Equal(events, log.Events);
        Assert.Equal(1, log.State.RollCount);
    }

    [Fact]
    public void Skill_check_loop_passes_are_cached_independently_and_non_loop_rolls_are_unchanged()
    {
        var check = new SkillCheck(EntityId.Player, Athletics, new NumberLiteral(14));
        var identity = new SkillCheckIdentity(new("start"), EntityId.Player, Athletics, 0);

        var nonLoopLog = NewLog(seed: 123);
        var nonLoopResult = SkillCheckResolver.Resolve(check, identity, nonLoopLog,
            RandomnessMode.ChecksOnly, NamedPredicateRegistry.Empty, loopPass: null);
        Assert.Equal(17, nonLoopResult.Roll);
        Assert.Null(Assert.Single(nonLoopLog.Events.OfType<SkillCheckResolved>()).LoopPass);

        var loopLog = NewLog(seed: 123);
        var firstPass = SkillCheckResolver.Resolve(check, identity, loopLog,
            RandomnessMode.ChecksOnly, NamedPredicateRegistry.Empty, loopPass: "[0]");
        var secondPass = SkillCheckResolver.Resolve(check, identity, loopLog,
            RandomnessMode.ChecksOnly, NamedPredicateRegistry.Empty, loopPass: "[1]");
        var repeatedFirstPass = SkillCheckResolver.Resolve(check, identity, loopLog,
            RandomnessMode.ChecksOnly, NamedPredicateRegistry.Empty, loopPass: "[0]");

        Assert.Equal(3, firstPass.Roll);
        Assert.Equal(16, secondPass.Roll);
        Assert.Equal(firstPass, repeatedFirstPass);
        Assert.Equal(["[0]", "[1]"], loopLog.Events.OfType<SkillCheckResolved>().Select(result => result.LoopPass));
        Assert.Equal(2, loopLog.Events.OfType<DiceRolled>().Count());
    }

    [Fact]
    public void Reentering_a_scene_uses_a_new_check_visit_key()
    {
        var check = new SkillCheck(EntityId.Player, Athletics, new NumberLiteral(14));
        var identity = new SkillCheckIdentity(new("start"), EntityId.Player, Athletics, 0);
        var log = NewLog(seed: 123);
        log.Append(new SceneEntered(new("start")));
        SkillCheckResolver.Resolve(check, identity, log, RandomnessMode.ChecksOnly, NamedPredicateRegistry.Empty);
        log.Append(new SceneEntered(new("start")));

        SkillCheckResolver.Resolve(check, identity, log, RandomnessMode.ChecksOnly, NamedPredicateRegistry.Empty);

        Assert.Equal([1, 2], log.Events.OfType<SkillCheckResolved>().Select(resolved => resolved.Visit));
        Assert.Equal(2, log.Events.OfType<DiceRolled>().Count());
    }

    [Fact]
    public void A_check_evaluated_from_a_hub_uses_the_hub_visit()
    {
        var check = new SkillCheck(EntityId.Player, Athletics, new NumberLiteral(14));
        var identity = new SkillCheckIdentity(new("target"), EntityId.Player, Athletics, 0);
        var log = NewLog(seed: 123);
        log.Append(new SceneEntered(new("hub")));

        SkillCheckResolver.Resolve(check, identity, log, RandomnessMode.ChecksOnly, NamedPredicateRegistry.Empty);

        var resolved = Assert.Single(log.Events.OfType<SkillCheckResolved>());
        Assert.Equal(new SceneId("target"), resolved.Identity.Scene);
        Assert.Equal(new SceneId("hub"), resolved.ExecutionScene);
        Assert.Equal(1, resolved.Visit);
    }

    private (TriggerEngine Engine, EventLog Log, FlagId[] Flags) CreateTriggerChain(int count)
    {
        var log = NewLog();
        var flags = Enumerable.Range(0, count + 1).Select(index => new FlagId($"chain-{index}")).ToArray();
        var triggers = Enumerable.Range(0, count)
            .Reverse()
            .Select(index => new TriggerDefinition(
                $"chain-{index}",
                new FlagRef(flags[index]),
                [new SetFlag(flags[index + 1], true)],
                Once: false))
            .ToArray();
        var engine = new TriggerEngine(triggers, NamedPredicateRegistry.Empty, log.State);
        EffectExecutor.Execute(new SetFlag(flags[0], true), log, NamedPredicateRegistry.Empty);
        return (engine, log, flags);
    }

    [Fact]
    public void Skill_checks_without_randomness_take_ten()
    {
        var log = NewLog();

        var check = new SkillCheck(EntityId.Player, Athletics, new NumberLiteral(14));
        var identity = new SkillCheckIdentity(new("start"), EntityId.Player, Athletics, 0);
        var result = SkillCheckResolver.Resolve(check, identity, log, RandomnessMode.Off, NamedPredicateRegistry.Empty);

        Assert.True(result.Success == true); // 10 + 4
        Assert.Empty(log.Events.OfType<DiceRolled>());
    }
}
