using System.Text.Json;
using System.Text;
using Talewright.Core.State;
using Talewright.Narrative.Grammar;
using Talewright.Narrative.Rendering;
using Talewright.Narrative.Templates;
using Talewright.Rules.Expressions;
using Talewright.Talemark.Analysis;
using Talewright.Talemark.Vocabulary;

namespace Talewright.Authoring;

public sealed record PreviewStep(string Name, string Value);
public sealed record SubstitutionPreview(SourceRange Range, string? Value, IReadOnlyList<PreviewStep> Steps,
    string? UnavailableReason)
{
    public string PlainText => Value is null
        ? $"Preview unavailable: {UnavailableReason}"
        : $"Result: {StoryPreview.Quote(Value)} (default)\nAuthored defaults, not current gameplay state.\n\n" +
          string.Join("\n", Steps.Select(step => $"{step.Name}: {StoryPreview.Quote(step.Value)}"));
}

/// <summary>Read-only examples from typed substitutions; never invokes project registrations.</summary>
public static class StoryPreview
{
    public const int MaximumHintLength = 40;
    private static readonly JsonSerializerOptions QuoteOptions = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static IReadOnlyList<SubstitutionPreview> Get(StoryAnalysis analysis, string file)
    {
        if (analysis.Diagnostics.Any(diagnostic => diagnostic.Code is AuthoringDiagnosticCodes.CustomFeaturesUnavailable or AuthoringDiagnosticCodes.StoryAnalysisUnavailable))
            throw new InvalidOperationException("Preview is unavailable until project authoring metadata is supplied and valid.");
        if (analysis.World is not { } world) return [];
        var state = GameState.CreateInitial(world, 0);
        var renderer = new TemplateRenderer(EnglishGrammar.Instance, NamedPredicateRegistry.Empty);
        var context = renderer.WithPlainTextRenderer(new EvaluationContext(state, NamedPredicateRegistry.Empty));
        return analysis.Substitutions.Where(substitution => substitution.Range.Start.File == file)
            .Select(substitution => Preview(analysis, substitution, context)).ToArray();
    }

    public static string HintLabel(string value)
    {
        var label = Quote(value);
        if (label.Length <= MaximumHintLength) return label;
        var length = MaximumHintLength - 4;
        if (char.IsHighSurrogate(label[length - 1])) length--;
        return label[..length] + "...\"";
    }

    internal static string Quote(string value) => JsonSerializer.Serialize(value, QuoteOptions);

