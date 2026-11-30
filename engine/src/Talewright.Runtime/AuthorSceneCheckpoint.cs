using Talewright.Core.Events;
using Talewright.Core;
using Talewright.Core.Identity;
using Talewright.Core.Rulesets;
using Talewright.Core.State;
using Talewright.Core.World;
using Talewright.Narrative.Rendering;
using Talewright.Rules.Diagnostics;
using Talewright.Talemark.Model;

namespace Talewright.Runtime;

/// <summary>
/// Immutable pre-entry evidence plus a replay recipe. Replaying the prefix reconstructs trigger-edge
/// memory and pending actions as well as event-backed state; folding Events alone does not.
/// </summary>
public sealed class AuthorSceneCheckpoint
{
    private readonly StoryDefinition _story;
    private readonly SceneId _start;
    private readonly AuthorSetup _setup;
    private readonly CharacterSelection? _character;
    private readonly AuthorCommand[] _commands;
    private readonly bool _captureDecisions;
    private readonly IReadOnlyList<string> _triggerEdges;
    private readonly AuthorPlayedChoice[] _playedChoices;
    private readonly AuthorSceneEntryReplay[] _entryReplay;
    private readonly AuthorContinuation? _continuation;
    private readonly AuthorCommand[] _entryCommands;
    private readonly RuleDecision[] _decisions;

    internal AuthorSceneCheckpoint(StoryDefinition story, SceneId start, AuthorSetup setup, ulong seed,
        CharacterSelection? character, AuthorCommand[] commands, SceneEntryBoundary boundary, IReadOnlyList<GameEvent> events,
        bool captureDecisions, AuthorPlayedChoice[] playedChoices, AuthorSceneEntryReplay[] entryReplay,
        AuthorContinuation? continuation, AuthorCommand[] entryCommands, RuleDecision[] decisions)
    {
        _story = story;
        _start = start;
        _setup = setup;
        _character = character;
        _commands = commands;
        _captureDecisions = captureDecisions;
        _triggerEdges = boundary.TriggerEdges;
        _playedChoices = playedChoices;
        _entryReplay = entryReplay;
        _continuation = continuation;
        _entryCommands = entryCommands;
        _decisions = decisions;
        Scene = boundary.Scene;
        Seed = seed;
        Events = Array.AsReadOnly(events.Take(boundary.EventCount).ToArray());
        PendingNotes = Array.AsReadOnly(boundary.Pending.ToArray());
        State = new AuthorStateView(EventLog.Replay(story.World, seed, Events).State);
    }

    public SceneId Scene { get; }
    public ulong Seed { get; }
    public IReadOnlyList<GameEvent> Events { get; }
    public IGameStateView State { get; }
    public IReadOnlyList<RenderedBlock> PendingNotes { get; }

    /// <summary>
    /// Rebuilds the captured run and enters this scene once, returning an independent candidate.
    /// Requires the same unchanged story and deterministic extensions; this is not cross-source reload.
    /// </summary>
    public AuthorSession Reenter() => AuthorSession.Replay(_story, _start, _setup, Seed, _character,
        _commands, _captureDecisions, _continuation);

