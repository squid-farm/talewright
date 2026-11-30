using System.Collections.ObjectModel;
using Talewright.Core.Events;
using Talewright.Core;
using Talewright.Core.Identity;
using Talewright.Core.Rulesets;
using Talewright.Core.World;

namespace Talewright.Core.State;

/// <summary>
/// The current state of a playthrough. It is only ever changed by <see cref="Apply"/>, which makes the state a
/// pure fold over events: <c>state = events.Aggregate(GameState.CreateInitial(world, seed), Apply)</c>.
/// </summary>
/// <remarks>
/// Use <see cref="EventLog"/> rather than calling <see cref="Apply"/> directly so the log and the state stay in sync.
/// </remarks>
public sealed class GameState : IGameStateView
{
    private static readonly IReadOnlyDictionary<string, ItemPropertyValue> EmptyItemDefinitionOverrides =
        new ReadOnlyDictionary<string, ItemPropertyValue>(new Dictionary<string, ItemPropertyValue>(StringComparer.Ordinal));
    private readonly Dictionary<EntityId, CharacterState> _characters = [];
    private readonly Dictionary<ItemId, Dictionary<string, ItemPropertyValue>> _itemDefinitionOverrides = [];
    private readonly Dictionary<FactionId, int> _standings = [];
    private readonly HashSet<FlagId> _flags = [];
    private readonly Dictionary<VarId, ExactNumber> _variables = [];
    private readonly Dictionary<VarId, string> _textVariables = [];
    private readonly Dictionary<SceneId, int> _visits = [];
    private readonly HashSet<string> _firedTriggers = [];

    private GameState(WorldDefinition world, ulong seed)
    {
        World = world;
        Seed = seed;
    }

    public WorldDefinition World { get; }
    public Ruleset Ruleset => World.Ruleset;
    public ulong Seed { get; }
    public int RollCount { get; private set; }
    public SceneId? CurrentScene { get; private set; }
    public bool IsEnded { get; private set; }

    /// <summary>Creates the state before any event, from the world's declarations.</summary>
    public static GameState CreateInitial(WorldDefinition world, ulong seed)
    {
        var state = new GameState(world, seed);
        foreach (var character in world.Characters.Values)
        {
            var cs = new CharacterState();
            foreach (var stat in world.Ruleset.Stats)
            {
                var resource = world.TalemarkVersion == 2 && world.Ruleset.IsFractionalResource(stat.Id);
                if (resource)
                {
                    var initial = character.ExactStats is not null && character.ExactStats.TryGetValue(stat.Id, out var exactValue)
                        ? exactValue : character.Stats.TryGetValue(stat.Id, out var startingValue) ? startingValue : stat.ExactDefault ?? stat.Default;
                    cs.ExactStats[stat.Id] = stat.ClampExact(initial);
                }
                else
                    cs.Stats[stat.Id] = stat.Clamp(character.Stats.TryGetValue(stat.Id, out var value) ? value : stat.Default);
            }

            foreach (var (item, qty) in character.Inventory)
            {
                cs.Inventory[item] = qty;
            }
            if (character.ExactInventory is { } exactInventory)
                foreach (var (item, qty) in exactInventory)
                    cs.Inventory[item] = world.TalemarkVersion == 2 &&
                        world.Items.TryGetValue(item, out var definition) && definition.Divisible
                            ? qty
                            : qty.ToInt32RoundedAwayFromZero();

            if (world.TalemarkVersion == 2)
            {
                foreach (var (item, quantity) in cs.Inventory)
                {
                    if (quantity > 0 && IsGroupedItem(world, item))
                        cs.ItemGroups[item] = [NewGroup(quantity, world.Items[item].CustomProperties,
                            world.Items[item].Name)];
                }
            }
            state._characters[character.Id] = cs;
        }

        foreach (var faction in world.Factions.Values)
        {
            state._standings[faction.Id] = faction.InitialStanding;
        }

        foreach (var (id, value) in world.InitialFlags)
        {
            if (value) state._flags.Add(id);
        }

        foreach (var (id, value) in world.ExactVariables)
        {
            state._variables[id] = value;
        }

        foreach (var (id, value) in world.TextVariables)
        {
            state._textVariables[id] = value;
        }

        return state;
    }

