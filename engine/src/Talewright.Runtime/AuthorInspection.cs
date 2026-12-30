using Talewright.Core.Events;
using Talewright.Core;
using Talewright.Core.Identity;
using Talewright.Core.State;
using Talewright.Core.World;
using Talewright.Rules.Diagnostics;
using Talewright.Talemark.Model;
using Talewright.Talemark.Analysis;
using System.Text.Json.Serialization;

namespace Talewright.Runtime;

public sealed record AuthorStatInspection(StatId Id, string Name, int BaseValue, int EffectiveValue)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExactBaseValue { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExactEffectiveValue { get; init; }
}
public sealed record AuthorEventInspection(int Offset, GameEvent Event);
public sealed record AuthorItemInspection(ItemId Id, string Name, int Quantity)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExactQuantity { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ItemGroupSnapshot>? Groups { get; init; }
}
public sealed record AuthorCharacterInspection(EntityId Id, string FirstName, string LastName, Pronouns Pronouns,
    IReadOnlyList<AuthorStatInspection> Stats, IReadOnlyList<AuthorItemInspection> Inventory);
public sealed record AuthorFactionInspection(FactionId Id, string Name, int Standing, string? Tier);
public sealed record AuthorSceneInspection(SceneId Id, string? Title, int Visits);
public sealed record AuthorTriggerInspection(string Id, bool HasFired);
public sealed record AuthorItemDefinitionInspection(ItemId Item, ItemPropertySnapshot Property);

/// <summary>
/// A stable read-only author snapshot. Decisions describe past evaluations at event offsets,
/// not hypothetical evaluations against the snapshot's final state.
/// </summary>
public sealed class AuthorInspection
{
    private readonly IReadOnlyDictionary<(SceneId Scene, string Step), SourceRange> _stepSources;
    private readonly IReadOnlyDictionary<(SceneId Scene, string Choice), SourceRange> _choiceSources;

    internal AuthorInspection(StoryDefinition story, IGameStateView state, IReadOnlyList<GameEvent> events,
        IReadOnlyList<RuleDecision> decisions, bool decisionsCaptured)
    {
        _stepSources = story.Scenes.SelectMany(scene => SceneSteps.Walk(scene.Steps)
            .Select(step => (Key: (scene.Id, step.Id), step.Source))).ToDictionary(step => step.Key, step => step.Source);
        _choiceSources = story.Scenes.SelectMany(scene => SceneSteps.Walk(scene.Steps).OfType<ChoiceStep>()
            .Select(step => (Key: (scene.Id, step.Choice.Key), step.Source)))
            .ToDictionary(step => step.Key, step => step.Source);
        Seed = state.Seed;
        TalemarkVersion = story.TalemarkVersion;
        RollCount = state.RollCount;
        CurrentScene = state.CurrentScene;
        IsEnded = state.IsEnded;
        DecisionsCaptured = decisionsCaptured;
        var eventState = GameState.CreateInitial(story.World, state.Seed);
        EventEntries = VisibleEvents(story, eventState, events);
        Events = Array.AsReadOnly(EventEntries.Select(entry => entry.Event).ToArray());
        Decisions = decisions;
        Characters = Array.AsReadOnly(story.World.Characters.Keys.Select(id =>
        {
            var identity = state.GetCharacterDefinition(id);
            var stats = story.World.Ruleset.Stats.Where(stat => story.IsStatVisible(stat.Id, state))
                .Select(stat => new AuthorStatInspection(stat.Id, stat.Name,
                state.GetBaseStat(id, stat.Id), state.GetStat(id, stat.Id))
                {
                    ExactBaseValue = state.GetExactBaseStat(id, stat.Id).ToCanonicalString(),
                    ExactEffectiveValue = state.GetExactStat(id, stat.Id).ToCanonicalString(),
                }).ToArray();
            var inventory = state.GetExactInventory(id).Select(item => new AuthorItemInspection(item.Key,
                story.World.Items[item.Key].Name, item.Value.ToInt32RoundedAwayFromZero())
            {
                ExactQuantity = item.Value.ToCanonicalString(),
                Groups = Array.AsReadOnly(state.GetItemGroups(id, item.Key).Select(group => new ItemGroupSnapshot(
                        group.Quantity.ToCanonicalString(),
                        Array.AsReadOnly(group.Properties.Select(property =>
                            ItemPropertySnapshot.From(property.Key, property.Value)).ToArray()), group.Name)).ToArray()),
            }).ToArray();
            return new AuthorCharacterInspection(id, identity.FirstName, identity.LastName, identity.Pronouns,
                Array.AsReadOnly(stats), Array.AsReadOnly(inventory));
        }).ToArray());
        Factions = Array.AsReadOnly(story.World.Factions.Values.Select(faction =>
        {
            var standing = state.GetStanding(faction.Id);
            return new AuthorFactionInspection(faction.Id, faction.Name, standing, state.Ruleset.TierFor(standing)?.Name);
        }).ToArray());
        Flags = Array.AsReadOnly(story.World.Flags.OrderBy(id => id.Value, StringComparer.Ordinal)
            .Select(id => new KeyValuePair<FlagId, bool>(id, state.GetFlag(id))).ToArray());
        Variables = Array.AsReadOnly(story.World.Variables.Keys.OrderBy(id => id.Value, StringComparer.Ordinal)
            .Select(id => new KeyValuePair<VarId, int>(id, state.GetVariable(id))).ToArray());
        ExactVariables = Array.AsReadOnly(story.World.ExactVariables.Keys
            .OrderBy(id => id.Value, StringComparer.Ordinal)
            .Select(id => new KeyValuePair<VarId, ExactNumber>(id, state.GetExactVariable(id))).ToArray());
        TextVariables = Array.AsReadOnly(story.World.TextVariables.Keys.OrderBy(id => id.Value, StringComparer.Ordinal)
            .Select(id => new KeyValuePair<VarId, string>(id, state.GetTextVariable(id))).ToArray());
        ItemDefinitionProperties = Array.AsReadOnly(story.World.Items.Values
            .OrderBy(item => item.Id.Value, StringComparer.Ordinal)
            .SelectMany(item => item.CustomProperties.Keys.Order(StringComparer.Ordinal)
                .Select(key => new AuthorItemDefinitionInspection(item.Id,
                    ItemPropertySnapshot.From(key, state.GetItemDefinitionProperty(item.Id, key))))).ToArray());
        Scenes = Array.AsReadOnly(story.Scenes.Select(scene =>
            new AuthorSceneInspection(scene.Id, scene.Title, state.VisitCount(scene.Id))).ToArray());
        Triggers = Array.AsReadOnly(story.Triggers.Select(trigger =>
            new AuthorTriggerInspection(trigger.Id, state.HasFiredTrigger(trigger.Id))).ToArray());
    }

