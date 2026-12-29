using Talewright.Core.Identity;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Vocabulary;

namespace Talewright.Talemark.Parsing;

internal readonly record struct TaleDeclaration(TaleSceneSyntax Syntax, SourceLocation Location)
{
    public SceneId Id => new(Syntax.Id);
}

internal readonly record struct TaleDeclarationInfo(TaleDeclarationKind Kind, SourceLocation Location);

internal readonly record struct PartialUseScope(string File, SceneId Partial, IReadOnlyList<string> LoopNames);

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
            effects is null ? null : (text, location, _, _) => effects(text, location), cancellationToken);

    internal static void CollectScoped(string file, TaleFileSyntax syntax, Action<TaleDeclaration> declaration,
        Action<string, SourceLocation, IReadOnlyList<string>, SceneId?>? effects, CancellationToken cancellationToken,
        Action<PartialUseScope>? partialUse = null)
    {
        var lines = 0;
        foreach (var sceneSyntax in syntax.Scenes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            declaration(new(sceneSyntax, new SourceLocation(file, sceneSyntax.Line + 1, sceneSyntax.HeaderIndent + 1)));
            if ((effects is null && partialUse is null) || sceneSyntax.DeclarationKind == TaleDeclarationKind.Fragment)
                continue;

            SceneId? partial = sceneSyntax.DeclarationKind == TaleDeclarationKind.Partial
                ? new SceneId(sceneSyntax.Id) : null;
            Stack<IReadOnlyList<string>>? outerScopes = null;
            IReadOnlyList<string> loopNames = [];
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
                    if (LoopName(tokens[0]) is { } name)
                        loopNames = [.. loopNames, name];
                    continue;
                }

                if (!line.IsInvalid && line.Kind == TaleLineKind.BlockEndFor)
                {
                    loopNames = outerScopes!.Pop();
                    continue;
                }

                if (partialUse is not null && partial is null &&
                    line.Kind == TaleLineKind.PartialUse && !line.IsInvalid && !line.IsAttached)
                {
                    partialUse(new(file, new SceneId(syntax.Value(sceneSyntax, line).ToString()), loopNames));
                    continue;
                }

                if (effects is null)
                    continue;

                if (line.Kind == TaleLineKind.Effects)
                {
                    effects(syntax.Value(sceneSyntax, line).ToString(),
                        At(file, sceneSyntax, line, sceneSyntax.Part(line).ValueStart), loopNames, partial);
                    continue;
                }

                if (line.Kind == TaleLineKind.Metadata && !line.IsInvalid &&
                    sceneSyntax.DeclarationKind == TaleDeclarationKind.Scene &&
                    line.MetadataKey == SceneMetadataKey.HubEffect)
                {
                    effects(syntax.Value(sceneSyntax, line).ToString(),
                        At(file, sceneSyntax, line, sceneSyntax.Part(line).ValueStart), [], null);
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
                            At(file, sceneSyntax, line, clause.ValueStart), loopNames, null);
                }
            }
        }
    }

    // Partials share one bound body. A free loop name must resolve at every insertion;
    // loop names cannot also be declared story names with a different meaning.
    internal static IReadOnlyDictionary<SceneId, IReadOnlyList<string>> CommonPartialLoopNames(
        IEnumerable<PartialUseScope> uses) =>
        uses.GroupBy(use => use.Partial).ToDictionary(group => group.Key,
            group => group.Select(use => use.LoopNames).Aggregate((common, names) =>
                common.Count == 0 ? common : common.Intersect(names, StringComparer.Ordinal).ToArray()));

    internal static string? LoopName(Token first) =>
        first.Kind == TokenKind.Identifier && IdentifierRules.IsValid(first.Text) ? first.Text.ToString() : null;

    private static SourceLocation At(string file, TaleSceneSyntax scene, TaleLineSyntax line, int column) =>
        new(file, scene.FileLine(line.Line) + 1, column + 1);
}