    private static SubstitutionPreview Preview(StoryAnalysis analysis, AuthoredSubstitution substitution, EvaluationContext context)
    {
        var template = substitution.Template;
        if (UsesUnavailableStat(template.Value, analysis, context.State))
            return new(substitution.Range, null, [],
                "This substitution uses a stat hidden from the player or whose visibility is unavailable for this gameplay state.");

        // Direct variables are previewed only when they have an explicit manifest default.
        var variable = template.Value switch
        {
            VarRef reference => reference.Variable.Value,
            TextVarRef reference => reference.Variable.Value,
            _ => null,
        };
        var declaredDefault = variable is not null && analysis.Tokens.Any(token =>
            token.ManifestPath is { Count: 2 } path && path[0] == ManifestVocabulary.Vars && path[1] == variable);
        if (template.Value is InventoryItemNameRef)
            return new(substitution.Range, null, [], "Held item names depend on gameplay state; no default example is shown.");
        var numericSelector = template.Modifiers.Any(modifier => modifier is OneManyTextModifier);
        var numericDefault = (numericSelector || ContainsNumericModifier(template.Value)) &&
            template.Value.Type == ExprType.Number &&
            HasNumericDefault(template.Value, analysis);
        var interpolatedDefault = template.Value is InterpolatedTextExpr interpolated &&
            HasPreviewablePlainText(interpolated.Template, analysis) &&
            !HasCustomPlainTextModifier(interpolated.Template);
        if (!declaredDefault &&
            !numericDefault &&
            !interpolatedDefault &&
            template.Value is not (NameRef or PronounRef or ItemNameRef { Item: FixedItemOperand } or FactionNameRef or
                ItemPropertyRef or InventoryItemPropertyRef or
                TextLiteral or NumberLiteral or BoolLiteral or TierLiteral))
            return new(substitution.Range, null, [], "This value depends on gameplay state; no default example is shown.");
        if (template.Modifiers.Any(modifier => !TextModifierRegistry.IsBuiltIn(modifier)))
            return new(substitution.Range, null, [], "Custom or metadata-only manipulators are not executed while editing.");
        if (template.Value is InterpolatedTextExpr interpolatedValue &&
            HasCustomPlainTextModifier(interpolatedValue.Template))
            return new(substitution.Range, null, [], "Custom manipulators are not executed while editing.");

        var evaluated = ExpressionEvaluator.Evaluate(template.Value, context);
        var value = evaluated.Type == ExprType.Number
            ? evaluated.ExactNumber.ToDisplayString()
            : evaluated.ToString();
        var steps = new List<PreviewStep> { new("Input", value) };
        var item = template.Value is ItemNameRef { Item: FixedItemOperand } itemName
            && itemName.Item.Resolve(context) is { } itemId
            && context.State.World.Items.TryGetValue(itemId, out var resolvedItem)
                ? resolvedItem
                : null;
        var plural = item is not null
            ? item.NameAgreement == Talewright.Core.World.GrammaticalNumber.Plural
            : template.Value is PronounRef pronoun
                ? context.State.GetCharacterDefinition(pronoun.Character).Pronouns.Agreement ==
                  Talewright.Core.World.GrammaticalNumber.Plural
                : template.IsPlural;
        var modifierContext = new ModifierContext(EnglishGrammar.Instance, plural, item?.Uncountable ?? false)
        {
            NumberValue = evaluated.Type == ExprType.Number ? evaluated.Number : null,
            ExactNumberValue = evaluated.Type == ExprType.Number ? evaluated.ExactNumber : null,
        };
        foreach (var modifier in template.Modifiers)
        {
            if (modifier is OneManyTextModifier { SingularTemplate: { } singular, PluralTemplate: { } pluralTemplate } selector)
            {
                var text = new StringBuilder();
                foreach (var part in selector.SelectPlural(modifierContext) ? pluralTemplate : singular)
                {
                    if (part is TextTemplate literal)
                        text.Append(literal.Text);
                    else if (part is SubstitutionTemplate nested)
                    {
                        var preview = Preview(analysis, new(substitution.Range, nested), context);
                        if (preview.Value is null)
                            return new(substitution.Range, null, [], preview.UnavailableReason);
                        text.Append(preview.Value);
                    }
                    else
                        throw new InvalidOperationException("Unsupported plain-text modifier argument.");
                }
                value = text.ToString();
            }
            else
                value = modifier.Apply(value, modifierContext);
            steps.Add(new(AuthoringSyntaxVocabulary.FormatModifier(modifier.Name), value));
        }
        return new(substitution.Range, value, steps.AsReadOnly(), null);
    }

    private static bool UsesUnavailableStat(Expr expression, StoryAnalysis analysis, IGameStateView state) =>
        expression switch
        {
            StatRef stat => state.Ruleset.Modifiers.Count > 0 ||
                !AuthoringStatVisibility.IsVisible(analysis, stat.Stat, state),
            SkillCheckExpr check => !AuthoringStatVisibility.IsVisible(analysis, check.Skill, state),
            UnaryExpr unary => UsesUnavailableStat(unary.Operand, analysis, state),
            BinaryExpr binary => UsesUnavailableStat(binary.Left, analysis, state) ||
                UsesUnavailableStat(binary.Right, analysis, state),
            InterpolatedTextExpr interpolated => interpolated.Template.Parts
                .OfType<PlainTextSubstitutionPart>()
                .Any(part => UsesUnavailableStat(part.Value, analysis, state) ||
                    part.Modifiers.Any(modifier =>
                        (modifier.Singular is { } singular && UsesUnavailableStat(singular, analysis, state)) ||
                        (modifier.Plural is { } plural && UsesUnavailableStat(plural, analysis, state)))),
            _ => false,
        };

    private static bool UsesUnavailableStat(PlainTextTemplate template, StoryAnalysis analysis, IGameStateView state) =>
        template.Parts.OfType<PlainTextSubstitutionPart>()
            .Any(part => UsesUnavailableStat(part.Value, analysis, state) ||
                part.Modifiers.Any(modifier =>
                    (modifier.Singular is { } singular && UsesUnavailableStat(singular, analysis, state)) ||
                    (modifier.Plural is { } plural && UsesUnavailableStat(plural, analysis, state))));

