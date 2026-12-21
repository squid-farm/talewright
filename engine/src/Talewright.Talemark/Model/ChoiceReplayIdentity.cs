using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using Talewright.Core.Identity;
using Talewright.Core.State;
using Talewright.Core.World;
using Talewright.Rules.Checks;
using Talewright.Rules.Effects;
using Talewright.Rules.Expressions;
using Talewright.Rules.Triggers;
using Talewright.Talemark.Vocabulary;

namespace Talewright.Talemark.Model;

internal static class ChoiceReplayIdentity
{
    internal const int CompactLength = 8;
    internal const int FullLength = 32;

    /// <summary>Computes identities for compiler-owned definitions and records them on those definitions.</summary>
    internal static ReplayIdentityTable Assign(IEnumerable<SceneDefinition> scenes,
        IReadOnlyList<TriggerDefinition>? triggers = null) =>
        AssignCore(scenes, triggers, hash: null, attach: true);

    internal static ReplayIdentityTable Assign(IEnumerable<SceneDefinition> scenes, Func<byte[], byte[]> hash) =>
        AssignCore(scenes, triggers: null, hash: hash, attach: true);

    /// <summary>Computes identities for one story without changing definitions that other stories may share.</summary>
    internal static ReplayIdentityTable Build(IEnumerable<SceneDefinition> scenes,
        IReadOnlyList<TriggerDefinition>? triggers = null) =>
        AssignCore(scenes, triggers, hash: null, attach: false);

