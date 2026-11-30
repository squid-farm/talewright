using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using Talewright.Core.Events;
using Talewright.Core.State;
using Talewright.Rules.Checks;
using Talewright.Rulesets.Generic;
using Talewright.Talemark.Model;

namespace Talewright.Runtime;

/// <summary>
/// Owns the replay-evidence hash inputs stored in player saves. Type names and enum values are written as the frozen
/// tokens below, not taken from CLR names; event payloads use the author-scenario serializer and are pinned by
/// <c>ReplayEvidenceEncodingTests</c>. Change <see cref="Version"/> deliberately when the encoding must change.
/// </summary>
internal static class ReplayEvidence
{
    private const byte Version = 4;
    internal const int Length = 1 + 32;

    public static bool IsValid(byte[] evidence) => evidence.Length == Length && evidence[0] == Version;

    public static byte[] Encode(byte[] digest, int cursor)
    {
        var bound = Hash(writer =>
        {
            writer.WriteStringValue("cursor");
            writer.WriteBase64StringValue(digest);
            writer.WriteNumberValue(cursor);
        });
        var evidence = new byte[Length];
        evidence[0] = Version;
        bound.CopyTo(evidence, 1);
        return evidence;
    }

    public static bool Matches(byte[] evidence, byte[] digest, int cursor) =>
        IsValid(evidence) && CryptographicOperations.FixedTimeEquals(evidence, Encode(digest, cursor));

    public static byte[] InitialState(StoryDefinition story, IGameStateView state) =>
        Hash(writer => WriteInitialState(writer, story, state));

    private static void WriteInitialState(Utf8JsonWriter writer, StoryDefinition story, IGameStateView state)
    {
        writer.WriteStringValue("initial-state-v1");
        writer.WriteStringValue(Token(story.Randomness));
        writer.WriteStringValue(state.Ruleset.Id);
        WriteRuleset(writer, state);
        WriteWorldState(writer, state);
    }

    /// <summary>The bytes <see cref="InitialState"/> hashes; exposed so tests can pin them.</summary>
    internal static byte[] InitialStateInput(StoryDefinition story, IGameStateView state) =>
        Input(writer => WriteInitialState(writer, story, state));

    /// <summary>The bytes a recorded event contributes to evidence; exposed so tests can pin them.</summary>
    internal static byte[] EventInput(GameEvent gameEvent) => Input(writer => WriteTyped(writer, gameEvent));

    public static byte[] Start(StoryDefinition story, StorySession session, CharacterSelection? character,
        byte[] initialState) =>
        Hash(writer =>
        {
            writer.WriteStringValue("start");
            writer.WriteStringValue(story.Id);
            writer.WriteStringValue(story.ReplayCompatibilityId);
            writer.WriteNumberValue(session.Seed);
            WriteCharacter(writer, character);
            writer.WriteBase64StringValue(initialState);
            WriteEvents(writer, session.Events, 0);
        });

    public static byte[] Next(byte[] previous, StoryFrame frame, ReadOnlyMemory<byte> choiceIdentity,
        IReadOnlyList<GameEvent> events, int eventStart) =>
        Hash(writer => WriteNext(writer, previous, frame, choiceIdentity, events, eventStart));

    private static void WriteNext(Utf8JsonWriter writer, byte[] previous, StoryFrame frame,
        ReadOnlyMemory<byte> choiceIdentity, IReadOnlyList<GameEvent> events, int eventStart)
    {
        writer.WriteStringValue("choice");
        writer.WriteBase64StringValue(previous);
        writer.WriteStringValue(frame.Scene?.Value);
        writer.WriteBase64StringValue(choiceIdentity.Span);
        WriteEvents(writer, events, eventStart, choiceIdentity.Span);
    }

    internal sealed class HashContext : IDisposable
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly HashBufferWriter _buffer;
        private readonly Utf8JsonWriter _writer;

        public HashContext()
        {
            _buffer = new HashBufferWriter(_hash);
            _writer = new Utf8JsonWriter(_buffer);
        }

        public byte[] Next(byte[] previous, StoryFrame frame, ReadOnlyMemory<byte> choiceIdentity,
            IReadOnlyList<GameEvent> events, int eventStart)
        {
            _writer.WriteStartArray();
            WriteNext(_writer, previous, frame, choiceIdentity, events, eventStart);
            _writer.WriteEndArray();
            _writer.Flush();
            var digest = _hash.GetHashAndReset();
            _writer.Reset(_buffer);
            return digest;
        }

