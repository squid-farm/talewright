using System.Text;
using Talewright.Core.Identity;
using Talewright.Core.Randomness;
using Talewright.Narrative.Templates;
using Talewright.Rules.Expressions;
using Talewright.Talemark.Analysis;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Vocabulary;

namespace Talewright.Talemark.Parsing;

/// <summary>
/// A run of source text (one or more joined lines) that remembers where every character came from, so
/// diagnostics inside multi-line paragraphs still point at the right line and column.
/// </summary>
internal sealed class SourceText
{
    private readonly List<(int Start, SourceLocation Location)> _lines = [];
    private readonly StringBuilder _text = new();
    private readonly SourceLocation[]? _locations;
    private string? _frozen;

    internal SourceText()
    {
    }

    private SourceText(string text, SourceLocation[] locations)
    {
        _text.Append(text);
        _frozen = text;
        _locations = locations;
    }

    public string Text => _frozen ??= _text.ToString();

    public bool IsEmpty => _text.Length == 0;

    internal long Probes { get; private set; }

    public void AppendLine(string line, SourceLocation location)
    {
        _frozen = null;
        if (_text.Length > 0)
        {
            _text.Append('\n');
        }

        _lines.Add((_text.Length, location));
        _text.Append(line);
    }

    public static SourceText Single(string text, SourceLocation location)
    {
        var source = new SourceText();
        source.AppendLine(text, location);
        return source;
    }

    public SourceLocation Locate(int offset)
    {
        if (_locations is { Length: > 0 })
        {
            var index = offset < 0 ? 0 : Math.Min(offset, _locations.Length - 1);
            return _locations[index];
        }

        var low = 0;
        var high = _lines.Count;
        while (low < high)
        {
            Probes++;
            var middle = low + (high - low) / 2;
            if (_lines[middle].Start <= offset) low = middle + 1;
            else high = middle;
        }

        if (low > 0) return _lines[low - 1].Location.Offset(offset - _lines[low - 1].Start);
        return _lines.Count > 0 ? _lines[0].Location : SourceLocation.None;
    }

    /// <summary>
    /// A string whose characters are not a 1:1 slice of a source line.
    /// <paramref name="locations"/> has one entry per character, plus a final entry for the position after the text.
    /// </summary>
    public static SourceText Mapped(string text, IReadOnlyList<SourceLocation> locations)
    {
        if (locations.Count != text.Length + 1)
        {
            throw new ArgumentException("A mapped source needs one location per character and one trailing location.", nameof(locations));
        }

        return new SourceText(text, locations as SourceLocation[] ?? locations.ToArray());
    }
}

internal sealed record InlineParseResult(IReadOnlyList<TemplateInline> Inlines, int WorkUnits);

/// <summary>Parses Talemark reader text directly into its inline template tree.</summary>
internal static class InlineParser
{
    private const int MaximumInlineConditionDepth = 64;
    private const int MaximumFormattingDepth = 64;
    private const int CancellationInterval = 512;

    private enum TokenKind
    {
        Text,
        LineBreak,
        Construct,
        FormatDelimiter,
        FormatOpen,
        FormatClose,
    }

    private sealed class Token(TokenKind kind, int start, int length, string? text = null)
    {
        public TokenKind Kind { get; set; } = kind;
        public int Start { get; } = start;
        public int Length { get; } = length;
        public int End => Start + Length;
        public string? Text { get; set; } = text;
        public Piece? Piece { get; set; }
        public int RunLength { get; set; }
        public TextStyle Style { get; set; }
        public bool CanOpen { get; set; }
        public bool CanClose { get; set; }
        public bool IsInlinePiece { get; set; }
        public bool IsIfPiece { get; set; }
    }

    private abstract record Piece;

    private sealed record InlinePiece(TemplateInline Inline) : Piece;

    private sealed record IfPiece(Expr Condition, SourceLocation Location, SourceLocation StartLocation) : Piece;

    private sealed record ElsePiece(SourceLocation Location) : Piece;

    private sealed record EndIfPiece(SourceLocation Location) : Piece;

    internal readonly record struct ReusableUseSyntax(string Keyword, int KeywordStart, int NameStart, int NameLength,
        bool IsValid)
    {
        public bool IsPartial => ReferenceEquals(Keyword, SceneVocabulary.Partial);
    }

    private sealed class Context(
        SourceText source,
        StorySymbols? symbols,
        DiagnosticBag diagnostics,
        bool allowImages,
        bool allowFormattedOutput,
        CancellationToken cancellationToken,
        List<TalemarkClassification>? classifications = null,
        Func<EntityId, StatId, SkillCheckIdentity>? createSkillCheckIdentity = null,
        SceneId? sceneOwner = null, int talemarkVersion = 2, bool isSceneBodyParagraph = false)
    {
        private int _remaining = CancellationInterval;

        public SourceText Source { get; } = source;
        public StorySymbols? Symbols { get; } = symbols;
        public DiagnosticBag Diagnostics { get; } = diagnostics;
        public bool AllowImages { get; } = allowImages;
        public bool AllowFormattedOutput { get; } = allowFormattedOutput;
        public CancellationToken CancellationToken { get; } = cancellationToken;
        public List<TalemarkClassification>? Classifications { get; } = classifications;
        public Func<EntityId, StatId, SkillCheckIdentity>? CreateSkillCheckIdentity { get; } =
            createSkillCheckIdentity;
        public SceneId? SceneOwner { get; } = sceneOwner;
        public int TalemarkVersion { get; } = symbols?.World.TalemarkVersion ?? talemarkVersion;
        public bool IsSceneBodyParagraph { get; } = isSceneBodyParagraph;
        public int WorkUnits { get; set; }

        public void Check()
        {
            WorkUnits++;
            if (--_remaining != 0) return;
            CancellationToken.ThrowIfCancellationRequested();
            _remaining = CancellationInterval;
        }

        public void CheckCharacters(int count)
        {
            WorkUnits += count;
            _remaining -= count;
            if (_remaining > 0) return;
            CancellationToken.ThrowIfCancellationRequested();
            _remaining = CancellationInterval;
        }
    }

