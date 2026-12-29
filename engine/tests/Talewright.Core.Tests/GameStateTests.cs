using Talewright.Core.Events;
using Talewright.Core.Identity;
using Talewright.Core.Randomness;
using Talewright.Core.Rulesets;
using Talewright.Core.State;
using Talewright.Core.World;
using Talewright.Rulesets.Generic;

namespace Talewright.Core.Tests;

public class GameStateTests
{
    private static readonly ItemId Rope = new("rope");
    private static readonly ItemId Amulet = new("amulet");
    private static readonly FactionId Guild = new("guild");

    private static WorldDefinition CreateWorld(Ruleset? ruleset = null) => new(
        ruleset ?? GenericRuleset.Create(),
        [new CharacterDefinition(EntityId.Player, "Mara", "Burns", Pronouns.She,
            new Dictionary<StatId, int> { [GenericRuleset.Dexterity] = 14 },
            new Dictionary<ItemId, int> { [Rope] = 1 })],
        [new ItemDefinition(Rope, "rope", new Dictionary<StatId, int>()),
         new ItemDefinition(Amulet, "amulet", new Dictionary<StatId, int> { [GenericRuleset.Wisdom] = 2 })],
        [new FactionDefinition(Guild, "Guild", 0)],
        [],
        new Dictionary<VarId, int>());

    [Fact]
    public void Initial_state_uses_declared_values_and_ruleset_defaults()
    {
        var state = GameState.CreateInitial(CreateWorld(), 1);

        Assert.Equal(14, state.GetStat(EntityId.Player, GenericRuleset.Dexterity));
        Assert.Equal(10, state.GetStat(EntityId.Player, GenericRuleset.Strength));
        Assert.Equal(1, state.GetStat(EntityId.Player, GenericRuleset.Level));
        Assert.Equal(1, state.GetItemCount(EntityId.Player, Rope));
    }

    [Fact]
    public void Stat_changes_are_clamped_to_definition_bounds()
    {
        var log = new EventLog(CreateWorld(), 1);

        log.AppendRange(StateChanges.AdjustStat(log.State, EntityId.Player, GenericRuleset.HitPoints, -50));

        Assert.Equal(0, log.State.GetStat(EntityId.Player, GenericRuleset.HitPoints));
        var e = Assert.IsType<ExactStatChanged>(Assert.Single(log.Events));
        Assert.Equal("10", e.OldValue);
        Assert.Equal("0", e.NewValue);
    }

    [Fact]
    public void Exact_resource_state_and_extension_modifiers_survive_replay()
    {
        var ruleset = GenericRuleset.Create().ToBuilder().AddModifier(new FractionalModifier()).Build();
        var world = new WorldDefinition(ruleset,
            [new CharacterDefinition(EntityId.Player, "Mara", "", Pronouns.She,
                new Dictionary<StatId, int>(), new Dictionary<ItemId, int>())
            {
                ExactStats = new Dictionary<StatId, ExactNumber> { [GenericRuleset.HitPoints] = ExactNumber.Parse("20.5") },
            }],
            [], [], [], new Dictionary<VarId, int>(), talemarkVersion: 2);
        var log = new EventLog(world, 1);
        log.AppendRange(StateChanges.AdjustStat(log.State, EntityId.Player, GenericRuleset.HitPoints,
            ExactNumber.FromFraction(-1, 3)));
        var expected = ExactNumber.Parse("20.5") - ExactNumber.FromFraction(1, 3);
        Assert.Equal(expected, log.State.GetExactBaseStat(EntityId.Player, GenericRuleset.HitPoints));
        Assert.Equal(expected + ExactNumber.FromFraction(1, 4), log.State.GetExactStat(EntityId.Player, GenericRuleset.HitPoints));
        Assert.IsType<ExactStatChanged>(Assert.Single(log.Events));
        var replay = EventLog.Replay(world, 1, log.Events);
        Assert.Equal(expected, replay.State.GetExactBaseStat(EntityId.Player, GenericRuleset.HitPoints));
    }

    private sealed class FractionalModifier : IStatModifier
    {
        public int GetModifier(IGameStateView state, EntityId character, StatId stat) => 0;
        public ExactNumber GetExactModifier(IGameStateView state, EntityId character, StatId stat) =>
            stat == GenericRuleset.HitPoints ? ExactNumber.FromFraction(1, 4) : ExactNumber.Zero;
    }

