using Talewright.Core.Identity;
using Talewright.Core.State;
using Talewright.Core.World;
using Talewright.Rules.Expressions;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Parsing;
using Talewright.Narrative.Templates;
using Talewright.Talemark.Vocabulary;
using static Talewright.Talemark.Vocabulary.ExpressionVocabulary;

namespace Talewright.Talemark.Analysis;

/// <summary>
/// Parser-recognized reference slot, with decoded token boundaries mapped to authored UTF-16 positions.
/// <see cref="KeywordDetails"/> optionally describes individual keywords, such as which argument value is the default.
/// </summary>
public sealed record CompletionSite(string Text, SourceRange Range, IReadOnlyList<AuthoringSymbolKind> Kinds,
    IReadOnlyList<string> Keywords, IReadOnlyList<SourceLocation> Positions,
    char? FollowingDelimiter = null, IReadOnlyList<AuthoringSymbol>? Candidates = null,
    IReadOnlyDictionary<string, string>? KeywordDetails = null, bool IsImagePath = false)
{
    public SourceRange? ReplacementRange { get; init; }
    public string CompletionPrefix { get; init; } = string.Empty;
    public string? CompletionSuffix { get; init; }
    public IReadOnlyList<LoopNameInfo> LoopNames { get; init; } = [];
}

internal static class ExpressionCompletion
{
    private static readonly IReadOnlyDictionary<string, string> PronounFormDetails =
        AuthoringSyntaxVocabulary.KeywordDetails(SubjectForm, ObjectForm, PossessivePronoun, ReflexiveForm,
            OneManyTextModifier.ModifierName);

    private static readonly string[] NumericModifierKeywords =
        [ExpressionVocabulary.Round, ExpressionVocabulary.RoundUp, ExpressionVocabulary.RoundDown];
    private static readonly IReadOnlyDictionary<string, string> NumericModifierDetails =
        AuthoringSyntaxVocabulary.KeywordDetails(NumericModifierKeywords);

    private static readonly IReadOnlyDictionary<string, string> PossessivePropertyDetails =
        AuthoringSyntaxVocabulary.KeywordDetails(Determiner, Independent);

    private static readonly string[] CharacterMemberKeywords = [.. CharacterProperties, Inventory];
    private static readonly string[] NumericCharacterMemberKeywords = [Inventory];
    private static readonly string[] InventoryItemKeywords = [Count, Name];
    private static readonly string[] NumericInventoryItemKeywords = [Count];