    private sealed class FormattingFrame(TextStyle style)
    {
        public TextStyle Style { get; } = style;
        public List<Piece> Pieces { get; } = [];
    }

    internal static IReadOnlyList<TemplateInline> Parse(SourceText source, StorySymbols symbols, DiagnosticBag diagnostics,
        bool allowImages = true, CancellationToken cancellationToken = default, bool allowFormattedOutput = true,
        Func<EntityId, StatId, SkillCheckIdentity>? createSkillCheckIdentity = null, SceneId? sceneOwner = null,
        bool isSceneBodyParagraph = false) =>
        ParseWithWork(source, symbols, diagnostics, allowImages, cancellationToken, allowFormattedOutput,
            createSkillCheckIdentity, sceneOwner, isSceneBodyParagraph).Inlines;

    internal static InlineParseResult ParseWithWork(SourceText source, StorySymbols symbols, DiagnosticBag diagnostics,
        bool allowImages = true, CancellationToken cancellationToken = default, bool allowFormattedOutput = true,
        Func<EntityId, StatId, SkillCheckIdentity>? createSkillCheckIdentity = null, SceneId? sceneOwner = null,
        bool isSceneBodyParagraph = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var context = new Context(source, symbols, diagnostics, allowImages, allowFormattedOutput, cancellationToken,
            createSkillCheckIdentity: createSkillCheckIdentity, sceneOwner: sceneOwner,
            isSceneBodyParagraph: isSceneBodyParagraph);
        var text = source.Text;
        var scan = DelimiterScanner.Scan(text, DelimiterScanMode.ReaderText, cancellationToken: cancellationToken,
            talemarkVersion: context.TalemarkVersion);
        if (scan.NestingLimitOffset >= 0)
            diagnostics.Error(CompilerDiagnosticCodes.NestingLimitExceeded,
                $"Expression is nested more than {ExpressionSyntaxParser.MaximumNestingDepth} levels deep.",
                source.Locate(scan.NestingLimitOffset));
        context.WorkUnits += scan.WorkUnits;
        var bracePairs = new List<DelimiterPair>();
        foreach (var pair in scan.Pairs)
        {
            context.Check();
            if (pair.Kind == DelimiterKind.Brace) bracePairs.Add(pair);
        }
        var tokens = Tokenize(context, text, bracePairs);
        PairFormatting(context, text, tokens);
        var inlines = BuildTemplate(context, text, tokens);
        cancellationToken.ThrowIfCancellationRequested();
        return new(inlines, context.WorkUnits);
    }

    internal static IReadOnlyList<TalemarkClassification> Classify(SourceText source,
        CancellationToken cancellationToken = default, int talemarkVersion = 2)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var context = new Context(source, null, new DiagnosticBag(), allowImages: true,
            allowFormattedOutput: true, cancellationToken: cancellationToken, classifications: [],
            talemarkVersion: talemarkVersion);
        var text = source.Text;
        var scan = DelimiterScanner.Scan(text, DelimiterScanMode.ReaderText, cancellationToken: cancellationToken,
            talemarkVersion: talemarkVersion);
        context.WorkUnits += scan.WorkUnits;
        var bracePairs = new List<DelimiterPair>();
        foreach (var pair in scan.Pairs)
        {
            context.Check();
            if (pair.Kind == DelimiterKind.Brace) bracePairs.Add(pair);
        }

        var tokens = Tokenize(context, text, bracePairs);
        PairFormatting(context, text, tokens);
        foreach (var token in tokens)
        {
            context.Check();
            if (token.Kind is TokenKind.FormatOpen or TokenKind.FormatClose)
                AddClassification(context, token.Start, token.Length, TalemarkClassificationKind.Formatting);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return Array.AsReadOnly(context.Classifications!.ToArray());
    }

    internal static void AnalyzePartial(SourceText source, StorySymbols symbols, CancellationToken cancellationToken)
    {
        _ = ParseWithWork(source, symbols, new DiagnosticBag(), cancellationToken: cancellationToken);
    }