    [Fact]
    public void Held_items_modify_effective_but_not_base_stats()
    {
        var log = new EventLog(CreateWorld(), 1);

        log.AppendRange(StateChanges.GiveItem(EntityId.Player, Amulet, 1));

        Assert.Equal(12, log.State.GetStat(EntityId.Player, GenericRuleset.Wisdom));
        Assert.Equal(10, log.State.GetBaseStat(EntityId.Player, GenericRuleset.Wisdom));

        log.AppendRange(StateChanges.TakeItem(log.State, EntityId.Player, Amulet, 5));
        Assert.Equal(10, log.State.GetStat(EntityId.Player, GenericRuleset.Wisdom));
        Assert.Equal(1, ((ItemsRemoved)log.Events[^1]).Quantity);
    }

    [Fact]
    public void Referenced_nonfront_group_change_merges_at_front_and_replays()
    {
        var world = CreateGroupedWorld();
        var log = new EventLog(world, 1);
        var sword = new ItemId("sword");
        log.AppendRange(StateChanges.GiveItem(log.State, EntityId.Player, sword, 3));
        var reference = ItemReference.ForGroup(EntityId.Player, sword, log.State.GetItemGroups(EntityId.Player, sword)[0]);
        log.AppendRange(StateChanges.SetItemProperty(log.State, EntityId.Player, sword, "durability",
            new ItemPropertyValue.Number(80)));
        Assert.Empty(StateChanges.SetItemGroupProperty(log.State, reference, "durability", new ItemPropertyValue.Number(100)));
        log.AppendRange(StateChanges.SetItemGroupProperty(log.State, reference, "durability", new ItemPropertyValue.Number(80)));
        Assert.Collection(log.State.GetItemGroups(EntityId.Player, sword),
            group => AssertGroup(group, 2, 80),
            group => AssertGroup(group, 1, 100));
        Assert.Collection(EventLog.Replay(world, 1, log.Events).State.GetItemGroups(EntityId.Player, sword),
            group => AssertGroup(group, 2, 80),
            group => AssertGroup(group, 1, 100));
    }

    [Fact]
    public void Definition_changes_affect_future_grants_but_not_held_groups_and_replay()
    {
        var world = CreateGroupedWorld();
        var log = new EventLog(world, 1);
        var sword = new ItemId("sword");
        var updated = new ItemPropertyValue.Number(80);

        log.AppendRange(StateChanges.GiveItem(log.State, EntityId.Player, sword, 1));
        log.AppendRange(StateChanges.SetItemDefinitionProperty(log.State, sword, "durability", updated));
        Assert.Empty(StateChanges.SetItemDefinitionProperty(log.State, sword, "durability", updated));
        log.AppendRange(StateChanges.GiveItem(log.State, EntityId.Player, sword, 1));

        Assert.Equal(updated, log.State.GetItemDefinitionProperty(sword, "durability"));
        Assert.Collection(log.State.GetItemGroups(EntityId.Player, sword),
            group => AssertGroup(group, 1, 100),
            group => AssertGroup(group, 1, 80));
        var replay = EventLog.Replay(world, 1, log.Events);
        Assert.Equal(updated, replay.State.GetItemDefinitionProperty(sword, "durability"));
        Assert.Collection(replay.State.GetItemGroups(EntityId.Player, sword),
            group => AssertGroup(group, 1, 100),
            group => AssertGroup(group, 1, 80));
        log.AppendRange(StateChanges.TakeItem(log.State, EntityId.Player, sword, 2));
        Assert.Equal(updated, log.State.GetItemProperty(EntityId.Player, sword, "durability"));
    }

    [Fact]
    public void Taking_from_a_divisible_group_uses_the_exact_quantity()
    {
        var log = new EventLog(CreateGroupedWorld(divisible: true), 1);
        var sword = new ItemId("sword");
        var half = ExactNumber.FromFraction(1, 2);
        log.AppendRange(StateChanges.GiveItem(log.State, EntityId.Player, sword, ExactNumber.One));
        var group = Assert.Single(log.State.GetItemGroups(EntityId.Player, sword));
        var reference = ItemReference.ForGroup(EntityId.Player, sword, group);

        log.AppendRange(StateChanges.TakeItemGroup(log.State, EntityId.Player, reference, half));

        var removed = Assert.IsType<ExactItemsRemoved>(log.Events[^1]);
        Assert.Equal("1/2", removed.Quantity);
        Assert.Equal(half, log.State.GetExactItemCount(EntityId.Player, sword));
    }