    internal GameState Fork()
    {
        var fork = new GameState(World, Seed)
        {
            RollCount = RollCount,
            CurrentScene = CurrentScene,
            IsEnded = IsEnded,
        };
        foreach (var (id, character) in _characters)
        {
            var copy = new CharacterState { Definition = character.Definition };
            foreach (var (stat, value) in character.Stats)
                copy.Stats.Add(stat, value);
            foreach (var (stat, value) in character.ExactStats)
                copy.ExactStats.Add(stat, value);
            foreach (var (item, quantity) in character.Inventory)
                copy.Inventory.Add(item, quantity);
            foreach (var (item, groups) in character.ItemGroups)
                copy.ItemGroups.Add(item, groups.Select(group => group.Copy()).ToList());
            fork._characters.Add(id, copy);
        }
        foreach (var (item, properties) in _itemDefinitionOverrides)
            fork._itemDefinitionOverrides.Add(item, new Dictionary<string, ItemPropertyValue>(properties, StringComparer.Ordinal));
        foreach (var (id, value) in _standings)
            fork._standings.Add(id, value);
        fork._flags.UnionWith(_flags);
        foreach (var (id, value) in _variables)
            fork._variables.Add(id, value);
        foreach (var (id, value) in _textVariables)
            fork._textVariables.Add(id, value);
        foreach (var (id, value) in _visits)
            fork._visits.Add(id, value);
        fork._firedTriggers.UnionWith(_firedTriggers);
        return fork;
    }

    /// <summary>Applies one event. This is the only mutation path.</summary>
    public void Apply(GameEvent gameEvent)
    {
        switch (gameEvent)
        {
            case CharacterIdentityChanged e:
                Character(e.Character).Definition = GetCharacterDefinition(e.Character) with
                {
                    FirstName = e.FirstName, LastName = e.LastName, Pronouns = e.Pronouns,
                };
                break;
            case StatChanged e:
                Character(e.Character).Stats[e.Stat] = e.NewValue;
                Character(e.Character).ExactStats.Remove(e.Stat);
                break;
            case ExactStatChanged e:
                Character(e.Character).ExactStats[e.Stat] = ExactNumber.Parse(e.NewValue);
                break;
            case LevelChanged e when World.Ruleset.LevelingRule is { } leveling:
                Character(e.Character).Stats[leveling.LevelStat] = e.NewLevel;
                Character(e.Character).ExactStats.Remove(leveling.LevelStat);
                break;
            case LevelChanged:
                break;
            case ItemsGranted e:
                var inv = Character(e.Character).Inventory;
                inv[e.Item] = World.TalemarkVersion == 1
                    ? unchecked(inv.GetValueOrDefault(e.Item).ToInt32RoundedAwayFromZero() + e.Quantity)
                    : inv.GetValueOrDefault(e.Item) + e.Quantity;
                if (IsGroupedItem(World, e.Item))
                    ChangeGroupQuantity(e.Character, e.Item, ExactNumber.FromInteger(e.Quantity));
                break;
            case ItemsRemoved e:
                var inventory = Character(e.Character).Inventory;
                var previous = inventory.GetValueOrDefault(e.Item);
                var left = World.TalemarkVersion == 1
                    ? unchecked(inventory.GetValueOrDefault(e.Item).ToInt32RoundedAwayFromZero() - e.Quantity)
                    : inventory.GetValueOrDefault(e.Item) - e.Quantity;
                if (left > 0)
                {
                    inventory[e.Item] = left;
                }
                else
                {
                    inventory.Remove(e.Item);
                }

                if (IsGroupedItem(World, e.Item))
                    ChangeGroupQuantity(e.Character, e.Item, -Min(ExactNumber.FromInteger(Math.Max(0, e.Quantity)), Max(ExactNumber.Zero, previous)));
                break;
            case ExactItemsGranted e:
                var exactInventory = Character(e.Character).Inventory;
                var exactGrant = ExactNumber.Parse(e.Quantity);
                exactInventory[e.Item] = exactInventory.GetValueOrDefault(e.Item) + exactGrant;
                if (IsGroupedItem(World, e.Item))
                    ChangeGroupQuantity(e.Character, e.Item, exactGrant);
                break;
            case ExactItemsRemoved e:
                var exactItems = Character(e.Character).Inventory;
                var exactPrevious = exactItems.GetValueOrDefault(e.Item);
                var exactRemoved = ExactNumber.Parse(e.Quantity);
                var exactLeft = exactPrevious - exactRemoved;
                if (exactLeft > 0)
                    exactItems[e.Item] = exactLeft;
                else
                    exactItems.Remove(e.Item);
                if (IsGroupedItem(World, e.Item))
                    ChangeGroupQuantity(e.Character, e.Item, -Min(exactRemoved, Max(ExactNumber.Zero, exactPrevious)));
                break;
            case ItemPropertyChanged e:
                ChangeItemProperty(e);
                break;
            case ItemDefinitionPropertyChanged e:
                ChangeItemDefinitionProperty(e);
                break;
            case ItemNameChanged e:
                ChangeItemName(e);
                break;
            case ItemGroupsRestored e:
                RestoreItemGroups(e);
                break;
            case StandingChanged e:
                _standings[e.Faction] = e.NewValue;
                break;
            case FlagChanged e:
                if (e.Value)
                {
                    _flags.Add(e.Flag);
                }
                else
                {
                    _flags.Remove(e.Flag);
                }

                break;
            case VariableChanged e:
                if (World.TextVariables.ContainsKey(e.Variable))
                {
                    throw new InvalidOperationException($"Variable '{e.Variable}' holds text, not an integer.");
                }
                _variables[e.Variable] = ExactNumber.FromInteger(e.NewValue);
                break;
            case ExactVariableChanged e:
                if (World.TextVariables.ContainsKey(e.Variable))
                {
                    throw new InvalidOperationException($"Variable '{e.Variable}' holds text, not a number.");
                }
                _variables[e.Variable] = ExactNumber.Parse(e.NewValue);
                break;
            case TextVariableChanged e:
                if (!World.TextVariables.ContainsKey(e.Variable) || e.NewValue is null)
                {
                    throw new InvalidOperationException($"Variable '{e.Variable}' is not a declared text variable or its value is null.");
                }
                _textVariables[e.Variable] = e.NewValue;
                break;
            case SceneEntered e:
                CurrentScene = e.Scene;
                _visits[e.Scene] = _visits.GetValueOrDefault(e.Scene) + 1;
                break;
            case DiceRolled:
                RollCount++;
                break;
            case TriggerFired e:
                _firedTriggers.Add(e.TriggerId);
                break;
            case StoryEnded:
                IsEnded = true;
                break;
            case ChoiceMade or SkillCheckResolved or TriggerDiverted:
                // Pure history; queried through the event log.
                break;
            default:
                throw new NotSupportedException($"Unknown event type {gameEvent.GetType().Name}.");
        }
    }

