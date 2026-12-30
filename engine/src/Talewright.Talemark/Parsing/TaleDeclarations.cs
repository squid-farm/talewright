using Talewright.Core.Identity;
using Talewright.Talemark.Analysis;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Vocabulary;

namespace Talewright.Talemark.Parsing;

internal readonly record struct TaleDeclaration(TaleSceneSyntax Syntax, SourceLocation Location)
{
    public SceneId Id => new(Syntax.Id);
}

internal readonly record struct TaleDeclarationInfo(TaleDeclarationKind Kind, SourceLocation Location);

/// <summary>
/// Reads what a <c>.tale</c> file declares straight from its syntax: scene ids, and the effect text whose
/// assignments declare flags and variables. Every file is collected before any is bound, so forward references
/// across files resolve. Nothing here consults story symbols or parses prose.
/// </summary>
internal static class TaleDeclarations
{
    /// <summary>Reports each scene header and, in source order, each effect the binder will bind.</summary>
    /// <param name="file">Story-relative path used for locations.</param>
    /// <param name="syntax">The file's syntax.</param>
    /// <param name="declaration">Receives each scene's syntax and header location.</param>
    /// <param name="effects">Receives effect text at its first character, or <see langword="null"/> to skip effects.</param>
    /// <param name="cancellationToken">Stops collection.</param>
    public static void Collect(string file, TaleFileSyntax syntax, Action<TaleDeclaration> declaration,
        Action<string, SourceLocation>? effects, CancellationToken cancellationToken = default) =>
        CollectScoped(file, syntax, declaration,
            effects is null ? null : (text, location, _) => effects(text, location), cancellationToken);

    internal static void CollectScoped(string file, TaleFileSyntax syntax, Action<TaleDeclaration> declaration,
        Action<string, SourceLocation, IReadOnlyList<LoopBinding>>? effects, CancellationToken cancellationToken)
    {
        var lines = 0;
        foreach (var sceneSyntax in syntax.Scenes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            declaration(new(sceneSyntax, new SourceLocation(file, sceneSyntax.Line + 1, sceneSyntax.HeaderIndent + 1)));
            if (effects is null || sceneSyntax.DeclarationKind == TaleDeclarationKind.Fragment)
                continue;

            Stack<IReadOnlyList<LoopBinding>>? outerScopes = null;
            IReadOnlyList<LoopBinding> loopNames = [];
            foreach (var line in sceneSyntax.Lines)
            {
                if ((lines++ & 63) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                // Outcome lines no check attached are never bound; dropped choices still bind their clauses.
                if (line.IsSuppressed ||
                    line.Kind is TaleLineKind.SuccessOutcome or TaleLineKind.FailureOutcome && !line.IsAttached)
                    continue;

                if (!line.IsInvalid && line.Kind == TaleLineKind.BlockFor)
                {
                    (outerScopes ??= new()).Push(loopNames);
                    var tokens = Lexer.Tokenize(syntax.Value(sceneSyntax, line).ToString());
                    if (tokens.Count > 1 && tokens[1].Is(SceneVocabulary.In) &&
                        LoopName(tokens[0]) is { } name)
                        loopNames = [.. loopNames, NamedLoop(name,
                            At(file, sceneSyntax, line, sceneSyntax.Part(line).ValueStart + tokens[0].Offset),
                            BoundValue(tokens))];
                    continue;
                }

                if (!line.IsInvalid && line.Kind == TaleLineKind.BlockEndFor)
                {
                    loopNames = outerScopes!.Pop();
                    continue;
                }

                if (line.Kind == TaleLineKind.Effects)
                {
                    effects(syntax.Value(sceneSyntax, line).ToString(),
                        At(file, sceneSyntax, line, sceneSyntax.Part(line).ValueStart), loopNames);
                    continue;
                }

                if (line.Kind == TaleLineKind.Metadata && !line.IsInvalid &&
                    sceneSyntax.DeclarationKind == TaleDeclarationKind.Scene &&
                    line.MetadataKey == SceneMetadataKey.HubEffect)
                {
                    effects(syntax.Value(sceneSyntax, line).ToString(),
                        At(file, sceneSyntax, line, sceneSyntax.Part(line).ValueStart), []);
                    continue;
                }

                // Partials cannot contain choices or skill checks, so their clauses declare nothing.
                if (sceneSyntax.DeclarationKind == TaleDeclarationKind.Partial ||
                    line.Kind is not (TaleLineKind.Choice or TaleLineKind.SuccessOutcome or TaleLineKind.FailureOutcome))
                    continue;
                foreach (var clause in sceneSyntax.Clauses(line))
                {
                    if (clause.Kind == TaleClauseKind.Effects)
                        effects(syntax.Value(sceneSyntax, line, clause).ToString(),
                            At(file, sceneSyntax, line, clause.ValueStart), loopNames);
                }
            }
        }
    }

    internal static string? LoopName(Token first) =>
        first.Kind == TokenKind.Identifier && IdentifierRules.IsValid(first.Text) ? first.Text.ToString() : null;

    internal static bool IsInventoryLoopSource(TokenBuffer tokens) =>
        tokens.Count == 6 &&
        tokens[2].Kind == TokenKind.Identifier &&
        tokens[3].Kind == TokenKind.Colon &&
        tokens[4].Is(ExpressionVocabulary.Inventory);

    /// <summary>The value a named loop header binds: an inventory source binds items, any other source counts.</summary>
    internal static LoopValueKind BoundValue(TokenBuffer tokens) =>
        IsInventoryLoopSource(tokens) ? LoopValueKind.Item : LoopValueKind.Number;

    internal static LoopBinding NamedLoop(string name, SourceLocation location, LoopValueKind kind) =>
        new(name, AnalysisCollector.Range(location, name), kind == LoopValueKind.Item
            ? $"{ExpressionVocabulary.Player}:{ExpressionVocabulary.Inventory}"
            : "pass number", kind);

    private static SourceLocation At(string file, TaleSceneSyntax scene, TaleLineSyntax line, int column) =>
        new(file, scene.FileLine(line.Line) + 1, column + 1);
}
