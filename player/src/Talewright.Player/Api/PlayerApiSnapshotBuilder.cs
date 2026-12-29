using System.Numerics;
using System.Text.Json.Serialization;
using Talewright.Core;
using Talewright.Core.Identity;
using Talewright.Core.State;
using Talewright.Core.World;
using Talewright.Narrative.Rendering;
using Talewright.Narrative.Templates;
using Talewright.Runtime;
using Talewright.Talemark.Model;

namespace Talewright.Player.Api;

internal sealed class PlayerApiSnapshotBuilder
{
    public PlayerApiSnapshot Build(StoryDefinition story, IGameStateView state, StoryFrame? frame, int revision)
    {
        ArgumentNullException.ThrowIfNull(story);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentOutOfRangeException.ThrowIfNegative(revision);

        var characters = story.World.Characters.Keys
            .OrderBy(id => id.Value, StringComparer.Ordinal)
            .Select(id => BuildCharacter(state, id))
            .ToArray();
        var inventories = characters.ToDictionary(
            character => character.Id,
            character => (IReadOnlyList<PlayerApiInventoryGroup>)BuildInventory(state, new EntityId(character.Id)),
            StringComparer.Ordinal);

        return new PlayerApiSnapshot(
            new PlayerApiMeta(story.Id, story.Version, state.CurrentScene?.Value, state.IsEnded, revision),
            characters,
            inventories,
            BuildState(story, state),
            frame is null ? null : BuildFrame(frame));
    }

    private static PlayerApiCharacter BuildCharacter(IGameStateView state, EntityId id)
    {
        var character = state.GetCharacterDefinition(id);
        var stats = new Dictionary<string, PlayerApiCharacterStat>(StringComparer.Ordinal);
        foreach (var stat in state.Ruleset.Stats)
        {
            stats.Add(stat.Id.Value, new(
                ToApiNumber(state.GetExactBaseStat(id, stat.Id)),
                ToApiNumber(state.GetExactStat(id, stat.Id))));
        }

        return new(id.Value, character.FirstName, character.LastName,
            new(character.Pronouns.Subject, character.Pronouns.Object, character.Pronouns.Possessive,
                character.Pronouns.PossessivePronoun, character.Pronouns.Reflexive,
                character.Pronouns.Agreement.ToString().ToLowerInvariant()),
            stats);
    }

    private static IReadOnlyList<PlayerApiInventoryGroup> BuildInventory(IGameStateView state, EntityId character)
    {
        var groups = new List<PlayerApiInventoryGroup>();
        foreach (var reference in state.GetHeldItems(character))
        {
            if (!state.World.Items.TryGetValue(reference.Item, out var definition))
                throw new InvalidOperationException($"Held item '{reference.Item}' has no world definition.");

            var itemGroups = state.GetItemGroups(character, reference.Item);
            var groupIndex = reference.FindGroup(itemGroups, definition.Name);
            if (groupIndex < 0)
                throw new InvalidOperationException($"Held item group '{reference.Item}' is no longer present.");

            var group = itemGroups[groupIndex];
            groups.Add(new(
                reference.Item.Value,
                ToApiNumber(group.Quantity),
                group.Name,
                ToApiProperties(group.Properties),
                ToApiProperties(definition.CustomProperties),
                ToApiProperties(state.GetItemDefinitionOverrides(reference.Item)),
                new(definition.Stowable, definition.Divisible, definition.Uncountable)));
        }
        return groups;
    }

    private static PlayerApiState BuildState(StoryDefinition story, IGameStateView state)
    {
        var flags = story.World.Flags
            .OrderBy(id => id.Value, StringComparer.Ordinal)
            .ToDictionary(id => id.Value, state.GetFlag, StringComparer.Ordinal);
        var variables = story.World.ExactVariables.Keys
            .OrderBy(id => id.Value, StringComparer.Ordinal)
            .ToDictionary(id => id.Value, id => ToApiNumber(state.GetExactVariable(id)), StringComparer.Ordinal);
        var itemVariables = story.ItemVariables
            .OrderBy(id => id.Value, StringComparer.Ordinal)
            .ToDictionary(id => id.Value, id => BuildItemReference(state, id), StringComparer.Ordinal);
        var itemVariableIds = story.ItemVariables.Select(id => id.Value).ToHashSet(StringComparer.Ordinal);
        var textVariables = story.World.TextVariables.Keys
            .Where(id => !itemVariableIds.Contains(id.Value))
            .OrderBy(id => id.Value, StringComparer.Ordinal)
            .ToDictionary(id => id.Value, state.GetTextVariable, StringComparer.Ordinal);
        var factions = story.World.Factions.Keys
            .OrderBy(id => id.Value, StringComparer.Ordinal)
            .ToDictionary(id => id.Value, id =>
            {
                var standing = state.GetStanding(id);
                var tier = state.Ruleset.TierFor(standing);
                return new PlayerApiFaction(standing, tier is null
                    ? null
                    : new(tier.Id, tier.Name, tier.Minimum));
            }, StringComparer.Ordinal);
        var sceneVisits = story.Scenes.ToDictionary(
            scene => scene.Id.Value,
            scene => state.VisitCount(scene.Id),
            StringComparer.Ordinal);

        return new(flags, variables, textVariables, itemVariables, factions, sceneVisits);
    }