    public bool HasCharacter(EntityId id) => _characters.ContainsKey(id);

    public CharacterDefinition GetCharacterDefinition(EntityId id) =>
        Character(id).Definition ?? (World.Characters.TryGetValue(id, out var def)
            ? def : throw new KeyNotFoundException($"Unknown character '{id}'."));

    public int GetBaseStat(EntityId character, StatId stat)
    {
        var state = Character(character);
        return World.TalemarkVersion == 2 && state.ExactStats.TryGetValue(stat, out var exact)
            ? exact.ToInt32RoundedAwayFromZero() : state.Stats.GetValueOrDefault(stat);
    }

    public ExactNumber GetExactBaseStat(EntityId character, StatId stat) =>
        Character(character).ExactStats.TryGetValue(stat, out var exact)
            ? exact : Character(character).Stats.GetValueOrDefault(stat);

    public int GetStat(EntityId character, StatId stat)
    {
        if (World.TalemarkVersion == 2)
            return GetExactStat(character, stat).ToInt32RoundedAwayFromZero();
        var value = GetBaseStat(character, stat);
        foreach (var (item, qty) in Character(character).Inventory)
        {
            if (qty > 0 && World.Items.TryGetValue(item, out var def) && def.Modifiers.TryGetValue(stat, out var bonus))
            {
                value += bonus;
            }
        }

        foreach (var modifier in World.Ruleset.Modifiers)
        {
            value += modifier.GetModifier(this, character, stat);
        }

        return World.Ruleset.StatsById.TryGetValue(stat, out var definition) ? definition.Clamp(value) : value;
    }