    internal static IEnumerable<CompletionSite> Sites(TokenBuffer tokens, ExpressionContextKind kind, Func<int, int, SourceRange> map,
        IReadOnlyList<AuthoringSymbol> symbols, int talemarkVersion, WorldDefinition? world,
        IReadOnlySet<string> itemVariables, IReadOnlyList<LoopNameInfo> loopNames)
    {
        var text = tokens.Source;
        var loopCandidates = loopNames.Select(loopName => new AuthoringSymbol(loopName.Name,
            AuthoringSymbolKind.Variable, loopName.IsNumber ? "number (loop pass)" :
                $"loop item ({loopName.SourceDescription})", loopName.Declaration)).ToArray();
        var itemLoopNames = loopNames.Where(loopName => !loopName.IsNumber).ToArray();
        var numberLoopNames = loopNames.Where(loopName => loopName.IsNumber).ToArray();
        var itemLoopCandidates = loopCandidates.Where(candidate => itemLoopNames.Any(name => name.Name == candidate.Name)).ToArray();
        var numberLoopCandidates = loopCandidates.Where(candidate => numberLoopNames.Any(name => name.Name == candidate.Name)).ToArray();
        foreach (var token in tokens)
        {
            if (token.Kind is not (TokenKind.String or TokenKind.Error))
                continue;
            if (token.Source.AsSpan(token.Offset, token.Length).IndexOf(SceneVocabulary.InlineOpen) < 0)
                continue;

            var literal = QuotedStringSyntax.Read(token.Source, token.Offset, token.Offset + token.Length);
            for (var index = 0; index < literal.Value.Length; index++)
            {
                if (literal.Value[index] != SceneVocabulary.InlineOpen ||
                    literal.EscapedBraceIndexes.Contains(index))
                    continue;

                var close = PlainTextTemplateSyntax.FindClose(literal.Value, index);
                var expressionEnd = close < 0 ? literal.Value.Length : close;
                var expressionText = literal.Value[(index + 1)..expressionEnd];
                var locations = Enumerable.Range(index + 1, expressionText.Length)
                    .Select(offset => map(literal.ValueOffsets[offset], 0).Start)
                    .Append(map(close < 0 ? literal.End - (literal.Closed ? 1 : 0) :
                        literal.ValueOffsets[close], 0).Start).ToArray();
                var expressionSource = SourceText.Mapped(expressionText, locations);
                var expressionTokens = Lexer.Tokenize(expressionText, talemarkVersion);
                foreach (var site in Sites(expressionTokens, ExpressionContextKind.Substitution,
                             (offset, length) => new SourceRange(expressionSource.Locate(offset),
                                 expressionSource.Locate(offset + length)),
                             symbols, talemarkVersion, world, itemVariables, loopNames))
                    yield return site;
                if (close < 0)
                    break;
                index = close;
            }
        }

        var offsets = new HashSet<int> { text.Length };
        if (kind is ExpressionContextKind.Condition or ExpressionContextKind.Substitution)
            offsets.Add(0);
        foreach (var token in tokens)
        {
            if (token.Kind is TokenKind.Identifier or TokenKind.NamedPredicate) offsets.Add(token.Offset);
        }
        for (var index = 0; index < text.Length; index++)
            if (char.IsWhiteSpace(text[index]) || text[index] is Separator or OpenParen or ModifierMarker or PredicateMarker or StatementSeparator) offsets.Add(index + 1);
        var tokenIndex = 0;
        foreach (var offset in offsets.Order())
        {
            var start = offset;
            if (start < text.Length && text[start] == PredicateMarker) start++;
            while (tokenIndex < tokens.Count && tokens[tokenIndex].Offset < start) tokenIndex++;
            if (tokenIndex > 0 && tokens[tokenIndex - 1] is { } previous &&
                previous.StringEnd is { } stringEnd &&
                (start < stringEnd || start == stringEnd && previous.ErrorOffset is not null)) continue;
            var end = start;
            if (tokenIndex < tokens.Count && tokens[tokenIndex] is { Kind: TokenKind.Identifier } identifier &&
                identifier.Offset == start)
            {
                end += identifier.Text.Length;
            }
            else if (tokenIndex > 0 && tokens[tokenIndex - 1] is { Kind: TokenKind.NamedPredicate } predicate &&
                     predicate.Offset + 1 == start)
                end += predicate.Text.Length;
            if (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || IdentifierRules.IsPart(text[start - 1]))) continue;
            var before = tokens.Slice(Math.Max(0, tokenIndex - 2), Math.Min(2, tokenIndex));
            AuthoringSymbolKind[] kinds = [];
            string[] keywords = [];
            IReadOnlyDictionary<string, string>? details = null;
            AuthoringSymbol[] scopedCandidates = [];
            if (start > 0 && text[start - 1] == ModifierMarker || before is [.., { Kind: TokenKind.Hash }])
            {
                if (kind == ExpressionContextKind.Substitution)
                {
                    kinds = [AuthoringSymbolKind.Modifier];
                    if (IsNumericExpressionBeforeModifier(tokens, start, symbols, world, numberLoopNames))
                    {
                        keywords = NumericModifierKeywords;
                        details = NumericModifierDetails;
                    }
                    if (IsAgreementReference(tokens, symbols, itemVariables, itemLoopNames))
                    {
                        keywords = [.. keywords, OneManyTextModifier.ModifierName];
                        details = PronounFormDetails;
                    }
                }
                else if (kind is ExpressionContextKind.Condition or ExpressionContextKind.Number or ExpressionContextKind.Effects)
                {
                    if (IsNumericExpressionBeforeModifier(tokens, start, symbols, world, numberLoopNames))
                    {
                        keywords = NumericModifierKeywords;
                        details = NumericModifierDetails;
                    }
                }
            }
            else if (kind != ExpressionContextKind.Number && tokenIndex >= 6 &&
                     tokens.Slice(tokenIndex - 6, 6) is [{ Kind: TokenKind.Identifier } possessor,
                         { Kind: TokenKind.Colon }, { Kind: TokenKind.Identifier, Text: Pronoun },
                         { Kind: TokenKind.Colon }, { Kind: TokenKind.Identifier, Text: PossessivePronoun },
                         { Kind: TokenKind.Colon }] &&
                     symbols.Any(symbol => symbol.Kind == AuthoringSymbolKind.Character && possessor.Is(symbol.Name)))
            {
                keywords = [.. PossessiveProperties];
                details = PossessivePropertyDetails;
            }
            else if (tokenIndex >= 6 &&
                     tokens.Slice(tokenIndex - 6, 6) is [{ Kind: TokenKind.Identifier } inventoryCharacter,
                         { Kind: TokenKind.Colon }, { Kind: TokenKind.Identifier, Text: Inventory },
                         { Kind: TokenKind.Colon }, { Kind: TokenKind.Identifier } item,
                         { Kind: TokenKind.Colon }] &&
                     HasSymbol(symbols, AuthoringSymbolKind.Character, inventoryCharacter) &&
                     HasSymbol(symbols, AuthoringSymbolKind.Item, item))
            {
                var definition = world?.Items.GetValueOrDefault(new ItemId(item.Text.ToString()));
                var availableProperties = definition is not null
                    ? definition.CustomProperties
                        .Where(property => property.Key != Count && property.Key != Name &&
                                           (kind != ExpressionContextKind.Number || property.Value is ItemPropertyValue.Number))
                        .ToArray()
                    : [];
                keywords = kind == ExpressionContextKind.Number
                    ? [.. NumericInventoryItemKeywords, .. availableProperties.Select(property => property.Key)]
                    : [.. InventoryItemKeywords, .. availableProperties.Select(property => property.Key)];
                details = availableProperties.ToDictionary(property => property.Key,
                    property => HeldItemPropertyDetails(property.Value), StringComparer.Ordinal);
            }
            else if (tokenIndex >= 4 &&
                     tokens.Slice(tokenIndex - 4, 4) is [{ Kind: TokenKind.Identifier } inventoryOwner,
                         { Kind: TokenKind.Colon }, { Kind: TokenKind.Identifier, Text: Inventory },
                         { Kind: TokenKind.Colon }] &&
                     HasSymbol(symbols, AuthoringSymbolKind.Character, inventoryOwner))
            {
                kinds = [AuthoringSymbolKind.Item];
                scopedCandidates = itemLoopCandidates;
            }
            else if (start > 0 && text[start - 1] == PredicateMarker)
            {
                if (kind == ExpressionContextKind.Condition) kinds = [AuthoringSymbolKind.Predicate];
            }
            else if (tokenIndex > 0 && tokens[tokenIndex - 1].Is(SceneVocabulary.SkillCheck))
            {
                kinds = [AuthoringSymbolKind.Character, AuthoringSymbolKind.Stat];
                keywords = [SceneVocabulary.Difficulty];
            }
            else if (tokenIndex >= 2 && tokens[tokenIndex - 2].Is(SceneVocabulary.SkillCheck) &&
                     tokens[tokenIndex - 1].Kind == TokenKind.Identifier)
            {
                kinds = [AuthoringSymbolKind.Stat];
                keywords = [SceneVocabulary.Difficulty];
            }
            else if (tokenIndex >= 3 && tokens[tokenIndex - 1].Is(SceneVocabulary.Difficulty) &&
                     (tokens[tokenIndex - 3].Is(SceneVocabulary.SkillCheck) &&
                      tokens[tokenIndex - 2].Kind == TokenKind.Identifier ||
                      tokenIndex >= 4 && tokens[tokenIndex - 4].Is(SceneVocabulary.SkillCheck) &&
                      tokens[tokenIndex - 3].Kind == TokenKind.Identifier &&
                      tokens[tokenIndex - 2].Kind == TokenKind.Identifier))
            {
                kinds = [AuthoringSymbolKind.Character];
                keywords = [VarPrefix, ScenePrefix, SceneVocabulary.SkillCheck];
                scopedCandidates = numberLoopCandidates;
            }
            else if (tokenIndex >= 3 && tokens[tokenIndex - 3].Is(SceneVocabulary.SkillCheck) &&
                     tokens[tokenIndex - 2].Kind == TokenKind.Identifier &&
                     tokens[tokenIndex - 1].Kind == TokenKind.Identifier)
            {
                keywords = [SceneVocabulary.Difficulty];
            }
            else if (before is [.., { Kind: TokenKind.Comma }])
            {
                keywords = [SceneVocabulary.Hidden];
            }
            else if (before is [.., { Kind: TokenKind.Identifier } member, { Kind: TokenKind.Colon }] &&
                     (itemLoopNames.Any(loopName => member.Is(loopName.Name)) ||
                      tokenIndex >= 4 &&
                      tokens[tokenIndex - 4].Kind == TokenKind.Identifier &&
                      tokens[tokenIndex - 3].Kind == TokenKind.Colon &&
                      (tokens[tokenIndex - 4].Is(Faction) || tokens[tokenIndex - 4].Is(Item) ||
                       tokens[tokenIndex - 4].Is(Var) && itemVariables.Contains(member.Value) ||
                       kind != ExpressionContextKind.Number && member.Is(Pronoun) &&
                       symbols.Any(symbol => symbol.Kind == AuthoringSymbolKind.Character &&
                           tokens[tokenIndex - 4].Is(symbol.Name)))))
            {
                if (itemLoopNames.Any(loopName => member.Is(loopName.Name)))
                {
                    var properties = ItemVariableProperties(world, kind);
                    keywords = kind == ExpressionContextKind.Number ? properties : [Name, .. properties];
                }
                else if (tokenIndex >= 4 && tokens[tokenIndex - 4].Is(Faction))
                    keywords = [.. FactionProperties];
                else if (tokenIndex >= 4 && tokens[tokenIndex - 4].Is(Var))
                {
                    var properties = ItemVariableProperties(world, kind);
                    keywords = kind == ExpressionContextKind.Number ? properties : [Name, .. properties];
                }
                else if (tokenIndex >= 4 && tokens[tokenIndex - 4].Is(Item))
                {
                    var customProperties = world?.Items.GetValueOrDefault(new ItemId(member.Text.ToString()))?.CustomProperties;
                    var availableProperties = customProperties?
                        .Where(property => kind != ExpressionContextKind.Number || property.Value is ItemPropertyValue.Number)
                        .ToArray() ?? [];
                    keywords = [.. ItemProperties.Where(property =>
                        kind != ExpressionContextKind.Number || property != Name), .. availableProperties.Select(property => property.Key)];
                    details = availableProperties.ToDictionary(property => property.Key,
                        property => ItemPropertyDetails(property.Value), StringComparer.Ordinal);
                }
                else
                {
                    keywords = [.. PronounProperties];
                    details = PronounFormDetails;
                }

                if (tokenIndex >= 4 && member.Is(Player) && symbols.Any(symbol =>
                        symbol.Kind == AuthoringSymbolKind.Scene && tokens[tokenIndex - 4].Is(symbol.Name)))
                    keywords = [.. keywords, Visits];
            }
            else if (before is [.., { Kind: TokenKind.Identifier, Text: Player }, { Kind: TokenKind.Colon }] &&
                     tokenIndex >= 4 &&
                     tokens[tokenIndex - 4] is { Kind: TokenKind.Identifier } sceneOwner &&
                     tokens[tokenIndex - 3].Kind == TokenKind.Colon &&
                     (sceneOwner.Is(Scene) || symbols.Any(symbol =>
                         symbol.Kind == AuthoringSymbolKind.Scene && sceneOwner.Is(symbol.Name))))
            {
                keywords = [Visits];
            }
            else if (before is [.., { Kind: TokenKind.Identifier } ns, { Kind: TokenKind.Colon }])
            {
                if (ns.Is(Scene))
                {
                    keywords = [PlayerPrefix];
                }
                else
                {
                    kinds = ns.Text switch
                    {
                        Flag when kind != ExpressionContextKind.Number => [AuthoringSymbolKind.Flag],
                        Var => [AuthoringSymbolKind.Variable],
                        Faction => [AuthoringSymbolKind.Faction],
                        Item when kind is ExpressionContextKind.Substitution or ExpressionContextKind.Condition
                            => [AuthoringSymbolKind.Item],
                        _ when symbols.Any(symbol => symbol.Kind == AuthoringSymbolKind.Character && ns.Is(symbol.Name))
                            => [AuthoringSymbolKind.Stat],
                        _ => []
                    };
                    if (kinds.Contains(AuthoringSymbolKind.Stat))
                        keywords = kind == ExpressionContextKind.Number ? NumericCharacterMemberKeywords : CharacterMemberKeywords;
                    if (symbols.Any(symbol => symbol.Kind == AuthoringSymbolKind.Scene && ns.Is(symbol.Name)))
                        keywords = [.. keywords, PlayerPrefix];
                }
            }
            else if (kind is ExpressionContextKind.Condition or ExpressionContextKind.Substitution &&
                     before is [.., { Kind: TokenKind.Identifier } visitedSubject,
                         { Text: ExpressionVocabulary.Visited or ExpressionVocabulary.FirstVisit }] &&
                     visitedSubject.Is(Player))
                kinds = [AuthoringSymbolKind.Scene];
            else if (kind is ExpressionContextKind.Condition or ExpressionContextKind.Substitution &&
                     before is [.., { Kind: TokenKind.Identifier } playerSubject] && playerSubject.Is(Player))
                keywords = [ExpressionVocabulary.Visited, ExpressionVocabulary.FirstVisit];
            else if (before is [.., { Text: Has }])
            {
                kinds = kind is ExpressionContextKind.Condition or ExpressionContextKind.Effects ? [AuthoringSymbolKind.Item] : [];
                if (kinds.Length > 0) scopedCandidates = itemLoopCandidates;
            }
            else if (before is [.., { Text: Has }, { Kind: TokenKind.Identifier }] ||
                     tokenIndex >= 4 && tokens.Slice(tokenIndex - 4, 4) is
                         [{ Text: Has }, { Text: Var }, { Kind: TokenKind.Colon }, { Kind: TokenKind.Identifier }])
            {
                kinds = [AuthoringSymbolKind.Character];
                keywords = [VarPrefix, FactionPrefix, ScenePrefix];
                scopedCandidates = numberLoopCandidates;
            }
            else if (before is [.., { Text: Give or Take }, { Kind: TokenKind.Identifier }])
            {
                kinds = kind == ExpressionContextKind.Effects ? [AuthoringSymbolKind.Item] : [];
                if (kinds.Length > 0) scopedCandidates = itemLoopCandidates;
            }
            else if (before is [.., { Text: Give or Take }])
                kinds = kind == ExpressionContextKind.Effects ? [AuthoringSymbolKind.Character] : [];
            else if (kind == ExpressionContextKind.Effects && tokenIndex >= 3 &&
                     tokens[tokenIndex - 3] is { Kind: TokenKind.Identifier, Text: Give or Take } &&
                     before is [{ Kind: TokenKind.Identifier }, { Kind: TokenKind.Identifier }])
            {
                kinds = [AuthoringSymbolKind.Character];
                keywords = [VarPrefix, FactionPrefix, ScenePrefix];
                scopedCandidates = numberLoopCandidates;
            }
            else if (before is [.., { Text: Set or Clear }])
                keywords = kind == ExpressionContextKind.Effects ? [FlagPrefix] : [];
            else if (before.Length == 0 || before[^1].Kind is TokenKind.LeftParen or TokenKind.Semicolon
                     or TokenKind.Plus or TokenKind.Minus or TokenKind.Star or TokenKind.Slash or TokenKind.Assign
                     or TokenKind.PlusAssign or TokenKind.MinusAssign or TokenKind.Equal or TokenKind.NotEqual
                     or TokenKind.Less or TokenKind.LessOrEqual or TokenKind.Greater or TokenKind.GreaterOrEqual ||
                     before[^1].Text is And or Or or Not)
            {
                kinds = [AuthoringSymbolKind.Character];
                scopedCandidates = kind == ExpressionContextKind.Number ? numberLoopCandidates : loopCandidates;
                if (kind == ExpressionContextKind.Effects &&
                    (before.Length == 0 || before[^1].Kind == TokenKind.Semicolon))
                    scopedCandidates = itemLoopCandidates;
                keywords = kind switch
                {
                    ExpressionContextKind.Effects when before.Length == 0 || before[^1].Kind == TokenKind.Semicolon
                        => [.. EffectVerbs, VarPrefix, FactionPrefix, SceneVocabulary.SkillCheck],
                    ExpressionContextKind.Effects => [VarPrefix, FactionPrefix, ScenePrefix, SceneVocabulary.SkillCheck],
                    ExpressionContextKind.Number => [VarPrefix, ScenePrefix, SceneVocabulary.SkillCheck],
                    ExpressionContextKind.Substitution when before.Length == 0 => [SceneVocabulary.If,
                        VarPrefix, FlagPrefix, FactionPrefix, ItemPrefix, ScenePrefix, ImageCall],
                    ExpressionContextKind.Substitution => [VarPrefix, FlagPrefix, FactionPrefix, ItemPrefix, ScenePrefix],
                    _ => [FlagPrefix, VarPrefix, FactionPrefix, ItemPrefix, ScenePrefix, True, False, Not,
                        SceneVocabulary.SkillCheck]
                };
            }
            if (scopedCandidates.Length > 0)
            {
                if (!kinds.Contains(AuthoringSymbolKind.Variable))
                    kinds = [.. kinds, AuthoringSymbolKind.Variable];
                var candidates = symbols.Where(symbol => kinds.Contains(symbol.Kind) &&
                    symbol.Kind != AuthoringSymbolKind.Variable).Concat(scopedCandidates).ToArray();
                yield return new(text[start..end], map(start, end - start), kinds, keywords,
                    Enumerable.Range(start, end - start + 1).Select(index => map(index, 0).Start).ToArray(),
                    end < text.Length && text[end] is Separator or OpenParen ? text[end] : null, candidates, details)
                {
                    LoopNames = loopNames
                };
                continue;
            }
            if (kinds.Length == 0 && keywords.Length == 0) continue;
            // Numeric references retain a trailing subtraction token; name slots may recover an unfinished hyphen.
            var unfinishedEnd = end;
            while (unfinishedEnd < text.Length && (text[unfinishedEnd] == IdentifierRules.DotSeparator ||
                   text[unfinishedEnd] == IdentifierRules.HyphenSeparator && !kinds.Any(candidate => candidate is
                       AuthoringSymbolKind.Stat or AuthoringSymbolKind.Variable or AuthoringSymbolKind.Faction)))
                unfinishedEnd++;
            if (unfinishedEnd == text.Length) end = unfinishedEnd;
            yield return new(text[start..end], map(start, end - start), kinds, keywords,
                Enumerable.Range(start, end - start + 1).Select(index => map(index, 0).Start).ToArray(),
                end < text.Length && text[end] is Separator or OpenParen ? text[end] : null, null, details)
            {
                LoopNames = []
            };
        }
    }

    private static string ItemPropertyDetails(ItemPropertyValue value)
    {
        var detail = value switch
        {
            ItemPropertyValue.Number number => $"(number): {number.Value.ToDecimalString()}",
            ItemPropertyValue.Boolean boolean => $"(boolean): {boolean.Value.ToString().ToLowerInvariant()}",
            ItemPropertyValue.Text text => $"(text): {text.Value}",
            _ => throw new InvalidOperationException("Unknown item property value type."),
        };
        return $"Custom item property {detail}. Definition value can change in Talemark 2.";
    }

    private static string[] ItemVariableProperties(WorldDefinition? world, ExpressionContextKind kind) =>
        world?.Items.Values.SelectMany(item => item.CustomProperties)
            .GroupBy(property => property.Key, StringComparer.Ordinal)
            .Where(group => group.Select(property => ItemPropertySnapshot.KindOf(property.Value)).Distinct().Count() == 1)
            .Where(group => kind != ExpressionContextKind.Number || group.First().Value is ItemPropertyValue.Number)
            .Select(group => group.Key).ToArray() ?? [];

    private static string HeldItemPropertyDetails(ItemPropertyValue value) => value switch
    {
        ItemPropertyValue.Number number => $"Held item property (number), default: {number.Value.ToDecimalString()}. Value is per held copy (front group).",
        ItemPropertyValue.Boolean boolean => $"Held item property (boolean), default: {boolean.Value.ToString().ToLowerInvariant()}. Value is per held copy (front group).",
        ItemPropertyValue.Text text => $"Held item property (text), default: {text.Value}. Value is per held copy (front group).",
        _ => throw new InvalidOperationException("Unknown item property value type."),
    };

    private static bool HasSymbol(IReadOnlyList<AuthoringSymbol> symbols, AuthoringSymbolKind kind, Token token)
    {
        if (kind == AuthoringSymbolKind.Character && token.Is(Player)) return true;
        for (var index = 0; index < symbols.Count; index++)
            if (symbols[index].Kind == kind && token.Is(symbols[index].Name)) return true;
        return false;
    }

    private static bool IsNumericExpressionBeforeModifier(TokenBuffer tokens, int position,
        IReadOnlyList<AuthoringSymbol> symbols, WorldDefinition? world, IReadOnlyList<LoopNameInfo> numberLoopNames)
    {
        var hashIndex = -1;
        for (var index = 0; index < tokens.Count; index++)
        {
            if (tokens[index].Kind == TokenKind.Hash && tokens[index].Offset < position)
                hashIndex = index;
        }
        if (hashIndex < 0) return false;

        var hashOffset = tokens[hashIndex].Offset;
        if (hashIndex > 0 && tokens[hashIndex - 1].Kind == TokenKind.RightParen)
        {
            var openIndex = FindMatchingOpenParen(tokens, hashIndex - 1);
            if (openIndex >= 0)
                return IsNumericExpression(tokens, tokens[openIndex].Offset, hashOffset, symbols, world, numberLoopNames);
        }

        for (var index = hashIndex - 1; index >= 0; index--)
        {
            var token = tokens[index];
            if (token.Kind is not (TokenKind.Number or TokenKind.String or TokenKind.Identifier or
                TokenKind.LeftParen or TokenKind.Minus))
                continue;
            if (token.Kind == TokenKind.Identifier && index > 0 &&
                tokens[index - 1].Kind is TokenKind.Colon or TokenKind.Hash)
                continue;

            if (IsNumericExpression(tokens, token.Offset, hashOffset, symbols, world, numberLoopNames))
                return true;
        }

        return false;
    }

    private static bool IsNumericExpression(TokenBuffer tokens, int startOffset, int endOffset,
        IReadOnlyList<AuthoringSymbol> symbols, WorldDefinition? world, IReadOnlyList<LoopNameInfo> numberLoopNames)
    {
        var source = tokens.Source[startOffset..endOffset];
        var operandTokens = Lexer.Tokenize(source, tokens.TalemarkVersion);
        var syntax = ExpressionSyntaxParser.ParseExpression(operandTokens, source.Length,
            offset => new SourceLocation("completion", 1, offset + 1), new DiagnosticBag());
        return !syntax.HasErrors && InferNumeric(operandTokens, syntax.Root, symbols, world, numberLoopNames) == true;
    }

    private static int FindMatchingOpenParen(TokenBuffer tokens, int closingIndex)
    {
        var depth = 0;
        for (var index = closingIndex; index >= 0; index--)
        {
            switch (tokens[index].Kind)
            {
                case TokenKind.RightParen:
                    depth++;
                    break;
                case TokenKind.LeftParen:
                    if (--depth == 0) return index;
                    break;
            }
        }

        return -1;
    }

    private static bool? InferNumeric(TokenBuffer tokens, ExpressionNode node,
        IReadOnlyList<AuthoringSymbol> symbols, WorldDefinition? world, IReadOnlyList<LoopNameInfo> numberLoopNames)
    {
        return node switch
        {
            NumberExpressionNode => true,
            TextExpressionNode => false,
            BooleanExpressionNode => false,
            NameExpressionNode name => numberLoopNames.Any(loopName => SpanText(tokens, name.Name) == loopName.Name),
            NamedPredicateExpressionNode => false,
            PlayerVisitedExpressionNode => false,
            ParenthesizedExpressionNode parenthesized => InferNumeric(tokens, parenthesized.Inner, symbols, world, numberLoopNames),
            InventoryItemPropertyExpressionNode property => InferHeldItemPropertyNumeric(tokens, property, world),
            InventoryItemNameExpressionNode => false,
            SkillCheckExpressionNode => true,
            HasItemExpressionNode => false,
            UnaryExpressionNode unary => unary.Operator switch
            {
                UnaryOp.Not => false,
                UnaryOp.Negate => InferNumeric(tokens, unary.Operand, symbols, world, numberLoopNames),
                UnaryOp.Round or UnaryOp.RoundUp or UnaryOp.RoundDown =>
                    InferNumeric(tokens, unary.Operand, symbols, world, numberLoopNames),
                _ => null,
            },
            BinaryExpressionNode binary => binary.Operator switch
            {
                BinaryOp.Add or BinaryOp.Subtract or BinaryOp.Multiply or BinaryOp.Divide =>
                    InferNumeric(tokens, binary.Left, symbols, world, numberLoopNames) &
                    InferNumeric(tokens, binary.Right, symbols, world, numberLoopNames),
                BinaryOp.Equal or BinaryOp.NotEqual or BinaryOp.Less or BinaryOp.LessOrEqual or
                    BinaryOp.Greater or BinaryOp.GreaterOrEqual or BinaryOp.And or BinaryOp.Or => false,
                _ => null,
            },
            ReferenceExpressionNode reference => InferReferenceNumeric(tokens, reference, symbols),
            _ => null,
        };
    }

    private static bool? InferHeldItemPropertyNumeric(TokenBuffer tokens,
        InventoryItemPropertyExpressionNode property, WorldDefinition? world)
    {
        var itemName = SpanText(tokens, property.Item);
        var propertyName = SpanText(tokens, property.Property);
        if (propertyName == Count)
            return true;
        if (world is null || !world.Items.TryGetValue(new ItemId(itemName), out var definition))
            return null;
        if (!definition.CustomProperties.TryGetValue(propertyName, out var declaredValue))
            return null;
        return declaredValue is ItemPropertyValue.Number;
    }

    private static bool? InferReferenceNumeric(TokenBuffer tokens, ReferenceExpressionNode reference,
        IReadOnlyList<AuthoringSymbol> symbols)
    {
        var name = reference.Name;
        var member = reference.Member;
        var subMember = reference.SubMember;
        return reference.Kind switch
        {
            ReferenceNamespace.Variable => InferSymbolNumeric(tokens, name, AuthoringSymbolKind.Variable, symbols),
            ReferenceNamespace.Flag => false,
            ReferenceNamespace.Item => false,
            ReferenceNamespace.Faction => member is null
                ? false
                : SpanText(tokens, member.Value) == Standing,
            ReferenceNamespace.Scene => member is not null &&
                                        SpanText(tokens, member.Value) == Visits,
            ReferenceNamespace.Character => InferCharacterNumeric(tokens, name, member, subMember, symbols),
            _ => null,
        };
    }

    private static bool? InferSymbolNumeric(TokenBuffer tokens, ExpressionSpan name,
        AuthoringSymbolKind kind, IReadOnlyList<AuthoringSymbol> symbols)
    {
        var nameText = SpanText(tokens, name);
        foreach (var symbol in symbols)
        {
            if (symbol.Kind != kind || symbol.Name != nameText) continue;
            return symbol.Type is ManifestVocabulary.SymbolNumber or ManifestVocabulary.SymbolInteger;
        }
        return null;
    }

    private static bool? InferCharacterNumeric(TokenBuffer tokens, ExpressionSpan name,
        ExpressionSpan? member, ExpressionSpan? subMember, IReadOnlyList<AuthoringSymbol> symbols)
    {
        if (member is null)
            return InferSymbolNumeric(tokens, name, AuthoringSymbolKind.Stat, symbols);
        var memberText = SpanText(tokens, member.Value);
        if (memberText == Visits) return true;
        if (memberText == Inventory)
        {
            return subMember is null
                ? false
                : SpanText(tokens, subMember.Value) == Count;
        }
        return InferSymbolNumeric(tokens, member.Value, AuthoringSymbolKind.Stat, symbols);
    }

    private static string SpanText(TokenBuffer tokens, ExpressionSpan span) =>
        tokens.Source[span.Start..span.End];
    private static bool IsAgreementReference(TokenBuffer tokens, IReadOnlyList<AuthoringSymbol> symbols,
        IReadOnlySet<string> itemVariables, IReadOnlyList<LoopNameInfo> loopNames)
    {
        var hash = tokens.FindHash();
        if (hash < 0) return false;
        Span<int> reference = stackalloc int[9];
        var count = 0;
        for (var index = 0; index < hash; index++)
        {
            if (tokens[index].Kind is TokenKind.LeftParen or TokenKind.RightParen) continue;
            if (count == reference.Length) return false;
            reference[count++] = index;
        }
        var bareItem = count == 1 ? tokens[reference[0]] : default;
        if (count == 1 && bareItem.Kind == TokenKind.Identifier &&
            loopNames.Any(loopName => bareItem.Is(loopName.Name)))
            return true;
        if (count < 3 || tokens[reference[0]].Kind != TokenKind.Identifier ||
            tokens[reference[1]].Kind != TokenKind.Colon ||
            tokens[reference[2]].Kind != TokenKind.Identifier)
            return false;
        var owner = tokens[reference[0]];
        var member = tokens[reference[2]];
        if (count == 3 && member.Is(Name) && loopNames.Any(loopName => owner.Is(loopName.Name)))
            return true;
        if (owner.Is(Var) && itemVariables.Contains(member.Value))
        {
            return count == 3 || count == 5 && tokens[reference[3]].Kind == TokenKind.Colon &&
                tokens[reference[4]] is { Kind: TokenKind.Identifier, Text: Name };
        }
        if (member.Is(Inventory) &&
            symbols.Any(symbol => symbol.Kind == AuthoringSymbolKind.Character && owner.Is(symbol.Name)) &&
            count >= 5 && tokens[reference[3]].Kind == TokenKind.Colon &&
            tokens[reference[4]].Kind == TokenKind.Identifier)
        {
            var item = tokens[reference[4]];
            if (symbols.Any(symbol => symbol.Kind == AuthoringSymbolKind.Item && item.Is(symbol.Name)) &&
                (count == 5 || count == 7 && tokens[reference[5]].Kind == TokenKind.Colon &&
                    tokens[reference[6]] is { Kind: TokenKind.Identifier, Text: Name }))
            {
                return true;
            }
            if (item.Is(Var) && count >= 7 &&
                tokens[reference[5]].Kind == TokenKind.Colon &&
                tokens[reference[6]].Kind == TokenKind.Identifier &&
                itemVariables.Contains(tokens[reference[6]].Value))
            {
                return count == 7 || count == 9 && tokens[reference[7]].Kind == TokenKind.Colon &&
                    tokens[reference[8]] is { Kind: TokenKind.Identifier, Text: Name };
            }
        }
        if (owner.Is(Item) && count == 3)
            return symbols.Any(symbol => symbol.Kind == AuthoringSymbolKind.Item && member.Is(symbol.Name));
        if (!member.Is(Pronoun) ||
            !symbols.Any(symbol => symbol.Kind == AuthoringSymbolKind.Character && owner.Is(symbol.Name)))
            return false;
        if (count == 3) return true;
        if (count < 5 || tokens[reference[3]].Kind != TokenKind.Colon) return false;
        var property = tokens[reference[4]];
        if (property.Kind != TokenKind.Identifier) return false;
        if (count == 5) return property.Text is SubjectForm or ObjectForm or ReflexiveForm;
        return count == 7 && property.Is(PossessivePronoun) &&
            tokens[reference[5]].Kind == TokenKind.Colon &&
            tokens[reference[6]] is { Kind: TokenKind.Identifier, Text: Determiner or Independent };
    }
}
