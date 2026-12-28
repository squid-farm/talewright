using Talewright.Core.Identity;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Vocabulary;

namespace Talewright.Talemark.Parsing;

internal static partial class TaleSyntaxParser
{
    private sealed partial class SceneState
    {
        private TaleLineSyntax Block(TaleLineSyntax line, ReadOnlySpan<char> content)
        {
            var keyword = line.Kind switch
            {
                TaleLineKind.BlockIf => SceneVocabulary.If,
                TaleLineKind.BlockElse => SceneVocabulary.Else,
                TaleLineKind.BlockFor => SceneVocabulary.For,
                TaleLineKind.BlockEndFor => SceneVocabulary.EndFor,
                _ => SceneVocabulary.EndIf,
            };
            var head = line.Indent + content.IndexOf(keyword, StringComparison.Ordinal);
            if (line.Kind is not (TaleLineKind.BlockIf or TaleLineKind.BlockFor))
                return Balance(WithPart(line, new(head, keyword.Length, 0, 0)));
            if (_blocks.Count == MaximumBlockConditionDepth)
            {
                Error(line, CompilerDiagnosticCodes.NestingLimitExceeded,
                    line.Kind == TaleLineKind.BlockIf
                        ? $"Conditions are nested more than {MaximumBlockConditionDepth} levels deep."
                        : $"Blocks are nested more than {MaximumBlockConditionDepth} levels deep.");
                _suppressedDepth = 1;
                _suppressedAt = (line.Line, line.Indent);
                return WithPart(line, new(head, keyword.Length, 0, 0)) with { IsInvalid = true };
            }

            if (line.Kind == TaleLineKind.BlockFor && _blocks.Any(block => block.Kind == TaleLineKind.BlockFor))
                Error(line, CompilerDiagnosticCodes.InvalidLoop,
                    "Loops inside loops aren't supported yet.");
            _blocks.Add((line.Kind, line.Line, line.Indent, false));
            var inner = content[1..^1];
            if (line.Kind == TaleLineKind.BlockIf)
            {
                return WithPart(line, new(head, keyword.Length,
                    line.Indent + 1 + Lead(inner) + SceneVocabulary.IfPrefix.Length,
                    inner.Trim().Length - SceneVocabulary.IfPrefix.Length));
            }

            var valueOffset = Lead(inner) + SceneVocabulary.For.Length;
            while (valueOffset < inner.Length && char.IsWhiteSpace(inner[valueOffset]))
                valueOffset++;
            return WithPart(line, new(head, keyword.Length, line.Indent + 1 + valueOffset,
                inner[valueOffset..].TrimEnd().Length));
        }

        private TaleLineSyntax PartialUse(TaleLineSyntax line, ReadOnlySpan<char> content)
        {
            var inner = content[1..^1];
            var keywordStart = 1 + Lead(inner);
            var index = keywordStart + SceneVocabulary.Partial.Length;
            var end = content.Length - 1;
            while (index < end && char.IsWhiteSpace(content[index]))
                index++;
            var nameStart = index;
            while (index < end && IdentifierRules.IsPart(content[index]))
                index++;
            var nameLength = index - nameStart;
            var valid = nameLength > 0 && IdentifierRules.IsValid(content[nameStart..index]);
            while (index < end && char.IsWhiteSpace(content[index]))
                index++;
            valid &= index == end;
            line = WithPart(line, new(line.Indent + keywordStart, SceneVocabulary.Partial.Length,
                line.Indent + nameStart, nameLength));
            if (valid)
                return line;
            Error(line, CompilerDiagnosticCodes.InvalidPartialUse,
                $"'{SceneVocabulary.Partial}' expects one bare partial name.");
            return line with { IsInvalid = true };
        }

        private TaleLineSyntax Balance(TaleLineSyntax line)
        {
            switch (line.Kind)
            {
                case TaleLineKind.BlockElse when _blocks.Count == 0:
                    Error(line, CompilerDiagnosticCodes.UnbalancedBlock,
                        $"{SceneVocabulary.InlineOpen}{SceneVocabulary.Else}{SceneVocabulary.InlineClose} without a " +
                        $"matching {SceneVocabulary.InlineOpen}{SceneVocabulary.If}{SceneVocabulary.InlineClose}.");
                    return line with { IsInvalid = true };
                case TaleLineKind.BlockElse:
                    if (_blocks[^1].Kind != TaleLineKind.BlockIf)
                    {
                        Error(line, CompilerDiagnosticCodes.UnbalancedBlock,
                            $"{SceneVocabulary.InlineOpen}{SceneVocabulary.Else}{SceneVocabulary.InlineClose} belongs to " +
                            $"{SceneVocabulary.InlineOpen}{SceneVocabulary.If}{SceneVocabulary.InlineClose}, not " +
                            $"{SceneVocabulary.InlineOpen}{SceneVocabulary.For}{SceneVocabulary.InlineClose}.");
                        return line with { IsInvalid = true };
                    }
                    if (_blocks[^1].InElse)
                    {
                        Error(line, CompilerDiagnosticCodes.UnbalancedBlock,
                            $"{SceneVocabulary.InlineOpen}{SceneVocabulary.Else}{SceneVocabulary.InlineClose} without a " +
                            $"matching {SceneVocabulary.InlineOpen}{SceneVocabulary.If}{SceneVocabulary.InlineClose}.");
                        return line with { IsInvalid = true };
                    }
                    _blocks[^1] = _blocks[^1] with { InElse = true };
                    return line;
                case TaleLineKind.BlockEndIf or TaleLineKind.BlockEndFor:
                {
                    if (_blocks.Count == 0)
                    {
                        var end = line.Kind == TaleLineKind.BlockEndFor
                            ? SceneVocabulary.EndFor
                            : SceneVocabulary.EndIf;
                        var open = line.Kind == TaleLineKind.BlockEndFor
                            ? SceneVocabulary.For
                            : SceneVocabulary.If;
                        Error(line, CompilerDiagnosticCodes.UnbalancedBlock,
                            $"{SceneVocabulary.InlineOpen}{end}{SceneVocabulary.InlineClose} without a matching " +
                            $"{SceneVocabulary.InlineOpen}{open}{SceneVocabulary.InlineClose}.");
                        return line with { IsInvalid = true };
                    }

                    var expected = line.Kind == TaleLineKind.BlockEndFor
                        ? TaleLineKind.BlockFor
                        : TaleLineKind.BlockIf;
                    if (_blocks[^1].Kind != expected)
                    {
                        var open = _blocks[^1].Kind == TaleLineKind.BlockFor
                            ? SceneVocabulary.For
                            : SceneVocabulary.If;
                        var end = line.Kind == TaleLineKind.BlockEndFor
                            ? SceneVocabulary.EndFor
                            : SceneVocabulary.EndIf;
                        var openLine = Line + _blocks[^1].Line + 1;
                        Error(line, CompilerDiagnosticCodes.UnbalancedBlock,
                            $"{SceneVocabulary.InlineOpen}{end}{SceneVocabulary.InlineClose} cannot close the " +
                            $"{SceneVocabulary.InlineOpen}{open}{SceneVocabulary.InlineClose} block opened on line {openLine}.");
                        return line with { IsInvalid = true };
                    }

                    _blocks.RemoveAt(_blocks.Count - 1);
                    return line;
                }
                default:
                    throw new ArgumentOutOfRangeException(nameof(line), line.Kind, null);
            }
        }

    }
}