    public ExactNumber GetExactStat(EntityId character, StatId stat)
    {
        if (World.TalemarkVersion == 1)
            return GetStat(character, stat);
        var value = GetExactBaseStat(character, stat);
        Ruleset.StatsById.TryGetValue(stat, out var definition);
        var resource = Ruleset.IsFractionalResource(stat);
        foreach (var (item, qty) in Character(character).Inventory)
        {
            if (qty <= 0 || !World.Items.TryGetValue(item, out var def)) continue;
            var bonus = def.ExactModifiers is not null && def.ExactModifiers.TryGetValue(stat, out var exactBonus)
                ? exactBonus : def.Modifiers.TryGetValue(stat, out var integerBonus) ? integerBonus : ExactNumber.Zero;
            value += resource ? bonus : bonus.ToInt32RoundedAwayFromZero();
        }
        foreach (var modifier in Ruleset.Modifiers)
        {
            var bonus = modifier.GetExactModifier(this, character, stat);
            value += resource ? bonus : bonus.ToInt32RoundedAwayFromZero();
        }
        return definition is null ? value : resource ? definition.ClampExact(value)
            : definition.Clamp(value.ToInt32RoundedAwayFromZero());
    }

    public int GetItemCount(EntityId character, ItemId item) =>
        GetExactItemCount(character, item).ToInt32RoundedAwayFromZero();

    public ExactNumber GetExactItemCount(EntityId character, ItemId item) =>
        Character(character).Inventory.GetValueOrDefault(item);

    public IEnumerable<KeyValuePair<ItemId, int>> GetInventory(EntityId character) =>
        GetExactInventory(character).Select(kv => KeyValuePair.Create(kv.Key, kv.Value.ToInt32RoundedAwayFromZero()))
            .Where(kv => kv.Value > 0);

    public IEnumerable<KeyValuePair<ItemId, ExactNumber>> GetExactInventory(EntityId character) =>
        Character(character).Inventory.Where(kv => kv.Value > 0);

    public IReadOnlyList<HeldItemGroup> GetItemGroups(EntityId character, ItemId item)
    {
        if (!IsGroupedItem(World, item)
            || !Character(character).ItemGroups.TryGetValue(item, out var groups))
            return [];
        return Array.AsReadOnly(groups.Select(group => new HeldItemGroup(group.Quantity,
            new ReadOnlyDictionary<string, ItemPropertyValue>(
                new Dictionary<string, ItemPropertyValue>(group.Properties, StringComparer.Ordinal)), group.Name))
            .ToArray());
    }

    public string GetItemName(EntityId character, ItemId item)
    {
        if (!World.Items.TryGetValue(item, out var definition))
            throw new KeyNotFoundException($"Unknown item '{item}'.");
        return Character(character).ItemGroups.TryGetValue(item, out var groups) && groups.Count > 0
            ? groups[0].Name
            : definition.Name;
    }

    public ItemPropertyValue GetItemProperty(EntityId character, ItemId item, string property)
    {
        if (!World.Items.TryGetValue(item, out var definition))
            throw new KeyNotFoundException($"Unknown item '{item}'.");
        if (!definition.CustomProperties.TryGetValue(property, out var declaredValue))
            throw new KeyNotFoundException($"Item '{item}' has no declared property '{property}'.");
        return Character(character).ItemGroups.TryGetValue(item, out var groups) && groups.Count > 0
            ? groups[0].Properties.GetValueOrDefault(property, declaredValue)
            : GetItemDefinitionProperty(item, property);
    }

    public ItemPropertyValue GetItemDefinitionProperty(ItemId item, string property)
    {
        if (!World.Items.TryGetValue(item, out var definition))
            throw new KeyNotFoundException($"Unknown item '{item}'.");
        if (!definition.CustomProperties.TryGetValue(property, out var declared))
            throw new KeyNotFoundException($"Item '{item}' has no declared property '{property}'.");
        return _itemDefinitionOverrides.TryGetValue(item, out var properties)
            && properties.TryGetValue(property, out var value) ? value : declared;
    }

