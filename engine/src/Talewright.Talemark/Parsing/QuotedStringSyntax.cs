using System.Text;
using Talewright.Narrative.Templates;
using Talewright.Talemark.Vocabulary;

namespace Talewright.Talemark.Parsing;

internal static class QuotedStringSyntax
{
    internal static readonly string InvalidEscape =
        $"Unknown string escape. Use '{TextVocabulary.EscapeMark}{TextVocabulary.QuoteMark}' for a quote or " +
        $"'{TextVocabulary.EscapeMark}{TextVocabulary.EscapeMark}' for a backslash.";
    internal const string Unterminated = "The string is missing its closing double quote.";

    internal readonly record struct Result(string Value, int End, bool Closed, string? Error, int ErrorOffset,
        IReadOnlyList<int> ValueOffsets, IReadOnlySet<int> EscapedBraceIndexes, int UnclosedBraceOffset,
        int NestingLimitOffset);

    internal readonly record struct ScanResult(int End, bool Closed, string? Error, int ErrorOffset, int WorkUnits,
        int UnclosedBraceOffset = -1, int NestingLimitOffset = -1);

    internal readonly record struct Unit(char Character, int Start, int End, bool Escaped, bool ClosingQuote);

    internal static bool IsOneManyArgument(string text, int quote, int previousQuoteStart, int previousQuoteEnd)
    {
        var before = quote - 1;
        while (before >= 0 && char.IsWhiteSpace(text[before]))
            before--;
        if (before >= 0 && text[before] == ExpressionVocabulary.ArgumentSeparator)
        {
            before--;
            while (before >= 0 && char.IsWhiteSpace(text[before]))
                before--;
            return previousQuoteStart >= 0 && before + 1 == previousQuoteEnd &&
                IsFirstOneManyArgument(text, previousQuoteStart);
        }

        return IsFirstOneManyArgument(text, quote);
    }

    private static bool IsFirstOneManyArgument(string text, int quote)
    {
        var before = quote - 1;
        while (before >= 0 && char.IsWhiteSpace(text[before]))
            before--;
        if (before < 0 || text[before] != ExpressionVocabulary.OpenParen)
            return false;
        before--;
        while (before >= 0 && char.IsWhiteSpace(text[before]))
            before--;
        var name = OneManyTextModifier.ModifierName;
        var start = before - name.Length + 1;
        return start > 0 && text[start - 1] == ExpressionVocabulary.ModifierMarker &&
            text.AsSpan(start, name.Length).SequenceEqual(name);
    }

