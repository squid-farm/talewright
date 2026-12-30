using Talewright.Rules.Expressions;
using Talewright.Talemark.Formatting;

namespace Talewright.Talemark.Model;

/// <summary>Preview. The kind of story state referenced by a condition.</summary>
public enum StoryStateReadKind
{
    /// <summary>A character stat, such as <c>player:dex</c>.</summary>
    Stat,

    /// <summary>A faction standing, such as <c>faction:river:standing</c>.</summary>
    Standing,

    /// <summary>A faction standing tier, such as <c>faction:river:tier</c>.</summary>
    StandingTier,

    /// <summary>A flag, such as <c>flag:ready</c>.</summary>
    Flag,

    /// <summary>A number variable, such as <c>var:coins</c>.</summary>
    NumberVariable,

    /// <summary>A text variable, such as <c>var:weather</c>.</summary>
    TextVariable,

    /// <summary>A scene visit count, such as <c>scene:player:visits</c> or <c>camp:player:visits</c>.</summary>
    SceneVisitCount,

    /// <summary>A character name property, such as <c>player:first-name</c>.</summary>
    CharacterName,

    /// <summary>A character pronoun property, such as <c>player:pronoun:object</c>.</summary>
    CharacterPronoun,

    /// <summary>A faction name, such as <c>faction:river</c>.</summary>
    FactionName,

    /// <summary>An item name, such as <c>item:lantern</c>.</summary>
    ItemName,

    /// <summary>A static declared item property, such as <c>item:lantern:color</c>.</summary>
    ItemProperty,

    /// <summary>Whether a character holds an item, such as <c>player has lantern</c>.</summary>
    ItemsHeld,

    /// <summary>Whether the player has visited a scene, such as <c>player visited camp</c>.</summary>
    VisitedScene,

    /// <summary>A named C# predicate, such as <c>@CanGo</c>.</summary>
    NamedPredicate,

    /// <summary>An item quantity, such as <c>player:inventory:rope:count</c>.</summary>
    InventoryCount,

    /// <summary>A held item's display name, such as <c>player:inventory:rope:name</c>.</summary>
    InventoryItemName,

    /// <summary>A skill check whose result affects the condition.</summary>
    SkillCheck,

    /// <summary>A held item's property, such as <c>player:inventory:sword:sharpness</c>.</summary>
    InventoryItemProperty,
}

/// <summary>Preview. One distinct reference to story state used by a condition.</summary>
/// <param name="Kind">The kind of state reference.</param>
/// <param name="Reference">The reference in canonical Talemark syntax.</param>
/// <param name="IsOpaque">True for named predicates, whose C# implementation cannot be inspected.</param>
public sealed record StoryStateRead(StoryStateReadKind Kind, string Reference, bool IsOpaque);

/// <summary>
/// Preview. The formatted parts of a divert or hub-offer condition, their combined Talemark text, and the state they read.
/// An empty <see cref="Parts"/> list and <see cref="Text"/> mean there is no expression requirement.
/// </summary>
public sealed class StoryCondition
{
    private StoryCondition(IReadOnlyList<string> parts, string text, IReadOnlyList<StoryStateRead> reads)
    {
        Parts = parts;
        Text = text;
        Reads = reads;
    }

    /// <summary>Condition expressions in source order; an <c>{else}</c> part is formatted as a negation.</summary>
    public IReadOnlyList<string> Parts { get; }

    /// <summary>The condition parts combined with <c>and</c>, preserving their grouping; empty when unconditional.</summary>
    public string Text { get; }

    /// <summary>Distinct state references in first-use order across the condition parts.</summary>
    public IReadOnlyList<StoryStateRead> Reads { get; }

    internal static StoryCondition FromExpressions(IEnumerable<Expr> expressions, int talemarkVersion = 2)
    {
        var parts = expressions.ToArray();
        if (parts.Any(expression => expression.Type != ExprType.Bool))
            throw new ArgumentException("Story condition parts must be boolean expressions.", nameof(expressions));

        var reads = new List<StoryStateRead>();
        var seen = new HashSet<StoryStateRead>();
        foreach (var expression in parts)
            AddReads(expression, reads, seen, talemarkVersion);

        var text = parts.Length switch
        {
            0 => string.Empty,
            1 => ExpressionFormatter.Format(parts[0], talemarkVersion),
            _ => ExpressionFormatter.Format(parts.Skip(1).Aggregate(parts[0],
                (combined, part) => new BinaryExpr(BinaryOp.And, combined, part)), talemarkVersion),
        };
        var formattedParts = parts.Length == 0 ? Array.Empty<string>() : new string[parts.Length];
        for (var index = 0; index < parts.Length; index++)
            formattedParts[index] = ExpressionFormatter.Format(parts[index], talemarkVersion);

        return new StoryCondition(formattedParts, text, reads.ToArray());
    }

