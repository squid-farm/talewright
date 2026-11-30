using System.Collections.ObjectModel;
using System.Globalization;
using Talewright.Core;
using Talewright.Core.Events;
using Talewright.Core.Identity;
using Talewright.Core.State;
using Talewright.Talemark.Model;

namespace Talewright.Runtime;

public sealed record AuthorStatValue(EntityId Character, StatId Stat, int Value)
{
    public AuthorStatValue(EntityId character, StatId stat, ExactNumber value)
        : this(character, stat, value.ToInt32RoundedAwayFromZero()) => ExactValue = value;

    public ExactNumber? ExactValue { get; init; }
    public ExactNumber Number => ExactValue ?? Value;
}
public sealed record AuthorItemValue(EntityId Character, ItemId Item, int Quantity)
{
    public AuthorItemValue(EntityId character, ItemId item, ExactNumber quantity)
        : this(character, item, quantity.ToInt32RoundedAwayFromZero()) => ExactQuantity = quantity;

    public ExactNumber? ExactQuantity { get; init; }
    public ExactNumber Value => ExactQuantity ?? Quantity;
}
public sealed record AuthorItemGroupsValue(EntityId Character, ItemId Item,
    IReadOnlyList<ItemGroupSnapshot> Groups);
public sealed record AuthorItemDefinitionPropertyValue(ItemId Item, ItemPropertySnapshot Property);

/// <summary>Fresh-world prerequisites, applied before trigger priming and target scene entry.</summary>
public sealed record AuthorSetup
{
    public IReadOnlyDictionary<FlagId, bool> Flags { get; init; } = new Dictionary<FlagId, bool>();
    public IReadOnlyDictionary<VarId, int> Variables { get; init; } = new Dictionary<VarId, int>();
    public IReadOnlyDictionary<VarId, ExactNumber> ExactVariables { get; init; } =
        new Dictionary<VarId, ExactNumber>();
    public IReadOnlyDictionary<VarId, string> TextVariables { get; init; } = new Dictionary<VarId, string>();
    public IReadOnlyDictionary<FactionId, int> Standings { get; init; } = new Dictionary<FactionId, int>();
    public IReadOnlyList<AuthorStatValue> Stats { get; init; } = [];
    public IReadOnlyList<AuthorItemValue> Inventory { get; init; } = [];
    /// <summary>Held groups to replace; their character/item pairs must not also occur in Inventory.</summary>
    public IReadOnlyList<AuthorItemGroupsValue> ItemGroups { get; init; } = [];
    public IReadOnlyList<AuthorItemDefinitionPropertyValue> ItemDefinitionProperties { get; init; } = [];