    private static ReplayIdentityTable AssignCore(IEnumerable<SceneDefinition> scenes,
        IReadOnlyList<TriggerDefinition>? triggers, Func<byte[], byte[]>? hash, bool attach)
    {
        var allScenes = scenes.ToArray();
        var scenesById = allScenes.ToDictionary(scene => scene.Id);
        var triggerTargets = triggers?
            .Select(trigger => trigger.Divert?.Scene)
            .OfType<SceneId>()
            .Distinct()
            .ToArray() ?? [];
        var identityCapacity = allScenes.Sum(scene =>
            (scene.Hub is null ? 0 : allScenes.Length - 1)
            + triggerTargets.Length
            + SceneSteps.Walk(scene.Steps).Sum(step => step switch
            {
                DivertStep { Target.IsEnd: false } => 1,
                CheckStep check => (check.Check.Success.Divert is { IsEnd: false } ? 1 : 0)
                    + (check.Check.Failure.Divert is { IsEnd: false } ? 1 : 0),
                _ => 0,
            }));
        var buffer = new ArrayBufferWriter<byte>();
        var replayIdentityData = new ArrayBufferWriter<byte>(Math.Max(1, identityCapacity * CompactLength));
        var table = new ReplayIdentityTable(identityCapacity, allScenes.Length, attach);
        using var writer = new Utf8JsonWriter(buffer);
        var descriptions = new Dictionary<ulong, (int Start, int Length)>();
        var choices = new List<(ChoiceDefinition Choice, byte[] Identity)>();
        var hubOffers = new List<((SceneId Hub, SceneId Storylet) Key, byte[] Identity)>();
        var compactCollisions = false;
        foreach (var scene in allScenes)
        {
            buffer.Clear();
            descriptions.Clear();
            choices.Clear();
            hubOffers.Clear();
            if (attach)
            {
                scene.ReplayIdentityCache = table;
            }
            compactCollisions = false;
            foreach (var step in SceneSteps.Walk(scene.Steps))
            {
                if (step is ChoiceStep choice)
                {
                    var effects = choice.Choice.Effects;
                    var check = choice.Choice.Check;
                    if (check is null && choice.Choice.Divert?.Scene is { } target)
                    {
                        if (scenesById.TryGetValue(target, out var destination))
                            effects = AppendDestinationEffects(effects, destination.ChoiceEffects);
                    }
                    else if (check is not null)
                    {
                        check = check with
                        {
                            Success = AddDestinationEffectsToOutcome(check.Success, scenesById),
                            Failure = AddDestinationEffectsToOutcome(check.Failure, scenesById),
                        };
                    }

                    Add(scene, choice.Choice.Divert?.Scene, effects, check, choice.Choice);
                }
            }
            foreach (var target in SyntheticTargets(scene, allScenes, triggerTargets))
            {
                if (!table.Offsets.ContainsKey((scene.Id, target)))
                {
                    Add(scene, target, effects: [], check: null, choice: null);
                }
            }
            if (scene.Hub is not null)
            {
                foreach (var storylet in allScenes)
                {
                    if (storylet.Id != scene.Id && storylet.ChoiceEffects.Count > 0)
                    {
                        Add(scene, storylet.Id, storylet.ChoiceEffects, check: null, choice: null,
                            hubOffer: (scene.Id, storylet.Id));
                    }
                }
            }
            if (compactCollisions)
            {
                table.FullScenes.Add(scene.Id);
                var targets = table.Offsets.Keys
                    .Where(key => key.Source == scene.Id)
                    .Select(key => key.Target)
                    .ToArray();
                if (targets.Length > 0)
                {
                    var digest = new byte[FullLength];
                    foreach (var target in targets)
                    {
                        var description = Describe(scene.Id, target, effects: [], check: null);
                        if (hash is null)
                        {
                            SHA256.HashData(description, digest);
                        }
                        else
                        {
                            hash(description).CopyTo(digest);
                        }
                        table.Offsets[(scene.Id, target)] = replayIdentityData.WrittenCount;
                        digest.CopyTo(replayIdentityData.GetSpan(FullLength));
                        replayIdentityData.Advance(FullLength);
                    }
                }
            }
            foreach (var (choice, identity) in choices)
            {
                table.Set(choice, compactCollisions ? identity : identity[..CompactLength]);
            }
            foreach (var (key, identity) in hubOffers)
            {
                table.SetHubOffer(key.Hub, key.Storylet,
                    compactCollisions ? identity : identity[..CompactLength]);
            }
        }
        table.Data = replayIdentityData.WrittenMemory;
        return table;

        static IReadOnlyList<Effect> AppendDestinationEffects(IReadOnlyList<Effect> effects,
            IReadOnlyList<Effect> destinationEffects) =>
            destinationEffects.Count == 0 ? effects : effects.Concat(destinationEffects).ToArray();

        static CheckOutcome AddDestinationEffectsToOutcome(CheckOutcome outcome,
            IReadOnlyDictionary<SceneId, SceneDefinition> scenesById) =>
            outcome.Divert?.Scene is { } target && scenesById.TryGetValue(target, out var destination)
                ? outcome with
                {
                    Effects = AppendDestinationEffects(outcome.Effects, destination.ChoiceEffects),
                }
                : outcome;

        void Add(SceneDefinition scene, SceneId? divert, IReadOnlyList<Effect> effects, CheckBranch? check,
            ChoiceDefinition? choice, (SceneId Hub, SceneId Storylet)? hubOffer = null)
        {
            var start = buffer.WrittenCount;
            writer.Reset(buffer);
            WriteDescription(writer, scene.Id, divert, effects, check);
            writer.Flush();
            var description = buffer.WrittenSpan[start..];
            Span<byte> digest = stackalloc byte[FullLength];
            if (hash is null)
            {
                SHA256.HashData(description, digest);
            }
            else
            {
                hash(description.ToArray()).CopyTo(digest);
            }
            var prefix = BinaryPrimitives.ReadUInt64LittleEndian(digest);
            if (descriptions.TryGetValue(prefix, out var previous))
            {
                if (!description.SequenceEqual(buffer.WrittenSpan.Slice(previous.Start, previous.Length)))
                {
                    compactCollisions = true;
                }
            }
            else
            {
                descriptions.Add(prefix, (start, description.Length));
            }
            if (choice is not null)
            {
                choices.Add((choice, digest.ToArray()));
            }
            else if (hubOffer is { } offer)
            {
                hubOffers.Add((offer, digest.ToArray()));
            }
            else if (divert is { } target)
            {
                var key = (scene.Id, target);
                table.Offsets.Add(key, replayIdentityData.WrittenCount);
                digest[..CompactLength].CopyTo(replayIdentityData.GetSpan(CompactLength));
                replayIdentityData.Advance(CompactLength);
            }
        }
    }