    public ulong Seed { get; }
    public int TalemarkVersion { get; }
    public int RollCount { get; }
    public SceneId? CurrentScene { get; }
    public bool IsEnded { get; }
    public bool DecisionsCaptured { get; }
    public IReadOnlyList<GameEvent> Events { get; }
    /// <summary>Visible event disclosures paired with their original zero-based event offsets.</summary>
    public IReadOnlyList<AuthorEventInspection> EventEntries { get; }
    public IReadOnlyList<RuleDecision> Decisions { get; }
    public IReadOnlyList<AuthorCharacterInspection> Characters { get; }
    public IReadOnlyList<AuthorFactionInspection> Factions { get; }
    public IReadOnlyList<KeyValuePair<FlagId, bool>> Flags { get; }
    public IReadOnlyList<KeyValuePair<VarId, int>> Variables { get; }
    public IReadOnlyList<KeyValuePair<VarId, ExactNumber>> ExactVariables { get; }
    public IReadOnlyList<KeyValuePair<VarId, string>> TextVariables { get; }
    public IReadOnlyList<AuthorItemDefinitionInspection> ItemDefinitionProperties { get; }
    public IReadOnlyList<AuthorSceneInspection> Scenes { get; }
    public IReadOnlyList<AuthorTriggerInspection> Triggers { get; }

    public SourceRange? SourceFor(RuleDecision decision)
    {
        if (decision.Scene is not { } scene)
            return null;

        var subject = WithoutLoopPasses(decision.Subject);
        if (_stepSources.TryGetValue((scene, subject), out var source))
            return source;

        var keyEnd = subject.IndexOf(':');
        return keyEnd > 0
            ? _choiceSources.GetValueOrDefault((scene, subject[..keyEnd]))
            : null;
    }

    private static string WithoutLoopPasses(string subject)
    {
        while (subject.Length > 2 && subject[^1] == ']')
        {
            var open = subject.LastIndexOf('[', subject.Length - 2);
            if (open < 0 || open == subject.Length - 2)
                break;
            var numeric = true;
            for (var index = open + 1; index < subject.Length - 1; index++)
            {
                if (subject[index] is < '0' or > '9')
                {
                    numeric = false;
                    break;
                }
            }
            if (!numeric)
                break;
            subject = subject[..open];
        }
        return subject;
    }

    public IEnumerable<RuleDecision> FindDecisions(string query = "", DecisionKind? kind = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        return Decisions.Where(decision => (kind is null || decision.Kind == kind) &&
            (decision.Subject.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             (decision.Scene?.Value.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)));
    }

    public IEnumerable<AuthorCharacterInspection> FindCharacters(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return Characters.Where(character => character.Id.Value.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            character.FirstName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            character.LastName.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    internal static IReadOnlyList<AuthorEventInspection> VisibleEvents(StoryDefinition story, GameState state,
        IReadOnlyList<GameEvent> events)
    {
        var visible = new List<AuthorEventInspection>();
        for (var offset = 0; offset < events.Count; offset++)
        {
            var gameEvent = events[offset];
            if (StatDisclosureVisibility.IsVisible(story, gameEvent, state))
            {
                visible.Add(new AuthorEventInspection(offset, gameEvent));
            }
            state.Apply(gameEvent);
        }

        return Array.AsReadOnly(visible.ToArray());
    }
}
