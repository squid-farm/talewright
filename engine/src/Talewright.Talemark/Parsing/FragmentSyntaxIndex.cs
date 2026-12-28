using Talewright.Core.Identity;
using Talewright.Narrative.Templates;
using Talewright.Talemark.Analysis;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Vocabulary;

namespace Talewright.Talemark.Parsing;

/// <summary>
/// The story's fragment declarations as parsed syntax, so a quoted plain-text slot can insert a fragment while it
/// binds, before (or without) the fragment's own declaration being bound. Also carries the active insertion path
/// while binding, and which fragments quoted slots used.
/// </summary>
internal sealed class FragmentSyntaxIndex
{
    internal const int MaximumDepth = 64;

    private readonly Dictionary<SceneId, (string File, TaleFileSyntax Syntax, TaleSceneSyntax Scene)> _sources = [];

    /// <summary>Fragments being inserted, outermost first; a bound fragment declaration starts with itself.</summary>
    public List<SceneId> Path { get; } = [];

    /// <summary>Fragments inserted by quoted slots, for the unused-fragment check.</summary>
    public HashSet<SceneId> Used { get; } = [];

    // Each fragment declaration's own quoted uses. Binding flattens them into the body, so whole-story validation
    // follows these with prose uses to count cycles and depth along one path.
    private readonly Dictionary<SceneId, List<FragmentUseTemplate>> _quotedUses = [];
    private SceneId? _declaration;

    // The scene that owns the outermost quoted slot, so 'scene' in an inserted body keeps naming it even when the
    // slot sits in a modifier argument whose binding does not carry the owner.
    private SceneId? _owner;

    /// <summary>Recorded fragment declarations.</summary>
    public IEnumerable<(string File, TaleFileSyntax Syntax, TaleSceneSyntax Scene)> Sources => _sources.Values;

    /// <summary>Records a fragment declaration; the first declaration of a name wins.</summary>
    public void Add(string file, TaleFileSyntax syntax, TaleSceneSyntax scene)
    {
        if (scene.DeclarationKind == TaleDeclarationKind.Fragment)
            _sources.TryAdd(new SceneId(scene.Id), (file, syntax, scene));
    }

    /// <summary>Starts binding a fragment declaration, whose quoted slots must not insert the fragment itself.</summary>
    internal void BeginDeclaration(SceneId id)
    {
        _declaration = id;
        Path.Add(id);
    }

    internal void EndDeclaration()
    {
        _declaration = null;
        Path.Clear();
    }

    /// <summary>The quoted uses written directly in a fragment declaration's body.</summary>
    internal IReadOnlyList<FragmentUseTemplate> QuotedUsesOf(SceneId fragment) =>
        _quotedUses.TryGetValue(fragment, out var uses) ? uses : [];

    internal SceneId? EnterOwner(SceneId? owner)
    {
        var previous = _owner;
        _owner = owner ?? previous;
        return previous;
    }

    internal void RestoreOwner(SceneId? previous) => _owner = previous;

    /// <summary>
    /// Inserts a <c>{fragment name}</c> in a quoted plain-text slot. Returns the body's literal text and
    /// substitutions, or <see langword="null"/> after reporting why it cannot be inserted.
    /// </summary>
    // source is the mapped text between the braces; range covers the braces too.
    internal IReadOnlyList<TemplateInline>? ResolveQuotedUse(InlineParser.ReusableUseSyntax use, SourceText source,
        SourceRange range, StorySymbols symbols, DiagnosticBag diagnostics)
    {
        if (!use.IsPartial)
        {
            var nameStart = source.Locate(use.NameStart);
            symbols.Analysis?.Reference(source.Text.Substring(use.NameStart, use.NameLength), nameStart,
                AuthoringSymbolKind.Fragment);
        }
        var keywordLocation = source.Locate(use.KeywordStart);
        symbols.Analysis?.Tokens.Add(new(use.Keyword,
            new(keywordLocation, keywordLocation.Offset(use.Keyword.Length)))
            { Kind = use.IsPartial ? AuthoringTokenKind.Partial : AuthoringTokenKind.Fragment });
        if (use.IsPartial)
        {
            diagnostics.Error(CompilerDiagnosticCodes.InvalidPartialUse,
                $"A {SceneVocabulary.Partial} use must be on its own line.", range.Start, range.End);
            return null;
        }

        if (!use.IsValid)
        {
            diagnostics.Error(CompilerDiagnosticCodes.InvalidFragmentUse,
                $"'{SceneVocabulary.Fragment}' expects one bare fragment name.", range.Start, range.End);
            return null;
        }

        var id = new SceneId(source.Text.Substring(use.NameStart, use.NameLength));
        var nameRange = new SourceRange(source.Locate(use.NameStart), source.Locate(use.NameStart + use.NameLength));
        if (!InlineParser.ResolveFragmentName(symbols, diagnostics, id, nameRange))
            return null;
        if (_declaration is { } declaration && Path is [_])
        {
            if (!_quotedUses.TryGetValue(declaration, out var uses))
                _quotedUses.Add(declaration, uses = []);
            uses.Add(new FragmentUseTemplate(id, range, nameRange));
        }
        if (!CanEnter(id, nameRange, diagnostics))
            return null;

        Used.Add(id);
        var body = new DiagnosticBag();
        var output = new List<TemplateInline>();
        Path.Add(id);
        BodyShape shape;
        try
        {
            shape = AppendBody(id, symbols.WithoutAnalysis(), body, output);
        }
        finally
        {
            Path.RemoveAt(Path.Count - 1);
        }

        symbols.UsesCustomInterpolatedModifiers |= symbols.WithoutAnalysis().UsesCustomInterpolatedModifiers;
        if (body.HasErrors)
        {
            // The body's own errors are reported where the fragment is declared; keep only the insertion failures
            // that this use path can introduce.
            foreach (var diagnostic in body.Items)
                if (diagnostic.Code is CompilerDiagnosticCodes.FragmentCycle or
                    CompilerDiagnosticCodes.FragmentDepthExceeded or CompilerDiagnosticCodes.InvalidFragmentUse)
                    diagnostics.AddOnce(diagnostic);
            return null;
        }

        if (shape == BodyShape.Incompatible)
        {
            diagnostics.Error(CompilerDiagnosticCodes.InvalidFragmentUse,
                $"Fragment '{id}' must be empty or a single paragraph of plain text here.", range.Start, range.End);
            return null;
        }

        return output;
    }

