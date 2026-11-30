using Talewright.Core.Identity;
using Talewright.Talemark.Vocabulary;

namespace Talewright.Talemark.Parsing;

internal enum TokenKind
{
    Identifier,
    Number,
    String,
    /// <summary><c>@Name</c>; text excludes the <c>@</c>.</summary>
    NamedPredicate,
    Colon,
    Comma,
    Semicolon,
    LeftParen,
    RightParen,
    Plus,
    Minus,
    Star,
    Slash,
    Equal,
    NotEqual,
    Less,
    LessOrEqual,
    Greater,
    GreaterOrEqual,
    Assign,
    /// <summary>The <c>#</c> that starts a substitution modifier.</summary>
    Hash,
    PlusAssign,
    MinusAssign,
    Error,
    End,
}

internal readonly record struct Token(TokenKind Kind, string Source, int Offset, int Length,
    string? Error = null, int ErrorAt = -1, int TalemarkVersion = 1)
{
    internal int? ErrorOffset => ErrorAt < 0 ? null : ErrorAt;
    internal int? StringEnd => Kind == TokenKind.String || ErrorOffset is not null ? Offset + Length : null;

    internal ReadOnlySpan<char> Text
    {
        get
        {
            if (Error is not null) return Error.AsSpan();
            if (Kind == TokenKind.String)
                return QuotedStringSyntax.Read(Source, Offset, Offset + Length,
                    talemarkVersion: TalemarkVersion).Value.AsSpan();
            var start = Offset;
            if (Length > 0 && Source[start] == ExpressionVocabulary.PredicateMarker && Kind is TokenKind.NamedPredicate or TokenKind.Error)
                start++;
            return Source.AsSpan(start, Offset + Length - start);
        }
    }

    internal bool Is(string text) => Text.SequenceEqual(text);

    internal string Value => Error ?? (Kind == TokenKind.String
        ? QuotedStringSyntax.Read(Source, Offset, Offset + Length, talemarkVersion: TalemarkVersion).Value
        : Text.ToString());
}

internal sealed class TokenBuffer(string source, List<Token> tokens, int talemarkVersion)
{
    private readonly List<Token> _tokens = tokens;

    internal string Source { get; } = source;
    internal int TalemarkVersion { get; } = talemarkVersion;
    internal int Count => _tokens.Count;
    internal Token this[int index] => _tokens[index];
    internal TokenWindow Slice(int start, int length) => new(this, start, length);
    public List<Token>.Enumerator GetEnumerator() => _tokens.GetEnumerator();

    internal int FindHash()
    {
        for (var index = 0; index < _tokens.Count; index++)
            if (_tokens[index].Kind == TokenKind.Hash) return index;
        return -1;
    }
}

internal readonly struct TokenWindow(TokenBuffer buffer, int start, int length)
{
    public int Length { get; } = length;
    public Token this[int index] => buffer[start + index];
    public Token this[Index index] => buffer[start + index.GetOffset(Length)];
    public TokenWindow this[Range range]
    {
        get
        {
            var (offset, count) = range.GetOffsetAndLength(Length);
            return new(buffer, start + offset, count);
        }
    }
}

/// <summary>
/// Tokenizer for expressions and effects. Identifiers follow <see cref="IdentifierRules"/>; a dot is only
/// part of a name, never a property separator.
/// </summary>
internal static class Lexer
{
    public static TokenBuffer Tokenize(string text, int talemarkVersion = 1)
    {
        if (talemarkVersion is not (1 or 2))
            throw new ArgumentOutOfRangeException(nameof(talemarkVersion), talemarkVersion, "Unsupported Talemark version.");

        var tokens = new List<Token>();
        var i = 0;
        var previousQuoteStart = -1;
        var previousQuoteEnd = -1;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            var start = i;
            if (IdentifierRules.IsStart(c))
            {
                while (i < text.Length && IdentifierRules.IsPart(text[i]))
                {
                    i++;
                }

                while (i > start && IdentifierRules.IsSeparator(text[i - 1])) i--;
                tokens.Add(new Token(IdentifierRules.IsValid(text.AsSpan(start, i - start))
                    ? TokenKind.Identifier : TokenKind.Error, text, start, i - start));
                continue;
            }

            if (char.IsDigit(c) || talemarkVersion == 2 && c == '.' &&
                i + 1 < text.Length && char.IsDigit(text[i + 1]))
            {
                if (c == '.') i++;
                while (i < text.Length && char.IsDigit(text[i]))
                {
                    i++;
                }

                if (talemarkVersion == 2 && i + 1 < text.Length && text[i] == '.' &&
                    char.IsDigit(text[i + 1]))
                {
                    i++;
                    while (i < text.Length && char.IsDigit(text[i]))
                        i++;
                }

                tokens.Add(new Token(TokenKind.Number, text, start, i - start));
                continue;
            }

            if (c == TextVocabulary.QuoteMark)
            {
                var stringVersion = talemarkVersion == 2 &&
                    QuotedStringSyntax.IsOneManyArgument(text, i, previousQuoteStart, previousQuoteEnd) ? 2 : 1;
                var literal = QuotedStringSyntax.Scan(text, i, text.Length, talemarkVersion: stringVersion);
                tokens.Add(literal.Error is { } error
                    ? new(TokenKind.Error, text, start, literal.End - start, error, literal.ErrorOffset, stringVersion)
                    : new(TokenKind.String, text, start, literal.End - start, TalemarkVersion: stringVersion));
                previousQuoteStart = start;
                previousQuoteEnd = literal.End;
                i = literal.End;
                continue;
            }

            if (c == ExpressionVocabulary.PredicateMarker)
            {
                i++;
                var nameStart = i;
                while (i < text.Length && IdentifierRules.IsPart(text[i]))
                {
                    i++;
                }

                while (i > nameStart && IdentifierRules.IsSeparator(text[i - 1])) i--;
                tokens.Add(new Token(IdentifierRules.IsValid(text.AsSpan(nameStart, i - nameStart))
                    ? TokenKind.NamedPredicate : TokenKind.Error, text, start, i - start));
                continue;
            }

            var kind = TokenKind.Error;
            var length = 1;
            foreach (var (spelling, symbol) in ExpressionVocabulary.Symbols)
            {
                if (!text.AsSpan(i).StartsWith(spelling, StringComparison.Ordinal)) continue;
                kind = symbol;
                length = spelling.Length;
                break;
            }

            tokens.Add(new Token(kind, text, start, length));
            i += length;
        }

        tokens.Add(new Token(TokenKind.End, text, text.Length, 0));
        return new TokenBuffer(text, tokens, talemarkVersion);
    }
}
