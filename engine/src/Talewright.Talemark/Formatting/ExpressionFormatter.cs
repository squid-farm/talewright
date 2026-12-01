using System.Globalization;
using Talewright.Core;
using System.Text;
using Talewright.Core.Identity;
using Talewright.Narrative.Templates;
using Talewright.Rules.Expressions;
using Talewright.Talemark.Parsing;
using Talewright.Talemark.Vocabulary;
using static Talewright.Talemark.Vocabulary.ExpressionVocabulary;

namespace Talewright.Talemark.Formatting;

/// <summary>Formats compiled expressions using Talemark's canonical spelling and grouping.</summary>
/// <remarks>
/// Reparse against the same story symbols, ruleset and predicate registrations. Parsed expressions
/// round-trip structurally; C#-constructed numeric negations may normalize to literals.
/// Text literals escape double quotes and backslashes using Talemark string syntax. Pass the
/// story's Talemark version when formatting version 2 literals that contain braces.
/// This API does not format substitutions' modifier chains or reproduce original source text.
/// </remarks>
public static class ExpressionFormatter
{
    /// <summary>Returns Talemark text without surrounding template braces.</summary>
    /// <exception cref="ArgumentNullException">The expression is null.</exception>
    /// <exception cref="ArgumentException">The tree has invalid operands, names or enum values.</exception>
    /// <exception cref="NotSupportedException">The expression kind cannot be represented.</exception>
    public static string Format(Expr expression) => Format(expression, 1);

    /// <summary>Returns Talemark text using the specified language version's string escapes.</summary>
    public static string Format(Expr expression, int talemarkVersion)
    {
        ArgumentNullException.ThrowIfNull(expression);
        if (talemarkVersion is not (1 or 2))
            throw new ArgumentOutOfRangeException(nameof(talemarkVersion), talemarkVersion, "Unsupported Talemark version.");
        return Write(expression, talemarkVersion);
    }

    private static string Write(Expr expression, int talemarkVersion)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var output = new StringBuilder();
        var pending = new Stack<FormatAction>();
        pending.Push(FormatAction.ForExpression(expression, 0, false));

        while (pending.TryPop(out var action))
        {
            if (action.Expression is not { } current)
            {
                output.Append(action.Text);
                continue;
            }

            var precedence = Precedence(current);
            var wrap = precedence < action.ParentPrecedence
                || action.GroupEqual && precedence == action.ParentPrecedence;
            if (wrap) pending.Push(FormatAction.ForText(CloseParen.ToString()));

            switch (current)
            {
                case UnaryExpr unary:
                    if (unary.Op is UnaryOp.Round or UnaryOp.RoundUp or UnaryOp.RoundDown)
                    {
                        if (unary.Operand.Type != ExprType.Number)
                            throw Invalid($"Numeric modifier '{ExpressionVocabulary.NumericModifierSpelling(unary.Op)}' requires a number operand.");
                        pending.Push(FormatAction.ForText(ExpressionVocabulary.NumericModifierSpelling(unary.Op)));
                        pending.Push(FormatAction.ForExpression(unary.Operand, precedence, false));
                        break;
                    }

                    pending.Push(FormatAction.ForExpression(unary.Operand, precedence, false));
                    pending.Push(FormatAction.ForText(UnaryPrefix(unary)));
                    break;
                case BinaryExpr binary:
                    var op = BinaryOperator(binary);
                    pending.Push(FormatAction.ForExpression(binary.Right, precedence, true));
                    pending.Push(FormatAction.ForText($" {op} "));
                    pending.Push(FormatAction.ForExpression(binary.Left, precedence, precedence == 4));
                    break;
                default:
                    pending.Push(FormatAction.ForText(Atom(current, talemarkVersion)));
                    break;
            }

            if (wrap) pending.Push(FormatAction.ForText(OpenParen.ToString()));
        }