    private static List<Token> Tokenize(Context context, string text, IReadOnlyList<DelimiterPair> bracePairs)
    {
        var tokens = new List<Token>();
        var textBuffer = new StringBuilder();
        var textStart = -1;
        var textEnd = -1;
        var braceIndex = 0;

        void AppendText(char value, int sourceStart, int sourceLength)
        {
            if (textStart < 0) textStart = sourceStart;
            textBuffer.Append(value);
            textEnd = sourceStart + sourceLength;
        }

        void FlushText()
        {
            if (textBuffer.Length == 0) return;
            tokens.Add(new(TokenKind.Text, textStart, textEnd - textStart, textBuffer.ToString()));
            textBuffer.Clear();
            textStart = -1;
            textEnd = -1;
        }

        void AddToken(Token token)
        {
            FlushText();
            tokens.Add(token);
        }

        var nextCancellationCheck = 0;
        for (var index = 0; index < text.Length;)
        {
            if (index >= nextCancellationCheck)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                nextCancellationCheck = index + CancellationInterval;
            }

            var current = text[index];
            if (current == TextVocabulary.EscapeMark)
            {
                if (index + 1 < text.Length)
                {
                    var next = text[index + 1];
                    if (DelimiterScanner.IsReaderTextEscape(next))
                    {
                        if (context.Classifications is not null)
                            AddClassification(context, index, 2, TalemarkClassificationKind.Escape);
                        AppendText(next, index, 2);
                        index += 2;
                        context.CheckCharacters(2);
                        continue;
                    }

                    if (next == '\n')
                    {
                        ReportTrailingBackslash(context, index);
                    }
                }
                else
                {
                    ReportTrailingBackslash(context, index);
                }

                AppendText(current, index, 1);
                index++;
                context.CheckCharacters(1);
                continue;
            }

            if (current == SceneVocabulary.InlineOpen)
            {
                while (braceIndex < bracePairs.Count && bracePairs[braceIndex].OpenOffset < index)
                {
                    context.Check();
                    braceIndex++;
                }

                if (braceIndex < bracePairs.Count && bracePairs[braceIndex].OpenOffset == index)
                {
                    var close = bracePairs[braceIndex++].CloseOffset;
                    var token = new Token(TokenKind.Construct, index, close + 1 - index);
                    if (context.Classifications is not null)
                    {
                        ClassifyConstructSyntax(context, text, index, close);
                        SetSyntaxPieceKinds(token, text, index, close);
                    }
                    else
                    {
                        token.Piece = ParseConstruct(context, text, index, close);
                        token.IsInlinePiece = token.Piece is InlinePiece;
                        token.IsIfPiece = token.Piece is IfPiece;
                    }
                    AddToken(token);
                    index = close + 1;
                    while (braceIndex < bracePairs.Count && bracePairs[braceIndex].OpenOffset < index)
                    {
                        context.Check();
                        braceIndex++;
                    }

                    continue;
                }

                FlushText();
                if (context.Classifications is null)
                    ParseUnclosedConstruct(context, text, index);
                else
                    ClassifyConstructSyntax(context, text, index, -1);
                tokens.Add(new(TokenKind.Text, index, text.Length - index, text[index..]));
                return tokens;
            }

            if (current == SceneVocabulary.LegacyImageMarker &&
                TryReadLegacyImage(context, text, index, out var imageEnd))
            {
                context.Diagnostics.Error(CompilerDiagnosticCodes.LegacyImageSyntax, "Unexpected syntax in reader text.",
                    context.Source.Locate(index));
                AddToken(new(TokenKind.Construct, index, imageEnd - index)
                {
                    Piece = new InlinePiece(new TextTemplate(text[index..imageEnd])),
                    IsInlinePiece = true,
                });
                context.CheckCharacters(imageEnd - index);
                index = imageEnd;
                continue;
            }

            if (current == '\n')
            {
                AddToken(new(TokenKind.LineBreak, index, 1));
                index++;
                context.CheckCharacters(1);
                continue;
            }

            if (current is SceneVocabulary.ChoiceMarker or SceneVocabulary.EmphasisMarker)
            {
                var end = index + 1;
                while (end < text.Length && text[end] == current)
                {
                    end++;
                    context.CheckCharacters(1);
                }
                var length = end - index;
                if (length <= 2)
                {
                    AddToken(new(TokenKind.FormatDelimiter, index, length)
                    {
                        RunLength = length,
                        Style = current == SceneVocabulary.ChoiceMarker
                            ? length == 1 ? TextStyle.Emphasis : TextStyle.Strong
                            : length == 1 ? TextStyle.Emphasis : TextStyle.Strong,
                        Text = current.ToString(),
                    });
                }
                else
                {
                    AddToken(new(TokenKind.Text, index, length, text[index..end]));
                }

                context.CheckCharacters(1);
                index = end;
                continue;
            }

            AppendText(current, index, 1);
            index++;
            context.CheckCharacters(1);
        }