    internal AuthorContinuation ContinueInPlace(StoryDefinition candidate)
    {
        var world = candidate.World;
        var setup = _setup with
        {
            Flags = _setup.Flags.Where(value => world.Flags.Contains(value.Key)).ToDictionary(),
            Variables = _setup.Variables.Where(value => world.Variables.ContainsKey(value.Key)).ToDictionary(),
            ExactVariables = _setup.ExactVariables.Where(value => world.ExactVariables.ContainsKey(value.Key))
                .ToDictionary(),
            TextVariables = _setup.TextVariables.Where(value => world.TextVariables.ContainsKey(value.Key)).ToDictionary(),
            Standings = _setup.Standings.Where(value => world.Factions.ContainsKey(value.Key)).ToDictionary(),
            Stats = _setup.Stats.Where(value => world.Characters.ContainsKey(value.Character)
                && world.Ruleset.StatsById.ContainsKey(value.Stat)).ToArray(),
            Inventory = _setup.Inventory.Where(value => world.Items.ContainsKey(value.Item)).ToArray(),
            ItemGroups = _setup.ItemGroups.Where(value => world.TalemarkVersion == 2
                && world.Characters.ContainsKey(value.Character)
                && world.Items.TryGetValue(value.Item, out var item)
                && (!item.Divisible || value.Groups.Count <= 1)
                && value.Groups.All(group => group.Properties.All(property =>
                    item.CustomProperties.TryGetValue(property.Key, out var declared)
                    && ItemPropertySnapshot.KindOf(declared) == property.Kind))).ToArray(),
            ItemDefinitionProperties = _setup.ItemDefinitionProperties.Where(value => world.TalemarkVersion == 2
                && world.Items.TryGetValue(value.Item, out var item)
                && item.CustomProperties.TryGetValue(value.Property.Key, out var declared)
                && ItemPropertySnapshot.KindOf(declared) == value.Property.Kind).ToArray(),
        };
        var retainedProperties = (_continuation?.RetainedItemDefinitionProperties ?? [])
            .Concat(Events.OfType<ItemDefinitionPropertyChanged>().Where(changed =>
                !world.Items.TryGetValue(changed.Item, out var item)
                || !item.CustomProperties.ContainsKey(changed.Property)))
            .GroupBy(changed => (changed.Item, changed.Property))
            .Select(group => group.Last()).ToArray();
        foreach (var retained in retainedProperties)
            if (world.Items.TryGetValue(retained.Item, out var item)
                && item.CustomProperties.TryGetValue(retained.Property, out var declared)
                && ItemPropertySnapshot.KindOf(declared) != retained.Kind)
                throw new AuthorReloadException($"item property '{retained.Item}:{retained.Property}' changed type");

        var events = Events.Where(gameEvent => gameEvent switch
        {
            FlagChanged changed => world.Flags.Contains(changed.Flag),
            VariableChanged changed => world.Variables.ContainsKey(changed.Variable),
            ExactVariableChanged changed => world.ExactVariables.ContainsKey(changed.Variable),
            TextVariableChanged changed => world.TextVariables.ContainsKey(changed.Variable),
            StandingChanged changed => world.Factions.ContainsKey(changed.Faction),
            StatChanged changed => world.Characters.ContainsKey(changed.Character)
                && world.Ruleset.StatsById.ContainsKey(changed.Stat),
            ExactStatChanged changed => world.Characters.ContainsKey(changed.Character)
                && world.Ruleset.StatsById.ContainsKey(changed.Stat),
            ItemsGranted changed => world.Items.ContainsKey(changed.Item),
            ItemsRemoved changed => world.Items.ContainsKey(changed.Item),
            ExactItemsGranted changed => world.Items.ContainsKey(changed.Item),
            ExactItemsRemoved changed => world.Items.ContainsKey(changed.Item),
            ItemPropertyChanged changed => world.Items.TryGetValue(changed.Item, out var item)
                && item.CustomProperties.TryGetValue(changed.Property, out var value)
                && ItemPropertySnapshot.KindOf(value) == changed.Kind,
            ItemDefinitionPropertyChanged changed => world.TalemarkVersion == 2
                && world.Items.TryGetValue(changed.Item, out var definition)
                && definition.CustomProperties.TryGetValue(changed.Property, out var declared)
                && ItemPropertySnapshot.KindOf(declared) == changed.Kind,
            ItemNameChanged changed => world.TalemarkVersion == 2
                && world.Items.ContainsKey(changed.Item),
            ItemGroupsRestored changed => world.TalemarkVersion == 2
                && world.Items.TryGetValue(changed.Item, out var grouped)
                && (!grouped.Divisible || changed.Groups.Count <= 1)
                && changed.Groups.All(group => group.Properties.All(property =>
                    !grouped.CustomProperties.TryGetValue(property.Key, out var declared)
                    || ItemPropertySnapshot.KindOf(declared) == property.Kind)),
            LevelChanged => world.Ruleset.LevelingRule is { } leveling
                && world.Ruleset.StatsById.ContainsKey(leveling.LevelStat),
            _ => true,
        }).Concat(retainedProperties.Where(changed => world.TalemarkVersion == 2
            && world.Items.TryGetValue(changed.Item, out var item)
            && item.CustomProperties.ContainsKey(changed.Property))).ToList();
        if (world.TalemarkVersion == 2 && _story.World.TalemarkVersion == 2)
        {
            foreach (var (id, previous) in _story.World.Items)
            {
                if (!world.Items.TryGetValue(id, out var current) || previous.Divisible != current.Divisible
                    || previous.CustomProperties.Keys.ToHashSet(StringComparer.Ordinal)
                        .SetEquals(current.CustomProperties.Keys))
                    continue;
                foreach (var character in world.Characters.Keys)
                {
                    var groups = State.GetItemGroups(character, id);
                    if (groups.Count > 0)
                        events.Add(new ItemGroupsRestored(character, id,
                            Array.AsReadOnly(groups.Select(group => new ItemGroupSnapshot(
                                group.Quantity.ToCanonicalString(),
                                Array.AsReadOnly(group.Properties.OrderBy(property => property.Key, StringComparer.Ordinal)
                                    .Select(property => ItemPropertySnapshot.From(property.Key, property.Value)).ToArray()),
                                group.Name)).ToArray())));
                }
            }
        }
        var stillRetained = retainedProperties.Where(changed => world.TalemarkVersion != 2
            || !world.Items.TryGetValue(changed.Item, out var item)
            || !item.CustomProperties.ContainsKey(changed.Property)).ToArray();
        return new(Scene, Seed, events.AsReadOnly(), _triggerEdges, PendingNotes,
            setup, _character, _entryCommands, _decisions, Array.AsReadOnly(stillRetained));
    }

