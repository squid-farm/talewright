using Talewright.Core.Identity;
using Talewright.Narrative.Templates;
using Talewright.Talemark.Analysis;
using Talewright.Rules.Expressions;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Vocabulary;

namespace Talewright.Talemark.Parsing;

internal static class PlainTextTemplateSyntax
{
    internal static bool HasSubstitutions(QuotedStringSyntax.Result literal)
    {
        for (var index = 0; index < literal.Value.Length; index++)
            if (literal.Value[index] == SceneVocabulary.InlineOpen &&
                !literal.EscapedBraceIndexes.Contains(index))
                return true;

        return false;
    }

    // An inserted fragment's 'scene' names sceneOwner, the scene that owns the slot.
    internal static IReadOnlyList<TemplateInline>? Parse(QuotedStringSyntax.Result literal,
        Func<int, SourceLocation> locate, StorySymbols symbols, DiagnosticBag diagnostics, SceneId? sceneOwner = null)
    {
        var previousOwner = symbols.Fragments.EnterOwner(sceneOwner);
        try
        {
            return ParseParts(literal, locate, symbols, diagnostics);
        }
        finally
        {
            symbols.Fragments.RestoreOwner(previousOwner);
        }
    }

    private static IReadOnlyList<TemplateInline>? ParseParts(QuotedStringSyntax.Result literal,
        Func<int, SourceLocation> locate, StorySymbols symbols, DiagnosticBag diagnostics)
    {
        var locations = literal.ValueOffsets.Select(locate)
            .Append(locate(Math.Max(0, literal.End - 1))).ToArray();
        var source = SourceText.Mapped(literal.Value, locations);
        var parts = new List<TemplateInline>();
        var textStart = 0;
        for (var index = 0; index < literal.Value.Length; index++)
        {
            if (literal.Value[index] != SceneVocabulary.InlineOpen || literal.EscapedBraceIndexes.Contains(index))
                continue;

            var close = FindClose(literal.Value, index);
            if (close < 0)
            {
                diagnostics.Error(CompilerDiagnosticCodes.UnclosedInlineConstruct,
                    "Unclosed substitution inside the quoted argument.", source.Locate(index));
                return null;
            }

            if (index > textStart)
                parts.Add(new TextTemplate(literal.Value[textStart..index]));

            var expressionText = literal.Value[(index + 1)..close];
            if (InlineParser.IsLoopBlockDirective(expressionText))
            {
                InlineParser.ReportLoopBlockDirective(diagnostics, source, index, close);
                return null;
            }

            if (InlineParser.TryReadReusableUse(expressionText, out var reusableUse))
            {
                var useSource = SourceText.Mapped(expressionText, locations[(index + 1)..(close + 1)]);
                var body = symbols.Fragments.ResolveQuotedUse(reusableUse, useSource,
                    new SourceRange(source.Locate(index), source.Locate(close + 1)), symbols, diagnostics);
                if (body is null)
                    return null;
                foreach (var inline in body)
                {
                    if (inline is TextTemplate text && parts is [.., TextTemplate previous])
                        parts[^1] = new TextTemplate(previous.Text + text.Text);
                    else
                        parts.Add(inline);
                }
                index = close;
                textStart = close + 1;
                continue;
            }

            if (ImageSyntax.IsCall(expressionText))
            {
                diagnostics.Error(CompilerDiagnosticCodes.InvalidModifier,
                    "Images are not allowed in plain-text modifier arguments.", source.Locate(index));
                return null;
            }

            var expressionSource = SourceText.Mapped(expressionText, locations[(index + 1)..(close + 1)]);
            var substitution = ExpressionParser.ParseSubstitution(expressionText, expressionSource.Locate(0),
                symbols, diagnostics, expressionSource.Locate, allowFormattedOutput: false);
            if (substitution is not SubstitutionTemplate bound)
                return null;
            parts.Add(bound);
            index = close;
            textStart = close + 1;
        }

        if (textStart < literal.Value.Length)
        {
            var text = literal.Value[textStart..];
            if (parts is [.., TextTemplate previous])
                parts[^1] = new TextTemplate(previous.Text + text);
            else
                parts.Add(new TextTemplate(text));
        }
        if (parts.Count == 0)
            parts.Add(new TextTemplate(string.Empty));
        return parts.AsReadOnly();
    }

    internal static int FindClose(string text, int open)
    {
        var depth = 1;
        for (var index = open + 1; index < text.Length; index++)
        {
            if (text[index] == TextVocabulary.QuoteMark)
            {
                var quoted = QuotedStringSyntax.Scan(text, index, text.Length);
                if (!quoted.Closed)
                    return -1;
                index = quoted.End - 1;
            }
            else if (text[index] == SceneVocabulary.InlineOpen)
                depth++;
            else if (text[index] == SceneVocabulary.InlineClose && --depth == 0)
                return index;
        }

        return -1;
    }

    internal static PlainTextTemplate ToExpressionTemplate(IReadOnlyList<TemplateInline> inlines) =>
        new(inlines.Select(inline => inline switch
        {
            TextTemplate literal => (PlainTextPart)new PlainTextLiteralPart(literal.Text),
            SubstitutionTemplate substitution => new PlainTextSubstitutionPart(substitution.Value,
                substitution.Modifiers.Select(ToPlainModifier).ToArray(), substitution.IsPlural,
                substitution.UseItemGrammar),
            _ => throw new InvalidOperationException("Unsupported plain-text template content."),
        }).ToArray());

    internal static bool UsesCustomModifiers(PlainTextTemplate template) =>
        template.Parts.OfType<PlainTextSubstitutionPart>().Any(part =>
            part.Modifiers.Any(modifier => !modifier.IsBuiltIn ||
                modifier.Singular is { } singular && UsesCustomModifiers(singular) ||
                modifier.Plural is { } plural && UsesCustomModifiers(plural)));

    private static PlainTextModifier ToPlainModifier(ITextModifier modifier) => modifier switch
    {
        OneManyTextModifier { SingularTemplate: { } singular, PluralTemplate: { } plural } =>
            new(OneManyTextModifier.ModifierName, ToExpressionTemplate(singular), ToExpressionTemplate(plural),
                IsBuiltIn: true),
        OneManyTextModifier selector =>
            new(OneManyTextModifier.ModifierName,
                new PlainTextTemplate([new PlainTextLiteralPart(selector.Singular)]),
                new PlainTextTemplate([new PlainTextLiteralPart(selector.Plural)]), IsBuiltIn: true),
        _ => new PlainTextModifier(modifier.Name, IsBuiltIn: TextModifierRegistry.IsBuiltIn(modifier)),
    };
}