    [Fact]
    public void Divisible_item_properties_and_names_mutate_the_single_fractional_tally()
    {
        var world = CreateGroupedWorld(divisible: true);
        var log = new EventLog(world, 1);
        var sword = new ItemId("sword");

        log.AppendRange(StateChanges.GiveItem(log.State, EntityId.Player, sword, ExactNumber.FromFraction(3, 2)));
        log.AppendRange(StateChanges.SetItemProperty(log.State, EntityId.Player, sword, "durability",
            new ItemPropertyValue.Number(ExactNumber.FromInteger(80))));
        log.AppendRange(StateChanges.SetItemName(log.State, EntityId.Player, sword, "worn sword"));
        log.AppendRange(StateChanges.GiveItem(log.State, EntityId.Player, sword, ExactNumber.FromFraction(1, 2)));

        var held = Assert.Single(log.State.GetItemGroups(EntityId.Player, sword));
        Assert.Equal(ExactNumber.FromInteger(2), held.Quantity);
        Assert.Equal("worn sword", held.Name);
        Assert.Equal(new ItemPropertyValue.Number(ExactNumber.FromInteger(80)), held.Properties["durability"]);
        var replayed = Assert.Single(EventLog.Replay(world, 1, log.Events).State.GetItemGroups(EntityId.Player, sword));
        Assert.Equal(held.Quantity, replayed.Quantity);
        Assert.Equal(held.Name, replayed.Name);
        Assert.Equal(held.Properties["durability"], replayed.Properties["durability"]);

        log.AppendRange(StateChanges.TakeItem(log.State, EntityId.Player, sword, ExactNumber.FromInteger(2)));
        Assert.Empty(log.State.GetItemGroups(EntityId.Player, sword));
        log.AppendRange(StateChanges.GiveItem(log.State, EntityId.Player, sword, ExactNumber.One));

        var fresh = Assert.Single(log.State.GetItemGroups(EntityId.Player, sword));
        Assert.Equal(ExactNumber.One, fresh.Quantity);
        Assert.Equal("sword", fresh.Name);
        Assert.Equal(new ItemPropertyValue.Number(ExactNumber.FromInteger(100)), fresh.Properties["durability"]);
    }

    [Fact]
    public void Divisible_item_restore_accepts_fractional_tallies_but_rejects_multiple_groups()
    {
        var log = new EventLog(CreateGroupedWorld(divisible: true), 1);
        var sword = new ItemId("sword");
        var durability = ItemPropertySnapshot.From("durability",
            new ItemPropertyValue.Number(ExactNumber.FromInteger(100)));

        log.Append(new ItemGroupsRestored(EntityId.Player, sword, [new("3/2", [durability], "half sword")]));

        Assert.Equal(ExactNumber.FromFraction(3, 2), log.State.GetExactItemCount(EntityId.Player, sword));
        Assert.Throws<InvalidOperationException>(() => log.Append(new ItemGroupsRestored(EntityId.Player, sword,
        [
            new("1", [durability]),
            new("1/2", [durability]),
        ])));
    }

