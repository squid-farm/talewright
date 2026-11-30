using Talewright.Narrative.Templates;
using Talewright.Rules.Expressions;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Vocabulary;

namespace Talewright.Talemark.Parsing;

internal static class PlainTextTemplateSyntax
{
    internal static bool HasSubstitutions(QuotedStringSyntax.Result literal)
    {
        for (var index = 0; index < literal.Value.Length; index++)
        {
            if (literal.Value[index] == SceneVocabulary.InlineOpen &&
                !literal.EscapedBraceIndexes.Contains(index))
                return true;
        }

        return false;
    }

    internal static PlainTextTemplate? Parse(QuotedStringSyntax.Result literal,
        Func<int, SourceLocation> locate, StorySymbols symbols, DiagnosticBag diagnostics, int nestingDepth = 0)
    {
        if (literal.NestingLimitOffset >= 0)
        {
            diagnostics.Error(CompilerDiagnosticCodes.NestingLimitExceeded,
                $"Expression is nested more than ExpressionSyntaxParser.MaximumNestingDepth levels deep.",
                locate(literal.NestingLimitOffset));
            return null;
        }

        var sourceLocations = literal.ValueOffsets.Select(locate)
            .Append(locate(Math.Max(0, literal.End - 1))).ToArray();
        var source = SourceText.Mapped(literal.Value, sourceLocations);
        var parts = new List<PlainTextPart>();
        var textStart = 0;
        for (var index = 0; index < literal.Value.Length; index++)
        {
            if (literal.Value[index] != SceneVocabulary.InlineOpen ||
                literal.EscapedBraceIndexes.Contains(index))
                continue;

            if (nestingDepth >= ExpressionSyntaxParser.MaximumNestingDepth)
            {
                diagnostics.Error(CompilerDiagnosticCodes.NestingLimitExceeded,
                    $"Expression is nested more than {ExpressionSyntaxParser.MaximumNestingDepth} levels deep.",
                    source.Locate(index));
                return null;
            }

            var close = FindClose(literal.Value, index, source, diagnostics);
            if (close < 0)
                return null;

            if (index > textStart)
                parts.Add(new PlainTextLiteralPart(literal.Value[textStart..index]));

            var expressionText = literal.Value[(index + 1)..close];
            if (ImageSyntax.IsCall(expressionText))
            {
                diagnostics.Error(CompilerDiagnosticCodes.InvalidModifier,
                    "Images are not allowed in plain-text expression strings or '#one-many' arguments.",
                    source.Locate(index));
                return null;
            }

            var expressionSource = SourceText.Mapped(expressionText,
                sourceLocations[(index + 1)..(close + 1)]);
            var substitution = ExpressionParser.ParseSubstitution(expressionText, expressionSource.Locate(0),
                symbols, diagnostics, expressionSource.Locate, allowFormattedOutput: false);
            if (substitution is not SubstitutionTemplate bound)
            {
                if (!diagnostics.HasErrors)
                    diagnostics.Error(CompilerDiagnosticCodes.InvalidModifier,
                        "Only plain-text substitutions are allowed in expression strings.",
                        source.Locate(index));
                return null;
            }

            var modifiers = bound.Modifiers.Select(PlainModifier).ToArray();
            parts.Add(new PlainTextSubstitutionPart(bound.Value, modifiers, bound.IsPlural,
                bound.UseItemGrammar));
            index = close;
            textStart = close + 1;
        }

        if (textStart < literal.Value.Length)
            parts.Add(new PlainTextLiteralPart(literal.Value[textStart..]));
        if (parts.Count == 0)
            parts.Add(new PlainTextLiteralPart(string.Empty));
        return new PlainTextTemplate(parts.AsReadOnly());
    }

    internal static bool TryGetLiteral(PlainTextTemplate template, out string text)
    {
        if (template.Parts.All(part => part is PlainTextLiteralPart))
        {
            text = string.Concat(template.Parts.Cast<PlainTextLiteralPart>().Select(part => part.Text));
            return true;
        }

        text = string.Empty;
        return false;
    }

    private static PlainTextModifier PlainModifier(ITextModifier modifier) => modifier switch
    {
        OneManyTextModifier { SingularTemplate: { } singular, PluralTemplate: { } plural } =>
            new(OneManyTextModifier.ModifierName, singular, plural),
        OneManyTextModifier oneMany =>
            new(OneManyTextModifier.ModifierName,
                new PlainTextTemplate([new PlainTextLiteralPart(oneMany.Singular)]),
                new PlainTextTemplate([new PlainTextLiteralPart(oneMany.Plural)])),
        _ => new PlainTextModifier(modifier.Name),
    };

    private static int FindClose(string text, int open, SourceText source, DiagnosticBag diagnostics)
    {
        var depth = 1;
        for (var index = open + 1; index < text.Length; index++)
        {
            var character = text[index];
            if (character == TextVocabulary.QuoteMark)
            {
                var quoted = QuotedStringSyntax.Scan(text, index, text.Length);
                if (!quoted.Closed)
                {
                    diagnostics.Error(CompilerDiagnosticCodes.InvalidExpression,
                        quoted.Error ?? QuotedStringSyntax.Unterminated, source.Locate(quoted.ErrorOffset));
                    return -1;
                }

                index = quoted.End - 1;
                continue;
            }

            if (character == SceneVocabulary.InlineOpen)
            {
                depth++;
                if (depth > ExpressionSyntaxParser.MaximumNestingDepth)
                {
                    diagnostics.Error(CompilerDiagnosticCodes.NestingLimitExceeded,
                        $"Expression is nested more than {ExpressionSyntaxParser.MaximumNestingDepth} levels deep.",
                        source.Locate(index));
                    return -1;
                }
            }
            else if (character == SceneVocabulary.InlineClose)
            {
                depth--;
                if (depth == 0)
                    return index;
            }
        }

        diagnostics.Error(CompilerDiagnosticCodes.UnclosedInlineConstruct,
            $"Unclosed '{SceneVocabulary.InlineOpen}' substitution inside the string.",
            source.Locate(open));
        return -1;
    }
}