    private bool CanEnter(SceneId id, SourceRange nameRange, DiagnosticBag diagnostics)
    {
        if (Path.Contains(id))
        {
            diagnostics.AddOnce(new Diagnostic(DiagnosticSeverity.Error, CompilerDiagnosticCodes.FragmentCycle,
                $"Fragment reference '{id}' creates a cycle.", nameRange.Start) { EndLocation = nameRange.End });
            return false;
        }

        if (Path.Count >= MaximumDepth)
        {
            diagnostics.AddOnce(new Diagnostic(DiagnosticSeverity.Error, CompilerDiagnosticCodes.FragmentDepthExceeded,
                $"Fragment nesting exceeds the maximum depth of {MaximumDepth}.", nameRange.Start)
                { EndLocation = nameRange.End });
            return false;
        }

        return true;
    }

    private enum BodyShape
    {
        Plain,
        Incompatible,
    }

    // Parses the fragment's single paragraph as reader text, then flattens nested fragment uses.
    private BodyShape AppendBody(SceneId id, StorySymbols symbols, DiagnosticBag diagnostics,
        List<TemplateInline> output)
    {
        if (!_sources.TryGetValue(id, out var source))
            return BodyShape.Plain;

        var paragraph = new SourceText();
        var ended = false;
        foreach (var line in source.Scene.Lines)
        {
            if (line.IsSuppressed || line.IsAttached)
                continue;
            switch (line.Kind)
            {
                case TaleLineKind.Blank:
                    ended |= !paragraph.IsEmpty;
                    continue;
                case TaleLineKind.Prose when !ended:
                    paragraph.AppendLine(source.Syntax.ProseText(source.Scene, line).ToString(),
                        new SourceLocation(source.File, source.Scene.FileLine(line.Line) + 1, 1));
                    continue;
                case TaleLineKind.Prose or TaleLineKind.Speech or TaleLineKind.BlockIf or TaleLineKind.BlockElse or
                    TaleLineKind.BlockEndIf or TaleLineKind.BlockFor or TaleLineKind.BlockEndFor:
                    return BodyShape.Incompatible;
                // Metadata and comments carry no text; prohibited lines are reported at the declaration.
                default:
                    continue;
            }
        }

        if (paragraph.IsEmpty)
            return BodyShape.Plain;
        var inlines = InlineParser.Parse(paragraph, symbols, diagnostics, sceneOwner: _owner);
        return Append(inlines, symbols, diagnostics, output);
    }

    private BodyShape Append(IReadOnlyList<TemplateInline> inlines, StorySymbols symbols, DiagnosticBag diagnostics,
        List<TemplateInline> output)
    {
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case TextTemplate or SubstitutionTemplate:
                    output.Add(inline);
                    break;
                case FragmentUseTemplate use:
                    if (!CanEnter(use.Fragment, use.NameRange, diagnostics))
                        break;
                    Path.Add(use.Fragment);
                    try
                    {
                        if (AppendBody(use.Fragment, symbols, diagnostics, output) == BodyShape.Incompatible)
                            return BodyShape.Incompatible;
                    }
                    finally
                    {
                        Path.RemoveAt(Path.Count - 1);
                    }

                    break;
                default:
                    return BodyShape.Incompatible;
            }
        }

        return BodyShape.Plain;
    }
}