    [Fact]
    public void Non_divisible_item_changes_stay_at_the_front_and_are_removed_first()
    {
        var world = CreateGroupedWorld();
        var log = new EventLog(world, 1);
        var sword = new ItemId("sword");

        log.AppendRange(StateChanges.GiveItem(log.State, EntityId.Player, sword, 3));
        log.AppendRange(StateChanges.SetItemProperty(log.State, EntityId.Player, sword, "durability",
            new ItemPropertyValue.Number(ExactNumber.FromInteger(90))));
        log.AppendRange(StateChanges.SetItemProperty(log.State, EntityId.Player, sword, "durability",
            new ItemPropertyValue.Number(ExactNumber.FromInteger(80))));
        log.AppendRange(StateChanges.GiveItem(log.State, EntityId.Player, sword, 1));

        Assert.Equal(4, log.State.GetItemCount(EntityId.Player, sword));
        Assert.Collection(log.State.GetItemGroups(EntityId.Player, sword),
            group => AssertGroup(group, 1, 80),
            group => AssertGroup(group, 3, 100));
        Assert.Equal(new ItemPropertyValue.Number(ExactNumber.FromInteger(80)),
            log.State.GetItemProperty(EntityId.Player, sword, "durability"));

        log.AppendRange(StateChanges.TakeItem(log.State, EntityId.Player, sword, 1));

        Assert.Equal(3, log.State.GetItemCount(EntityId.Player, sword));
        Assert.Collection(log.State.GetItemGroups(EntityId.Player, sword),
            group => AssertGroup(group, 3, 100));
        var replay = EventLog.Replay(world, 1, log.Events);
        Assert.Collection(replay.State.GetItemGroups(EntityId.Player, sword),
            group => AssertGroup(group, 3, 100));
    }

    [Fact]
    public void Held_name_changes_split_front_copy_and_replay_with_the_group()
    {
        var log = new EventLog(CreateGroupedWorld(), 1);
        var sword = new ItemId("sword");

        log.AppendRange(StateChanges.GiveItem(log.State, EntityId.Player, sword, 3));
        log.AppendRange(StateChanges.SetItemName(log.State, EntityId.Player, sword, "first name"));
        log.AppendRange(StateChanges.SetItemName(log.State, EntityId.Player, sword, "renamed sword"));

        Assert.Collection(log.State.GetItemGroups(EntityId.Player, sword),
            group =>
            {
                Assert.Equal(ExactNumber.One, group.Quantity);
                Assert.Equal("renamed sword", group.Name);
            },
            group =>
            {
                Assert.Equal(ExactNumber.FromInteger(2), group.Quantity);
                Assert.Equal("sword", group.Name);
            });
        Assert.Equal(2, log.Events.OfType<ItemNameChanged>().Count());
        log.AppendRange(StateChanges.TakeItem(log.State, EntityId.Player, sword, 1));
        Assert.Equal("sword", Assert.Single(log.State.GetItemGroups(EntityId.Player, sword)).Name);
        Assert.Equal("sword", Assert.Single(EventLog.Replay(CreateGroupedWorld(), 1, log.Events)
            .State.GetItemGroups(EntityId.Player, sword)).Name);
    }

    [Fact]
    public void New_grants_match_the_declared_name_and_unheld_name_changes_are_no_ops()
    {
        var world = CreateGroupedWorld();
        var log = new EventLog(world, 1);
        var sword = new ItemId("sword");

        log.AppendRange(StateChanges.GiveItem(log.State, EntityId.Player, sword, 2));
        log.AppendRange(StateChanges.SetItemName(log.State, EntityId.Player, sword, "worn sword"));
        log.AppendRange(StateChanges.GiveItem(log.State, EntityId.Player, sword, 1));

        Assert.Collection(log.State.GetItemGroups(EntityId.Player, sword),
            group =>
            {
                Assert.Equal(ExactNumber.One, group.Quantity);
                Assert.Equal("worn sword", group.Name);
            },
            group =>
            {
                Assert.Equal(ExactNumber.FromInteger(2), group.Quantity);
                Assert.Equal("sword", group.Name);
            });

        var unheld = GameState.CreateInitial(world, 1);
        Assert.Empty(StateChanges.SetItemName(unheld, EntityId.Player, sword, "worn sword"));
        Assert.Equal("sword", unheld.GetItemName(EntityId.Player, sword));
    }