    private static bool HasPreviewablePlainText(PlainTextTemplate template, StoryAnalysis analysis) =>
        template.Parts.OfType<PlainTextSubstitutionPart>()
            .All(part => IsPreviewable(part.Value, analysis) &&
                part.Modifiers.All(modifier =>
                    (modifier.Singular is null || HasPreviewablePlainText(modifier.Singular, analysis)) &&
                    (modifier.Plural is null || HasPreviewablePlainText(modifier.Plural, analysis))));

    private static bool IsPreviewable(Expr expression, StoryAnalysis analysis) => expression switch
    {
        VarRef variable => HasDeclaredDefault(variable.Variable.Value, analysis),
        TextVarRef variable => HasDeclaredDefault(variable.Variable.Value, analysis),
        LoopItemRef or LoopNumberRef => false,
        InterpolatedTextExpr interpolated => HasPreviewablePlainText(interpolated.Template, analysis),
        UnaryExpr unary => IsPreviewable(unary.Operand, analysis),
        BinaryExpr binary => IsPreviewable(binary.Left, analysis) && IsPreviewable(binary.Right, analysis),
        NameRef or PronounRef or ItemNameRef { Item: FixedItemOperand } or FactionNameRef or
            ItemPropertyRef or InventoryItemPropertyRef or TextLiteral or NumberLiteral or BoolLiteral or TierLiteral => true,
        _ => expression.Type == ExprType.Number && HasNumericDefault(expression, analysis),
    };

    private static bool HasDeclaredDefault(string variable, StoryAnalysis analysis) =>
        analysis.Tokens.Any(token =>
            token.ManifestPath is { Count: 2 } path && path[0] == ManifestVocabulary.Vars && path[1] == variable);

    private static bool HasCustomPlainTextModifier(PlainTextTemplate template) =>
        template.Parts.OfType<PlainTextSubstitutionPart>().Any(part =>
            HasCustomPlainTextModifier(part.Value) ||
            part.Modifiers.Any(modifier => !modifier.IsBuiltIn) ||
            part.Modifiers.Any(modifier =>
                (modifier.Singular is { } singular && HasCustomPlainTextModifier(singular)) ||
                (modifier.Plural is { } plural && HasCustomPlainTextModifier(plural))));

    private static bool HasCustomPlainTextModifier(Expr expression) => expression switch
    {
        InterpolatedTextExpr interpolated => HasCustomPlainTextModifier(interpolated.Template),
        UnaryExpr unary => HasCustomPlainTextModifier(unary.Operand),
        BinaryExpr binary => HasCustomPlainTextModifier(binary.Left) || HasCustomPlainTextModifier(binary.Right),
        _ => false,
    };

    private static bool ContainsNumericModifier(Expr expression) => expression switch
    {
        UnaryExpr { Op: UnaryOp.Round or UnaryOp.RoundUp or UnaryOp.RoundDown } => true,
        UnaryExpr unary => ContainsNumericModifier(unary.Operand),
        BinaryExpr binary => ContainsNumericModifier(binary.Left) || ContainsNumericModifier(binary.Right),
        _ => false,
    };

    private static bool HasNumericDefault(Expr expression, StoryAnalysis analysis) => expression switch
    {
        NumberLiteral => true,
        VarRef reference => analysis.Tokens.Any(token =>
            token.ManifestPath is { Count: 2 } path &&
            path[0] == ManifestVocabulary.Vars && path[1] == reference.Variable.Value),
        StatRef or StandingRef or SceneVisitCountRef or InventoryCountRef or ItemPropertyRef
            or InventoryItemPropertyRef => true,
        UnaryExpr { Op: UnaryOp.Negate or UnaryOp.Round or UnaryOp.RoundUp or UnaryOp.RoundDown } unary =>
            HasNumericDefault(unary.Operand, analysis),
        BinaryExpr { Op: BinaryOp.Add or BinaryOp.Subtract or BinaryOp.Multiply or BinaryOp.Divide } binary =>
            HasNumericDefault(binary.Left, analysis) && HasNumericDefault(binary.Right, analysis),
        _ => false,
    };
}