    internal void VerifyPlayedChoice(int index, AuthorPlayedChoice choice)
    {
        var matchesReplayIdentity = index < _playedChoices.Length
            && SameReplayIdentity(_playedChoices[index].Choice.ReplayIdentity, choice.Choice.ReplayIdentity);
        AuthorReloadComparison.Require(index < _playedChoices.Length
            && _playedChoices[index].Scene.Id == choice.Scene.Id
            && _playedChoices[index].Choice.Key == choice.Choice.Key
            && matchesReplayIdentity
            && _playedChoices[index].Storylet?.Id == choice.Storylet?.Id,
            $"previously consumed scene/choice meaning changed at '{choice.Scene.Id}'");
    }

    internal void VerifyEntryReplay(int index, SceneId scene, IReadOnlyList<AuthorEntryReplayStep> replay)
    {
        if (index < _entryReplay.Length)
        {
            var expected = _entryReplay[index];
            AuthorReloadComparison.Require(expected.Scene == scene && SameEntryReplay(expected.Steps, replay),
                $"previously entered scene meaning changed at '{scene}'");
            return;
        }

        AuthorReloadComparison.Require(index == _entryReplay.Length && scene == Scene,
            $"the replay no longer reaches the displayed scene '{Scene}'");
    }

    internal void VerifyEntryReplayCount(int count) =>
        AuthorReloadComparison.Require(count == _entryReplay.Length + 1,
            "the replay no longer follows the same scene-entry history");

    private static bool SameEntryReplay(IReadOnlyList<AuthorEntryReplayStep> left,
        IReadOnlyList<AuthorEntryReplayStep> right) =>
        left.Count == right.Count && left.Zip(right).All(pair =>
            pair.First.Kind == pair.Second.Kind
            && AuthorReloadComparison.Equal(pair.First.Value, pair.Second.Value));

    private static bool SameReplayIdentity(ReadOnlyMemory<byte>? left, ReadOnlyMemory<byte>? right)
    {
        if (left is not { } leftIdentity || right is not { } rightIdentity)
        {
            return left is null && right is null;
        }

        return leftIdentity.Span.SequenceEqual(rightIdentity.Span);
    }

    internal void VerifyBoundary(SceneEntryBoundary boundary, IReadOnlyList<GameEvent> events)
    {
        AuthorReloadComparison.Require(boundary.Scene == Scene && boundary.EventCount == Events.Count
            && AuthorReloadComparison.Equal(Events, events), "pre-entry history/state or RNG position diverged");
        AuthorReloadComparison.Require(AuthorReloadComparison.Equal(_triggerEdges, boundary.TriggerEdges),
            "pre-entry trigger-edge memory diverged");
        AuthorReloadComparison.Require(AuthorReloadComparison.Equal(PendingNotes, boundary.Pending),
            "pre-entry pending consequences diverged");
    }
}