    private static PlayerApiItemReference? BuildItemReference(IGameStateView state, VarId variable)
    {
        var encoded = state.GetTextVariable(variable);
        if (encoded.Length == 0)
            return null;
        if (!ItemReference.TryDecode(encoded, out var reference))
            throw new InvalidDataException($"Item variable '{variable}' contains an invalid item reference.");

        var properties = reference.Properties.ToDictionary(
            property => property.Key,
            property => ToApiProperty(property.ToValue()),
            StringComparer.Ordinal);
        return new(reference.Item.Value, reference.Holder?.Value, reference.Name, properties);
    }

    private static PlayerApiFrame BuildFrame(StoryFrame frame) =>
        new(frame.Scene?.Value, frame.Title,
            frame.Document.Blocks.Select(BuildBlock).ToArray(),
            frame.Choices.Select(choice => new PlayerApiChoice(
                choice.Key, choice.Text, choice.Label.Select(BuildInline).ToArray())).ToArray(),
            frame.Menu.Select(entry => new PlayerApiMenuEntry(
                entry.Number, entry.Key, entry.Text, entry.IsAvailable,
                entry.Label.Select(BuildInline).ToArray())).ToArray(),
            frame.IsEnded, frame.ContinuesPrevious, frame.ClearsPrevious);

    private static PlayerApiRenderedBlock BuildBlock(RenderedBlock block) => block switch
    {
        RenderedParagraph paragraph =>
            new PlayerApiParagraph(paragraph.Inlines.Select(BuildInline).ToArray()),
        RenderedBlankLine => new PlayerApiBlankLine(),
        RenderedSpeech speech => new PlayerApiSpeech(
            speech.Speaker.Value, speech.SpeakerName,
            speech.Paragraphs.Select(paragraph => (IReadOnlyList<PlayerApiRenderedInline>)
                paragraph.Select(BuildInline).ToArray()).ToArray()),
        RenderedNote note => new PlayerApiNote(NoteKindName(note.Kind), note.Text),
        _ => throw new ArgumentOutOfRangeException(nameof(block), block, "Unknown rendered block."),
    };

    private static PlayerApiRenderedInline BuildInline(RenderedInline inline) => inline switch
    {
        RenderedText text => new PlayerApiText(text.Text, BuildTextStyle(text.Style)),
        RenderedLineBreak => new PlayerApiLineBreak(),
        RenderedBlankLineInline => new PlayerApiBlankLineInline(),
        RenderedMedia media => new PlayerApiMedia(media.MediaId, media.AltText,
            BuildTextStyle(media.Style), media.Accessibility switch
            {
                MediaAccessibility.Descriptive => "descriptive",
                MediaAccessibility.Decorative => "decorative",
                _ => throw new ArgumentOutOfRangeException(nameof(media), media.Accessibility,
                    "Unknown media accessibility value."),
            }),
        _ => throw new ArgumentOutOfRangeException(nameof(inline), inline, "Unknown rendered inline."),
    };

    private static PlayerApiTextStyle BuildTextStyle(TextStyle style) => new(
        style.HasFlag(TextStyle.Strong),
        style.HasFlag(TextStyle.Emphasis),
        style.HasFlag(TextStyle.Code));

    private static string NoteKindName(NoteKind kind) => kind switch
    {
        NoteKind.Check => "check",
        NoteKind.Change => "change",
        NoteKind.Info => "info",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown rendered note kind."),
    };

    private static IReadOnlyDictionary<string, PlayerApiProperty> ToApiProperties(
        IReadOnlyDictionary<string, ItemPropertyValue> properties) =>
        properties.OrderBy(property => property.Key, StringComparer.Ordinal)
            .ToDictionary(property => property.Key, property => ToApiProperty(property.Value), StringComparer.Ordinal);

    private static PlayerApiProperty ToApiProperty(ItemPropertyValue value) => value switch
    {
        ItemPropertyValue.Number number => new("number", ToApiNumber(number.Value)),
        ItemPropertyValue.Boolean boolean => new("boolean", boolean.Value),
        ItemPropertyValue.Text text => new("text", text.Value),
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown item property value."),
    };

    private static PlayerApiNumber ToApiNumber(ExactNumber value)
    {
        var numerator = (double)value.Numerator;
        var denominator = (double)value.Denominator;
        var number = numerator / denominator;
        if (double.IsFinite(number))
            return new(value.ToCanonicalString(), number);

        var logMagnitude = BigInteger.Log(BigInteger.Abs(value.Numerator)) - BigInteger.Log(value.Denominator);
        var sign = value.Numerator.Sign;
        var maxLog = Math.Log(double.MaxValue);
        var minLog = Math.Log(double.Epsilon);
        var magnitude = logMagnitude >= maxLog
            ? double.MaxValue
            : logMagnitude <= minLog
                ? 0d
                : Math.Exp(logMagnitude);
        if (!double.IsFinite(magnitude))
            magnitude = double.MaxValue;
        return new(value.ToCanonicalString(), sign * magnitude);
    }
}

