using Talewright.Core.Identity;
using Talewright.Core.State;
using Talewright.Narrative.Grammar;
using Talewright.Narrative.Rendering;
using Talewright.Narrative.Templates;
using Talewright.Rules.Expressions;
using Talewright.Talemark.Analysis;

namespace Talewright.Authoring;

internal static class AuthoringStatVisibility
{
    internal static bool IsVisible(StoryAnalysis analysis, StatId stat, IGameStateView state)
    {
        if (analysis.CharacterSheet is not { } sheet || !sheet.Stats)
            return false;
        if (!sheet.StatRules.TryGetValue(stat, out var condition))
            return true;
        if (!CanEvaluate(condition, state))
            return false;
        var renderer = new TemplateRenderer(EnglishGrammar.Instance, NamedPredicateRegistry.Empty);
        return ExpressionEvaluator.IsTrue(condition,
            renderer.WithPlainTextRenderer(new EvaluationContext(state, NamedPredicateRegistry.Empty)));
    }

    // Exported ruleset metadata cannot establish whether effective stats have project-defined modifiers.
    private static bool CanEvaluate(Expr expression, IGameStateView state) => expression switch
    {
        UnaryExpr unary => CanEvaluate(unary.Operand, state),
        BinaryExpr binary => CanEvaluate(binary.Left, state) && CanEvaluate(binary.Right, state),
        HasItem hasItem => hasItem.Quantity is null || CanEvaluate(hasItem.Quantity, state),
        InterpolatedTextExpr interpolated => interpolated.Template.Parts
            .OfType<PlainTextSubstitutionPart>()
            .All(part => CanEvaluate(part.Value, state) &&
                part.Modifiers.All(modifier =>
                    modifier.IsBuiltIn &&
                    (modifier.Singular is null || CanEvaluate(modifier.Singular, state)) &&
                    (modifier.Plural is null || CanEvaluate(modifier.Plural, state)))),
        StandingTierRef => state.Ruleset.Tiers.Count > 0,
        NumberLiteral or BoolLiteral or TextLiteral or TierLiteral or StandingRef or FlagRef or VarRef or TextVarRef or LoopItemRef
            or NameRef or PronounRef or FactionNameRef or ItemNameRef or ItemPropertyRef or Visited
            or SceneVisitCountRef or InventoryCountRef or InventoryItemNameRef or InventoryItemPropertyRef
            or ItemComparison or ItemReferencePropertyRef => true,
        _ => false,
    };

    private static bool CanEvaluate(PlainTextTemplate template, IGameStateView state) =>
        template.Parts.OfType<PlainTextSubstitutionPart>()
            .All(part => CanEvaluate(part.Value, state) &&
                part.Modifiers.All(modifier =>
                    modifier.IsBuiltIn &&
                    (modifier.Singular is null || CanEvaluate(modifier.Singular, state)) &&
                    (modifier.Plural is null || CanEvaluate(modifier.Plural, state))));
}