    [Fact]
    public void Group_reference_matches_captured_values_and_picks_the_first_matching_group()
    {
        static HeldItemGroup Group(params (string Key, ItemPropertyValue Value)[] properties) =>
            NamedGroup("sword", properties);
        static HeldItemGroup NamedGroup(string name, params (string Key, ItemPropertyValue Value)[] properties) =>
            new(ExactNumber.One, properties.ToDictionary(property => property.Key, property => property.Value), name);

        var reference = ItemReference.ForGroup(EntityId.Player, new ItemId("sword"),
            Group(("sharpness", new ItemPropertyValue.Number(5))));
        HeldItemGroup[] groups =
        [
            Group(("material", new ItemPropertyValue.Text("iron"))),
            Group(("sharpness", new ItemPropertyValue.Text("5"))),
            Group(("sharpness", new ItemPropertyValue.Number(5)), ("material", new ItemPropertyValue.Text("iron"))),
            Group(("sharpness", new ItemPropertyValue.Number(5)), ("material", new ItemPropertyValue.Text("steel"))),
            NamedGroup("worn sword", ("sharpness", new ItemPropertyValue.Number(5)),
                ("material", new ItemPropertyValue.Text("steel"))),
        ];

        Assert.Equal(2, reference.FindGroup(groups));
        Assert.Equal(-1, reference.FindGroup(groups[..2]));
        var propertyFree = ItemReference.ForGroup(EntityId.Player, new ItemId("sword"), Group());
        Assert.Equal(0, propertyFree.FindGroup(groups));
        Assert.Equal(-1, propertyFree.FindGroup([]));
        var namedReference = ItemReference.ForGroup(EntityId.Player, new ItemId("sword"),
            NamedGroup("worn sword", ("sharpness", new ItemPropertyValue.Number(5)),
                ("material", new ItemPropertyValue.Text("steel"))));
        Assert.Equal(4, namedReference.FindGroup(groups));
    }

    [Fact]
    public void Unheld_item_property_reads_the_definition_and_a_change_is_a_no_op()
    {
        var state = GameState.CreateInitial(CreateGroupedWorld(), 1);
        var sword = new ItemId("sword");

        Assert.Equal(new ItemPropertyValue.Number(ExactNumber.FromInteger(100)),
            state.GetItemProperty(EntityId.Player, sword, "durability"));
        Assert.Empty(StateChanges.SetItemProperty(state, EntityId.Player, sword, "durability",
            new ItemPropertyValue.Number(ExactNumber.FromInteger(90))));
    }

    [Fact]
    public void Divisible_items_keep_a_fractional_tally_and_support_property_changes()
    {
        var world = CreateGroupedWorld(divisible: true);
        var log = new EventLog(world, 1);
        var item = new ItemId("sword");

        log.AppendRange(StateChanges.GiveItem(log.State, EntityId.Player, item, ExactNumber.Parse("1/2")));

        Assert.Equal(ExactNumber.Parse("1/2"), log.State.GetExactItemCount(EntityId.Player, item));
        var group = Assert.Single(log.State.GetItemGroups(EntityId.Player, item));
        Assert.Equal(ExactNumber.Parse("1/2"), group.Quantity);
        log.AppendRange(StateChanges.SetItemProperty(log.State, EntityId.Player, item, "durability",
            new ItemPropertyValue.Number(ExactNumber.FromInteger(90))));
        Assert.Equal(new ItemPropertyValue.Number(ExactNumber.FromInteger(90)),
            log.State.GetItemProperty(EntityId.Player, item, "durability"));
    }

    [Fact]
    public void Restored_groups_fill_new_properties_and_merge_in_existing_order()
    {
        var world = CreateGroupedWorld();
        var log = new EventLog(world, 1);
        var sword = new ItemId("sword");
        var declared = ItemPropertySnapshot.From("durability",
            new ItemPropertyValue.Number(ExactNumber.FromInteger(100)));

        log.Append(new ItemGroupsRestored(EntityId.Player, sword,
        [
            new("1", []),
            new("2", [declared]),
        ]));

        Assert.Equal(3, log.State.GetItemCount(EntityId.Player, sword));
        Assert.Collection(log.State.GetItemGroups(EntityId.Player, sword),
            group => AssertGroup(group, 3, 100));
    }

    [Fact]
    public void Granting_a_copy_moves_its_matching_group_to_the_back()
    {
        var log = new EventLog(CreateGroupedWorld(), 1);
        var sword = new ItemId("sword");

        log.Append(new ItemGroupsRestored(EntityId.Player, sword,
        [
            new("1", [ItemPropertySnapshot.From("durability",
                new ItemPropertyValue.Number(ExactNumber.FromInteger(100)))]),
            new("1", [ItemPropertySnapshot.From("durability",
                new ItemPropertyValue.Number(ExactNumber.FromInteger(90)))]),
        ]));
        log.AppendRange(StateChanges.GiveItem(log.State, EntityId.Player, sword, 1));

        Assert.Collection(log.State.GetItemGroups(EntityId.Player, sword),
            group => AssertGroup(group, 1, 90),
            group => AssertGroup(group, 2, 100));
    }