    internal static Result Read(string text, int start, int end, ICollection<int>? positions = null,
        CancellationToken cancellationToken = default, int talemarkVersion = 1)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var value = new StringBuilder();
        var valueOffsets = new List<int>();
        var escapedBraceIndexes = new HashSet<int>();
        var scan = Scan(text, start, end, value, positions, cancellationToken, talemarkVersion: talemarkVersion,
            valueOffsets: valueOffsets, escapedBraceIndexes: escapedBraceIndexes);
        return new(value.ToString(), scan.End, scan.Closed, scan.Error, scan.ErrorOffset, valueOffsets,
            escapedBraceIndexes, scan.UnclosedBraceOffset, scan.NestingLimitOffset);
    }

    internal static ScanResult Scan(string text, int start, int end, StringBuilder? value = null,
        ICollection<int>? positions = null, CancellationToken cancellationToken = default,
        CancellationCheckpoint? checkpoint = null, int talemarkVersion = 1,
        ICollection<int>? valueOffsets = null, ISet<int>? escapedBraceIndexes = null, int nestingDepth = 0)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var i = start + 1;
        string? error = null;
        var errorOffset = start;
        var interpolationStart = -1;
        var braceDepth = 0;
        var maximumBraceDepth = 0;
        var nestingLimitOffset = -1;
        var previousQuoteStart = -1;
        var previousQuoteEnd = -1;
        var nextCancellationCheck = i;
        var workUnits = 0;
        positions?.Add(i);
        while (i < end)
        {
            checkpoint?.Check();
            if (i >= nextCancellationCheck)
            {
                cancellationToken.ThrowIfCancellationRequested();
                nextCancellationCheck = i + 512;
            }

            var character = text[i];
            if (character == TextVocabulary.QuoteMark)
            {
                workUnits++;
                if (braceDepth == 0)
                    return new(i + 1, true, error, errorOffset, workUnits, NestingLimitOffset: nestingLimitOffset);

                var nestedVersion = talemarkVersion == 2 &&
                    IsOneManyArgument(text, i, previousQuoteStart, previousQuoteEnd) ? 2 : 1;
                if (nestingDepth + braceDepth >= ExpressionSyntaxParser.MaximumNestingDepth)
                    return new(i, false, "Expression nesting limit exceeded.", i, workUnits,
                        interpolationStart, i);
                var nested = Scan(text, i, end, talemarkVersion: nestedVersion, cancellationToken: cancellationToken,
                    checkpoint: checkpoint, nestingDepth: nestingDepth + braceDepth);
                workUnits += nested.WorkUnits;
                if (nested.NestingLimitOffset >= 0)
                    return new(nested.End, false, nested.Error, nested.ErrorOffset, workUnits,
                        interpolationStart, nested.NestingLimitOffset);
                if (!nested.Closed)
                {
                    return new(i + 1, true, error, errorOffset, workUnits, interpolationStart,
                        nestingLimitOffset);
                }

                if (value is not null || valueOffsets is not null || positions is not null)
                {
                    for (var raw = i; raw < nested.End; raw++)
                    {
                        checkpoint?.Check();
                        valueOffsets?.Add(raw);
                        value?.Append(text[raw]);
                        positions?.Add(raw + 1);
                    }
                }
                previousQuoteStart = i;
                previousQuoteEnd = nested.End;
                i = nested.End;
                continue;
            }

            var unit = ReadUnit(text, i, end);
            workUnits += unit.End - i;
            if (unit.Escaped)
            {
                var preserveForExpression = braceDepth > 0 &&
                    unit.Character is SceneVocabulary.InlineOpen or SceneVocabulary.InlineClose;
                if (preserveForExpression)
                {
                    valueOffsets?.Add(unit.Start);
                    value?.Append(text[unit.Start]);
                    positions?.Add(unit.Start + 1);
                    valueOffsets?.Add(unit.Start + 1);
                    value?.Append(unit.Character);
                    positions?.Add(unit.End);
                    i = unit.End;
                    continue;
                }

                if (talemarkVersion == 2 && braceDepth == 0 &&
                    unit.Character is SceneVocabulary.InlineOpen or SceneVocabulary.InlineClose)
                {
                    escapedBraceIndexes?.Add(value?.Length ?? valueOffsets?.Count ?? 0);
                    valueOffsets?.Add(unit.Start);
                    value?.Append(unit.Character);
                    positions?.Add(unit.End);
                    i = unit.End;
                    continue;
                }

                if (unit.End == unit.Start + 1 ||
                    unit.Character is not (TextVocabulary.QuoteMark or TextVocabulary.EscapeMark))
                {
                    if (error is null)
                    {
                        error = InvalidEscape;
                        errorOffset = unit.Start;
                    }
                }

                valueOffsets?.Add(unit.Start);
                value?.Append(unit.Character);
                positions?.Add(unit.End);
                i = unit.End;
                continue;
            }

            if (talemarkVersion == 2 && character == SceneVocabulary.InlineOpen)
            {
                if (braceDepth == 0)
                    interpolationStart = i;
                braceDepth++;
                maximumBraceDepth = Math.Max(maximumBraceDepth, braceDepth);
                if (nestingDepth + maximumBraceDepth > ExpressionSyntaxParser.MaximumNestingDepth && nestingLimitOffset < 0)
                    nestingLimitOffset = i;
            }
            else if (talemarkVersion == 2 && character == SceneVocabulary.InlineClose && braceDepth > 0)
            {
                braceDepth--;
                if (braceDepth == 0)
                    interpolationStart = -1;
            }

            valueOffsets?.Add(i);
            value?.Append(character);
            positions?.Add(i + 1);
            i++;
        }
        if (braceDepth > 0 && error is null)
        {
            error = "Unclosed '{' substitution inside the string.";
            errorOffset = interpolationStart;
        }
        return new(i, false, error ?? Unterminated, errorOffset, workUnits,
            braceDepth > 0 ? interpolationStart : -1, nestingLimitOffset);
    }

    internal static Unit ReadUnit(string text, int start, int end)
    {
        var character = text[start];
        if (character == TextVocabulary.QuoteMark)
            return new(character, start, start + 1, false, true);
        if (character == TextVocabulary.EscapeMark)
        {
            if (start + 1 < end)
                return new(text[start + 1], start, start + 2, true, false);
            return new(character, start, start + 1, true, false);
        }

        return new(character, start, start + 1, false, false);
    }

    internal static string EscapeContent(string text) =>
        text.Replace(TextVocabulary.EscapeMark.ToString(),
                $"{TextVocabulary.EscapeMark}{TextVocabulary.EscapeMark}")
            .Replace(TextVocabulary.QuoteMark.ToString(),
                $"{TextVocabulary.EscapeMark}{TextVocabulary.QuoteMark}");

    internal static string Quote(string text) =>
        TextVocabulary.QuoteMark + EscapeContent(text) + TextVocabulary.QuoteMark;
}