    /// <summary>Revalidates against declared IDs and returns a copied setup without entering a scene.</summary>
    public AuthorSetup Validate(StoryDefinition story)
    {
        ArgumentNullException.ThrowIfNull(story);
        ArgumentNullException.ThrowIfNull(Flags);
        ArgumentNullException.ThrowIfNull(Variables);
        ArgumentNullException.ThrowIfNull(ExactVariables);
        ArgumentNullException.ThrowIfNull(TextVariables);
        ArgumentNullException.ThrowIfNull(Standings);
        ArgumentNullException.ThrowIfNull(Stats);
        ArgumentNullException.ThrowIfNull(Inventory);
        ArgumentNullException.ThrowIfNull(ItemGroups);
        ArgumentNullException.ThrowIfNull(ItemDefinitionProperties);
        var world = story.World;
        foreach (var id in Flags.Keys)
        {
            if (!world.Flags.Contains(id))
            {
                throw new ArgumentException($"Unknown setup flag '{id}'.");
            }
        }
        foreach (var id in Variables.Keys)
        {
            if (!world.Variables.ContainsKey(id))
            {
                throw new ArgumentException(world.TextVariables.ContainsKey(id)
                    ? $"Setup variable '{id}' requires text, not an integer."
                    : $"Unknown setup variable '{id}'.");
            }
        }
        foreach (var id in ExactVariables.Keys)
        {
            if (!world.ExactVariables.ContainsKey(id) || Variables.ContainsKey(id))
            {
                throw new ArgumentException($"Setup exact variable '{id}' must name a declared numeric variable and not duplicate an integer setup value.");
            }
            if (story.TalemarkVersion == 1 && ExactVariables[id].Denominator != System.Numerics.BigInteger.One)
            {
                throw new ArgumentException($"Talemark version 1 variable '{id}' must be a whole number.");
            }
        }
        foreach (var (id, value) in TextVariables)
        {
            if (!world.TextVariables.ContainsKey(id) || value is null)
            {
                throw new ArgumentException($"Setup text variable '{id}' must be declared as text and have a non-null text value.");
            }
        }
        foreach (var id in Standings.Keys)
        {
            if (!world.Factions.ContainsKey(id))
            {
                throw new ArgumentException($"Unknown setup faction '{id}'.");
            }
        }
        var stats = new HashSet<(EntityId, StatId)>();
        foreach (var value in Stats)
        {
            if (value is null || !world.Characters.ContainsKey(value.Character) ||
                !world.Ruleset.StatsById.ContainsKey(value.Stat))
            {
                throw new ArgumentException("Every setup stat must name a declared character and ruleset stat.");
            }
            if (!stats.Add((value.Character, value.Stat)))
            {
                throw new ArgumentException($"Duplicate setup stat '{value.Character}:{value.Stat}'.");
            }
            if (value.ExactValue is { } exact && (world.TalemarkVersion == 1 ||
                !world.Ruleset.IsFractionalResource(value.Stat))
                && exact.Denominator != System.Numerics.BigInteger.One)
                throw new ArgumentException($"Setup stat '{value.Stat}' requires a whole value.");
        }
        var items = new HashSet<(EntityId, ItemId)>();
        foreach (var value in Inventory)
        {
            if (value is null || !world.Characters.ContainsKey(value.Character) ||
                !world.Items.ContainsKey(value.Item) || value.Value < 0)
            {
                throw new ArgumentException("Every setup item must name a declared character and item with a nonnegative quantity.");
            }
            if (value.ExactQuantity is { } exact && (world.TalemarkVersion == 1 || !world.Items[value.Item].Divisible)
                && exact.Denominator != System.Numerics.BigInteger.One)
                throw new ArgumentException($"Setup item '{value.Item}' requires a whole quantity.");
            if (!items.Add((value.Character, value.Item)))
            {
                throw new ArgumentException($"Duplicate setup item '{value.Character}:{value.Item}'.");
            }
        }
        var itemGroups = new HashSet<(EntityId, ItemId)>();
        var validatedItemGroups = new List<AuthorItemGroupsValue>(ItemGroups.Count);
        foreach (var value in ItemGroups)
        {
            if (value is null || story.TalemarkVersion != 2 || !world.Characters.ContainsKey(value.Character) ||
                !world.Items.TryGetValue(value.Item, out var definition) ||
                value.Groups is null)
            {
                throw new ArgumentException("Every setup item group must name a Talemark 2 character and grouped item.");
            }
            if (definition.Divisible && value.Groups.Count > 1)
                throw new ArgumentException($"Divisible setup item '{value.Item}' can have only one held tally.");
            if (!itemGroups.Add((value.Character, value.Item)))
            {
                throw new ArgumentException($"Duplicate setup item groups '{value.Character}:{value.Item}'.");
            }
            if (items.Contains((value.Character, value.Item)))
            {
                throw new ArgumentException($"Setup item '{value.Character}:{value.Item}' cannot specify both inventory and item groups.");
            }

            var groups = new List<ItemGroupSnapshot>(value.Groups.Count);
            foreach (var group in value.Groups)
            {
                if (group is null || group.Properties is null ||
                    !ExactNumber.TryParse(group.Quantity, out var quantity) || quantity <= 0 ||
                    (!definition.Divisible && !quantity.Denominator.IsOne) ||
                    quantity.ToCanonicalString() != group.Quantity)
                {
                    throw new ArgumentException($"Setup item '{value.Item}' has an invalid group quantity.");
                }

                var properties = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in group.Properties)
                {
                    if (property is null || string.IsNullOrEmpty(property.Key) ||
                        !properties.Add(property.Key) ||
                        !definition.CustomProperties.TryGetValue(property.Key, out var declared) ||
                        ItemPropertySnapshot.KindOf(declared) != property.Kind)
                    {
                        throw new ArgumentException($"Setup item '{value.Item}' has invalid group properties.");
                    }
                    _ = property.ToValue();
                }
                groups.Add(group with { Properties = Array.AsReadOnly(group.Properties.ToArray()) });
            }
            validatedItemGroups.Add(value with { Groups = Array.AsReadOnly(groups.ToArray()) });
        }
        var itemProperties = new HashSet<(ItemId, string)>();
        foreach (var value in ItemDefinitionProperties)
        {
            if (value is null || value.Property is null || string.IsNullOrEmpty(value.Property.Key)
                || world.TalemarkVersion != 2 || !world.Items.TryGetValue(value.Item, out var item)
                || !item.CustomProperties.TryGetValue(value.Property.Key, out var declared)
                || ItemPropertySnapshot.KindOf(declared) != value.Property.Kind
                || !itemProperties.Add((value.Item, value.Property.Key)))
                throw new ArgumentException("Every setup item definition property must name a unique declared Talemark 2 property with its declared type.");
            _ = value.Property.ToValue();
        }
        return this with
        {
            Flags = new ReadOnlyDictionary<FlagId, bool>(Flags.ToDictionary()),
            Variables = new ReadOnlyDictionary<VarId, int>(Variables.ToDictionary()),
            ExactVariables = new ReadOnlyDictionary<VarId, ExactNumber>(ExactVariables.ToDictionary()),
            TextVariables = new ReadOnlyDictionary<VarId, string>(TextVariables.ToDictionary()),
            Standings = new ReadOnlyDictionary<FactionId, int>(Standings.ToDictionary()),
            Stats = Array.AsReadOnly(Stats.OrderBy(v => v.Character.Value, StringComparer.Ordinal)
                .ThenBy(v => v.Stat.Value, StringComparer.Ordinal).ToArray()),
            Inventory = Array.AsReadOnly(Inventory.OrderBy(v => v.Character.Value, StringComparer.Ordinal)
                .ThenBy(v => v.Item.Value, StringComparer.Ordinal).ToArray()),
            ItemGroups = Array.AsReadOnly(validatedItemGroups.ToArray()),
            ItemDefinitionProperties = Array.AsReadOnly(ItemDefinitionProperties
                .OrderBy(value => value.Item.Value, StringComparer.Ordinal)
                .ThenBy(value => value.Property.Key, StringComparer.Ordinal).ToArray()),
        };
    }

    internal void Apply(EventLog log)
    {
        foreach (var value in ItemDefinitionProperties)
            log.Append(new ItemDefinitionPropertyChanged(value.Item, value.Property.Key, value.Property.Kind, value.Property.Value));
        foreach (var value in Stats)
        {
            log.AppendRange(StateChanges.SetStat(log.State, value.Character, value.Stat, value.Number));
        }
        foreach (var value in Inventory)
        {
            var current = log.State.GetExactItemCount(value.Character, value.Item);
            log.AppendRange(value.Value >= current
                ? StateChanges.GiveItem(log.State, value.Character, value.Item, value.Value - current)
                : StateChanges.TakeItem(log.State, value.Character, value.Item, current - value.Value));
        }
        foreach (var value in ItemGroups)
        {
            log.AppendRange([new ItemGroupsRestored(value.Character, value.Item, value.Groups)]);
        }
        foreach (var (id, value) in Standings.OrderBy(v => v.Key.Value, StringComparer.Ordinal))
        {
            log.AppendRange(StateChanges.SetStanding(log.State, id, value));
        }
        foreach (var (id, value) in Flags.OrderBy(v => v.Key.Value, StringComparer.Ordinal))
        {
            log.AppendRange(StateChanges.SetFlag(log.State, id, value));
        }
        foreach (var (id, value) in Variables.OrderBy(v => v.Key.Value, StringComparer.Ordinal))
        {
            log.AppendRange(StateChanges.SetVariable(log.State, id, value));
        }
        foreach (var (id, value) in ExactVariables.OrderBy(v => v.Key.Value, StringComparer.Ordinal))
        {
            log.AppendRange(StateChanges.SetVariable(log.State, id, value));
        }
        foreach (var (id, value) in TextVariables.OrderBy(v => v.Key.Value, StringComparer.Ordinal))
        {
            log.AppendRange(StateChanges.SetTextVariable(log.State, id, value));
        }
    }

    internal IEnumerable<KeyValuePair<string, string>> ReadValues(IGameStateView state)
    {
        foreach (var id in Flags.Keys)
        {
            yield return new($"flag:{id}", state.GetFlag(id).ToString());
        }
        foreach (var id in Variables.Keys)
        {
            yield return new($"var:{id}", state.GetVariable(id).ToString(CultureInfo.InvariantCulture));
        }
        foreach (var id in ExactVariables.Keys)
        {
            yield return new($"var:{id}", state.GetExactVariable(id).ToCanonicalString());
        }
        foreach (var id in TextVariables.Keys)
        {
            yield return new($"var:{id}", state.GetTextVariable(id));
        }
        foreach (var id in Standings.Keys)
        {
            yield return new($"faction:{id}", state.GetStanding(id).ToString(CultureInfo.InvariantCulture));
        }
        foreach (var value in Stats)
        {
            yield return new($"stat:{value.Character}:{value.Stat}", state.GetExactBaseStat(value.Character, value.Stat).ToCanonicalString());
        }
        foreach (var value in Inventory)
        {
            yield return new($"inventory:{value.Character}:{value.Item}", state.GetExactItemCount(value.Character, value.Item).ToCanonicalString());
        }
        foreach (var value in ItemGroups)
        {
            var groups = state.GetItemGroups(value.Character, value.Item).Select(group => new ItemGroupSnapshot(
                group.Quantity.ToCanonicalString(),
                Array.AsReadOnly(group.Properties.Select(property =>
                    ItemPropertySnapshot.From(property.Key, property.Value)).ToArray()), group.Name)).ToArray();
            yield return new($"inventory-groups:{value.Character}:{value.Item}",
                System.Text.Json.JsonSerializer.Serialize(groups));
        }
        foreach (var value in ItemDefinitionProperties)
        {
            var property = state.GetItemDefinitionProperty(value.Item, value.Property.Key);
            yield return new($"item:{value.Item}:{value.Property.Key}",
                ItemPropertySnapshot.From(value.Property.Key, property).Value);
        }
    }
}
