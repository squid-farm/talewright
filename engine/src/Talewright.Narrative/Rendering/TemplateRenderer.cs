using System.Text;
using Talewright.Core.State;
using Talewright.Core.World;
using Talewright.Narrative.Grammar;
using Talewright.Narrative.Templates;
using Talewright.Rules.Expressions;

namespace Talewright.Narrative.Rendering;

/// <summary>
/// Renders template ASTs against a read-only game state. The renderer does not mutate state directly, but a
/// play context can resolve a skill-check expression and record its event during rendering.
/// </summary>
public sealed class TemplateRenderer
{
    private readonly IGrammar _grammar;
    private readonly NamedPredicateRegistry _predicates;
    private readonly TextModifierRegistry _modifiers;
    private readonly Func<PlainTextTemplate, EvaluationContext, string> _plainTextRenderer;

    public TemplateRenderer(IGrammar grammar, NamedPredicateRegistry predicates, TextModifierRegistry? modifiers = null)
    {
        _grammar = grammar;
        _modifiers = modifiers ?? TextModifierRegistry.CreateDefault();
        _plainTextRenderer = RenderPlainText;
        _predicates = predicates.WithPlainTextRenderer(_plainTextRenderer);
    }

    public TemplateRenderer()
        : this(EnglishGrammar.Instance, NamedPredicateRegistry.Empty)
    {
    }

    public IGrammar Grammar => _grammar;

    public NamedPredicateRegistry Predicates => _predicates;

    public RenderedDocument Render(IEnumerable<TemplateBlock> blocks, IGameStateView state)
        => Render(blocks, CreateEvaluationContext(state));

    public RenderedDocument Render(IEnumerable<TemplateBlock> blocks, EvaluationContext context)
    {
        context = WithPlainTextRenderer(context);
        var output = new List<RenderedBlock>();
        RenderBlocks(blocks, context, output);
        return new RenderedDocument(output);
    }

    /// <summary>Renders inline content only (choice labels, titles).</summary>
    public IReadOnlyList<RenderedInline> RenderInlines(IEnumerable<TemplateInline> inlines, IGameStateView state)
        => RenderInlines(inlines, CreateEvaluationContext(state));

    public IReadOnlyList<RenderedInline> RenderInlines(IEnumerable<TemplateInline> inlines, EvaluationContext context)
    {
        context = WithPlainTextRenderer(context);
        if (inlines is IReadOnlyList<TemplateInline> { Count: 1 } single && single[0] is TextTemplate text)
        {
            if (string.IsNullOrWhiteSpace(text.Text))
                return [];
            var normalized = CollapseSpaces(text.Text).Trim();
            return [new RenderedText(normalized, TextStyle.None)];
        }

        var output = new List<RenderedInline>();
        RenderInlines(inlines, TextStyle.None, context, output);
        return Normalize(output, preserveWhitespace: false);
    }

    public EvaluationContext CreateEvaluationContext(IGameStateView state,
        Func<SkillCheckExpr, Value>? resolveSkillCheck = null) =>
        new(state, _predicates)
        {
            ResolveSkillCheck = resolveSkillCheck,
        };

    public EvaluationContext WithPlainTextRenderer(EvaluationContext context)
    {
        var predicates = context.Predicates.WithPlainTextRenderer(_plainTextRenderer);
        return ReferenceEquals(context.Predicates, predicates)
            ? context
            : context with { Predicates = predicates };
    }

    public string RenderPlainText(PlainTextTemplate template, EvaluationContext context)
    {
        context = WithPlainTextRenderer(context);
        var output = new StringBuilder();
        foreach (var part in template.Parts)
        {
            switch (part)
            {
                case PlainTextLiteralPart literal:
                    output.Append(literal.Text);
                    break;
                case PlainTextSubstitutionPart substitution:
                    output.Append(SubstitutePlainText(substitution, context));
                    break;
                default:
                    throw new NotSupportedException($"Unknown plain-text template part '{part.GetType().Name}'.");
            }
        }
        return output.ToString();
    }

    private void RenderBlocks(IEnumerable<TemplateBlock> blocks, EvaluationContext context, List<RenderedBlock> output)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case ParagraphTemplate p:
                    var inlines = Render(p.Inlines, context);
                    if (inlines.Count > 0)
                    {
                        output.Add(new RenderedParagraph(inlines));
                    }