    public IReadOnlyDictionary<string, ItemPropertyValue> GetItemDefinitionOverrides(ItemId item) =>
        _itemDefinitionOverrides.TryGetValue(item, out var properties)
            ? new ReadOnlyDictionary<string, ItemPropertyValue>(
                new Dictionary<string, ItemPropertyValue>(properties, StringComparer.Ordinal))
            : EmptyItemDefinitionOverrides;

    public int GetStanding(FactionId faction) => _standings.GetValueOrDefault(faction);

    public bool GetFlag(FlagId flag) => _flags.Contains(flag);

    public int GetVariable(VarId variable) => GetExactVariable(variable).ToInt32RoundedAwayFromZero();

    public ExactNumber GetExactVariable(VarId variable) => World.TextVariables.ContainsKey(variable)
        ? throw new InvalidOperationException($"Variable '{variable}' holds text, not an integer.")
        : _variables.GetValueOrDefault(variable, ExactNumber.Zero);

    public string GetTextVariable(VarId variable) => _textVariables.TryGetValue(variable, out var value)
        ? value
        : throw new KeyNotFoundException($"Unknown text variable '{variable}'.");

    public int VisitCount(SceneId scene) => _visits.GetValueOrDefault(scene);

    public bool HasFiredTrigger(string triggerId) => _firedTriggers.Contains(triggerId);

    private CharacterState Character(EntityId id) =>
        _characters.TryGetValue(id, out var cs) ? cs : throw new KeyNotFoundException($"Unknown character '{id}'.");

    private void ChangeItemDefinitionProperty(ItemDefinitionPropertyChanged change)
    {
        if (World.TalemarkVersion != 2 || !World.Items.TryGetValue(change.Item, out var definition)
            || !definition.CustomProperties.TryGetValue(change.Property, out var declared))
            throw new InvalidOperationException($"Item property '{change.Item}:{change.Property}' cannot be changed.");
        var value = new ItemPropertySnapshot(change.Property, change.Kind, change.NewValue).ToValue();
        if (ItemPropertySnapshot.KindOf(declared) != change.Kind)
            throw new InvalidOperationException($"Item property '{change.Item}:{change.Property}' changed type.");
        if (!_itemDefinitionOverrides.TryGetValue(change.Item, out var properties))
            _itemDefinitionOverrides.Add(change.Item, properties = new Dictionary<string, ItemPropertyValue>(StringComparer.Ordinal));
        properties[change.Property] = value;
    }

    private void ChangeItemProperty(ItemPropertyChanged change)
    {
        if (!IsGroupedItem(World, change.Item))
            throw new InvalidOperationException($"Item property '{change.Item}:{change.Property}' cannot be changed.");
        var definition = World.Items[change.Item];
        if (!definition.CustomProperties.TryGetValue(change.Property, out var declared))
            throw new InvalidOperationException($"Item property '{change.Item}:{change.Property}' cannot be changed.");
        var newValue = new ItemPropertySnapshot(change.Property, change.Kind, change.NewValue).ToValue();
        if (ItemPropertySnapshot.KindOf(declared) != change.Kind)
            throw new InvalidOperationException($"Item property '{change.Item}:{change.Property}' changed type.");

        var character = Character(change.Character);
        if (!character.ItemGroups.TryGetValue(change.Item, out var groups) || groups.Count == 0)
            throw new InvalidOperationException($"Character '{change.Character}' does not hold '{change.Item}'.");
        if (definition.Divisible && groups.Count != 1)
            throw new InvalidOperationException($"Divisible item '{change.Item}' must have one held tally.");
        var front = groups[0];
        if (!front.Properties.TryGetValue(change.Property, out var oldValue))
            throw new InvalidOperationException($"Held item '{change.Item}' is missing property '{change.Property}'.");
        if (oldValue == newValue)
            return;

        if (definition.Divisible)
        {
            front.Properties[change.Property] = newValue;
            return;
        }

        var properties = new Dictionary<string, ItemPropertyValue>(front.Properties, StringComparer.Ordinal)
        {
            [change.Property] = newValue,
        };
        front.Quantity -= ExactNumber.One;
        if (front.Quantity == ExactNumber.Zero)
            groups.RemoveAt(0);

        var matching = groups.FindIndex(group => group.Name == front.Name
            && SameProperties(group.Properties, properties));
        if (matching >= 0)
        {
            var group = groups[matching];
            groups.RemoveAt(matching);
            groups.Insert(0, new ItemGroupState(group.Quantity + ExactNumber.One, group.Properties, group.Name));
        }
        else
        {
            groups.Insert(0, new ItemGroupState(ExactNumber.One, properties, front.Name));
        }
    }