internal sealed record AuthorContinuation(SceneId Scene, ulong Seed, IReadOnlyList<GameEvent> Events,
    IReadOnlyList<string> TriggerEdges, IReadOnlyList<RenderedBlock> PendingNotes, AuthorSetup Setup,
    CharacterSelection? Character, IReadOnlyList<AuthorCommand> EntryCommands, IReadOnlyList<RuleDecision> Decisions,
    IReadOnlyList<ItemDefinitionPropertyChanged> RetainedItemDefinitionProperties);

internal sealed record AuthorEntryReplayStep(string Kind, object? Value);
internal sealed record AuthorSceneEntryReplay(SceneId Scene, IReadOnlyList<AuthorEntryReplayStep> Steps);

internal sealed record AuthorPlayedChoice(SceneDefinition Scene, ChoiceView Choice,
    AuthorStoryletChoice? Storylet)
{
    public static AuthorPlayedChoice Capture(StoryDefinition story, SceneDefinition scene, ChoiceView choice)
    {
        AuthorStoryletChoice? selected = null;
        if (choice.Key.StartsWith(StorySession.StoryletKeyPrefix, StringComparison.Ordinal))
        {
            var target = story.GetScene(new(choice.Key[StorySession.StoryletKeyPrefix.Length..]));
            selected = new(target.Id);
        }
        return new(scene, choice, selected);
    }
}

internal sealed record AuthorStoryletChoice(SceneId Id);

internal sealed class AuthorStateView(GameState state) : IGameStateView
{
    public WorldDefinition World => state.World;
    public Ruleset Ruleset => state.Ruleset;
    public ulong Seed => state.Seed;
    public int RollCount => state.RollCount;
    public SceneId? CurrentScene => state.CurrentScene;
    public bool IsEnded => state.IsEnded;
    public bool HasCharacter(EntityId id) => state.HasCharacter(id);
    public CharacterDefinition GetCharacterDefinition(EntityId id) => state.GetCharacterDefinition(id);
    public int GetBaseStat(EntityId character, StatId stat) => state.GetBaseStat(character, stat);
    public int GetStat(EntityId character, StatId stat) => state.GetStat(character, stat);
    public ExactNumber GetExactBaseStat(EntityId character, StatId stat) => state.GetExactBaseStat(character, stat);
    public ExactNumber GetExactStat(EntityId character, StatId stat) => state.GetExactStat(character, stat);
    public int GetItemCount(EntityId character, ItemId item) => state.GetItemCount(character, item);
    public ExactNumber GetExactItemCount(EntityId character, ItemId item) => state.GetExactItemCount(character, item);
    public IEnumerable<KeyValuePair<ItemId, int>> GetInventory(EntityId character) => state.GetInventory(character);
    public IEnumerable<KeyValuePair<ItemId, ExactNumber>> GetExactInventory(EntityId character) => state.GetExactInventory(character);
    public IReadOnlyList<HeldItemGroup> GetItemGroups(EntityId character, ItemId item) =>
        state.GetItemGroups(character, item);
    public string GetItemName(EntityId character, ItemId item) => state.GetItemName(character, item);
    public ItemPropertyValue GetItemDefinitionProperty(ItemId item, string property) =>
        state.GetItemDefinitionProperty(item, property);
    public IReadOnlyDictionary<string, ItemPropertyValue> GetItemDefinitionOverrides(ItemId item) =>
        state.GetItemDefinitionOverrides(item);
    public ItemPropertyValue GetItemProperty(EntityId character, ItemId item, string property) =>
        state.GetItemProperty(character, item, property);
    public int GetStanding(FactionId faction) => state.GetStanding(faction);
    public bool GetFlag(FlagId flag) => state.GetFlag(flag);
    public int GetVariable(VarId variable) => state.GetVariable(variable);
    public ExactNumber GetExactVariable(VarId variable) => state.GetExactVariable(variable);
    public string GetTextVariable(VarId variable) => state.GetTextVariable(variable);
    public int VisitCount(SceneId scene) => state.VisitCount(scene);
    public bool HasFiredTrigger(string triggerId) => state.HasFiredTrigger(triggerId);
}