    /// <summary>Reads the identity recorded on a compiler-owned scene; runtime lookups use the story's table.</summary>
    internal static ReadOnlyMemory<byte> ForDivert(SceneDefinition source, DivertTarget target) =>
        source.ReplayIdentityCache is { } table
            ? table.ForDivert(source.Id, target)
            : throw NotPrecomputed(source.Id, target);

    internal static ReadOnlyMemory<byte> ForHubOffer(SceneDefinition source, SceneDefinition storylet) =>
        source.ReplayIdentityCache is { } table
            ? table.ForHubOffer(source.Id, storylet)
            : throw new InvalidOperationException(
                $"Replay identity for hub offer from '{source.Id}' to '{storylet.Id}' was not precomputed.");

    internal static InvalidOperationException NotPrecomputed(SceneId source, DivertTarget target) =>
        new($"Replay identity for divert from '{source}' to '{target}' was not precomputed.");

    private static IEnumerable<SceneId> SyntheticTargets(SceneDefinition scene,
        IReadOnlyList<SceneDefinition> allScenes, IReadOnlyList<SceneId> triggerTargets)
    {
        foreach (var target in triggerTargets)
        {
            yield return target;
        }

        if (scene.Hub is not null)
        {
            foreach (var storylet in allScenes)
            {
                if (storylet.Id != scene.Id)
                {
                    yield return storylet.Id;
                }
            }
        }

        foreach (var step in SceneSteps.Walk(scene.Steps))
        {
            switch (step)
            {
                case DivertStep { Target.Scene: { } target }:
                    yield return target;
                    break;
                case CheckStep check:
                    if (check.Check.Success.Divert?.Scene is { } success) yield return success;
                    if (check.Check.Failure.Divert?.Scene is { } failure) yield return failure;
                    break;
            }
        }
    }