        return output.ToString();
    }

    private static string Atom(Expr expression, int talemarkVersion) => expression switch
    {
        NumberLiteral number => number.Value.ToCanonicalString(),
        BoolLiteral boolean => boolean.Value ? True : False,
        TextLiteral literal => Quote(literal.Value, talemarkVersion),
        InterpolatedTextExpr interpolated => QuoteInterpolated(interpolated.Template),
        TierLiteral tier => TierName(tier.Tier.Id),
        StatRef stat => Reference(Character(stat.Character), StatName(stat.Stat.Value)),
        StandingRef standing => Reference(Faction, Name(standing.Faction.Value), Standing),
        StandingTierRef standing => Reference(Faction, Name(standing.Faction.Value), Tier),
        FlagRef flag => Reference(Flag, Name(flag.Flag.Value)),
        VarRef variable => Reference(Var, Name(variable.Variable.Value)),
        TextVarRef variable => Reference(Var, Name(variable.Variable.Value)),
        NameRef name => Reference(Character(name.Character),
            TryGetSpelling(name.Part, out var part) ? part : throw Invalid("Unknown name part.")),
        PronounRef pronoun => PronounReference(Character(pronoun.Character), pronoun.Form),
        FactionNameRef faction => Reference(Faction, Name(faction.Faction.Value)),
        ItemNameRef item => item.Item switch
        {
            FixedItemOperand fixedItem => Reference(Item, Name(fixedItem.Item.Value)),
            ResolvedItemOperand resolved => Write(resolved.Expression, talemarkVersion),
            _ => throw new NotSupportedException($"Unknown item operand '{item.Item.GetType().Name}'."),
        },
        InventoryItemNameRef item => item.Item switch
        {
            FixedItemOperand fixedItem => Reference(
                Character(item.Character), Inventory, Name(fixedItem.Item.Value)),
            ResolvedItemOperand resolved => Reference(
                Character(item.Character), Inventory, Write(resolved.Expression, talemarkVersion)),
            _ => throw new NotSupportedException($"Unknown item operand '{item.Item.GetType().Name}'."),
        },
        ItemPropertyRef property => Reference(Item, Name(property.Item.Value), Name(property.Property)),
        ItemComparison comparison =>
            $"{Operand(comparison.Item, talemarkVersion)} {ExpressionVocabulary.Spelling(comparison.Op)} {ComparisonItem(comparison.Expected)}",
        ItemReferencePropertyRef property => Reference(Operand(property.Item, talemarkVersion), Name(property.Property)),
        HasItem item => $"{Character(item.Character)} {Has} {HasItemOperand(item.Item, talemarkVersion)}" +
            (item.Quantity is null ? "" : $" {Write(item.Quantity, talemarkVersion)}"),
        Visited visited => $"{Player} {ExpressionVocabulary.Visited} {Name(visited.Scene.Value)}",
        SceneVisitCountRef visits => Reference(
            visits.IsSceneAlias
                ? ExpressionVocabulary.Scene
                : visits.Scene is { } namedScene
                    ? Name(namedScene.Value)
                    : ExpressionVocabulary.Scene,
            Player,
            Visits),
        InventoryCountRef count => count.Item switch
        {
            FixedItemOperand fixedItem => Reference(
                Character(count.Character), Inventory, Name(fixedItem.Item.Value), Count),
            ResolvedItemOperand resolved => Reference(
                Character(count.Character), Inventory, Write(resolved.Expression, talemarkVersion), Count),
            _ => throw new NotSupportedException($"Unknown item operand '{count.Item.GetType().Name}'."),
        },
        InventoryItemPropertyRef property => Reference(
            Character(property.Character), Inventory, Name(property.Item.Value), Name(property.Property)),
        SkillCheckExpr check => SkillCheck(check, talemarkVersion),
        NamedPredicate predicate => $"{PredicateMarker}{Name(predicate.Name)}",
        UnaryExpr or BinaryExpr => throw new InvalidOperationException("Composite expressions are formatted separately."),
        _ => throw new NotSupportedException($"Expression kind '{expression.GetType().Name}' has no Talemark spelling."),
    };

    private static string SkillCheck(SkillCheckExpr check, int talemarkVersion)
    {
        var actor = check.Actor == EntityId.Player ? "" : check.Actor.Value + " ";
        var difficulty = check.Difficulty is null
            ? ""
            : $" {SceneVocabulary.Difficulty} {Write(check.Difficulty, talemarkVersion)}";
        var hidden = check.IsHidden ? ", " + SceneVocabulary.Hidden : "";
        return $"{SceneVocabulary.SkillCheck} {actor}{check.Skill.Value}{difficulty}{hidden}";
    }

    private static string Reference(params string[] parts) => string.Join(Separator, parts);

    private static string ComparisonItem(ItemId item)
    {
        var name = Name(item.Value);
        return name == SceneVocabulary.SkillCheck ? Reference(Item, name) : name;
    }

    private static string Operand(ItemOperand operand, int talemarkVersion) => operand switch
    {
        FixedItemOperand fixedItem => Reference(Item, Name(fixedItem.Item.Value)),
        ResolvedItemOperand resolved => Write(resolved.Expression, talemarkVersion),
        _ => throw new NotSupportedException($"Unknown item operand '{operand.GetType().Name}'."),
    };

    private static string HasItemOperand(ItemOperand operand, int talemarkVersion) => operand switch
    {
        FixedItemOperand fixedItem => Name(fixedItem.Item.Value),
        ResolvedItemOperand resolved => Write(resolved.Expression, talemarkVersion),
        _ => throw new NotSupportedException($"Unknown item operand '{operand.GetType().Name}'."),
    };

    private static string PronounReference(string character, PronounForm form)
    {
        if (form == PronounForm.Subject) return Reference(character, Pronoun);
        if (TryGetPronounSpelling(form, out var property)) return Reference(character, Pronoun, property);
        return TryGetPossessiveSpelling(form, out var possessive)
            ? Reference(character, Pronoun, PossessivePronoun, possessive)
            : throw Invalid("Unknown pronoun form.");
    }

    private static string UnaryPrefix(UnaryExpr expression)
    {
        var expected = expression.Op == UnaryOp.Not ? ExprType.Bool : ExprType.Number;
        if (expression.Operand.Type != expected)
        {
            throw Invalid($"Unary '{expression.Op}' requires a {expected} operand.");
        }

        if (!TryGetSpelling(expression.Op, out var spelling)) throw Invalid("Unknown unary operator.");
        return expression.Op == UnaryOp.Not ? spelling + " " : spelling;
    }

    private static string BinaryOperator(BinaryExpr expression)
    {
        var left = expression.Left.Type;
        var right = expression.Right.Type;
        var valid = expression.Op switch
        {
            BinaryOp.Add or BinaryOp.Subtract or BinaryOp.Multiply or BinaryOp.Divide =>
                left == ExprType.Number && right == ExprType.Number,
            BinaryOp.And or BinaryOp.Or => left == ExprType.Bool && right == ExprType.Bool,
            BinaryOp.Equal or BinaryOp.NotEqual => left == right,
            _ => left == right && left is ExprType.Number or ExprType.Tier,
        };
        if (!valid)
        {
            throw Invalid($"Binary '{expression.Op}' cannot combine {left} and {right} operands.");
        }

        return TryGetSpelling(expression.Op, out var spelling) ? spelling : throw Invalid("Unknown binary operator.");
    }

    private readonly record struct FormatAction(Expr? Expression, string? Text, int ParentPrecedence, bool GroupEqual)
    {
        public static FormatAction ForExpression(Expr expression, int parentPrecedence, bool groupEqual) =>
            new(expression, null, parentPrecedence, groupEqual);

        public static FormatAction ForText(string text) => new(null, text, 0, false);
    }

    private static int Precedence(Expr expression) => expression switch
    {
        BinaryExpr { Op: BinaryOp.Or } => 1,
        BinaryExpr { Op: BinaryOp.And } => 2,
        UnaryExpr { Op: UnaryOp.Not } => 3,
        BinaryExpr { Op: BinaryOp.Equal or BinaryOp.NotEqual or BinaryOp.Less or BinaryOp.LessOrEqual
            or BinaryOp.Greater or BinaryOp.GreaterOrEqual } or ItemComparison => 4,
        BinaryExpr { Op: BinaryOp.Add or BinaryOp.Subtract } => 5,
        BinaryExpr { Op: BinaryOp.Multiply or BinaryOp.Divide } => 6,
        UnaryExpr { Op: UnaryOp.Round or UnaryOp.RoundUp or UnaryOp.RoundDown } => 7,
        UnaryExpr { Op: UnaryOp.Negate } => 8,
        NumberLiteral number when number.Value < ExactNumber.Zero => 8,
        UnaryExpr => throw Invalid("Unknown unary operator."),
        BinaryExpr => throw Invalid("Unknown binary operator."),
        _ => 9,
    };

    private static string Quote(string value, int talemarkVersion)
    {
        ArgumentNullException.ThrowIfNull(value);
        return talemarkVersion == 2
            ? TextVocabulary.QuoteMark + EscapeInterpolatedLiteral(value) + TextVocabulary.QuoteMark
            : QuotedStringSyntax.Quote(value);
    }

    private static string QuoteInterpolated(PlainTextTemplate template)
    {
        var content = new StringBuilder();
        foreach (var part in template.Parts)
        {
            switch (part)
            {
                case PlainTextLiteralPart literal:
                    content.Append(EscapeInterpolatedLiteral(literal.Text));
                    break;
                case PlainTextSubstitutionPart substitution:
                    content.Append(SceneVocabulary.InlineOpen)
                        .Append(Write(substitution.Value, 2));
                    foreach (var modifier in substitution.Modifiers)
                    {
                        content.Append(FormatPlainTextModifier(modifier));
                    }
                    content.Append(SceneVocabulary.InlineClose);
                    break;
                default:
                    throw new NotSupportedException($"Unknown plain-text template part '{part.GetType().Name}'.");
            }
        }

        return TextVocabulary.QuoteMark + content.ToString() + TextVocabulary.QuoteMark;
    }

    private static string FormatPlainTextModifier(PlainTextModifier modifier)
    {
        if (modifier.Name != OneManyTextModifier.ModifierName)
            return ExpressionVocabulary.ModifierMarker + modifier.Name;
        if (modifier.Singular is null || modifier.Plural is null)
            throw Invalid("#one-many requires two plain-text argument templates.");
        return $"{ExpressionVocabulary.ModifierMarker}{modifier.Name}(" +
            $"{QuotePlainTextArgument(modifier.Singular)}, {QuotePlainTextArgument(modifier.Plural)})";
    }

    private static string QuotePlainTextArgument(PlainTextTemplate template)
    {
        var content = new StringBuilder();
        foreach (var part in template.Parts)
        {
            switch (part)
            {
                case PlainTextLiteralPart literal:
                    content.Append(EscapeInterpolatedLiteral(literal.Text));
                    break;
                case PlainTextSubstitutionPart substitution:
                    content.Append(SceneVocabulary.InlineOpen)
                        .Append(Write(substitution.Value, 2));
                    foreach (var modifier in substitution.Modifiers)
                        content.Append(FormatPlainTextModifier(modifier));
                    content.Append(SceneVocabulary.InlineClose);
                    break;
                default:
                    throw new NotSupportedException($"Unknown plain-text template part '{part.GetType().Name}'.");
            }
        }
        return TextVocabulary.QuoteMark + content.ToString() + TextVocabulary.QuoteMark;
    }

    private static string EscapeInterpolatedLiteral(string value) =>
        value.Replace(TextVocabulary.EscapeMark.ToString(),
                $"{TextVocabulary.EscapeMark}{TextVocabulary.EscapeMark}")
            .Replace(TextVocabulary.QuoteMark.ToString(),
                $"{TextVocabulary.EscapeMark}{TextVocabulary.QuoteMark}")
            .Replace(SceneVocabulary.InlineOpen.ToString(),
                $"{TextVocabulary.EscapeMark}{SceneVocabulary.InlineOpen}")
            .Replace(SceneVocabulary.InlineClose.ToString(),
                $"{TextVocabulary.EscapeMark}{SceneVocabulary.InlineClose}");

    private static string Name(string value)
    {
        if (value is null || !IdentifierRules.IsValid(value))
        {
            throw Invalid($"'{value}' is not a valid Talemark identifier.");
        }

        return value;
    }

    private static string Character(EntityId character)
    {
        var name = Name(character.Value);
        if (name is Faction or Item or Flag or Var or True or False or ExpressionVocabulary.Visited or Not)
        {
            throw Invalid($"Character name '{name}' is reserved in Talemark expressions.");
        }

        return name;
    }

    private static string StatName(string value)
    {
        var name = Name(value);
        if (CharacterProperties.Contains(name))
        {
            throw Invalid($"Stat name '{name}' resolves to a text property in Talemark.");
        }

        return name;
    }

    private static string TierName(string value)
    {
        var name = Name(value);
        if (name is True or False or ExpressionVocabulary.Visited or Not)
        {
            throw Invalid($"Tier name '{name}' is reserved in Talemark expressions.");
        }

        return name;
    }

    private static ArgumentException Invalid(string message) => new(message, "expression");
}