    private void ChangeItemName(ItemNameChanged change)
    {
        if (!IsGroupedItem(World, change.Item) || change.NewName is null)
            throw new InvalidOperationException($"Item '{change.Item}' cannot have a held display name.");

        var groups = Character(change.Character).ItemGroups.GetValueOrDefault(change.Item);
        if (groups is null || groups.Count == 0)
            throw new InvalidOperationException($"Character '{change.Character}' does not hold '{change.Item}'.");
        var definition = World.Items[change.Item];
        if (definition.Divisible && groups.Count != 1)
            throw new InvalidOperationException($"Divisible item '{change.Item}' must have one held tally.");
        var front = groups[0];
        if (string.Equals(front.Name, change.NewName, StringComparison.Ordinal))
            return;

        if (definition.Divisible)
        {
            front.Name = change.NewName;
            return;
        }

        front.Quantity -= ExactNumber.One;
        if (front.Quantity == ExactNumber.Zero)
            groups.RemoveAt(0);

        var matching = groups.FindIndex(group => group.Name == change.NewName
            && SameProperties(group.Properties, front.Properties));
        if (matching >= 0)
        {
            var group = groups[matching];
            groups.RemoveAt(matching);
            groups.Insert(0, new ItemGroupState(group.Quantity + ExactNumber.One, group.Properties, group.Name));
        }
        else
        {
            groups.Insert(0, new ItemGroupState(ExactNumber.One, front.Properties, change.NewName));
        }
    }

    private void RestoreItemGroups(ItemGroupsRestored restore)
    {
        if (!IsGroupedItem(World, restore.Item))
            throw new InvalidOperationException($"Item '{restore.Item}' cannot have held-item groups.");
        ArgumentNullException.ThrowIfNull(restore.Groups);
        var definition = World.Items[restore.Item];
        if (definition.Divisible && restore.Groups.Count > 1)
            throw new InvalidOperationException($"Divisible item '{restore.Item}' cannot have multiple held tallies.");
        var groups = new List<ItemGroupState>(restore.Groups.Count);
        foreach (var snapshot in restore.Groups)
        {
            var quantity = ExactNumber.Parse(snapshot.Quantity);
            if (quantity <= 0 || (!definition.Divisible && !quantity.Denominator.IsOne))
                throw new InvalidOperationException($"Item '{restore.Item}' has an invalid saved group quantity.");
            var properties = new Dictionary<string, ItemPropertyValue>(StringComparer.Ordinal);
            foreach (var property in snapshot.Properties)
            {
                if (string.IsNullOrEmpty(property.Key) || !properties.TryAdd(property.Key, property.ToValue()))
                    throw new InvalidOperationException($"Item '{restore.Item}' has invalid saved group properties.");
            }
            groups.Add(new ItemGroupState(quantity, properties, snapshot.Name ?? definition.Name));
        }

        var normalized = NormalizeGroups(groups, definition);
        var total = normalized.Aggregate(ExactNumber.Zero, (sum, group) => sum + group.Quantity);
        var character = Character(restore.Character);
        if (total > 0)
        {
            character.Inventory[restore.Item] = total;
            character.ItemGroups[restore.Item] = normalized;
        }
        else
        {
            character.Inventory.Remove(restore.Item);
            character.ItemGroups.Remove(restore.Item);
        }
    }