    internal static byte[] Describe(SceneId scene, SceneId? divert,
        IReadOnlyList<Effect> effects, CheckBranch? check)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            WriteDescription(writer, scene, divert, effects, check);
        }
        return stream.ToArray();
    }

    private static void WriteDescription(Utf8JsonWriter writer, SceneId scene, SceneId? divert,
        IReadOnlyList<Effect> effects, CheckBranch? check)
    {
        writer.WriteStartArray();
        writer.WriteStringValue("choice-replay-v1");
        writer.WriteStringValue(scene.Value);
        writer.WriteStringValue(divert?.Value);
        writer.WriteStartArray();
        foreach (var effect in effects)
        {
            WriteEffect(writer, effect);
        }
        writer.WriteEndArray();
        WriteCheck(writer, check);
        writer.WriteEndArray();
    }

    private static void WriteDivert(Utf8JsonWriter writer, DivertTarget? target)
    {
        if (target is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            writer.WriteStringValue(target.Scene?.Value);
        }
    }

    private static void WriteCheck(Utf8JsonWriter writer, CheckBranch? check)
    {
        if (check is null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteStartArray();
        writer.WriteStringValue(check.Check.Actor.Value);
        writer.WriteStringValue(check.Check.Skill.Value);
        if (check.Check.Difficulty is { } difficulty)
            WriteExpr(writer, difficulty);
        else
            writer.WriteNullValue();
        WriteOutcome(writer, check.Success);
        WriteOutcome(writer, check.Failure);
        writer.WriteEndArray();
    }

    private static void WriteOutcome(Utf8JsonWriter writer, CheckOutcome outcome)
    {
        writer.WriteStartArray();
        writer.WriteStartArray();
        foreach (var effect in outcome.Effects)
        {
            WriteEffect(writer, effect);
        }
        writer.WriteEndArray();
        WriteDivert(writer, outcome.Divert);
        writer.WriteEndArray();
    }

    private static void WriteEffect(Utf8JsonWriter writer, Effect effect)
    {
        writer.WriteStartArray();
        switch (effect)
        {
            case ChangeStat change:
                writer.WriteStringValue("stat");
                writer.WriteStringValue(change.Character.Value);
                writer.WriteStringValue(change.Stat.Value);
                writer.WriteStringValue(Token(change.Op));
                WriteExpr(writer, change.Amount);
                break;
            case ChangeStanding change:
                writer.WriteStringValue(ExpressionVocabulary.Standing);
                writer.WriteStringValue(change.Faction.Value);
                writer.WriteStringValue(Token(change.Op));
                WriteExpr(writer, change.Amount);
                break;
            case ChangeVariable change:
                writer.WriteStringValue("variable");
                writer.WriteStringValue(change.Variable.Value);
                writer.WriteStringValue(Token(change.Op));
                WriteExpr(writer, change.Amount);
                break;
            case SetTextVariable change:
                writer.WriteStringValue("text-variable");
                writer.WriteStringValue(change.Variable.Value);
                WriteExpr(writer, change.Value);
                break;
            case SetFlag change:
                writer.WriteStringValue(ExpressionVocabulary.Flag);
                writer.WriteStringValue(change.Flag.Value);
                writer.WriteBooleanValue(change.Value);
                break;
            case ChangeItemProperty change:
                writer.WriteStringValue("item-property");
                writer.WriteStringValue(change.Character.Value);
                writer.WriteStringValue(change.Item.Value);
                writer.WriteStringValue(change.Property);
                writer.WriteStringValue(Token(change.Op));
                WriteExpr(writer, change.Amount);
                break;
            case ChangeItemDefinitionProperty change:
                writer.WriteStringValue("item-definition-property");
                writer.WriteStringValue(change.Item.Value);
                writer.WriteStringValue(change.Property);
                writer.WriteStringValue(Token(change.Op));
                WriteExpr(writer, change.Amount);
                break;
            case ChangeItemReferenceProperty change:
                writer.WriteStringValue("item-reference-property");
                WriteExpr(writer, change.ItemVariable);
                writer.WriteStringValue(change.Property);
                writer.WriteStringValue(Token(change.Op));
                WriteExpr(writer, change.Amount);
                break;
            case GiveItem change:
                writer.WriteStringValue("give-item");
                writer.WriteStringValue(change.Character.Value);
                WriteItemOperand(writer, change.Item);
                WriteExpr(writer, change.Quantity);
                break;
            case TakeItem change:
                writer.WriteStringValue("take-item");
                writer.WriteStringValue(change.Character.Value);
                WriteItemOperand(writer, change.Item);
                WriteExpr(writer, change.Quantity);
                break;
            default:
                throw new NotSupportedException($"Unknown choice effect '{effect.GetType().Name}'.");
        }
        writer.WriteEndArray();
    }

    private static void WriteItemOperand(Utf8JsonWriter writer, ItemOperand operand)
    {
        switch (operand)
        {
            case FixedItemOperand fixedItem:
                writer.WriteStringValue(fixedItem.Item.Value);
                break;
            case ResolvedItemOperand resolved:
                writer.WriteStartArray();
                writer.WriteStringValue("resolved-item");
                WriteExpr(writer, resolved.Expression);
                writer.WriteEndArray();
                break;
            default:
                throw new NotSupportedException($"Unknown item operand '{operand.GetType().Name}'.");
        }
    }

    private static void WriteExpr(Utf8JsonWriter writer, Expr expression)
    {
        writer.WriteStartArray();
        switch (expression)
        {
            case NumberLiteral value:
                writer.WriteStringValue("number");
                if (value.Value.Denominator.IsOne)
                    writer.WriteRawValue(value.Value.Numerator.ToString(System.Globalization.CultureInfo.InvariantCulture));
                else
                    writer.WriteStringValue(value.Value.ToCanonicalString());
                break;
            case BoolLiteral value:
                writer.WriteStringValue("bool");
                writer.WriteBooleanValue(value.Value);
                break;
            case TextLiteral value:
                writer.WriteStringValue("text");
                writer.WriteStringValue(value.Value);
                break;
            case InterpolatedTextExpr value:
                writer.WriteStringValue("interpolated-text");
                WritePlainTextTemplate(writer, value.Template);
                break;
            case TierLiteral value:
                writer.WriteStringValue(ExpressionVocabulary.Tier);
                writer.WriteStringValue(value.Tier.Id);
                break;
            case StatRef value:
                writer.WriteStringValue("stat-ref");
                writer.WriteStringValue(value.Character.Value);
                writer.WriteStringValue(value.Stat.Value);
                break;
            case StandingRef value:
                writer.WriteStringValue("standing-ref");
                writer.WriteStringValue(value.Faction.Value);
                break;
            case StandingTierRef value:
                writer.WriteStringValue("standing-tier-ref");
                writer.WriteStringValue(value.Faction.Value);
                break;
            case FlagRef value:
                writer.WriteStringValue("flag-ref");
                writer.WriteStringValue(value.Flag.Value);
                break;
            case VarRef value:
                writer.WriteStringValue("variable-ref");
                writer.WriteStringValue(value.Variable.Value);
                break;
            case TextVarRef value:
                writer.WriteStringValue("text-variable-ref");
                writer.WriteStringValue(value.Variable.Value);
                break;
            case NameRef value:
                writer.WriteStringValue("name-ref");
                writer.WriteStringValue(value.Character.Value);
                writer.WriteStringValue(Token(value.Part));
                break;
            case PronounRef value:
                writer.WriteStringValue("pronoun-ref");
                writer.WriteStringValue(value.Character.Value);
                writer.WriteStringValue(Token(value.Form));
                break;
            case FactionNameRef value:
                writer.WriteStringValue("faction-name-ref");
                writer.WriteStringValue(value.Faction.Value);
                break;
            case ItemNameRef value:
                writer.WriteStringValue("item-name-ref");
                WriteItemOperand(writer, value.Item);
                break;
            case InventoryItemNameRef value:
                writer.WriteStringValue("inventory-item-name-ref");
                writer.WriteStringValue(value.Character.Value);
                WriteItemOperand(writer, value.Item);
                break;
            case ItemComparison value:
                writer.WriteStringValue("item-comparison");
                WriteItemOperand(writer, value.Item);
                writer.WriteStringValue(Token(value.Op));
                writer.WriteStringValue(value.Expected.Value);
                break;
            case ItemReferencePropertyRef value:
                writer.WriteStringValue("item-reference-property-ref");
                WriteItemOperand(writer, value.Item);
                writer.WriteStringValue(value.Property);
                writer.WriteStringValue(value.Kind switch
                {
                    ItemPropertyValueKind.Number => "number",
                    ItemPropertyValueKind.Boolean => "bool",
                    ItemPropertyValueKind.Text => "text",
                    _ => throw new NotSupportedException($"Unknown item property kind '{value.Kind}'."),
                });
                break;
            case ItemPropertyRef value:
                writer.WriteStringValue("item-property-ref");
                writer.WriteStringValue(value.Item.Value);
                writer.WriteStringValue(value.Property);
                WriteItemPropertyValue(writer, value.Value);
                break;
            case HasItem value:
                writer.WriteStringValue("has-item");
                writer.WriteStringValue(value.Character.Value);
                WriteItemOperand(writer, value.Item);
                if (value.Quantity is { } quantity)
                    WriteExpr(writer, quantity);
                break;
            case Visited value:
                writer.WriteStringValue(ExpressionVocabulary.Visited);
                writer.WriteStringValue(value.Scene.Value);
                break;
            case SceneVisitCountRef value:
                writer.WriteStringValue("scene-visit-count-ref");
                writer.WriteStringValue(value.IsSceneAlias ? null : value.Scene?.Value);
                break;
            case InventoryCountRef value:
                writer.WriteStringValue("inventory-count-ref");
                writer.WriteStringValue(value.Character.Value);
                WriteItemOperand(writer, value.Item);
                break;
            case InventoryItemPropertyRef value:
                writer.WriteStringValue("inventory-item-property-ref");
                writer.WriteStringValue(value.Character.Value);
                writer.WriteStringValue(value.Item.Value);
                writer.WriteStringValue(value.Property);
                WriteItemPropertyValue(writer, value.DeclaredValue);
                break;
            case SkillCheckExpr value:
                writer.WriteStringValue("skill-check-expr");
                writer.WriteStringValue(value.Actor.Value);
                writer.WriteStringValue(value.Skill.Value);
                writer.WriteStringValue(value.Identity.Scene.Value);
                writer.WriteNumberValue(value.Identity.Occurrence);
                writer.WriteBooleanValue(value.IsHidden);
                if (value.Difficulty is null)
                    writer.WriteNullValue();
                else
                    WriteExpr(writer, value.Difficulty);
                break;
            case NamedPredicate value:
                writer.WriteStringValue("predicate");
                writer.WriteStringValue(value.Name);
                break;
            case UnaryExpr value:
                writer.WriteStringValue("unary");
                writer.WriteStringValue(Token(value.Op));
                WriteExpr(writer, value.Operand);
                break;
            case BinaryExpr value:
                writer.WriteStringValue("binary");
                writer.WriteStringValue(Token(value.Op));
                WriteExpr(writer, value.Left);
                WriteExpr(writer, value.Right);
                break;
            default:
                throw new NotSupportedException($"Unknown choice expression '{expression.GetType().Name}'.");
        }
        writer.WriteEndArray();
    }

    private static void WritePlainTextTemplate(Utf8JsonWriter writer, PlainTextTemplate template)
    {
        writer.WriteStartArray();
        foreach (var part in template.Parts)
        {
            writer.WriteStartArray();
            switch (part)
            {
                case PlainTextLiteralPart literal:
                    writer.WriteStringValue("literal");
                    writer.WriteStringValue(literal.Text);
                    break;
                case PlainTextSubstitutionPart substitution:
                    writer.WriteStringValue("substitution");
                    WriteExpr(writer, substitution.Value);
                    writer.WriteBooleanValue(substitution.IsPlural);
                    writer.WriteBooleanValue(substitution.UseItemGrammar);
                    writer.WriteStartArray();
                    foreach (var modifier in substitution.Modifiers)
                    {
                        writer.WriteStartArray();
                        writer.WriteStringValue(modifier.Name);
                        if (modifier.Singular is null)
                            writer.WriteNullValue();
                        else
                            WritePlainTextTemplate(writer, modifier.Singular);
                        if (modifier.Plural is null)
                            writer.WriteNullValue();
                        else
                            WritePlainTextTemplate(writer, modifier.Plural);
                        writer.WriteEndArray();
                    }
                    writer.WriteEndArray();
                    break;
                default:
                    throw new NotSupportedException($"Unknown plain-text template part '{part.GetType().Name}'.");
            }
            writer.WriteEndArray();
        }
        writer.WriteEndArray();
    }

    private static void WriteItemPropertyValue(Utf8JsonWriter writer, ItemPropertyValue value)
    {
        writer.WriteStartArray();
        switch (value)
        {
            case ItemPropertyValue.Number number:
                writer.WriteStringValue("number");
                if (number.Value.Denominator.IsOne)
                    writer.WriteRawValue(number.Value.Numerator.ToString(System.Globalization.CultureInfo.InvariantCulture));
                else
                    writer.WriteStringValue(number.Value.ToCanonicalString());
                break;
            case ItemPropertyValue.Boolean boolean:
                writer.WriteStringValue("bool");
                writer.WriteBooleanValue(boolean.Value);
                break;
            case ItemPropertyValue.Text text when text.Value is not null:
                writer.WriteStringValue("text");
                writer.WriteStringValue(text.Value);
                break;
            default:
                throw new InvalidOperationException("Compiled item property has an invalid value.");
        }
        writer.WriteEndArray();
    }

    // Saved identities hash these tokens, so they are frozen here rather than taken from enum member names.
    internal static string Token(AssignOp op) => op switch
    {
        AssignOp.Set => "Set",
        AssignOp.Add => "Add",
        AssignOp.Subtract => "Subtract",
        _ => throw Unsupported(op),
    };

    internal static string Token(NamePart part) => part switch
    {
        NamePart.First => "First",
        NamePart.Last => "Last",
        NamePart.Full => "Full",
        _ => throw Unsupported(part),
    };

    internal static string Token(PronounForm form) => form switch
    {
        PronounForm.Subject => "Subject",
        PronounForm.Object => "Object",
        PronounForm.Possessive => "Possessive",
        PronounForm.PossessivePronoun => "PossessivePronoun",
        PronounForm.Reflexive => "Reflexive",
        _ => throw Unsupported(form),
    };

    internal static string Token(UnaryOp op) => op switch
    {
        UnaryOp.Not => "Not",
        UnaryOp.Negate => "Negate",
        UnaryOp.Round => "Round",
        UnaryOp.RoundUp => "RoundUp",
        UnaryOp.RoundDown => "RoundDown",
        _ => throw Unsupported(op),
    };

    internal static string Token(BinaryOp op) => op switch
    {
        BinaryOp.Add => "Add",
        BinaryOp.Subtract => "Subtract",
        BinaryOp.Multiply => "Multiply",
        BinaryOp.Divide => "Divide",
        BinaryOp.Equal => "Equal",
        BinaryOp.NotEqual => "NotEqual",
        BinaryOp.Less => "Less",
        BinaryOp.LessOrEqual => "LessOrEqual",
        BinaryOp.Greater => "Greater",
        BinaryOp.GreaterOrEqual => "GreaterOrEqual",
        BinaryOp.And => "And",
        BinaryOp.Or => "Or",
        _ => throw Unsupported(op),
    };

    private static NotSupportedException Unsupported<T>(T value) where T : struct, Enum =>
        new($"Unknown {typeof(T).Name} '{value}' has no replay identity token.");
}