    [Fact]
    public void No_op_changes_emit_no_events()
    {
        var log = new EventLog(CreateWorld(), 1);

        log.AppendRange(StateChanges.SetStanding(log.State, Guild, 0));
        log.AppendRange(StateChanges.TakeItem(log.State, EntityId.Player, Amulet, 1));

        Assert.Empty(log.Events);
    }

    [Fact]
    public void Held_item_modifiers_clamp_without_wrapping()
    {
        var stat = new StatId("overflow");
        var ruleset = GenericRuleset.Create().ToBuilder()
            .AddStat(new StatDefinition(stat, "Overflow", StatCategory.Custom, 0, 20, 0))
            .Build();
        var world = new WorldDefinition(ruleset,
            [new CharacterDefinition(EntityId.Player, "Mara", "", Pronouns.She,
                new Dictionary<StatId, int> { [stat] = 20 },
                new Dictionary<ItemId, int> { [Amulet] = 1 })],
            [new ItemDefinition(Amulet, "amulet", new Dictionary<StatId, int> { [stat] = int.MaxValue })],
            [], [], new Dictionary<VarId, int>());
        var state = GameState.CreateInitial(world, 1);

        Assert.Equal(20, state.GetStat(EntityId.Player, stat));
    }

    [Fact]
    public void Ruleset_modifiers_clamp_without_wrapping()
    {
        var stat = new StatId("overflow");
        var ruleset = GenericRuleset.Create().ToBuilder()
            .AddStat(new StatDefinition(stat, "Overflow", StatCategory.Custom, 0, 20, 0))
            .AddModifier(new IntOverflowModifier(stat))
            .Build();
        var world = new WorldDefinition(ruleset,
            [new CharacterDefinition(EntityId.Player, "Mara", "", Pronouns.She,
                new Dictionary<StatId, int> { [stat] = 20 },
                new Dictionary<ItemId, int>())],
            [], [], [], new Dictionary<VarId, int>());
        var state = GameState.CreateInitial(world, 1);

        Assert.Equal(20, state.GetStat(EntityId.Player, stat));
    }

    private sealed record IntOverflowModifier(StatId Stat) : IStatModifier
    {
        public int GetModifier(IGameStateView state, EntityId character, StatId stat) =>
            stat == Stat ? int.MaxValue : 0;
    }

    private static WorldDefinition CreateGroupedWorld(bool divisible = false) => new(
        GenericRuleset.Create(),
        [new CharacterDefinition(EntityId.Player, "Mara", "", Pronouns.She,
            new Dictionary<StatId, int>(), new Dictionary<ItemId, int>())],
        [new ItemDefinition(new ItemId("sword"), "sword", new Dictionary<StatId, int>(), Divisible: divisible)
        {
            CustomProperties = new Dictionary<string, ItemPropertyValue>(StringComparer.Ordinal)
            {
                ["durability"] = new ItemPropertyValue.Number(ExactNumber.FromInteger(100)),
            },
        }],
        [], [], new Dictionary<VarId, int>(), talemarkVersion: 2);

    private static void AssertGroup(HeldItemGroup group, int quantity, int durability)
    {
        Assert.Equal(ExactNumber.FromInteger(quantity), group.Quantity);
        Assert.Equal(new ItemPropertyValue.Number(ExactNumber.FromInteger(durability)),
            group.Properties["durability"]);
    }

    [Fact]
    public void Replay_reproduces_state_and_truncate_rewinds()
    {
        var world = CreateWorld();
        var log = new EventLog(world, 42);
        log.Append(new SceneEntered(new SceneId("a")));
        log.AppendRange(StateChanges.SetStanding(log.State, Guild, 15));
        log.Append(new DiceRolled(20, 7));
        log.Append(new SceneEntered(new SceneId("b")));

        var replayed = EventLog.Replay(world, 42, log.Events);

        Assert.Equal(new SceneId("b"), replayed.State.CurrentScene);
        Assert.Equal(15, replayed.State.GetStanding(Guild));
        Assert.Equal(1, replayed.State.RollCount);

        log.Truncate(1);
        Assert.Equal(new SceneId("a"), log.State.CurrentScene);
        Assert.Equal(0, log.State.GetStanding(Guild));
        Assert.Equal(0, log.State.VisitCount(new SceneId("b")));
    }