    private void ChangeGroupQuantity(EntityId characterId, ItemId item, ExactNumber delta)
    {
        var character = Character(characterId);
        var divisible = World.Items.TryGetValue(item, out var definition) && definition.Divisible;
        if (!delta.Denominator.IsOne && !divisible)
            throw new InvalidOperationException($"Non-divisible item '{item}' cannot have a fractional group.");
        if (delta > 0)
        {
            if (definition is null)
                return;
            if (!character.ItemGroups.TryGetValue(item, out var groups))
                character.ItemGroups[item] = groups = [];
            if (divisible && groups.Count > 1)
                throw new InvalidOperationException($"Divisible item '{item}' cannot have multiple held tallies.");
            if (divisible && groups.Count == 1)
            {
                groups[0].Quantity += delta;
                return;
            }
            var effective = definition.CustomProperties.ToDictionary(
                property => property.Key, property => GetItemDefinitionProperty(item, property.Key), StringComparer.Ordinal);
            var matching = groups.FindIndex(group => group.Name == definition.Name
                && SameProperties(group.Properties, effective));
            if (matching >= 0)
            {
                var group = groups[matching];
                groups.RemoveAt(matching);
                groups.Add(new ItemGroupState(group.Quantity + delta, group.Properties, group.Name));
            }
            else
            {
                groups.Add(NewGroup(delta, effective, definition.Name));
            }
            return;
        }

        if (delta == ExactNumber.Zero)
            return;
        if (!character.ItemGroups.TryGetValue(item, out var existing))
            return;
        if (divisible && existing.Count > 1)
            throw new InvalidOperationException($"Divisible item '{item}' cannot have multiple held tallies.");
        var remaining = -delta;
        while (remaining > 0 && existing.Count > 0)
        {
            var amount = Min(remaining, existing[0].Quantity);
            existing[0].Quantity -= amount;
            remaining -= amount;
            if (existing[0].Quantity == ExactNumber.Zero)
                existing.RemoveAt(0);
        }
        if (existing.Count == 0)
            character.ItemGroups.Remove(item);
    }

    private static List<ItemGroupState> NormalizeGroups(IEnumerable<ItemGroupState> groups, ItemDefinition definition)
    {
        var normalized = new List<ItemGroupState>();
        foreach (var group in groups)
        {
            var properties = new Dictionary<string, ItemPropertyValue>(group.Properties, StringComparer.Ordinal);
            foreach (var (key, value) in definition.CustomProperties)
            {
                if (properties.TryGetValue(key, out var oldValue))
                {
                    if (ItemPropertySnapshot.KindOf(oldValue) != ItemPropertySnapshot.KindOf(value))
                        throw new InvalidOperationException($"Held item property '{definition.Id}:{key}' changed type.");
                }
                else
                {
                    properties.Add(key, value);
                }
            }

            var name = group.Name;
            var matching = normalized.FindIndex(existing => existing.Name == name
                && SameProperties(existing.Properties, properties));
            if (matching >= 0)
                normalized[matching].Quantity += group.Quantity;
            else
                normalized.Add(new ItemGroupState(group.Quantity, properties, name));
        }
        return normalized;
    }

    private static ItemGroupState NewGroup(ExactNumber quantity,
        IReadOnlyDictionary<string, ItemPropertyValue> properties, string name) =>
        new(quantity, new Dictionary<string, ItemPropertyValue>(properties, StringComparer.Ordinal), name);

    private static bool SameProperties(IReadOnlyDictionary<string, ItemPropertyValue> left,
        IReadOnlyDictionary<string, ItemPropertyValue> right) =>
        left.Count == right.Count && left.All(property =>
            right.TryGetValue(property.Key, out var value) && value == property.Value);

    private static bool IsGroupedItem(WorldDefinition world, ItemId item) =>
        world.TalemarkVersion == 2 && world.Items.ContainsKey(item);

    private static ExactNumber Min(ExactNumber left, ExactNumber right) => left < right ? left : right;
    private static ExactNumber Max(ExactNumber left, ExactNumber right) => left > right ? left : right;

    private sealed class CharacterState
    {
        public CharacterDefinition? Definition { get; set; }
        public Dictionary<StatId, int> Stats { get; } = [];
        public Dictionary<StatId, ExactNumber> ExactStats { get; } = [];
        public Dictionary<ItemId, ExactNumber> Inventory { get; } = [];
        public Dictionary<ItemId, List<ItemGroupState>> ItemGroups { get; } = [];
    }

    private sealed class ItemGroupState(ExactNumber quantity, Dictionary<string, ItemPropertyValue> properties,
        string name)
    {
        public ExactNumber Quantity { get; set; } = quantity;
        public Dictionary<string, ItemPropertyValue> Properties { get; } = properties;
        public string Name { get; set; } = name;
        public ItemGroupState Copy() => new(Quantity, new(Properties, StringComparer.Ordinal), Name);
    }
}