        FlushText();
        return tokens;
    }

    private static void ClassifyConstructSyntax(Context context, string text, int open, int close)
    {
        AddClassification(context, open, 1, TalemarkClassificationKind.Punctuation);
        if (close >= 0)
            AddClassification(context, close, 1, TalemarkClassificationKind.Punctuation);

        var innerStart = open + 1;
        var innerEnd = close < 0 ? text.Length : close;
        var inner = text.AsSpan(innerStart, innerEnd - innerStart);
        var leading = inner.Length - inner.TrimStart().Length;
        var trimmed = inner.Trim();
        if (TryReadReusableUse(inner, out var reusableUse))
        {
            AddReusableUseClassification(context, innerStart, reusableUse);
            return;
        }

        if (ImageSyntax.IsCall(inner))
        {
            ImageSyntax.Classify(context.Source, innerStart, innerEnd, context.Classifications!,
                context.CancellationToken);
            return;
        }

        if (trimmed.SequenceEqual(SceneVocabulary.Else))
        {
            AddClassification(context, innerStart + leading, trimmed.Length, TalemarkClassificationKind.Keyword);
            return;
        }

        if (trimmed.SequenceEqual(SceneVocabulary.EndIf))
        {
            AddClassification(context, innerStart + leading, trimmed.Length, TalemarkClassificationKind.Keyword);
            return;
        }

        if (inner[leading..].StartsWith(SceneVocabulary.IfPrefix, StringComparison.Ordinal))
        {
            AddClassification(context, innerStart + leading, SceneVocabulary.If.Length,
                TalemarkClassificationKind.Keyword);
            var expressionStart = innerStart + leading + SceneVocabulary.IfPrefix.Length;
            var expression = text[expressionStart..innerEnd];
            TalemarkClassifier.ClassifyExpressionSyntax(expression,
                offset => context.Source.Locate(expressionStart + offset), context.Classifications!,
                context.CancellationToken, context.TalemarkVersion);
            return;
        }

        var source = text[innerStart..innerEnd];
        TalemarkClassifier.ClassifyExpressionSyntax(source, offset => context.Source.Locate(innerStart + offset),
            context.Classifications!, context.CancellationToken, context.TalemarkVersion);
    }

    private static void SetSyntaxPieceKinds(Token token, string text, int open, int close)
    {
        var end = close < 0 ? text.Length : close;
        var inner = text.AsSpan(open + 1, end - open - 1).Trim();
        if (TryReadReusableUse(inner, out _))
        {
            token.IsInlinePiece = true;
            return;
        }

        if (inner.SequenceEqual(SceneVocabulary.Else) || inner.SequenceEqual(SceneVocabulary.EndIf))
            return;
        if (inner.StartsWith(SceneVocabulary.IfPrefix, StringComparison.Ordinal))
        {
            token.IsIfPiece = true;
            return;
        }
        token.IsInlinePiece = true;
    }

    private static void AddClassification(Context context, int start, int length, TalemarkClassificationKind kind)
    {
        if (length <= 0)
            return;
        var source = context.Source;
        context.Classifications!.Add(new(new SourceRange(source.Locate(start), source.Locate(start + length)), kind));
    }

    private static void ParseUnclosedConstruct(Context context, string text, int open)
    {
        var start = open + 1;
        if (TryReadReusableUse(text.AsSpan(start), out var reusableUse))
        {
            if (!reusableUse.IsPartial || IsPartialUseCompletionSlot(context, text, open))
                AddReusableUseReferenceSite(context, start, reusableUse);
            AddReusableUseSyntaxTokens(context, start, reusableUse);
            context.Diagnostics.Error(CompilerDiagnosticCodes.UnclosedInlineConstruct,
                $"Unclosed '{SceneVocabulary.InlineOpen}'. Use " +
                $"'{TextVocabulary.EscapeMark}{SceneVocabulary.InlineOpen}' for a literal brace.",
                context.Source.Locate(open));
            return;
        }

        if (ImageSyntax.IsCall(text.AsSpan(start)))
        {
            if (!context.AllowImages)
            {
                context.Diagnostics.Error(CompilerDiagnosticCodes.InvalidImageCall,
                    $"Image alt text cannot contain {SceneVocabulary.InlineOpen}{ExpressionVocabulary.ImageCall}..." +
                    $"{ExpressionVocabulary.CloseParen}{SceneVocabulary.InlineClose}. Write the description as text.",
                    context.Source.Locate(open));
            }

            else
            {
                ImageSyntax.Parse(context.Source, start, text.Length, false, context.Diagnostics,
                        context.Symbols!, context.CancellationToken, context.SceneOwner);
            }

            return;
        }

        TokenBuffer? expressionTokens = null;
        var errorStart = start;
        if (context.Symbols?.Analysis is { } analysis)
        {
            var incomplete = text[start..];
            var lead = incomplete.Length - incomplete.TrimStart().Length;
            var conditionalText = incomplete[lead..];
            var bareCondition = conditionalText.Equals(SceneVocabulary.If, StringComparison.Ordinal);
            var condition = conditionalText.StartsWith(SceneVocabulary.IfPrefix, StringComparison.Ordinal) ||
                bareCondition;
            var kind = condition ? ExpressionContextKind.Condition : ExpressionContextKind.Substitution;
            var expressionOffset = condition
                ? lead + (bareCondition ? SceneVocabulary.If.Length : SceneVocabulary.IfPrefix.Length)
                : 0;
            var expressionEnd = incomplete.Length;
            var lineStart = open == 0 ? 0 : text.LastIndexOf('\n', open - 1) + 1;
            if (context.IsSceneBodyParagraph && text.AsSpan(lineStart, open - lineStart).Trim().IsEmpty &&
                SceneVocabulary.StartsWithKeyword(conditionalText, SceneVocabulary.For))
            {
                kind = ExpressionContextKind.Number;
                var headerStart = lead + SceneVocabulary.For.Length;
                var lineEnd = incomplete.IndexOf('\n', headerStart);
                expressionEnd = lineEnd < 0 ? incomplete.Length : lineEnd;
                var header = Lexer.Tokenize(incomplete[headerStart..expressionEnd], context.Symbols.World.TalemarkVersion);
                var hasName = header.Count > 1 && header[1].Is(SceneVocabulary.In);
                expressionOffset = headerStart + header[hasName ? 2 : 0].Offset;
            }
            if (condition)
            {
                analysis.Tokens.Add(new(SceneVocabulary.If,
                    new(context.Source.Locate(start + lead),
                        context.Source.Locate(start + lead + SceneVocabulary.If.Length)))
                    { Kind = AuthoringTokenKind.If });
            }

            var expressionStart = start + expressionOffset;
            var expressionSource = context.Source;
            expressionTokens = analysis.Expression(kind, incomplete[expressionOffset..expressionEnd],
                expressionSource.Locate(expressionStart),
                offset => expressionSource.Locate(expressionStart + offset),
                loopNames: context.Symbols.LoopNameInfos);
            errorStart = expressionStart;
        }

        if (expressionTokens is null)
            ExpressionParser.ReportStringErrors(text[start..], offset => context.Source.Locate(start + offset),
                context.Diagnostics);
        else
            ExpressionParser.ReportStringErrors(expressionTokens, offset => context.Source.Locate(errorStart + offset),
                context.Diagnostics);
        context.Diagnostics.Error(CompilerDiagnosticCodes.UnclosedInlineConstruct,
            $"Unclosed '{SceneVocabulary.InlineOpen}'. Use " +
            $"'{TextVocabulary.EscapeMark}{SceneVocabulary.InlineOpen}' for a literal brace.",
            context.Source.Locate(open));
    }

    private static void ReportTrailingBackslash(Context context, int offset) =>
        context.Diagnostics.Error(CompilerDiagnosticCodes.TrailingReaderTextBackslash,
            $"Line breaks now render as written; remove the trailing '{TextVocabulary.EscapeMark}'.",
            context.Source.Locate(offset));

    private static Piece? ParseConstruct(Context context, string text, int open, int close)
    {
        var sourceOffset = open + 1;
        var inner = text[sourceOffset..close];
        var location = context.Source.Locate(sourceOffset);
        if (TryReadReusableUse(inner, out var reusableUse))
        {
            if (!reusableUse.IsPartial)
                return ParseFragmentUse(context, inner, sourceOffset, open, close, reusableUse);
            AddReusableUseSyntaxTokens(context, sourceOffset, reusableUse);
            context.Diagnostics.Error(CompilerDiagnosticCodes.InvalidPartialUse,
                $"A {SceneVocabulary.Partial} use must be on its own line.",
                context.Source.Locate(open), context.Source.Locate(close + 1));
            return null;
        }

        if (ImageSyntax.IsCall(inner))
        {
            if (!context.AllowImages)
            {
                context.Diagnostics.Error(CompilerDiagnosticCodes.InvalidImageCall,
                    $"Image alt text cannot contain {SceneVocabulary.InlineOpen}{ExpressionVocabulary.ImageCall}..." +
                    $"{ExpressionVocabulary.CloseParen}{SceneVocabulary.InlineClose}. Write the description as text.",
                    context.Source.Locate(open));
                return null;
            }

            var lead = inner.Length - inner.TrimStart().Length;
            context.Symbols!.Analysis?.Tokens.Add(new(ExpressionVocabulary.Image,
                new(context.Source.Locate(sourceOffset + lead),
                    context.Source.Locate(sourceOffset + lead + ExpressionVocabulary.Image.Length)))
                { Kind = AuthoringTokenKind.Image });
            var media = ImageSyntax.Parse(context.Source, sourceOffset, close, true, context.Diagnostics,
                context.Symbols!, context.CancellationToken, context.SceneOwner);
            return media is null ? null : new InlinePiece(media);
        }

        var trimmed = inner.Trim();
        var leading = inner.Length - inner.TrimStart().Length;
        if (IsLoopBlockDirective(inner))
        {
            ReportLoopBlockDirective(context.Diagnostics, context.Source, open, close);
            return null;
        }

        var keyword = trimmed.StartsWith(SceneVocabulary.IfPrefix, StringComparison.Ordinal) ? SceneVocabulary.If :
            trimmed is SceneVocabulary.Else or SceneVocabulary.EndIf ? trimmed : null;
        if (keyword is not null)
        {
            context.Symbols!.Analysis?.Tokens.Add(new(keyword,
                new(context.Source.Locate(sourceOffset + leading),
                    context.Source.Locate(sourceOffset + leading + keyword.Length)))
                { Kind = AuthoringSyntaxVocabulary.ConditionalKind(keyword) });
        }

        var fragment = ParseFragment(inner, location, context, sourceOffset);
        if (fragment is InlinePiece { Inline: var inline })
        {
            var range = new SourceRange(context.Source.Locate(open), context.Source.Locate(close + 1));
            foreach (var substitution in FindSubstitutions(inline))
                context.Symbols!.Analysis?.Substitutions.Add(new(range, substitution));
        }

        return fragment;
    }

    internal static bool IsLoopBlockDirective(ReadOnlySpan<char> text)
    {
        var inner = text.TrimStart();
        return inner.TrimEnd().SequenceEqual(SceneVocabulary.EndFor) ||
               inner.Length > SceneVocabulary.For.Length &&
               inner.StartsWith(SceneVocabulary.For, StringComparison.Ordinal) &&
               char.IsWhiteSpace(inner[SceneVocabulary.For.Length]);
    }

    internal static void ReportLoopBlockDirective(DiagnosticBag diagnostics, SourceText source, int open, int close) =>
        diagnostics.Error(CompilerDiagnosticCodes.UnbalancedBlock,
            $"'{SceneVocabulary.InlineOpen}{SceneVocabulary.For} ...{SceneVocabulary.InlineClose}' and " +
            $"'{SceneVocabulary.InlineOpen}{SceneVocabulary.EndFor}{SceneVocabulary.InlineClose}' must be on their own line.",
            source.Locate(open), source.Locate(close + 1));

    private static Piece? ParseFragmentUse(Context context, ReadOnlySpan<char> inner, int sourceOffset,
        int open, int close, ReusableUseSyntax fragmentUse)
    {
        AddReusableUseReferenceSite(context, sourceOffset, fragmentUse);
        AddReusableUseSyntaxTokens(context, sourceOffset, fragmentUse);
        if (!fragmentUse.IsValid)
        {
            context.Diagnostics.Error(CompilerDiagnosticCodes.InvalidFragmentUse,
                $"'{SceneVocabulary.Fragment}' expects one bare fragment name.",
                context.Source.Locate(open), context.Source.Locate(close + 1));
            return null;
        }

        var name = inner[fragmentUse.NameStart..(fragmentUse.NameStart + fragmentUse.NameLength)].ToString();
        var nameStart = sourceOffset + fragmentUse.NameStart;
        var nameLocation = context.Source.Locate(nameStart);
        var nameEnd = context.Source.Locate(nameStart + fragmentUse.NameLength);
        var id = new SceneId(name);
        if (!ResolveFragmentName(context.Symbols!, context.Diagnostics, id, new(nameLocation, nameEnd)))
            return null;

        return new InlinePiece(new FragmentUseTemplate(id,
            new(context.Source.Locate(open), context.Source.Locate(close + 1)),
            new(nameLocation, nameEnd)));
    }

    /// <summary>Reports an unknown name, or one declared as something other than a fragment.</summary>
    internal static bool ResolveFragmentName(StorySymbols symbols, DiagnosticBag diagnostics, SceneId id,
        SourceRange nameRange)
    {
        if (!symbols.Declarations.TryGetValue(id, out var declaration))
        {
            diagnostics.Error(CompilerDiagnosticCodes.InvalidFragmentReference,
                $"Unknown fragment '{id}'.", nameRange.Start, nameRange.End);
            return false;
        }

        if (declaration.Kind != TaleDeclarationKind.Fragment)
        {
            var kind = declaration.Kind switch
            {
                TaleDeclarationKind.Scene => ManifestVocabulary.SymbolScene,
                _ => "declaration",
            };
            diagnostics.Error(CompilerDiagnosticCodes.InvalidFragmentReference,
                $"'{id}' is a {kind}, not a fragment.", nameRange.Start, nameRange.End);
            return false;
        }

        return true;
    }

    internal static bool TryReadReusableUse(ReadOnlySpan<char> text, out ReusableUseSyntax syntax)
    {
        var leading = text.Length - text.TrimStart().Length;
        var trimmed = text[leading..].TrimEnd();
        var keyword = SceneVocabulary.StartsWithKeyword(trimmed, SceneVocabulary.Fragment) ? SceneVocabulary.Fragment
            : SceneVocabulary.StartsWithKeyword(trimmed, SceneVocabulary.Partial) ? SceneVocabulary.Partial
            : null;
        if (keyword is null)
        {
            syntax = default;
            return false;
        }

        var index = leading + keyword.Length;
        var nameStart = index;
        while (index < text.Length && char.IsWhiteSpace(text[index]))
            index++;

        nameStart = index;
        while (index < text.Length && IdentifierRules.IsPart(text[index]))
            index++;

        var nameLength = index - nameStart;
        var valid = nameLength > 0 && IdentifierRules.IsValid(text[nameStart..index]);
        while (index < text.Length && char.IsWhiteSpace(text[index]))
            index++;
        valid &= index == text.Length;
        syntax = new(keyword, leading, nameStart, nameLength, valid);
        return true;
    }

    private static void AddReusableUseReferenceSite(Context context, int sourceOffset, ReusableUseSyntax use)
    {
        if (context.Symbols?.Analysis is not { } analysis)
            return;

        var nameStart = sourceOffset + use.NameStart;
        var name = context.Source.Text.Substring(nameStart, use.NameLength);
        analysis.Reference(name, context.Source.Locate(nameStart),
            use.IsPartial ? AuthoringSymbolKind.Partial : AuthoringSymbolKind.Fragment);
    }

    private static bool IsPartialUseCompletionSlot(Context context, string text, int open)
    {
        if (!context.IsSceneBodyParagraph || context.SceneOwner is not { } owner ||
            context.Symbols?.Declarations.TryGetValue(owner, out var declaration) != true ||
            declaration.Kind != TaleDeclarationKind.Scene)
            return false;

        var lineStart = open == 0 ? 0 : text.LastIndexOf('\n', open - 1) + 1;
        return text.AsSpan(lineStart, open - lineStart).Trim().IsEmpty;
    }

    private static void AddReusableUseClassification(Context context, int sourceOffset,
        ReusableUseSyntax fragmentUse)
    {
        AddClassification(context, sourceOffset + fragmentUse.KeywordStart, fragmentUse.Keyword.Length,
            TalemarkClassificationKind.Keyword);
        if (fragmentUse.NameLength > 0)
            AddClassification(context, sourceOffset + fragmentUse.NameStart, fragmentUse.NameLength,
                TalemarkClassificationKind.Identifier);
    }

    private static void AddReusableUseSyntaxTokens(Context context, int sourceOffset,
        ReusableUseSyntax fragmentUse)
    {
        var keywordLocation = context.Source.Locate(sourceOffset + fragmentUse.KeywordStart);
        context.Symbols?.Analysis?.Tokens.Add(new(fragmentUse.Keyword,
            new(keywordLocation, keywordLocation.Offset(fragmentUse.Keyword.Length)))
            { Kind = fragmentUse.IsPartial ? AuthoringTokenKind.Partial : AuthoringTokenKind.Fragment });
    }

    private static Piece? ParseFragment(string inner, SourceLocation location, Context context, int sourceOffset)
    {
        var trimmed = inner.Trim();
        var lead = inner.Length - inner.TrimStart().Length;
        var symbols = context.Symbols ?? throw new InvalidOperationException("Binding requires story symbols.");
        // Analysis retains these mappings for on-request completion; capture only the source text.
        var source = context.Source;
        if (trimmed == SceneVocabulary.Else) return new ElsePiece(location);
        if (trimmed == SceneVocabulary.EndIf) return new EndIfPiece(location);

        if (trimmed.StartsWith(SceneVocabulary.IfPrefix, StringComparison.Ordinal))
        {
            var condition = ExpressionParser.ParseCondition(trimmed[SceneVocabulary.IfPrefix.Length..],
                location.Offset(lead + SceneVocabulary.IfPrefix.Length),
                symbols, context.Diagnostics,
                locate: offset => source.Locate(sourceOffset + lead + SceneVocabulary.IfPrefix.Length + offset),
                allowSkillChecks: context.CreateSkillCheckIdentity is not null,
                createSkillCheckIdentity: context.CreateSkillCheckIdentity,
                sceneOwner: context.SceneOwner);
            return condition is null
                ? null
                : new IfPiece(condition, location, context.Source.Locate(sourceOffset - 1));
        }

        var substitution = ExpressionParser.ParseSubstitution(inner, location, symbols, context.Diagnostics,
            offset => source.Locate(sourceOffset + offset), context.AllowFormattedOutput,
            sceneOwner: context.SceneOwner);
        return substitution is null ? null : new InlinePiece(substitution);
    }

    private static IEnumerable<SubstitutionTemplate> FindSubstitutions(TemplateInline inline)
    {
        switch (inline)
        {
            case SubstitutionTemplate substitution:
                yield return substitution;
                break;
            case StyledTemplate styled:
                foreach (var child in styled.Children)
                    foreach (var substitution in FindSubstitutions(child))
                        yield return substitution;
                break;
            case ConditionalInlineTemplate conditional:
                foreach (var child in conditional.Then.Concat(conditional.Else))
                    foreach (var substitution in FindSubstitutions(child))
                        yield return substitution;
                break;
        }
    }

    private static bool TryReadLegacyImage(Context context, string text, int start, out int end)
    {
        end = start;
        if (start + 1 >= text.Length || text[start] != SceneVocabulary.LegacyImageMarker ||
            text[start + 1] != SceneVocabulary.OpenBracket) return false;

        var cursor = start + 2;
        while (cursor < text.Length && text[cursor] != SceneVocabulary.CloseBracket)
        {
            context.Check();
            var c = text[cursor];
            if (c is SceneVocabulary.LegacyImageEscape or SceneVocabulary.OpenBracket or SceneVocabulary.InlineOpen or
                SceneVocabulary.InlineClose or '\r' or '\n')
                return false;
            cursor++;
        }

        if (cursor >= text.Length || cursor + 1 >= text.Length ||
            text[cursor + 1] != ExpressionVocabulary.OpenParen) return false;
        var pathStart = cursor + 2;
        cursor = pathStart;
        while (cursor < text.Length && text[cursor] != ExpressionVocabulary.CloseParen)
        {
            context.Check();
            var c = text[cursor];
            if (char.IsWhiteSpace(c) ||
                c is ExpressionVocabulary.OpenParen or SceneVocabulary.LegacyImageEscape or
                    SceneVocabulary.LegacyImageQuote or SceneVocabulary.InlineOpen or SceneVocabulary.InlineClose or
                    '\r' or '\n')
                return false;
            cursor++;
        }

        if (cursor >= text.Length || cursor == pathStart) return false;
        end = cursor + 1;
        return true;
    }

    private static void PairFormatting(Context context, string text, List<Token> tokens)
    {
        var openers = new List<(int Token, int PreviousOfKind)>();
        Span<int> topOfKind = [-1, -1, -1, -1];

        for (var index = 0; index < tokens.Count; index++)
        {
            context.Check();
            var token = tokens[index];
            if (token.Kind != TokenKind.FormatDelimiter) continue;
            var delimiter = text[token.Start];
            var kind = (delimiter == SceneVocabulary.EmphasisMarker ? 2 : 0) + token.RunLength - 1;
            token.CanOpen = !IsWordLikeBefore(tokens, index) && IsNonWhitespaceNonBoundaryAfter(tokens, index);
            token.CanClose = IsNonWhitespaceNonBoundaryBefore(tokens, index) && !IsWordLikeAfter(tokens, index);

            if (token.CanClose && topOfKind[kind] >= 0)
            {
                var matching = topOfKind[kind];
                if (matching != openers.Count - 1) continue;
                var opener = openers[^1];
                openers.RemoveAt(openers.Count - 1);
                topOfKind[kind] = opener.PreviousOfKind;
                tokens[opener.Token].Kind = TokenKind.FormatOpen;
                token.Kind = TokenKind.FormatClose;
                continue;
            }

            if (!token.CanOpen) continue;
            openers.Add((index, topOfKind[kind]));
            topOfKind[kind] = openers.Count - 1;
        }

        var depth = 0;
        var depthReported = false;
        foreach (var token in tokens)
        {
            context.Check();
            if (token.Kind == TokenKind.FormatClose)
            {
                if (depth > MaximumFormattingDepth) token.Kind = TokenKind.FormatDelimiter;
                depth--;
            }
            else if (token.Kind == TokenKind.FormatOpen)
            {
                depth++;
                if (depth <= MaximumFormattingDepth) continue;
                token.Kind = TokenKind.FormatDelimiter;
                if (depthReported) continue;

                context.Diagnostics.Error(CompilerDiagnosticCodes.NestingLimitExceeded,
                    $"Formatting spans are nested more than {MaximumFormattingDepth} levels deep.",
                    context.Source.Locate(token.Start));
                depthReported = true;
            }
        }
    }

    private static bool IsWordLikeBefore(IReadOnlyList<Token> tokens, int index)
    {
        if (index == 0) return false;
        var previous = tokens[index - 1];
        return previous.Kind switch
        {
            TokenKind.Text => EndsWithWordCharacter(previous.Text!),
            TokenKind.Construct => previous.IsInlinePiece,
            _ => false,
        };
    }

    private static bool IsWordLikeAfter(IReadOnlyList<Token> tokens, int index)
    {
        if (index + 1 >= tokens.Count) return false;
        var next = tokens[index + 1];
        return next.Kind switch
        {
            TokenKind.Text => StartsWithWordCharacter(next.Text!),
            TokenKind.Construct => next.IsInlinePiece || next.IsIfPiece,
            _ => false,
        };
    }

    private static bool IsNonWhitespaceNonBoundaryBefore(IReadOnlyList<Token> tokens, int index)
    {
        if (index == 0) return false;
        var previous = tokens[index - 1];
        return previous.Kind switch
        {
            TokenKind.Text => EndsWithNonWhitespaceCharacter(previous.Text!),
            TokenKind.Construct => previous.IsInlinePiece,
            TokenKind.FormatDelimiter or TokenKind.FormatOpen or TokenKind.FormatClose => true,
            _ => false,
        };
    }

    private static bool IsNonWhitespaceNonBoundaryAfter(IReadOnlyList<Token> tokens, int index)
    {
        if (index + 1 >= tokens.Count) return false;
        var next = tokens[index + 1];
        return next.Kind switch
        {
            TokenKind.Text => StartsWithNonWhitespaceCharacter(next.Text!),
            TokenKind.Construct => next.IsInlinePiece || next.IsIfPiece,
            TokenKind.FormatDelimiter or TokenKind.FormatOpen or TokenKind.FormatClose => true,
            _ => false,
        };
    }

    private static bool StartsWithNonWhitespaceCharacter(string text)
    {
        if (text.Length == 0) return false;
        if (text.Length > 1 && char.IsHighSurrogate(text[0]) && char.IsLowSurrogate(text[1]) &&
            Rune.TryCreate(text[0], text[1], out var rune))
            return !Rune.IsWhiteSpace(rune);
        return !char.IsWhiteSpace(text[0]);
    }

    private static bool EndsWithNonWhitespaceCharacter(string text)
    {
        if (text.Length == 0) return false;
        var last = text[^1];
        if (char.IsLowSurrogate(last) && text.Length > 1 && char.IsHighSurrogate(text[^2]) &&
            Rune.TryCreate(text[^2], last, out var rune))
            return !Rune.IsWhiteSpace(rune);
        return !char.IsWhiteSpace(last);
    }

    private static bool StartsWithWordCharacter(string text)
    {
        if (text.Length == 0) return false;
        if (text.Length > 1 && char.IsHighSurrogate(text[0]) && char.IsLowSurrogate(text[1]) &&
            Rune.TryCreate(text[0], text[1], out var rune))
            return Rune.IsLetterOrDigit(rune);
        return Rune.TryCreate(text[0], out var first) && Rune.IsLetterOrDigit(first);
    }

    private static bool EndsWithWordCharacter(string text)
    {
        if (text.Length == 0) return false;
        var last = text[^1];
        if (char.IsLowSurrogate(last) && text.Length > 1 && char.IsHighSurrogate(text[^2]) &&
            Rune.TryCreate(text[^2], last, out var rune))
            return Rune.IsLetterOrDigit(rune);
        return Rune.TryCreate(last, out var final) && Rune.IsLetterOrDigit(final);
    }

    private static IReadOnlyList<TemplateInline> BuildTemplate(Context context, string text, List<Token> tokens)
    {
        var root = new List<Piece>();
        var frames = new Stack<FormattingFrame>();

        List<Piece> Current() => frames.TryPeek(out var frame) ? frame.Pieces : root;

        void CloseFrame()
        {
            var frame = frames.Pop();
            var children = Fold(frame.Pieces, context);
            Current().Add(new InlinePiece(new StyledTemplate(frame.Style, children)));
        }

        foreach (var token in tokens)
        {
            context.Check();
            switch (token.Kind)
            {
                case TokenKind.Text:
                    AddText(token, Current());
                    break;
                case TokenKind.LineBreak:
                    Current().Add(new InlinePiece(new LineBreakTemplate()));
                    break;
                case TokenKind.Construct:
                    if (token.Piece is { } construct) Current().Add(construct);
                    break;
                case TokenKind.FormatOpen:
                    frames.Push(new FormattingFrame(token.Style));
                    break;
                case TokenKind.FormatClose:
                    CloseFrame();
                    break;
                case TokenKind.FormatDelimiter:
                    Current().Add(new InlinePiece(new TextTemplate(text.Substring(token.Start, token.Length))));
                    break;
            }
        }

        return Fold(root, context);
    }

    private static void AddText(Token token, List<Piece> pieces)
    {
        var value = token.Text!;
        if (value.Length > 0) pieces.Add(new InlinePiece(new TextTemplate(value)));
    }

    private static IReadOnlyList<TemplateInline> Fold(List<Piece> pieces, Context context)
    {
        var output = new List<TemplateInline>();
        var frames = new Stack<InlineConditionalFrame>();
        var suppressedDepth = 0;
        SourceLocation suppressedLocation = SourceLocation.None;

        void Add(TemplateInline inline)
        {
            if (frames.TryPeek(out var frame))
                (frame.InElse ? frame.Else : frame.Then).Add(inline);
            else
                output.Add(inline);
        }

        void Close(InlineConditionalFrame frame) =>
            Add(new ConditionalInlineTemplate(frame.Open.Condition, frame.Then, frame.Else));

        foreach (var piece in pieces)
        {
            context.Check();
            switch (piece)
            {
                case InlinePiece inline:
                    if (suppressedDepth == 0) Add(inline.Inline);
                    break;
                case IfPiece open:
                    if (suppressedDepth > 0)
                    {
                        suppressedDepth++;
                        break;
                    }

                    if (frames.Count == MaximumInlineConditionDepth)
                    {
                        context.Diagnostics.Error(CompilerDiagnosticCodes.NestingLimitExceeded,
                            $"Conditions are nested more than {MaximumInlineConditionDepth} levels deep.", open.StartLocation);
                        suppressedDepth = 1;
                        suppressedLocation = open.Location;
                        break;
                    }

                    frames.Push(new InlineConditionalFrame(open));
                    break;
                case ElsePiece alternative when suppressedDepth == 0:
                    if (!frames.TryPeek(out var frame))
                    {
                        context.Diagnostics.Error(CompilerDiagnosticCodes.UnbalancedBlock,
                            $"{SceneVocabulary.InlineOpen}{SceneVocabulary.Else}{SceneVocabulary.InlineClose} without an " +
                            $"{SceneVocabulary.InlineOpen}{SceneVocabulary.If}{SceneVocabulary.InlineClose} in the same " +
                            "paragraph and formatting.", alternative.Location);
                    }
                    else if (frame.InElse)
                    {
                        context.Diagnostics.Error(CompilerDiagnosticCodes.UnbalancedBlock,
                            $"A second {SceneVocabulary.InlineOpen}{SceneVocabulary.Else}{SceneVocabulary.InlineClose} " +
                            $"in the same {SceneVocabulary.InlineOpen}{SceneVocabulary.If}{SceneVocabulary.InlineClose}.",
                            alternative.Location);
                        frames.Pop();
                        Close(frame);
                    }
                    else
                    {
                        frame.InElse = true;
                    }
                    break;
                case EndIfPiece end:
                    if (suppressedDepth > 0)
                    {
                        suppressedDepth--;
                    }
                    else if (frames.TryPop(out var closed))
                    {
                        Close(closed);
                    }
                    else
                    {
                        context.Diagnostics.Error(CompilerDiagnosticCodes.UnbalancedBlock,
                            $"{SceneVocabulary.InlineOpen}{SceneVocabulary.EndIf}{SceneVocabulary.InlineClose} without an " +
                            $"{SceneVocabulary.InlineOpen}{SceneVocabulary.If}{SceneVocabulary.InlineClose} in the same " +
                            "paragraph and formatting.", end.Location);
                    }
                    break;
            }
        }

        if (suppressedDepth > 0)
        {
            context.Diagnostics.Error(CompilerDiagnosticCodes.UnbalancedBlock,
                $"{SceneVocabulary.InlineOpen}{SceneVocabulary.If}{SceneVocabulary.InlineClose} has no matching " +
                $"{SceneVocabulary.InlineOpen}{SceneVocabulary.EndIf}{SceneVocabulary.InlineClose} here. Inline " +
                $"conditionals must open and close inside the same paragraph and the same " +
                $"{SceneVocabulary.ChoiceMarker}emphasis{SceneVocabulary.ChoiceMarker}.",
                suppressedLocation);
        }
        while (frames.TryPop(out var unclosed))
        {
            context.Diagnostics.Error(CompilerDiagnosticCodes.UnbalancedBlock,
                $"{SceneVocabulary.InlineOpen}{SceneVocabulary.If}{SceneVocabulary.InlineClose} has no matching " +
                $"{SceneVocabulary.InlineOpen}{SceneVocabulary.EndIf}{SceneVocabulary.InlineClose} here. Inline " +
                $"conditionals must open and close inside the same paragraph and the same " +
                $"{SceneVocabulary.ChoiceMarker}emphasis{SceneVocabulary.ChoiceMarker}.",
                unclosed.Open.Location);
        }

        return output;
    }

    private sealed class InlineConditionalFrame(IfPiece open)
    {
        public IfPiece Open { get; } = open;
        public List<TemplateInline> Then { get; } = [];
        public List<TemplateInline> Else { get; } = [];
        public bool InElse { get; set; }
    }
}