internal sealed record PlayerApiSnapshot(
    PlayerApiMeta Meta,
    IReadOnlyList<PlayerApiCharacter> Characters,
    IReadOnlyDictionary<string, IReadOnlyList<PlayerApiInventoryGroup>> Inventories,
    PlayerApiState State,
    PlayerApiFrame? Frame);

internal sealed record PlayerApiMeta(string StoryId, string StoryVersion, string? CurrentScene, bool IsEnded, int Revision);
internal sealed record PlayerApiNumber(string Exact, double Number);
internal sealed record PlayerApiPronouns(
    string Subject, string Object, string Possessive, string PossessivePronoun, string Reflexive, string Agreement);
internal sealed record PlayerApiCharacterStat(PlayerApiNumber Base, PlayerApiNumber Effective);
internal sealed record PlayerApiCharacter(
    string Id, string FirstName, string LastName, PlayerApiPronouns Pronouns,
    IReadOnlyDictionary<string, PlayerApiCharacterStat> Stats);
internal sealed record PlayerApiItemMetadata(bool Stowable, bool Divisible, bool Uncountable);
internal sealed record PlayerApiProperty(string Type, object Value);
internal sealed record PlayerApiInventoryGroup(
    string ItemId,
    PlayerApiNumber Count,
    string DisplayName,
    IReadOnlyDictionary<string, PlayerApiProperty> Properties,
    IReadOnlyDictionary<string, PlayerApiProperty> DeclaredProperties,
    IReadOnlyDictionary<string, PlayerApiProperty> DefinitionOverrides,
    PlayerApiItemMetadata Metadata);
internal sealed record PlayerApiItemReference(
    string Item, string? Holder, string? Name,
    IReadOnlyDictionary<string, PlayerApiProperty> Properties);
internal sealed record PlayerApiFaction(int Standing, PlayerApiReputationTier? Tier);
internal sealed record PlayerApiReputationTier(string Id, string Name, int Minimum);
internal sealed record PlayerApiState(
    IReadOnlyDictionary<string, bool> Flags,
    IReadOnlyDictionary<string, PlayerApiNumber> Vars,
    IReadOnlyDictionary<string, string> TextVars,
    IReadOnlyDictionary<string, PlayerApiItemReference?> ItemVars,
    IReadOnlyDictionary<string, PlayerApiFaction> Factions,
    IReadOnlyDictionary<string, int> SceneVisits);
internal sealed record PlayerApiChoice(string Key, string Text, IReadOnlyList<PlayerApiRenderedInline> Label);
internal sealed record PlayerApiMenuEntry(
    int Number, string Key, string Text, bool IsAvailable, IReadOnlyList<PlayerApiRenderedInline> Label);
internal sealed record PlayerApiFrame(
    string? Scene,
    string? Title,
    IReadOnlyList<PlayerApiRenderedBlock> Blocks,
    IReadOnlyList<PlayerApiChoice> Choices,
    IReadOnlyList<PlayerApiMenuEntry> Menu,
    bool IsEnded,
    bool ContinuesPrevious,
    bool ClearsPrevious);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(PlayerApiParagraph), "paragraph")]
[JsonDerivedType(typeof(PlayerApiBlankLine), "blankLine")]
[JsonDerivedType(typeof(PlayerApiSpeech), "speech")]
[JsonDerivedType(typeof(PlayerApiNote), "note")]
internal abstract record PlayerApiRenderedBlock;

internal sealed record PlayerApiParagraph(IReadOnlyList<PlayerApiRenderedInline> Inlines) : PlayerApiRenderedBlock;
internal sealed record PlayerApiBlankLine : PlayerApiRenderedBlock;
internal sealed record PlayerApiSpeech(
    string Speaker, string SpeakerName, IReadOnlyList<IReadOnlyList<PlayerApiRenderedInline>> Paragraphs)
    : PlayerApiRenderedBlock;
internal sealed record PlayerApiNote(string NoteKind, string Text) : PlayerApiRenderedBlock;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(PlayerApiText), "text")]
[JsonDerivedType(typeof(PlayerApiLineBreak), "lineBreak")]
[JsonDerivedType(typeof(PlayerApiBlankLineInline), "blankLine")]
[JsonDerivedType(typeof(PlayerApiMedia), "media")]
internal abstract record PlayerApiRenderedInline;

internal sealed record PlayerApiText(string Text, PlayerApiTextStyle Style) : PlayerApiRenderedInline;
internal sealed record PlayerApiLineBreak : PlayerApiRenderedInline;
internal sealed record PlayerApiBlankLineInline : PlayerApiRenderedInline;
internal sealed record PlayerApiMedia(
    string MediaId, string AltText, PlayerApiTextStyle Style, string Accessibility) : PlayerApiRenderedInline;
internal sealed record PlayerApiTextStyle(bool Strong, bool Emphasis, bool Code);