/// <summary>The replay identities of one complete scene set, owned by the story built from it.</summary>
internal sealed class ReplayIdentityTable
{
    private readonly Dictionary<ChoiceDefinition, byte[]>? _choices;
    private readonly Dictionary<(SceneId Hub, SceneId Storylet), byte[]> _hubOffers = [];

    internal ReplayIdentityTable(int capacity, int sceneCount, bool attached)
    {
        Offsets = new Dictionary<(SceneId Source, SceneId Target), int>(capacity);
        SceneCount = sceneCount;
        _choices = attached ? null : [];
    }

    /// <summary>Number of scenes in the set the table was built from.</summary>
    internal int SceneCount { get; }
    internal Dictionary<(SceneId Source, SceneId Target), int> Offsets { get; }
    internal HashSet<SceneId> FullScenes { get; } = [];
    internal ReadOnlyMemory<byte> Data { get; set; }

    internal void Set(ChoiceDefinition choice, byte[] identity)
    {
        if (_choices is null)
        {
            choice.ReplayIdentity = identity;
            choice.ReplayIdentityOwner = this;
        }
        else
        {
            _choices[choice] = identity;
        }
    }

    internal void SetHubOffer(SceneId hub, SceneId storylet, byte[] identity) =>
        _hubOffers.Add((hub, storylet), identity);

