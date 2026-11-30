using Talewright.Narrative.Templates;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Vocabulary;

namespace Talewright.Talemark.Parsing;

internal static class PlainTextTemplateSyntax
{
    internal static bool HasSubstitutions(QuotedStringSyntax.Result literal) =>
        Enumerable.Range(0, literal.Value.Length).Any(index =>
            literal.Value[index] == SceneVocabulary.InlineOpen && !literal.EscapedBraceIndexes.Contains(index));

    internal static IReadOnlyList<TemplateInline>? Parse(QuotedStringSyntax.Result literal,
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
            parts.Add(new TextTemplate(literal.Value[textStart..]));
        if (parts.Count == 0)
            parts.Add(new TextTemplate(string.Empty));
        return parts.AsReadOnly();
    }

    internal static int FindClose(string text, int open)
    {
        var depth = 1;
        var previousQuoteStart = -1;
        var previousQuoteEnd = -1;
        for (var index = open + 1; index < text.Length; index++)
        {
            if (text[index] == TextVocabulary.QuoteMark)
            {
                var version = QuotedStringSyntax.IsOneManyArgument(text, index, previousQuoteStart, previousQuoteEnd)
                    ? 2 : 1;
                var quoted = QuotedStringSyntax.Scan(text, index, text.Length, talemarkVersion: version);
                if (!quoted.Closed)
                    return -1;
                previousQuoteStart = index;
                previousQuoteEnd = quoted.End;
                index = quoted.End - 1;
            }
            else if (text[index] == SceneVocabulary.InlineOpen)
                depth++;
            else if (text[index] == SceneVocabulary.InlineClose && --depth == 0)
                return index;
        }

        return -1;
    }
}