    private static void AddReads(Expr expression, List<StoryStateRead> reads, HashSet<StoryStateRead> seen, int talemarkVersion)
    {
        var pending = new Stack<Expr>();
        pending.Push(expression);
        while (pending.TryPop(out var current))
        {
            switch (current)
            {
                case NumberLiteral or BoolLiteral or TextLiteral or TierLiteral or LoopItemRef or LoopNumberRef:
                    continue;
                case InterpolatedTextExpr interpolated:
                    PushPlainTextExpressions(interpolated.Template, pending);
                    continue;
                case SkillCheckExpr value:
                    var checkRead = new StoryStateRead(StoryStateReadKind.SkillCheck,
                        $"depends on a {value.Skill.Value} check", IsOpaque: false);
                    if (seen.Add(checkRead))
                        reads.Add(checkRead);
                    if (value.Difficulty is { } difficulty)
                        pending.Push(difficulty);
                    continue;
                case UnaryExpr unary:
                    pending.Push(unary.Operand);
                    continue;
                case BinaryExpr binary:
                    pending.Push(binary.Right);
                    pending.Push(binary.Left);
                    continue;
            }

            var read = current switch
            {
                StatRef value => Create(StoryStateReadKind.Stat, value),
                StandingRef value => Create(StoryStateReadKind.Standing, value),
                StandingTierRef value => Create(StoryStateReadKind.StandingTier, value),
                FlagRef value => Create(StoryStateReadKind.Flag, value),
                VarRef value => Create(StoryStateReadKind.NumberVariable, value),
                SceneVisitCountRef value => CreateSceneVisitRead(value),
                InventoryCountRef value => Create(StoryStateReadKind.InventoryCount, value),
                TextVarRef value => Create(StoryStateReadKind.TextVariable, value),
                NameRef value => Create(StoryStateReadKind.CharacterName, value),
                PronounRef value => Create(StoryStateReadKind.CharacterPronoun, value),
                FactionNameRef value => Create(StoryStateReadKind.FactionName, value),
                ItemNameRef value => Create(StoryStateReadKind.ItemName, value),
                InventoryItemNameRef value => Create(StoryStateReadKind.InventoryItemName, value),
                ItemPropertyRef value => Create(StoryStateReadKind.ItemProperty, value),
                ItemComparison value => Create(StoryStateReadKind.ItemName, value),
                ItemReferencePropertyRef value => Create(StoryStateReadKind.InventoryItemProperty, value),
                InventoryItemPropertyRef value => Create(StoryStateReadKind.InventoryItemProperty, value),
                HasItem value => Create(StoryStateReadKind.ItemsHeld, value),
                Visited value => Create(StoryStateReadKind.VisitedScene, value),
                NamedPredicate value => Create(StoryStateReadKind.NamedPredicate, value, isOpaque: true),
                _ => throw new NotSupportedException($"Expression kind '{current.GetType().Name}' has no story-read visitor."),
            };
            if (seen.Add(read))
                reads.Add(read);

            if (current is HasItem { Quantity: { } quantity })
                pending.Push(quantity);

            if (current is ItemNameRef { Item: ResolvedItemOperand itemNameOperand })
                pending.Push(itemNameOperand.Expression);
            else if (current is InventoryItemNameRef { Item: ResolvedItemOperand inventoryNameOperand })
                pending.Push(inventoryNameOperand.Expression);
            else if (current is HasItem { Item: ResolvedItemOperand hasItemOperand })
                pending.Push(hasItemOperand.Expression);
            else if (current is InventoryCountRef { Item: ResolvedItemOperand inventoryOperand })
                pending.Push(inventoryOperand.Expression);
            else if (current is ItemComparison { Item: ResolvedItemOperand comparisonOperand })
                pending.Push(comparisonOperand.Expression);
            else if (current is ItemReferencePropertyRef { Item: ResolvedItemOperand propertyOperand })
                pending.Push(propertyOperand.Expression);
        }

        static void PushPlainTextExpressions(PlainTextTemplate template, Stack<Expr> pending)
        {
            for (var partIndex = template.Parts.Count - 1; partIndex >= 0; partIndex--)
            {
                if (template.Parts[partIndex] is not PlainTextSubstitutionPart part)
                    continue;

                for (var modifierIndex = part.Modifiers.Count - 1; modifierIndex >= 0; modifierIndex--)
                {
                    var modifier = part.Modifiers[modifierIndex];
                    if (modifier.Plural is { } plural)
                        PushPlainTextExpressions(plural, pending);
                    if (modifier.Singular is { } singular)
                        PushPlainTextExpressions(singular, pending);
                }
                pending.Push(part.Value);
            }
        }

        StoryStateRead Create(StoryStateReadKind kind, Expr value, bool isOpaque = false) =>
            new(kind, ExpressionFormatter.Format(value, talemarkVersion), isOpaque);
    }

    private static StoryStateRead CreateSceneVisitRead(SceneVisitCountRef value) =>
        new(StoryStateReadKind.SceneVisitCount,
            ExpressionFormatter.Format(new SceneVisitCountRef(value.Scene)),
            false);
}