    [Fact]
    public void Current_visit_check_lookup_follows_scene_entry_replay_and_truncate()
    {
        var world = CreateWorld();
        var log = new EventLog(world, 42);
        var scene = new SceneId("a");
        var identity = new SkillCheckIdentity(scene, EntityId.Player, GenericRuleset.Dexterity, 0);
        var firstPass = new SkillCheckResolved(identity.Actor, identity.Skill, identity, scene, 1, null,
            7, 0, 7, null, LoopPass: "[0]");
        var secondPass = firstPass with { Roll = 8, Total = 8, LoopPass = "[1]" };
        log.AppendRange([new SceneEntered(scene), firstPass, secondPass]);
        var firstVisitEnd = log.Events.Count;

        log.Append(new SceneEntered(scene));
        Assert.Null(log.FindSkillCheckInCurrentVisit(identity, "[0]"));
        var nextVisit = firstPass with { Visit = 2, Roll = 11, Total = 11 };
        log.Append(nextVisit);

        var replayed = EventLog.Replay(world, 42, log.Events);
        Assert.Equal(nextVisit, replayed.FindSkillCheckInCurrentVisit(identity, "[0]"));
        Assert.Null(replayed.FindSkillCheckInCurrentVisit(identity, "[1]"));

        log.Truncate(firstVisitEnd);
        Assert.Equal(firstPass, log.FindSkillCheckInCurrentVisit(identity, "[0]"));
        Assert.Equal(secondPass, log.FindSkillCheckInCurrentVisit(identity, "[1]"));
        log.Truncate(0);
        Assert.Null(log.FindSkillCheckInCurrentVisit(identity, "[0]"));
    }

    [Theory]
    [InlineData(0UL, 2UL, 3UL, 0UL)]
    [InlineData(null, 2UL, 3UL, 2UL)]
    [InlineData(null, null, 0UL, 0UL)]
    public void Seed_resolution_prefers_supplied_values_in_order(
        ulong? primary, ulong? secondary, ulong? fallback, ulong expected)
    {
        Assert.Equal(expected, DeterministicDice.ResolveSeed(primary, secondary, fallback));
    }

    [Fact]
    public void Dice_are_deterministic_and_in_range()
    {
        var rolls = Enumerable.Range(0, 2000)
            .Select(i => DeterministicDice.Roll(99, $"random-site:{i}", "scene:start:visit:1", 20))
            .ToArray();

        Assert.Equal(rolls, Enumerable.Range(0, 2000)
            .Select(i => DeterministicDice.Roll(99, $"random-site:{i}", "scene:start:visit:1", 20)));
        Assert.All(rolls, r => Assert.InRange(r, 1, 20));
        Assert.Equal(20, rolls.Distinct().Count());
        Assert.NotEqual(rolls.Take(20), Enumerable.Range(0, 20)
            .Select(i => DeterministicDice.Roll(100, $"random-site:{i}", "scene:start:visit:1", 20)));
    }

    [Fact]
    public void Keyed_dice_vectors_are_stable()
    {
        Assert.Equal(19, DeterministicDice.Roll(42, "cave:player:athletics:0", "scene:cave:visit:1", 20));
        Assert.Equal(6, DeterministicDice.Roll(0xDEADBEEF, "hall:guide:survival:2", "scene:hall:visit:4", 6));
    }

    [Fact]
    public void Other_random_sites_do_not_shift_a_roll()
    {
        var expected = DeterministicDice.Roll(42, "skill-check:cave:player:athletics:0", "scene:cave:visit:1", 20);
        _ = DeterministicDice.Roll(42, "voice-line:3", "scene:cave:visit:1", 20);

        Assert.Equal(expected,
            DeterministicDice.Roll(42, "skill-check:cave:player:athletics:0", "scene:cave:visit:1", 20));
    }
}