    internal byte[] For(ChoiceDefinition choice)
    {
        if (_choices is null)
        {
            if (ReferenceEquals(choice.ReplayIdentityOwner, this) && choice.ReplayIdentity is { } identity)
            {
                return identity;
            }
        }
        else if (_choices.TryGetValue(choice, out var identity))
        {
            return identity;
        }

        throw new InvalidOperationException($"Replay identity for choice '{choice.Key}' was not precomputed.");
    }

    internal ReadOnlyMemory<byte> ForDivert(SceneId source, DivertTarget target)
    {
        if (target.Scene is { } targetScene && Offsets.TryGetValue((source, targetScene), out var offset))
        {
            return Data.Slice(offset, FullScenes.Contains(source)
                ? ChoiceReplayIdentity.FullLength
                : ChoiceReplayIdentity.CompactLength);
        }

        throw ChoiceReplayIdentity.NotPrecomputed(source, target);
    }

    /// <summary>The identity of a generated offer, including its offered scene's choice effects.</summary>
    internal ReadOnlyMemory<byte> ForHubOffer(SceneId hub, SceneDefinition storylet)
    {
        if (storylet.ChoiceEffects.Count == 0)
            return ForDivert(hub, new DivertTarget(storylet.Id));
        return _hubOffers.TryGetValue((hub, storylet.Id), out var identity)
            ? identity
            : throw new InvalidOperationException(
                $"Replay identity for hub offer from '{hub}' to '{storylet.Id}' was not precomputed.");
    }
}