        public void Dispose()
        {
            _writer.Dispose();
            _hash.Dispose();
        }
    }

    internal static HashContext CreateHashContext() => new();

    internal static byte[] Next(HashContext context, byte[] previous, StoryFrame frame,
        ReadOnlyMemory<byte> choiceIdentity, IReadOnlyList<GameEvent> events, int eventStart) =>
        context.Next(previous, frame, choiceIdentity, events, eventStart);

    private static byte[] Hash(Action<Utf8JsonWriter> write)
    {
        using var hash = SHA256.Create();
        using var stream = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write);
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();
            write(writer);
            writer.WriteEndArray();
        }
        stream.FlushFinalBlock();
        return hash.Hash ?? throw new InvalidOperationException("Replay evidence could not be calculated.");
    }

    private sealed class HashBufferWriter(IncrementalHash hash) : IBufferWriter<byte>
    {
        private byte[] _buffer = new byte[256];

        public void Advance(int count)
        {
            if ((uint)count > (uint)_buffer.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(count));
            }
            if (count > 0)
            {
                hash.AppendData(_buffer.AsSpan(0, count));
            }
        }

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            EnsureCapacity(sizeHint);
            return _buffer;
        }

        public Span<byte> GetSpan(int sizeHint = 0)
        {
            EnsureCapacity(sizeHint);
            return _buffer;
        }

        private void EnsureCapacity(int sizeHint)
        {
            if (sizeHint < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(sizeHint));
            }
            if (sizeHint > _buffer.Length)
            {
                Array.Resize(ref _buffer, sizeHint);
            }
        }
    }

    private static byte[] Input(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            write(writer);
            writer.WriteEndArray();
        }
        return buffer.WrittenSpan.ToArray();
    }

    private static void WriteCharacter(Utf8JsonWriter writer, CharacterSelection? character)
    {
        if (character is null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteStartArray();
        writer.WriteStringValue(character.FirstName);
        writer.WriteStringValue(character.LastName);
        writer.WriteStringValue(character.Pronouns);
        writer.WriteStringValue(character.Preset);
        writer.WriteStartArray();
        foreach (var (id, value) in character.Stats.OrderBy(stat => stat.Key, StringComparer.Ordinal))
        {
            writer.WriteStartArray();
            writer.WriteStringValue(id);
            writer.WriteNumberValue(value);
            writer.WriteEndArray();
        }
        writer.WriteEndArray();
        writer.WriteEndArray();
    }

    private static void WriteRuleset(Utf8JsonWriter writer, IGameStateView state)
    {
        writer.WriteStartArray();
        foreach (var stat in state.Ruleset.Stats.OrderBy(stat => stat.Id.Value, StringComparer.Ordinal))
        {
            writer.WriteStartArray();
            writer.WriteStringValue(stat.Id.Value);
            writer.WriteNumberValue(stat.Min);
            writer.WriteNumberValue(stat.Max);
            writer.WriteNumberValue(stat.Default);
            writer.WriteStringValue(stat.GoverningAttribute?.Value);
            if (state.World.TalemarkVersion == 2)
            {
                writer.WriteStringValue(stat.Category switch
                {
                    Talewright.Core.Rulesets.StatCategory.Attribute => "attribute",
                    Talewright.Core.Rulesets.StatCategory.Skill => "skill",
                    Talewright.Core.Rulesets.StatCategory.Resource => "resource",
                    Talewright.Core.Rulesets.StatCategory.Progression => "progression",
                    Talewright.Core.Rulesets.StatCategory.Custom => "custom",
                    _ => throw new NotSupportedException($"Unsupported stat category {stat.Category}."),
                });
                writer.WriteStringValue((stat.ExactMin ?? stat.Min).ToCanonicalString());
                writer.WriteStringValue((stat.ExactMax ?? stat.Max).ToCanonicalString());
                writer.WriteStringValue((stat.ExactDefault ?? stat.Default).ToCanonicalString());
            }
            writer.WriteEndArray();
        }
        writer.WriteEndArray();

        writer.WriteStartArray();
        foreach (var tier in state.Ruleset.Tiers)
        {
            writer.WriteStartArray();
            writer.WriteStringValue(tier.Id);
            writer.WriteNumberValue(tier.Minimum);
            writer.WriteEndArray();
        }
        writer.WriteEndArray();

        writer.WriteStringValue(RuleToken(state.Ruleset.SkillCheckRule));
        writer.WriteNumberValue(state.Ruleset.SkillCheckRule?.DieSides ?? 0);
        writer.WriteStringValue(RuleToken(state.Ruleset.LevelingRule));
        writer.WriteStringValue(state.Ruleset.LevelingRule?.LevelStat.Value);
        writer.WriteStartArray();
        foreach (var modifier in state.Ruleset.Modifiers)
        {
            writer.WriteStringValue(RuleToken(modifier));
        }
        writer.WriteEndArray();
    }

    private static void WriteWorldState(Utf8JsonWriter writer, IGameStateView state)
    {
        writer.WriteStartArray();
        foreach (var id in state.World.Characters.Keys.OrderBy(id => id.Value, StringComparer.Ordinal))
        {
            writer.WriteStartArray();
            writer.WriteStringValue(id.Value);
            foreach (var stat in state.Ruleset.Stats.OrderBy(stat => stat.Id.Value, StringComparer.Ordinal))
            {
                writer.WriteStartArray();
                writer.WriteStringValue(stat.Id.Value);
                if (state.World.TalemarkVersion == 1)
                {
                    writer.WriteNumberValue(state.GetBaseStat(id, stat.Id));
                    writer.WriteNumberValue(state.GetStat(id, stat.Id));
                }
                else
                {
                    writer.WriteStringValue(state.GetExactBaseStat(id, stat.Id).ToCanonicalString());
                    writer.WriteStringValue(state.GetExactStat(id, stat.Id).ToCanonicalString());
                }
                writer.WriteEndArray();
            }
            writer.WriteStartArray();
            foreach (var item in state.World.Items.Keys.OrderBy(item => item.Value, StringComparer.Ordinal))
            {
                writer.WriteStartArray();
                writer.WriteStringValue(item.Value);
                if (state.World.TalemarkVersion == 1)
                    writer.WriteNumberValue(state.GetItemCount(id, item));
                else
                    writer.WriteStringValue(state.GetExactItemCount(id, item).ToCanonicalString());
                writer.WriteEndArray();
            }
            writer.WriteEndArray();
            writer.WriteEndArray();
        }
        writer.WriteEndArray();

        writer.WriteStartArray();
        foreach (var (id, item) in state.World.Items.OrderBy(entry => entry.Key.Value, StringComparer.Ordinal))
        {
            writer.WriteStartArray();
            writer.WriteStringValue(id.Value);
            if (state.World.TalemarkVersion == 2)
                writer.WriteBooleanValue(item.Divisible);
            var modifierStats = state.World.TalemarkVersion == 1
                ? item.Modifiers.Keys
                : item.Modifiers.Keys.Concat(item.ExactModifiers?.Keys ?? []).Distinct();
            foreach (var stat in modifierStats.OrderBy(id => id.Value, StringComparer.Ordinal))
            {
                writer.WriteStartArray();
                writer.WriteStringValue(stat.Value);
                var modifier = item.Modifiers.GetValueOrDefault(stat);
                writer.WriteNumberValue(modifier);
                if (state.World.TalemarkVersion == 2)
                    writer.WriteStringValue((item.ExactModifiers is not null && item.ExactModifiers.TryGetValue(stat, out var exact)
                        ? exact : modifier).ToCanonicalString());
                writer.WriteEndArray();
            }
            writer.WriteEndArray();
        }
        writer.WriteEndArray();

        writer.WriteStartArray();
        foreach (var faction in state.World.Factions.Keys.OrderBy(id => id.Value, StringComparer.Ordinal))
        {
            writer.WriteStartArray();
            writer.WriteStringValue(faction.Value);
            writer.WriteNumberValue(state.GetStanding(faction));
            writer.WriteEndArray();
        }
        writer.WriteEndArray();

        writer.WriteStartArray();
        foreach (var flag in state.World.Flags.OrderBy(id => id.Value, StringComparer.Ordinal))
        {
            writer.WriteStartArray();
            writer.WriteStringValue(flag.Value);
            writer.WriteBooleanValue(state.GetFlag(flag));
            writer.WriteEndArray();
        }
        writer.WriteEndArray();

        writer.WriteStartArray();
        foreach (var variable in state.World.Variables.Keys.OrderBy(id => id.Value, StringComparer.Ordinal))
        {
            writer.WriteStartArray();
            writer.WriteStringValue(variable.Value);
            if (state.World.TalemarkVersion == 1)
            {
                writer.WriteNumberValue(state.GetVariable(variable));
            }
            else
            {
                writer.WriteStringValue(state.GetExactVariable(variable).ToCanonicalString());
            }
            writer.WriteEndArray();
        }
        writer.WriteEndArray();

        writer.WriteStartArray();
        foreach (var variable in state.World.TextVariables.Keys.OrderBy(id => id.Value, StringComparer.Ordinal))
        {
            writer.WriteStartArray();
            writer.WriteStringValue(variable.Value);
            writer.WriteStringValue(state.GetTextVariable(variable));
            writer.WriteEndArray();
        }
        writer.WriteEndArray();

        if (state.World.TalemarkVersion != 2)
            return;
        var overrides = state.World.Items.Keys.OrderBy(id => id.Value, StringComparer.Ordinal)
            .Select(id => (Item: id, Properties: state.GetItemDefinitionOverrides(id)))
            .Where(item => item.Properties.Count > 0).ToArray();
        if (overrides.Length > 0)
        {
            writer.WriteStartArray();
            writer.WriteStringValue("item-definition-overrides");
            foreach (var item in overrides)
            {
                writer.WriteStartArray();
                writer.WriteStringValue(item.Item.Value);
                foreach (var property in item.Properties.OrderBy(value => value.Key, StringComparer.Ordinal))
                {
                    var snapshot = ItemPropertySnapshot.From(property.Key, property.Value);
                    writer.WriteStartArray();
                    writer.WriteStringValue(snapshot.Key);
                    writer.WriteNumberValue((int)snapshot.Kind);
                    writer.WriteStringValue(snapshot.Value);
                    writer.WriteEndArray();
                }
                writer.WriteEndArray();
            }
            writer.WriteEndArray();
        }
    }

    private static void WriteEvents(Utf8JsonWriter writer, IReadOnlyList<GameEvent> events, int start,
        ReadOnlySpan<byte> choiceIdentity = default)
    {
        writer.WriteStartArray();
        for (var i = start; i < events.Count; i++)
        {
            if (events[i] is ChoiceMade choice && !choiceIdentity.IsEmpty)
            {
                writer.WriteStartArray();
                writer.WriteStringValue(EventToken(choice));
                writer.WriteStringValue(choice.Scene.Value);
                writer.WriteBase64StringValue(choiceIdentity);
                writer.WriteEndArray();
            }
            else
            {
                WriteTyped(writer, events[i]);
            }
        }
        writer.WriteEndArray();
    }

    private static void WriteTyped(Utf8JsonWriter writer, GameEvent value)
    {
        writer.WriteStartArray();
        writer.WriteStringValue(EventToken(value));
        JsonSerializer.Serialize(writer, value, value.GetType(), ScenarioJsonContext.Default);
        writer.WriteEndArray();
    }

    internal static string Token(RandomnessMode randomness) => randomness switch
    {
        RandomnessMode.Off => "Off",
        RandomnessMode.ChecksOnly => "ChecksOnly",
        _ => throw new NotSupportedException($"Randomness mode '{randomness}' has no replay evidence token."),
    };

    // Built-in rules keep the names they were first encoded with. Extension types have no frozen token, so their CLR
    // full name is part of the evidence.
    internal static string? RuleToken(object? rule) => rule switch
    {
        null => null,
        D20SkillCheckRule => "Talewright.Rulesets.Generic.D20SkillCheckRule",
        ExperienceLevelingRule => "Talewright.Rulesets.Generic.ExperienceLevelingRule",
        _ => rule.GetType().FullName,
    };

    internal static string EventToken(GameEvent gameEvent) => gameEvent switch
    {
        CharacterIdentityChanged => "CharacterIdentityChanged",
        StatChanged => "StatChanged",
        ExactStatChanged => "ExactStatChanged",
        ItemsGranted => "ItemsGranted",
        ItemsRemoved => "ItemsRemoved",
        ExactItemsGranted => "ExactItemsGranted",
        ExactItemsRemoved => "ExactItemsRemoved",
        ItemPropertyChanged => "ItemPropertyChanged",
        ItemDefinitionPropertyChanged => "ItemDefinitionPropertyChanged",
        ItemNameChanged => "ItemNameChanged",
        ItemGroupsRestored => "ItemGroupsRestored",
        StandingChanged => "StandingChanged",
        FlagChanged => "FlagChanged",
        VariableChanged => "VariableChanged",
        ExactVariableChanged => "ExactVariableChanged",
        TextVariableChanged => "TextVariableChanged",
        SceneEntered => "SceneEntered",
        ChoiceMade => "ChoiceMade",
        DiceRolled => "DiceRolled",
        SkillCheckResolved => "SkillCheckResolved",
        LevelChanged => "LevelChanged",
        TriggerFired => "TriggerFired",
        TriggerDiverted => "TriggerDiverted",
        StoryEnded => "StoryEnded",
        _ => throw new NotSupportedException($"Game event '{gameEvent.GetType().Name}' has no replay evidence token."),
    };
}