                    break;
                case BlankLineTemplate:
                    output.Add(new RenderedBlankLine());
                    break;
                case SpeechTemplate s:
                    var speaker = context.State.GetCharacterDefinition(s.Speaker);
                    output.Add(new RenderedSpeech(s.Speaker, speaker.FirstName,
                        s.Paragraphs.Select(paragraph => Render(paragraph, context)).ToArray()));
                    break;
                case ConditionalBlockTemplate c:
                    RenderBlocks(ExpressionEvaluator.IsTrue(c.Condition, context) ? c.Then : c.Else, context, output);
                    break;
                default:
                    throw new NotSupportedException($"Unknown block {block.GetType().Name}.");
            }
        }
    }

    private IReadOnlyList<RenderedInline> Render(IEnumerable<TemplateInline> inlines, EvaluationContext context)
    {
        if (inlines is IReadOnlyList<TemplateInline> { Count: 1 } paragraph &&
            paragraph[0] is BlankLineInlineTemplate)
            return [new RenderedBlankLineInline()];

        var output = new List<RenderedInline>();
        RenderInlines(inlines, TextStyle.None, context, output);
        return Normalize(output, preserveWhitespace: true);
    }

    private void RenderInlines(IEnumerable<TemplateInline> inlines, TextStyle style, EvaluationContext context, List<RenderedInline> output)
    {
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case TextTemplate t:
                    output.Add(new RenderedText(t.Text, style));
                    break;
                case StyledTemplate s:
                    RenderInlines(s.Children, style | s.Style, context, output);
                    break;
                case LineBreakTemplate:
                    output.Add(new RenderedLineBreak());
                    break;
                case MediaTemplate m:
                    output.Add(new RenderedMedia(m.MediaId, RenderAlt(m, context))
                    {
                        Style = style,
                        Accessibility = m.Accessibility,
                    });
                    break;
                case SubstitutionTemplate s:
                    output.Add(new RenderedText(Substitute(s, context), style));
                    break;
                case ConditionalInlineTemplate c:
                    RenderInlines(ExpressionEvaluator.IsTrue(c.Condition, context) ? c.Then : c.Else, style, context, output);
                    break;
                default:
                    throw new NotSupportedException($"Unknown inline {inline.GetType().Name}.");
            }
        }
    }

    private string RenderAlt(MediaTemplate media, EvaluationContext context)
    {
        if (media.AltTemplate is not { } alt)
        {
            return media.AltText;
        }

        var rendered = new List<RenderedInline>();
        RenderInlines(alt, TextStyle.None, context, rendered);
        return RenderedInline.ToPlainText(Normalize(rendered, preserveWhitespace: false));
    }

    private string Substitute(SubstitutionTemplate substitution, EvaluationContext context)
    {
        var evaluated = ExpressionEvaluator.Evaluate(substitution.Value, context);
        var text = evaluated.Type == ExprType.Number
            ? evaluated.ExactNumber.ToDisplayString()
            : evaluated.ToString();
        if (substitution.Modifiers.Count == 0)
            return text;

        var itemOperand = substitution.Value switch
        {
            ItemNameRef itemName => itemName.Item,
            InventoryItemNameRef inventoryItemName => inventoryItemName.Item,
            _ => null,
        };
        var item = substitution.UseItemGrammar && itemOperand?.Resolve(context) is { } itemId
            && context.State.World.Items.TryGetValue(itemId, out var resolvedItem)
                ? resolvedItem
                : null;
        var isPlural = item is not null
            ? item.NameAgreement == GrammaticalNumber.Plural
            : substitution.Value is PronounRef pronoun
                ? context.State.GetCharacterDefinition(pronoun.Character).Pronouns.Agreement == GrammaticalNumber.Plural
                : substitution.IsPlural;
        var modifierContext = new ModifierContext(_grammar, isPlural, item?.Uncountable ?? false)
        {
            NumberValue = evaluated.Type == ExprType.Number ? evaluated.Number : null,
            ExactNumberValue = evaluated.Type == ExprType.Number ? evaluated.ExactNumber : null,
        };
        foreach (var modifier in substitution.Modifiers)
        {
            if (modifier is OneManyTextModifier { SingularTemplate: { } singular, PluralTemplate: { } plural } selector)
            {
                var rendered = new List<RenderedInline>();
                RenderInlines(selector.SelectPlural(modifierContext) ? plural : singular, TextStyle.None, context, rendered);
                text = RenderedInline.ToPlainText(rendered);
            }
            else
                text = modifier.Apply(text, modifierContext);
        }

        return text;
    }

    private string SubstitutePlainText(PlainTextSubstitutionPart substitution, EvaluationContext context)
    {
        var evaluated = ExpressionEvaluator.Evaluate(substitution.Value, context);
        var text = evaluated.Type == ExprType.Number
            ? evaluated.ExactNumber.ToDisplayString()
            : evaluated.ToString();
        if (substitution.Modifiers.Count == 0)
            return text;

        var itemOperand = substitution.Value switch
        {
            ItemNameRef itemName => itemName.Item,
            InventoryItemNameRef inventoryItemName => inventoryItemName.Item,
            _ => null,
        };
        var item = substitution.UseItemGrammar && itemOperand?.Resolve(context) is { } itemId
            && context.State.World.Items.TryGetValue(itemId, out var resolvedItem)
                ? resolvedItem
                : null;
        var isPlural = item is not null
            ? item.NameAgreement == GrammaticalNumber.Plural
            : substitution.Value is PronounRef pronoun
                ? context.State.GetCharacterDefinition(pronoun.Character).Pronouns.Agreement == GrammaticalNumber.Plural
                : substitution.IsPlural;
        var modifierContext = new ModifierContext(_grammar, isPlural, item?.Uncountable ?? false)
        {
            NumberValue = evaluated.Type == ExprType.Number ? evaluated.Number : null,
            ExactNumberValue = evaluated.Type == ExprType.Number ? evaluated.ExactNumber : null,
        };
        foreach (var modifier in substitution.Modifiers)
        {
            if (modifier.Name == OneManyTextModifier.ModifierName)
            {
                if (modifier.Singular is null || modifier.Plural is null)
                    throw new InvalidOperationException("#one-many requires singular and plural text templates.");
                var selector = new OneManyTextModifier(string.Empty, string.Empty);
                text = RenderPlainText(selector.SelectPlural(modifierContext)
                    ? modifier.Plural : modifier.Singular, context);
                continue;
            }

            if (!_modifiers.TryGet(modifier.Name, out var textModifier))
                throw new InvalidOperationException($"Plain-text modifier '#{modifier.Name}' is not registered.");
            if (!textModifier.AcceptsInput(TextModifierValueKind.Text) ||
                textModifier.OutputKind != TextModifierValueKind.Text)
                throw new InvalidOperationException($"Plain-text modifier '#{modifier.Name}' does not produce plain text.");
            text = textModifier.Apply(text, modifierContext);
        }
        return text;
    }

    /// <summary>
    /// Merges adjacent runs with the same style and removes lines with no visible content. For non-narrative
    /// inline text, also collapses spaces and trims the edges.
    /// </summary>
    private static IReadOnlyList<RenderedInline> Normalize(List<RenderedInline> inlines, bool preserveWhitespace)
    {
        var merged = new List<RenderedInline>();
        var buffer = new StringBuilder();
        TextStyle? bufferStyle = null;
        var lineStart = 0;
        var lineHasContent = false;

        void Flush()
        {
            if (bufferStyle is { } s && buffer.Length > 0)
            {
                merged.Add(new RenderedText(buffer.ToString(), s));
            }

            buffer.Clear();
            bufferStyle = null;
        }

        foreach (var inline in inlines)
        {
            if (inline is RenderedText text)
            {
                lineHasContent |= !string.IsNullOrWhiteSpace(text.Text);
                if (bufferStyle != text.Style)
                {
                    Flush();
                    bufferStyle = text.Style;
                }

                buffer.Append(text.Text);
            }
            else if (inline is RenderedLineBreak)
            {
                Flush();
                if (lineHasContent)
                {
                    merged.Add(inline);
                }
                else
                {
                    merged.RemoveRange(lineStart, merged.Count - lineStart);
                }

                lineStart = merged.Count;
                lineHasContent = false;
            }
            else
            {
                Flush();
                merged.Add(inline);
                lineHasContent = true;
            }
        }

        Flush();
        if (!lineHasContent)
        {
            merged.RemoveRange(lineStart, merged.Count - lineStart);
        }

        if (merged.Count > 0 && merged[^1] is RenderedLineBreak)
        {
            merged.RemoveAt(merged.Count - 1);
        }

        for (var i = 0; !preserveWhitespace && i < merged.Count; i++)
        {
            if (merged[i] is RenderedText t)
            {
                var collapsed = CollapseSpaces(t.Text);
                if (i == 0)
                {
                    collapsed = collapsed.TrimStart();
                }

                if (i == merged.Count - 1)
                {
                    collapsed = collapsed.TrimEnd();
                }

                merged[i] = t with { Text = collapsed };
            }
        }

        merged.RemoveAll(i => i is RenderedText { Text.Length: 0 });
        return merged;
    }

    private static string CollapseSpaces(string text)
    {
        if (!text.Contains("  ", StringComparison.Ordinal))
            return text;

        var sb = new StringBuilder(text.Length);
        var lastWasSpace = false;
        foreach (var c in text)
        {
            var isSpace = c == ' ';
            if (!(isSpace && lastWasSpace))
            {
                sb.Append(c);
            }

            lastWasSpace = isSpace;
        }

        return sb.ToString();
    }
}
