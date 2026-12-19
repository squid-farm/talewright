using Talewright.Core;
using Talewright.Core.Identity;
using Talewright.Core.State;
using Talewright.Core.World;
using Talewright.Rulesets.Generic;

namespace Talewright.Core.Tests;

public sealed class HeldItemOrderTests
{
    private static readonly ItemId Rope = new("rope");
    private static readonly ItemId Apple = new("apple");
    private static readonly ItemId Sword = new("sword");
    private static readonly ItemId Water = new("water");

    [Fact]
    public void Declaration_order_wins_over_grant_and_regrant_order()
    {
        var log = new EventLog(CreateWorld(), 1);
        Give(log, Sword, 1);
        Give(log, Apple, 1);
        Give(log, Rope, 1);

        Assert.Equal(new[] { Rope, Apple, Sword }, Held(log).Select(item => item.Item));
        log.AppendRange(StateChanges.TakeItem(log.State, EntityId.Player, Rope, 1));
        Give(log, Rope, 1);
        Assert.Equal(new[] { Rope, Apple, Sword }, Held(log).Select(item => item.Item));
    }

    [Fact]
    public void Unheld_items_are_skipped()
    {
        var log = new EventLog(CreateWorld(), 1);
        Assert.Empty(Held(log));

        Give(log, Apple, 1);
        Assert.Equal(Apple, Assert.Single(Held(log)).Item);
    }

    [Fact]
    public void Groups_are_adjacent_and_front_to_back_and_fractional_tally_is_single()
    {
        var log = new EventLog(CreateWorld(), 1);
        log.AppendRange(StateChanges.GiveItem(log.State, EntityId.Player, Water, ExactNumber.FromFraction(1, 2)));
        Give(log, Sword, 2);
        Give(log, Rope, 1);
        log.AppendRange(StateChanges.SetItemProperty(log.State, EntityId.Player, Sword, "durability",
            new ItemPropertyValue.Number(80)));

        var groups = log.State.GetItemGroups(EntityId.Player, Sword);
        Assert.Equal(2, groups.Count);
        var held = Held(log);
        Assert.Equal(new[] { Rope, Sword, Sword, Water }, held.Select(item => item.Item));
        Assert.Equal(groups.Select(group => ItemReference.ForGroup(EntityId.Player, Sword, group).Encode()),
            held.Skip(1).Take(2).Select(item => item.Encode()));
        Assert.All(held, item => Assert.True(item.IsGroup));
        Assert.Equal(ExactNumber.FromFraction(1, 2),
            Assert.Single(log.State.GetItemGroups(EntityId.Player, Water)).Quantity);
    }

    private static IReadOnlyList<ItemReference> Held(EventLog log) =>
        ((IGameStateView)log.State).GetHeldItems(EntityId.Player);

    private static void Give(EventLog log, ItemId item, int quantity) =>
        log.AppendRange(StateChanges.GiveItem(log.State, EntityId.Player, item, quantity));

    private static WorldDefinition CreateWorld() => new(
        GenericRuleset.Create(),
        [new CharacterDefinition(EntityId.Player, "Tester", "", Pronouns.She,
            new Dictionary<StatId, int>(), new Dictionary<ItemId, int>())],
        [
            new ItemDefinition(Rope, "rope", new Dictionary<StatId, int>()),
            new ItemDefinition(Apple, "apple", new Dictionary<StatId, int>()),
            new ItemDefinition(Sword, "sword", new Dictionary<StatId, int>())
            {
                CustomProperties = new Dictionary<string, ItemPropertyValue>
                {
                    ["durability"] = new ItemPropertyValue.Number(100),
                },
            },
            new ItemDefinition(Water, "water", new Dictionary<StatId, int>(), Divisible: true),
        ],
        [], [], new Dictionary<VarId, int>());
}
