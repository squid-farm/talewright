using Talewright.Core;
using Talewright.Core.Identity;
using Talewright.Core.Randomness;
using Talewright.Narrative.Templates;
using Talewright.Rules.Checks;
using Talewright.Rules.Effects;
using Talewright.Rules.Expressions;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Model;
using Talewright.Talemark.Analysis;
using Talewright.Talemark.Vocabulary;

namespace Talewright.Talemark.Parsing;

/// <summary>A compiled scene plus where it was declared (for validator diagnostics).</summary>
internal sealed record ParsedScene(SceneDefinition Definition, SourceLocation Location)
{
    public required int EndLine { get; init; }
    public bool HasExplicitPriority { get; init; }
    public bool DroppedMalformedChoice { get; init; }
    /// <summary>The steps contain <see cref="PartialUseStep"/> markers that expansion must replace.</summary>
    public bool HasPartialUse { get; init; }
}

internal sealed record ParsedFragment(SceneDefinition Definition, SourceLocation Location, SourceRange NameRange);

/// <summary>
/// Binds a file's <see cref="TaleFileSyntax"/> against story-wide <see cref="StorySymbols"/>, producing scenes and
/// steps. Syntax has already classified every line; prose lines are grouped into paragraphs by blank lines and
/// handed to <see cref="InlineParser"/>. <see cref="TaleDeclarations"/> collects symbols from the same syntax first.
/// </summary>
/// <remarks>
/// Block-level conditions retain their nested steps so the runtime decides each branch once.
/// </remarks>
internal sealed partial class TaleBinder
{
    private sealed class SpeechBuilder(
        EntityId speaker,
        bool knownSpeaker,
        SourceLocation start,
        SourceLocation end,
        SourceText paragraph)
    {
        public EntityId Speaker { get; } = speaker;
        public bool KnownSpeaker { get; } = knownSpeaker;
        public SourceLocation Start { get; } = start;
        public SourceLocation End { get; set; } = end;
        public SourceText Paragraph { get; set; } = paragraph;
        public List<IReadOnlyList<TemplateInline>> Paragraphs { get; } = [];
        public int BareLines { get; set; }
    }

    private readonly string _file;
    private readonly TaleFileSyntax _syntax;
    private readonly string _text;
    private readonly StorySymbols _symbols;
    private readonly DiagnosticBag _diagnostics;
    private readonly CancellationToken _cancellationToken;
    private int _linesSinceCancellationCheck;
    private readonly List<ParsedScene> _scenes = [];
    private readonly Action<ParsedFragment>? _fragment;
    private readonly Dictionary<(SceneId Scene, EntityId Actor, StatId Skill), int> _checkOccurrences = [];
    private SceneBuilder? _scene;
    private TaleSceneSyntax? _sceneSyntax;
    private SpeechBuilder? _speech;
    private int _lineCursor;
    private int _index;
    private int _lineStart;
    private int _lineLength;

    private TaleBinder(string file, TaleFileSyntax syntax, StorySymbols symbols, DiagnosticBag diagnostics,
        CancellationToken cancellationToken, Action<ParsedFragment>? fragment)
    {
        _file = file;
        _syntax = syntax;
        _text = syntax.Text;
        _symbols = symbols;
        _diagnostics = diagnostics;
        _cancellationToken = cancellationToken;
        _fragment = fragment;
    }

    public static List<ParsedScene> Parse(string file, TaleFileSyntax syntax, StorySymbols symbols,
        DiagnosticBag diagnostics, CancellationToken cancellationToken = default,
        Action<ParsedFragment>? fragment = null)
    {
        var parser = new TaleBinder(file, syntax, symbols, diagnostics, cancellationToken, fragment);
        parser.Run();
        return parser._scenes;
    }

    private SourceLocation At(int column) => new(_file, _index + 1, column + 1);
    private SourceRange SpanFrom(SourceLocation start) => new(start, At(_lineLength));
    private static string StepId(SourceLocation start) => $"step:{start.Line}:{start.Column}";

    private void Run()
    {
        _cancellationToken.ThrowIfCancellationRequested();
        _syntax.Report(_file, _diagnostics);
        foreach (var sceneSyntax in _syntax.Scenes)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            _index = sceneSyntax.Line;
            _symbols.Analysis?.Tokens.Add(new(SceneVocabulary.SceneHeader,
                AnalysisCollector.Range(At(sceneSyntax.HeaderIndent), SceneVocabulary.SceneHeader))
                { Kind = AuthoringTokenKind.SceneHeader });
            FinishScene();
            StartScene(sceneSyntax);
            CountLine();
            for (_lineCursor = 0; _lineCursor < sceneSyntax.Lines.Count; _lineCursor++)
            {
                var line = MoveTo(_lineCursor);
                if (line.Kind != TaleLineKind.Comment)
                    ParseSceneLine(line);
                else
                {
                    FlushSpeech();
                    _scene!.ConsecutiveBlankLines = 0;
                }
                CountLine();
            }
        }

        FinishScene();
    }

    private TaleLineSyntax MoveTo(int cursor)
    {
        var scene = _sceneSyntax!;
        var line = scene.Lines[cursor];
        _lineCursor = cursor;
        _index = scene.FileLine(line.Line);
        _lineStart = scene.FileOffset(line.Start);
        _lineLength = line.Length;
        return line;
    }

    private bool TryPeekLine(out TaleLineSyntax line)
    {
        var lines = _sceneSyntax!.Lines;
        if (_lineCursor + 1 < lines.Count)
        {
            line = lines[_lineCursor + 1];
            return true;
        }

        line = default;
        return false;
    }

    private void CountLine()
    {
        if ((_linesSinceCancellationCheck++ & 63) == 0)
            _cancellationToken.ThrowIfCancellationRequested();
    }

    private void StartScene(TaleSceneSyntax syntax)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        var location = At(syntax.HeaderIndent);
        _sceneSyntax = syntax;
        _scene = new SceneBuilder(new SceneId(syntax.Id), location);
        if (syntax.DeclarationKind == TaleDeclarationKind.Fragment)
            _symbols.Fragments.BeginDeclaration(_scene.Id);
        TaleFileSyntax.Report(_file, syntax, _diagnostics);
    }

    private void FinishScene()
    {
        if (_scene is null)
        {
            return;
        }

        FlushSpeech();
        FlushParagraph();
        // Syntax reported unclosed blocks; close them so their steps are kept.
        while (_scene.Frames.Count > 0)
            CloseFrame();

        if (_scene.HasBlankLines)
            PruneBlankLines(_scene.Steps);
        if (_sceneSyntax!.DeclarationKind == TaleDeclarationKind.Scene)
        {
            if (_scene.HubEffectLocation is { } location && _scene.Tags.Count == 0)
            {
                _diagnostics.Warning(CompilerDiagnosticCodes.UntaggedHubEffect,
                    $"'{SceneVocabulary.MetadataMarker}{SceneVocabulary.HubEffect}' runs only on a generated hub choice. " +
                    $"Add matching '{SceneVocabulary.MetadataMarker}{SceneVocabulary.Tags}' to the offered scene or remove the effect.",
                    location);
            }
            _scenes.Add(new ParsedScene(_scene.Build(_symbols.World.TalemarkVersion), _scene.Location)
            {
                EndLine = _sceneSyntax.Line + _sceneSyntax.LineCount,
                HasExplicitPriority = _scene.HasExplicitPriority,
                DroppedMalformedChoice = _scene.DroppedMalformedChoice,
                HasPartialUse = _scene.HasPartialUse,
            });
        }
        else if (_fragment is not null)
        {
            var nameStart = _scene.Location with { Column = _sceneSyntax.HeaderIdColumn + 1 };
            _fragment(new ParsedFragment(_scene.Build(_symbols.World.TalemarkVersion), _scene.Location,
                new(nameStart, nameStart.Offset(_sceneSyntax.Id.Length))));
        }
        _scene = null;
        _symbols.Fragments.EndDeclaration();
    }

    private void ParseSceneLine(TaleLineSyntax syntax)
    {
        var scene = _scene!;
        if (syntax.Kind != TaleLineKind.Speech)
            FlushSpeech();

        // Attached lines are bound by their skill check.
        if (syntax.IsSuppressed || syntax.IsAttached)
            return;

        if (IsReusable)
        {
            var kind = _sceneSyntax!.DeclarationKind;
            var prohibited = syntax.Kind switch
            {
                TaleLineKind.Choice => "choices",
                TaleLineKind.Divert => "diverts",
                TaleLineKind.SkillCheckBlock => "skill checks",
                TaleLineKind.PartialUse => "partial uses",
                TaleLineKind.Effects when kind == TaleDeclarationKind.Fragment => "effects",
                _ => null,
            };
            if (prohibited is not null)
            {
                _diagnostics.Error(CompilerDiagnosticCodes.InvalidReusableDeclarationContent,
                    $"A {SceneVocabulary.KindSpelling(kind)} cannot contain {prohibited}.", At(syntax.Indent));
                return;
            }
        }

        if (syntax.Kind == TaleLineKind.Blank)
        {
            FlushParagraph();
            if (++scene.ConsecutiveBlankLines > 1)
            {
                var location = At(0);
                scene.HasBlankLines = true;
                scene.CurrentSteps.Add(new ProseStep(StepId(location),
                    new SourceRange(location, location), new BlankLineTemplate()));
            }
            return;
        }

        scene.ConsecutiveBlankLines = 0;
        var indent = syntax.Indent;
        if (syntax.Kind == TaleLineKind.Metadata && TryParseMetadata(syntax))
        {
            return;
        }

        if (syntax.Kind is TaleLineKind.BlockIf or TaleLineKind.BlockElse or TaleLineKind.BlockEndIf or
            TaleLineKind.BlockFor or TaleLineKind.BlockEndFor)
        {
            FlushParagraph();
            ParseBlockDirective(syntax);
            return;
        }

        if (syntax.Kind == TaleLineKind.PartialUse)
        {
            FlushParagraph();
            ParsePartialUse(syntax);
            return;
        }

        switch (syntax.Kind)
        {
            case TaleLineKind.Speech:
                _symbols.Analysis?.Tokens.Add(new(SceneVocabulary.SpeechMarker.ToString(),
                    AnalysisCollector.Range(At(indent), SceneVocabulary.SpeechMarker.ToString()))
                    { Kind = AuthoringTokenKind.Speech });
                FlushParagraph();
                ParseSpeech(syntax);
                return;
            case TaleLineKind.Effects:
                _symbols.Analysis?.Tokens.Add(new(SceneVocabulary.EffectsMarker.ToString(),
                    AnalysisCollector.Range(At(indent), SceneVocabulary.EffectsMarker.ToString()))
                    { Kind = AuthoringTokenKind.Effects });
                FlushParagraph();
                var effects = ExpressionParser.ParseEffects(Value(syntax), At(Part(syntax).ValueStart), _symbols,
                    _diagnostics, SkillCheckIdentityFactory, SceneOwner);
                if (effects is not null)
                {
                    var effectStart = At(indent);
                    scene.CurrentSteps.Add(new EffectStep(StepId(effectStart), SpanFrom(effectStart), effects));
                }

                return;
            case TaleLineKind.Choice:
                _symbols.Analysis?.Tokens.Add(new(SceneVocabulary.ChoiceMarker.ToString(),
                    AnalysisCollector.Range(At(indent), SceneVocabulary.ChoiceMarker.ToString()))
                    { Kind = AuthoringTokenKind.Choice });
                FlushParagraph();
                var loopFrame = scene.Frames.FirstOrDefault(frame => frame.Kind == FrameKind.Loop);
                if (loopFrame?.LoopSource is CountLoopSource)
                {
                    _diagnostics.Error(CompilerDiagnosticCodes.InvalidLoop,
                        "Choices can't be inside a counted loop.", At(indent));
                    return;
                }
                ParseChoice(syntax);
                return;
            case TaleLineKind.Divert:
                _symbols.Analysis?.Tokens.Add(new(SceneVocabulary.Divert,
                    AnalysisCollector.Range(At(indent), SceneVocabulary.Divert))
                    { Kind = AuthoringTokenKind.Divert });
                FlushParagraph();
                var targetLocation = At(Part(syntax).ValueStart);
                var targetId = Value(syntax);
                _symbols.Analysis?.Reference(targetId, targetLocation, AuthoringSymbolKind.Scene, SceneVocabulary.End);
                var target = syntax.IsInvalid ? null : BindDivertTarget(targetId, targetLocation);
                if (target is not null)
                {
                    var start = At(indent);
                    scene.CurrentSteps.Add(new DivertStep(StepId(start), SpanFrom(start), target));
                }

                return;
            case TaleLineKind.SkillCheckBlock:
                _symbols.Analysis?.Tokens.Add(new(SceneVocabulary.SkillCheckBlock,
                    AnalysisCollector.Range(At(indent), SceneVocabulary.SkillCheckFence))
                    { Kind = AuthoringTokenKind.SkillCheckBlock });
                FlushParagraph();
                ParseBlockCheck(syntax);
                return;
            // Syntax reported outcome lines that no check attached.
            case TaleLineKind.SuccessOutcome or TaleLineKind.FailureOutcome:
            case TaleLineKind.MisplacedMetadata:
                return;
        }

        scene.Paragraph.AppendLine(_syntax.ProseText(_sceneSyntax!, syntax).ToString(), At(0));
    }

    // Keep only spacers that can lie between narrative blocks on a scene path.
    private void PruneBlankLines(List<SceneStep> steps)
    {
        var followed = new HashSet<string>(StringComparer.Ordinal);
        var kept = new HashSet<string>(StringComparer.Ordinal);

        bool Backward(IReadOnlyList<SceneStep> list, bool hasContent)
        {
            for (var i = list.Count - 1; i >= 0; i--)
            {
                CountLine();
                switch (list[i])
                {
                    case ProseStep { Block: BlankLineTemplate } blank:
                        if (hasContent) followed.Add(blank.Id);
                        break;
                    case ProseStep or PartialUseStep:
                        hasContent = true;
                        break;
                    case ConditionalStep branch:
                        var thenContent = Backward(branch.Then, hasContent);
                        var elseContent = Backward(branch.Else, hasContent);
                        hasContent = thenContent || elseContent;
                        break;
                    case LoopStep loop:
                        hasContent = Backward(loop.Body, hasContent) || hasContent;
                        break;
                    case ChoiceStep or DivertStep:
                        hasContent = false;
                        break;
                }
            }
            return hasContent;
        }

        bool Forward(IReadOnlyList<SceneStep> list, bool hasContent)
        {
            foreach (var step in list)
            {
                CountLine();
                switch (step)
                {
                    case ProseStep { Block: BlankLineTemplate } blank:
                        if (hasContent && followed.Contains(blank.Id)) kept.Add(blank.Id);
                        break;
                    case ProseStep or PartialUseStep:
                        hasContent = true;
                        break;
                    case ConditionalStep branch:
                        var thenContent = Forward(branch.Then, hasContent);
                        var elseContent = Forward(branch.Else, hasContent);
                        hasContent = thenContent || elseContent;
                        break;
                    case LoopStep loop:
                        hasContent = Forward(loop.Body, hasContent) || hasContent;
                        break;
                    case ChoiceStep or DivertStep:
                        hasContent = false;
                        break;
                }
            }
            return hasContent;
        }

        static void Remove(List<SceneStep> list, HashSet<string> kept)
        {
            list.RemoveAll(step => step is ProseStep { Block: BlankLineTemplate } blank && !kept.Contains(blank.Id));
            for (var i = list.Count - 1; i >= 0; i--)
            {
                if (list[i] is ConditionalStep branch)
                {
                    var then = branch.Then.ToList();
                    var otherwise = branch.Else.ToList();
                    Remove(then, kept);
                    Remove(otherwise, kept);
                    list[i] = branch with { Then = then, Else = otherwise };
                }
                else if (list[i] is LoopStep loop)
                {
                    var body = loop.Body.ToList();
                    Remove(body, kept);
                    list[i] = loop with { Body = body };
                }
            }
        }

        Backward(steps, false);
        Forward(steps, false);
        Remove(steps, kept);
    }

    private string Content(TaleLineSyntax line) => _syntax.Content(_sceneSyntax!, line).ToString();

    private TaleLinePart Part(TaleLineSyntax line) => _sceneSyntax!.Part(line);

    private string Head(TaleLineSyntax line) => _syntax.Head(_sceneSyntax!, line).ToString();

    private string Value(TaleLineSyntax line) => _syntax.Value(_sceneSyntax!, line).ToString();

    private ReadOnlySpan<TaleClause> Clauses(TaleLineSyntax line) => _sceneSyntax!.Clauses(line);

    private string Value(TaleLineSyntax line, TaleClause clause) => _syntax.Value(_sceneSyntax!, line, clause).ToString();

    // ---- metadata --------------------------------------------------------------------------------------------------

    private bool TryParseMetadata(TaleLineSyntax syntax)
    {
        _symbols.Analysis?.Reference(Head(syntax), At(Part(syntax).HeadStart), AuthoringSymbolKind.Directive,
            SceneVocabulary.MetadataSpellings);
        if (IsReusable)
            return true;

        if (syntax.MetadataKey is not { } key)
        {
            if (Head(syntax) != SceneVocabulary.Clear)
                return false;

            if (!syntax.IsInvalid)
                _scene!.ClearsPrevious = true;
            return true;
        }

        var metadataPart = Part(syntax);
        var value = Value(syntax);
        var valueLocation = At(value.Length == 0
            ? metadataPart.HeadStart + metadataPart.HeadLength
            : metadataPart.MetadataValueColumn(syntax));
        if (key == SceneMetadataKey.Hub)
            _symbols.Analysis?.HubSelector(value, valueLocation);
        if (key == SceneMetadataKey.Tags)
            _symbols.Analysis?.TagSelector(value, valueLocation);
        if (syntax.IsInvalid)
            return true;
        var scene = _scene!;
        switch (key)
        {
            case SceneMetadataKey.Title:
                scene.Title = value;
                return true;
            case SceneMetadataKey.ChoiceLabel:
                scene.ChoiceLabel = InlineParser.Parse(SourceText.Single(value, valueLocation), _symbols,
                    _diagnostics, cancellationToken: _cancellationToken,
                    createSkillCheckIdentity: CreateSkillCheckIdentity, sceneOwner: scene.Id);
                return true;
            case SceneMetadataKey.Continues:
                scene.ContinuesPrevious = true;
                return true;
            case SceneMetadataKey.Requires:
                var part = Part(syntax);
                var (requirement, shown) = BindRequirement(value, At(part.MetadataValueColumn(syntax)),
                    CompilerDiagnosticCodes.InvalidSceneMetadata, authoringLocation: At(part.ValueStart));
                scene.Requires = requirement;
                scene.Shown = shown;
                return true;
            case SceneMetadataKey.Tags:
                _symbols.Analysis?.Tags(value, valueLocation);
                foreach (var tag in TaleSyntaxParser.ReadTags(value))
                {
                    scene.Tags.Add(tag);
                }

                return true;
            case SceneMetadataKey.Priority:
                scene.Priority = int.Parse(value);
                scene.HasExplicitPriority = true;
                return true;
            case SceneMetadataKey.Once:
                scene.Once = true;
                return true;
            case SceneMetadataKey.Hub:
                TaleSyntaxParser.TryReadHub(value, out var tags, out var all);
                _symbols.Analysis?.HubTags(value, valueLocation);
                scene.Hub = new Talewright.Rules.Storylets.StoryletTags(tags, all);
                return true;
            case SceneMetadataKey.HubLimit:
                scene.HubLimit = int.Parse(value);
                return true;
            case SceneMetadataKey.HubEffect:
                var effects = ExpressionParser.ParseEffects(value, At(metadataPart.ValueStart), _symbols, _diagnostics,
                    SkillCheckIdentityFactory, scene.Id);
                if (effects is not null)
                {
                    scene.HubEffects = effects;
                    scene.HubEffectLocation = At(metadataPart.HeadStart - 1);
                }
                return true;
            default:
                throw new ArgumentOutOfRangeException(nameof(key), key, null);
        }
    }

    // ---- block conditionals ----------------------------------------------------------------------------------------

    private void ParseBlockDirective(TaleLineSyntax syntax)
    {
        var scene = _scene!;
        var keyword = Head(syntax);
        _symbols.Analysis?.Tokens.Add(new(keyword, AnalysisCollector.Range(At(Part(syntax).HeadStart), keyword))
            {
                Kind = syntax.Kind is TaleLineKind.BlockFor or TaleLineKind.BlockEndFor
                    ? AuthoringSyntaxVocabulary.LoopKind(keyword)
                    : AuthoringSyntaxVocabulary.ConditionalKind(keyword),
            });
        // Syntax reported unmatched and over-nested directives; the frames below always balance.
        if (syntax.IsInvalid)
            return;
        switch (syntax.Kind)
        {
            case TaleLineKind.BlockElse:
                scene.Frames.Peek().InElse = true;
                return;
            case TaleLineKind.BlockEndIf:
            case TaleLineKind.BlockEndFor:
                CloseFrame();
                return;
            case TaleLineKind.BlockFor:
                ParseLoopDirective(syntax);
                return;
        }

        var condition = ExpressionParser.ParseCondition(Value(syntax),
            At(syntax.Indent + 1 + SceneVocabulary.IfPrefix.Length), _symbols, _diagnostics,
            At(Part(syntax).ValueStart), allowSkillChecks: !IsReusable,
            createSkillCheckIdentity: SkillCheckIdentityFactory, sceneOwner: SceneOwner)
            ?? new BoolLiteral(false);
        scene.Frames.Push(new Frame(FrameKind.Conditional, At(syntax.Indent), condition));
    }

    private void ParseLoopDirective(TaleLineSyntax syntax)
    {
        var scene = _scene!;
        var part = Part(syntax);
        var header = Value(syntax).ToString();
        var tokens = Lexer.Tokenize(header, _symbols.World.TalemarkVersion);
        var first = tokens[0];
        var hasIn = tokens.Count > 1 && tokens[1].Is(SceneVocabulary.In);
        var namespacedNameEnd = 0;
        if (tokens.Count > 3 && tokens[1].Kind == TokenKind.Colon)
        {
            for (var index = 2; index < tokens.Count; index++)
            {
                if (!tokens[index].Is(SceneVocabulary.In)) continue;
                namespacedNameEnd = tokens[index - 1].Offset + tokens[index - 1].Length;
                break;
            }
        }
        var name = hasIn ? TaleDeclarations.LoopName(first) : null;
        var nameLocation = At(part.ValueStart + first.Offset);

        if (hasIn)
        {
            var inToken = tokens[1];
            var inLocation = At(part.ValueStart + inToken.Offset);
            _symbols.Analysis?.Tokens.Add(new(SceneVocabulary.In,
                AnalysisCollector.Range(inLocation, SceneVocabulary.In))
                { Kind = AuthoringSyntaxVocabulary.LoopKind(SceneVocabulary.In) });
        }

        var sourceOffset = hasIn ? tokens[2].Offset : 0;
        var source = header[sourceOffset..];
        var sourceLocation = At(part.ValueStart + sourceOffset);
        var bound = hasIn ? TaleDeclarations.BoundValue(tokens) : LoopValueKind.Number;
        var inventory = bound == LoopValueKind.Item;
        var character = inventory ? new EntityId(tokens[2].Text.ToString()) : EntityId.Player;
        if (inventory)
            _symbols.Analysis?.Reference(character.Value, sourceLocation, AuthoringSymbolKind.Character);
        LoopSource loopSource = inventory ? new InventoryLoopSource(character) : new CountLoopSource(new NumberLiteral(0));
        if (namespacedNameEnd > 0 || hasIn && name is null)
            _diagnostics.Error(CompilerDiagnosticCodes.InvalidLoop, "A loop name is a bare name, like `gear`.",
                nameLocation, At(part.ValueStart + Math.Max(namespacedNameEnd, first.Offset + first.Length)));
        else if (name is not null && IsReservedLoopName(name))
            _diagnostics.Error(CompilerDiagnosticCodes.InvalidLoop,
                $"Loop name '{name}' conflicts with a reserved word or declared story name.",
                nameLocation, nameLocation.Offset(first.Length));
        else if (source.Length == 0)
        {
            _symbols.Analysis?.Expression(ExpressionContextKind.Number, source, sourceLocation);
            _diagnostics.Error(CompilerDiagnosticCodes.InvalidLoop,
                "A loop needs a number expression or an inventory source.", sourceLocation);
        }
        else if (inventory && !_symbols.World.Characters.ContainsKey(character))
        {
            _diagnostics.Error(CompilerDiagnosticCodes.UnknownNameOrProperty,
                $"Unknown character '{character.Value}'.", sourceLocation, sourceLocation.Offset(tokens[2].Length));
        }
        else if (!inventory)
        {
            var count = ExpressionParser.ParseNumber(source, sourceLocation, _symbols, _diagnostics, SceneOwner);
            string? error = null;
            if (count is NumberLiteral literal)
            {
                if (literal.Value.Denominator != 1)
                    error = "A loop count must be a whole number.";
                else if (literal.Value > ExactNumber.FromInteger(CountLoopSource.MaxPasses))
                    error = FormattableString.Invariant($"A loop count can't be more than {CountLoopSource.MaxPasses:N0}.");
            }
            if (error is not null)
            {
                if (hasIn)
                    _diagnostics.Error(CompilerDiagnosticCodes.InvalidLoop, error, sourceLocation,
                        sourceLocation.Offset(source.Length));
                else
                    _diagnostics.Error(CompilerDiagnosticCodes.InvalidLoop, error, sourceLocation);
            }
            loopSource = new CountLoopSource(count ?? new NumberLiteral(0));
        }

        var priorLoopBindings = _symbols.LoopBindings;
        if (name is not null)
        {
            var declaration = TaleDeclarations.NamedLoop(name, nameLocation, tokens);
            _symbols.Analysis?.LoopDeclaration(declaration);
            _symbols.LoopBindings = [.. priorLoopBindings, declaration];
        }
        scene.Frames.Push(new Frame(FrameKind.Loop, At(syntax.Indent), null,
            name, priorLoopBindings, loopSource));
    }

    private bool IsReservedLoopName(string name) =>
        name is ExpressionVocabulary.Var or ExpressionVocabulary.Flag or ExpressionVocabulary.Item or
            ExpressionVocabulary.Faction or ExpressionVocabulary.Scene or ExpressionVocabulary.True or
            ExpressionVocabulary.False or ExpressionVocabulary.And or ExpressionVocabulary.Or or
            ExpressionVocabulary.Not or ExpressionVocabulary.Has or ExpressionVocabulary.Visited or
            SceneVocabulary.SkillCheck or SceneVocabulary.Difficulty or SceneVocabulary.Hidden or
            SceneVocabulary.For or SceneVocabulary.In or SceneVocabulary.End ||
        _symbols.World.Characters.ContainsKey(new EntityId(name)) ||
        _symbols.World.Items.ContainsKey(new ItemId(name)) ||
        _symbols.Scenes.Contains(new SceneId(name)) ||
        _symbols.World.Ruleset.FindTier(name) is not null;

    private void CloseFrame()
    {
        var scene = _scene!;
        var frame = scene.Frames.Pop();
        if (frame.Kind == FrameKind.Loop)
        {
            _symbols.LoopBindings = frame.PreviousLoopBindings!;
            scene.CurrentSteps.Add(new LoopStep(StepId(frame.Location), SpanFrom(frame.Location),
                frame.LoopSource!, frame.LoopName, frame.Then));
            return;
        }
        scene.CurrentSteps.Add(new ConditionalStep(StepId(frame.Location), SpanFrom(frame.Location),
            frame.Condition!, frame.Then, frame.Else));
    }

    // ---- partial uses ----------------------------------------------------------------------------------------------

    private void ParsePartialUse(TaleLineSyntax syntax)
    {
        var part = Part(syntax);
        _symbols.Analysis?.Tokens.Add(new(SceneVocabulary.Partial,
            AnalysisCollector.Range(At(part.HeadStart), SceneVocabulary.Partial))
            { Kind = AuthoringTokenKind.Partial });
        var name = Value(syntax);
        var nameStart = At(part.ValueStart);
        if (_scene is { } owner &&
            _symbols.Declarations.TryGetValue(owner.Id, out var ownerDeclaration) &&
            ownerDeclaration.Kind == TaleDeclarationKind.Scene)
            _symbols.Analysis?.Reference(name, nameStart, AuthoringSymbolKind.Partial);
        if (syntax.IsInvalid)
            return;

        var nameEnd = nameStart.Offset(name.Length);
        var id = new SceneId(name);
        if (!_symbols.Declarations.TryGetValue(id, out var declaration))
        {
            _diagnostics.Error(CompilerDiagnosticCodes.InvalidPartialReference,
                $"Unknown partial '{name}'.", nameStart, nameEnd);
            return;
        }

        if (declaration.Kind != TaleDeclarationKind.Partial)
        {
            _diagnostics.Error(CompilerDiagnosticCodes.InvalidPartialReference,
                $"'{name}' is a {SceneVocabulary.KindSpelling(declaration.Kind)}, not a " +
                $"{SceneVocabulary.Partial}.", nameStart, nameEnd);
            return;
        }

        var start = At(syntax.Indent);
        _scene!.CurrentSteps.Add(new PartialUseStep(StepId(start), SpanFrom(start), id, new(nameStart, nameEnd)));
        _scene.HasPartialUse = true;
    }

    // ---- prose -----------------------------------------------------------------------------------------------------

    private void FlushParagraph()
    {
        var scene = _scene!;
        if (scene.Paragraph.IsEmpty)
        {
            return;
        }

        var inlines = InlineParser.Parse(scene.Paragraph, _symbols, _diagnostics,
            cancellationToken: _cancellationToken, createSkillCheckIdentity: SkillCheckIdentityFactory,
            sceneOwner: SceneOwner, isSceneBodyParagraph: true);
        if (inlines.Count > 0)
        {
            var start = scene.Paragraph.Locate(0);
            var text = scene.Paragraph.Text.AsSpan();
            var contentStart = scene.Paragraph.Locate(text.Length - text.TrimStart().Length);
            scene.CurrentSteps.Add(new ProseStep(StepId(contentStart),
                new SourceRange(start, scene.Paragraph.Locate(scene.Paragraph.Text.Length)), new ParagraphTemplate(inlines)));
        }

        scene.Paragraph = new SourceText();
    }

    private void ParseSpeech(TaleLineSyntax syntax)
    {
        var marker = At(syntax.Indent);

        if (_speech is not null)
        {
            var continuationPart = Part(syntax);
            var text = Value(syntax);
            if (TryGetDeclaredSpeechSpeaker(text, out var nextSpeaker, out var nextText, out var textOffset))
            {
                if (nextSpeaker != _speech.Speaker)
                {
                    _diagnostics.Error(CompilerDiagnosticCodes.MissingSpeechSeparator,
                        $"Speech for '{nextSpeaker}' directly follows speech for '{_speech.Speaker}'. " +
                        "Insert a blank line between different speakers.", marker);
                    FlushSpeech();
                    BeginSpeech(nextSpeaker, nextText, At(continuationPart.ValueStart + textOffset), marker);
                    return;
                }
            }

            if (text.Length == 0)
            {
                FlushSpeechParagraph();
                _speech.BareLines++;
            }
            else
            {
                if (_speech.Paragraphs.Count > 0)
                    for (var i = 1; i < _speech.BareLines; i++)
                        _speech.Paragraphs.Add([new BlankLineInlineTemplate()]);
                _speech.BareLines = 0;
                _speech.Paragraph.AppendLine(text, At(continuationPart.ValueStart));
            }
            _speech.End = At(_lineLength);
            return;
        }

        var who = Head(syntax);
        var speakerLocation = At(Part(syntax).HeadStart);
        _symbols.Analysis?.Speaker(who, speakerLocation);
        if (syntax.IsInvalid)
            return;

        var speaker = new EntityId(who);
        var part = Part(syntax);
        BeginSpeech(speaker, Value(syntax), At(part.ValueStart), marker, At(_lineLength),
            At(part.HeadStart));
    }

    private bool TryGetDeclaredSpeechSpeaker(
        string text,
        out EntityId speaker,
        out string speech,
        out int speechOffset)
    {
        speaker = default;
        speech = string.Empty;
        speechOffset = 0;
        var colon = text.IndexOf(ExpressionVocabulary.Separator);
        if (colon <= 0)
            return false;

        var id = text[..colon].Trim();
        var candidate = new EntityId(id);
        if (id.Length == 0 || !_symbols.World.Characters.ContainsKey(candidate))
            return false;

        var remainder = text.AsSpan(colon + 1);
        var speechText = TaleSyntaxParser.SpeechText(remainder, out var delimiter);
        speechOffset = colon + 1 + delimiter;
        speaker = candidate;
        speech = speechText.ToString();
        return true;
    }

    private void BeginSpeech(EntityId speaker, string text, SourceLocation textLocation, SourceLocation start,
        SourceLocation? end = null, SourceLocation? speakerLocation = null)
    {
        var knownSpeaker = _symbols.World.Characters.ContainsKey(speaker);
        if (!knownSpeaker)
            _diagnostics.Error(CompilerDiagnosticCodes.UnknownNameOrProperty,
                $"Unknown character '{speaker}'. Declare it under characters in story.talewright.yaml.",
                speakerLocation ?? textLocation);

        var paragraph = new SourceText();
        if (text.Length > 0)
            paragraph.AppendLine(text, textLocation);
        _speech = new SpeechBuilder(speaker, knownSpeaker, start, end ?? At(_lineLength), paragraph);
    }

    private void FlushSpeechParagraph()
    {
        var speech = _speech!;
        if (speech.Paragraph.IsEmpty)
            return;

        speech.Paragraphs.Add(InlineParser.Parse(speech.Paragraph, _symbols,
            speech.KnownSpeaker ? _diagnostics : new DiagnosticBag(),
            cancellationToken: _cancellationToken, createSkillCheckIdentity: SkillCheckIdentityFactory,
            sceneOwner: SceneOwner));
        speech.Paragraph = new SourceText();
    }

    private void FlushSpeech()
    {
        if (_speech is not { } speech)
            return;

        FlushSpeechParagraph();
        if (speech.Paragraphs.Count == 0)
            speech.Paragraphs.Add([]);
        if (speech.KnownSpeaker)
        {
            var template = new SpeechTemplate(speech.Speaker, speech.Paragraphs.ToArray());
            _scene!.CurrentSteps.Add(new ProseStep(StepId(speech.Start),
                new SourceRange(speech.Start, speech.End), template));
        }
        _speech = null;
    }

    // ---- effects and diverts ---------------------------------------------------------------------------------------

    private DivertTarget? BindDivertTarget(string id, SourceLocation location)
    {
        if (id == SceneVocabulary.End)
        {
            return DivertTarget.End;
        }

        if (!_symbols.Scenes.Contains(new SceneId(id)))
        {
            _diagnostics.Error(CompilerDiagnosticCodes.UnknownScene, _symbols.NotSceneMessage(id), location);
            return null;
        }

        return new DivertTarget(new SceneId(id));
    }

    // ---- choices ---------------------------------------------------------------------------------------------------

    private void ParseChoice(TaleLineSyntax syntax)
    {
        var scene = _scene!;
        var start = At(syntax.Indent);
        IReadOnlyList<TemplateInline>? label = null;
        SourceLocation? labelLocation = null;
        Expr? requires = null;
        ShownDefinition? shown = null;
        IReadOnlyList<Effect> effects = [];
        DivertTarget? divert = null;
        CheckBranch? check = null;
        var hasRequires = false;
        var hasEffects = false;
        var malformedTextless = false;
        var clauses = Clauses(syntax);
        for (var index = 0; index < clauses.Length; index++)
        {
            var clause = clauses[index];
            var value = Value(syntax, clause);
            var location = At(clause.ValueStart);
            switch (clause.Kind)
            {
                case TaleClauseKind.Label:
                    labelLocation = location;
                    label = InlineParser.Parse(SourceText.Single(value, location), _symbols, _diagnostics,
                        cancellationToken: _cancellationToken,
                        createSkillCheckIdentity: CreateSkillCheckIdentity, sceneOwner: _scene!.Id);
                    break;
                case TaleClauseKind.UnclosedLabel when _symbols.Analysis is not null:
                    InlineParser.AnalyzePartial(SourceText.Single(value, location), _symbols, _cancellationToken);
                    break;
                case TaleClauseKind.UnclosedImage:
                    var rest = Content(syntax)[1..];
                    ImageSyntax.Parse(SourceText.Single(rest, At(syntax.Indent + 1)), clause.ValueStart - syntax.Indent - 1,
                        rest.Length, false, _diagnostics, _symbols, _cancellationToken);
                    break;
                case TaleClauseKind.UnclosedBrace:
                    ExpressionParser.ReportStringErrors(value, offset => At(clause.ValueStart + offset), _diagnostics);
                    break;
                case TaleClauseKind.Requires:
                    if (label is null)
                    {
                        _diagnostics.Error(CompilerDiagnosticCodes.MalformedChoice,
                            "A choice without a label only allows a divert. Wrap it in a `{if ...}` block or add a label, " +
                            $"e.g. `{SceneVocabulary.ChoiceMarker} [{ChoiceDefinition.ContinueLabelText}] " +
                            $"{SceneVocabulary.ChoiceRequiresExample} {SceneVocabulary.Divert} target`.",
                            At(clause.Start), At(clause.ValueStart + clause.ValueLength + 1));
                        malformedTextless = true;
                    }

                    var (condition, parsedShown) = BindRequirement(value, location,
                        CompilerDiagnosticCodes.MalformedChoice, highlightUnexpectedTokens: true);
                    if (!hasRequires)
                    {
                        requires = condition;
                        shown = parsedShown;
                    }
                    hasRequires = true;
                    break;
                case TaleClauseKind.UnclosedRequires or TaleClauseKind.UnclosedEffects:
                    var context = clause.Kind == TaleClauseKind.UnclosedRequires
                        ? ExpressionContextKind.Condition
                        : ExpressionContextKind.Effects;
                    var parsed = clause.Kind == TaleClauseKind.UnclosedRequires
                        ? RequirementClauseSyntax.Parse(value, _cancellationToken, _symbols.World.TalemarkVersion)
                        : default;
                    if (clause.Kind == TaleClauseKind.UnclosedRequires)
                        _symbols.Analysis?.RequirementSuffix(value, location, parsed);
                    var expression = clause.Kind == TaleClauseKind.UnclosedRequires
                        ? value[..parsed.ExpressionLength]
                        : value;
                    var tokens = _symbols.Analysis?.Expression(context, expression, location,
                        loopNames: _symbols.LoopBindings)
                        ?? Lexer.Tokenize(expression, _symbols.World.TalemarkVersion);
                    ExpressionParser.ReportStringErrors(tokens, offset => At(clause.ValueStart + offset), _diagnostics);
                    break;
                case TaleClauseKind.InvalidCondition when _symbols.Analysis is not null:
                    _symbols.Analysis.Expression(ExpressionContextKind.Condition, value, location,
                        loopNames: _symbols.LoopBindings);
                    break;
                case TaleClauseKind.Effects:
                    if (label is null)
                    {
                        _diagnostics.Error(CompilerDiagnosticCodes.MalformedChoice,
                            "A choice without a label only allows a divert. Add a label, " +
                            $"e.g. `{SceneVocabulary.ChoiceMarker} [{ChoiceDefinition.ContinueLabelText}] " +
                            $"{{ effects }} {SceneVocabulary.Divert} target`.",
                            At(clause.Start), At(clause.ValueStart + clause.ValueLength + 1));
                        malformedTextless = true;
                    }

                    var parsedEffects = ExpressionParser.ParseEffects(value, location, _symbols, _diagnostics,
                        CreateSkillCheckIdentity, _scene!.Id) ?? [];
                    if (!hasEffects)
                        effects = parsedEffects;
                    hasEffects = true;
                    break;
                case TaleClauseKind.Divert:
                    divert = BindDivert(syntax, clause);
                    break;
                case TaleClauseKind.SkillCheck:
                    // The spec's clauses are the last on the line.
                    var spec = BindCheckSpec(syntax, clauses[index..]);
                    var (success, failure) = BindOutcomes();
                    if (spec is not null && success is not null && failure is not null)
                        check = new CheckBranch(spec.Value.Check, success, failure, spec.Value.Identity);
                    index = clauses.Length;
                    break;
            }
        }

        if (syntax.IsInvalid || malformedTextless)
        {
            NoteDroppedChoice(scene);
            return;
        }

        var hasFragmentUse = ContainsFragmentUse(label);
        if (label is not null && !hasFragmentUse && ContainsDecorativeMedia(label) && IsCertainlyNameless(label))
        {
            _diagnostics.Error(CompilerDiagnosticCodes.MissingAccessibleChoiceLabel,
                "A choice label with only decorative images has no accessible name. Add label text or use a descriptive image.",
                labelLocation ?? start);
        }

        scene.CurrentSteps.Add(new ChoiceStep(StepId(start), SpanFrom(start), new ChoiceDefinition
        {
            Key = $"c{scene.ChoiceCount++}",
            Label = label,
            Requires = requires,
            Shown = shown,
            Effects = effects,
            Check = check,
            Divert = divert,
        }));
    }

    private static bool ContainsFragmentUse(IReadOnlyList<TemplateInline>? inlines)
    {
        if (inlines is null)
            return false;

        foreach (var inline in inlines)
        {
            if (inline switch
                {
                    FragmentUseTemplate => true,
                    StyledTemplate styled => ContainsFragmentUse(styled.Children),
                    ConditionalInlineTemplate conditional =>
                        ContainsFragmentUse(conditional.Then) || ContainsFragmentUse(conditional.Else),
                    MediaTemplate media => ContainsFragmentUse(media.AltTemplate),
                    _ => false,
                })
                return true;
        }

        return false;
    }

    private static bool ContainsDecorativeMedia(IReadOnlyList<TemplateInline> inlines)
    {
        foreach (var inline in inlines)
        {
            if (inline switch
                {
                    MediaTemplate { Accessibility: MediaAccessibility.Decorative } => true,
                    StyledTemplate styled => ContainsDecorativeMedia(styled.Children),
                    ConditionalInlineTemplate conditional =>
                        ContainsDecorativeMedia(conditional.Then) || ContainsDecorativeMedia(conditional.Else),
                    _ => false,
                })
                return true;
        }

        return false;
    }

    /// <summary>
    /// Whether every branch holds only whitespace, line breaks and decorative images. Text, substitutions
    /// and descriptive images are trusted to name the choice; what they render is left to playtesting.
    /// </summary>
    private static bool IsCertainlyNameless(IReadOnlyList<TemplateInline> inlines) =>
        inlines.All(inline => inline switch
        {
            TextTemplate text => string.IsNullOrWhiteSpace(text.Text),
            LineBreakTemplate => true,
            MediaTemplate media => media.Accessibility == MediaAccessibility.Decorative,
            StyledTemplate styled => IsCertainlyNameless(styled.Children),
            ConditionalInlineTemplate conditional =>
                IsCertainlyNameless(conditional.Then) && IsCertainlyNameless(conditional.Else),
            _ => false,
        });

    private DivertTarget? BindDivert(TaleLineSyntax syntax, TaleClause clause)
    {
        _symbols.Analysis?.Tokens.Add(new(SceneVocabulary.Divert,
            AnalysisCollector.Range(At(clause.Start), SceneVocabulary.Divert))
            { Kind = AuthoringTokenKind.Divert });
        var id = Value(syntax, clause);
        var location = At(clause.ValueStart);
        _symbols.Analysis?.Reference(id, location, AuthoringSymbolKind.Scene, SceneVocabulary.End);
        return clause.IsInvalid ? null : BindDivertTarget(id, location);
    }

    // ---- skill checks ----------------------------------------------------------------------------------------------

    private void ParseBlockCheck(TaleLineSyntax syntax)
    {
        AddEntrySkillCheckCompletion(syntax);
        // Syntax reported a fence that does not open a skill check.
        if (syntax.IsInvalid)
            return;
        var location = At(syntax.Indent);
        var boundCheck = BindCheckSpec(syntax, Clauses(syntax));
        var (success, failure) = BindOutcomes();
        if (boundCheck is { } check && success is not null && failure is not null)
        {
            _scene!.CurrentSteps.Add(new CheckStep(StepId(location), SpanFrom(location),
                new CheckBranch(check.Check, success, failure, check.Identity)));
        }
    }

    private void AddEntrySkillCheckCompletion(TaleLineSyntax syntax)
    {
        if (syntax.IsAttached || _symbols.Analysis is not { } analysis)
            return;

        var raw = _syntax.RawText(_sceneSyntax!, syntax);
        var fenceEnd = syntax.Indent + SceneVocabulary.SkillCheckFence.Length;
        var keywordStart = fenceEnd;
        while (keywordStart < raw.Length && char.IsWhiteSpace(raw[keywordStart]))
            keywordStart++;
        var keywordEnd = keywordStart;
        while (keywordEnd < raw.Length && !char.IsWhiteSpace(raw[keywordEnd]))
            keywordEnd++;

        var keywordText = raw[keywordStart..keywordEnd].ToString();
        if (keywordText == SceneVocabulary.SkillCheck)
            return;

        if (keywordText.Length == 0)
        {
            for (var offset = fenceEnd; offset <= keywordStart; offset++)
                analysis.KeywordCompletion("", At(offset), SceneVocabulary.SkillCheck,
                    offset == fenceEnd ? " " : "",
                    offset == raw.Length ? " " : null);
            return;
        }

        analysis.KeywordCompletion(keywordText, At(keywordStart), SceneVocabulary.SkillCheck,
            keywordStart == fenceEnd ? " " : "",
            keywordEnd == raw.Length ? " " : null);
    }

    /// <summary>
    /// Binds a <c>[actor] stat dc expr</c> spec: a <see cref="TaleClauseKind.SkillCheck"/> clause followed by its words
    /// and difficulty. The actor, stat and difficulty are checked independently so each mistake is reported.
    /// </summary>
    private (SkillCheck Check, SkillCheckIdentity Identity)? BindCheckSpec(
        TaleLineSyntax syntax, ReadOnlySpan<TaleClause> clauses)
    {
        var spec = clauses[0];
        var column = spec.ValueStart;
        var words = new List<string>(2);
        var wordClauses = new List<TaleClause>(2);
        TaleClause? difficultyClause = null;
        foreach (var clause in clauses[1..])
        {
            if (clause.Kind == TaleClauseKind.CheckWord)
            {
                words.Add(Value(syntax, clause));
                wordClauses.Add(clause);
            }
            else if (clause.Kind == TaleClauseKind.Difficulty)
                difficultyClause = clause;
        }

        var difficultyText = difficultyClause is { } found ? Value(syntax, found) : null;
        if (_symbols.Analysis is { } analysis)
        {
            analysis.Tokens.Add(new(SceneVocabulary.SkillCheck,
                AnalysisCollector.Range(At(spec.Start), SceneVocabulary.SkillCheck))
                { Kind = AuthoringTokenKind.SkillCheck });
            if (words.Count == 0)
            {
                analysis.Reference("", At(column), AuthoringSymbolKind.Character);
                analysis.Reference("", At(column), AuthoringSymbolKind.Stat);
            }

            for (var index = 0; index < words.Count; index++)
            {
                var location = At(wordClauses[index].ValueStart);
                switch (spec.DifficultyWord)
                {
                    case 1:
                        analysis.Reference(words[index], location, AuthoringSymbolKind.Stat);
                        break;
                    case 2:
                        analysis.Reference(words[index], location,
                            index == 0 ? AuthoringSymbolKind.Character : AuthoringSymbolKind.Stat);
                        break;
                    default:
                        analysis.Reference(words[index], location, AuthoringSymbolKind.Stat);
                        if (index == 0)
                            analysis.Reference(words[index], location, AuthoringSymbolKind.Character);
                        break;
                }
            }

            AddDifficultyCompletion(analysis, spec, clauses);

            // A known actor needs a stat slot both before and after a following dc clause.
            if (words.Count == 1 &&
                (spec.DifficultyWord == 0 && difficultyClause is null ||
                 spec.DifficultyWord == 1 && difficultyClause is not null))
            {
                var end = wordClauses[0].ValueStart + wordClauses[0].ValueLength;
                if (end < _lineLength && char.IsWhiteSpace(_text[_lineStart + end]) &&
                    _symbols.World.Characters.ContainsKey(new EntityId(words[0])))
                {
                    if (spec.DifficultyWord == 1)
                        analysis.ReferenceWithSuffix("", At(end + 1), AuthoringSymbolKind.Stat, " ");
                    else
                        analysis.Reference("", At(end + 1), AuthoringSymbolKind.Stat);
                }
            }

            if (difficultyClause is { } difficulty)
                analysis.Expression(ExpressionContextKind.Number, difficultyText!, At(difficulty.ValueStart),
                    cacheForReuse: difficulty.ValueLength > 0);
        }

        if (_symbols.World.Ruleset.SkillCheckRule is null)
        {
            _diagnostics.Error(CompilerDiagnosticCodes.SkillChecksUnsupported,
                $"The '{_symbols.World.Ruleset.Id}' ruleset has no {SceneVocabulary.SkillCheck} rule, " +
                $"so {SceneVocabulary.SkillCheck} cannot be used.", At(column));
            return null;
        }

        // Syntax reported a spec that is not [actor] stat dc expr.
        if (spec.IsInvalid)
            return null;

        var bound = true;
        var actor = words.Count == 2 ? new EntityId(words[0]) : EntityId.Player;
        if (!_symbols.World.Characters.ContainsKey(actor))
        {
            _diagnostics.Error(CompilerDiagnosticCodes.UnknownNameOrProperty, $"Unknown character '{actor}'.", At(column));
            bound = false;
        }

        var skill = new StatId(words[^1]);
        if (!_symbols.World.Ruleset.HasStat(skill))
        {
            _diagnostics.Error(CompilerDiagnosticCodes.UnknownNameOrProperty,
                $"Unknown stat '{skill}' (ruleset '{_symbols.World.Ruleset.Id}')." +
                _symbols.StatGuidance?.ForMissingStat(skill), At(column));
            bound = false;
        }

        var dc = ExpressionParser.ParseNumber(difficultyText!, At(difficultyClause!.Value.ValueStart), _symbols,
            _diagnostics, _scene!.Id);
        if (!bound || dc is null) return null;
        var hidden = clauses[1..].ToArray().Any(clause => clause.Kind == TaleClauseKind.CheckHidden);
        var identity = CreateSkillCheckIdentity(actor, skill);
        return (new SkillCheck(actor, skill, dc, hidden), identity);
    }

    private void AddDifficultyCompletion(AnalysisCollector analysis, TaleClause spec,
        ReadOnlySpan<TaleClause> clauses)
    {
        if (spec.DifficultyWord > 0)
            return;
        foreach (var clause in clauses[1..])
            if (clause.Kind == TaleClauseKind.CheckHidden)
                return;

        var specEnd = spec.ValueStart + spec.ValueLength;
        var words = new List<(int Start, int End)>();
        for (var position = spec.ValueStart; position < specEnd;)
        {
            while (position < specEnd && _text[_lineStart + position] == ' ')
                position++;
            if (position == specEnd)
                break;

            var end = position;
            while (end < specEnd && _text[_lineStart + end] != ' ')
                end++;
            words.Add((position, end));
            position = end;
        }

        if (words.Count == 0)
            return;

        var last = words[^1];
        var lastText = _text[(_lineStart + last.Start)..(_lineStart + last.End)];
        var isPartialDifficulty = lastText.Length < SceneVocabulary.Difficulty.Length &&
            SceneVocabulary.Difficulty.StartsWith(lastText, StringComparison.OrdinalIgnoreCase);
        if (isPartialDifficulty && last.End == specEnd)
        {
            var statBeforeDifficulty = words.Count == 2 && IsStatWord(words[0]) ||
                words.Count == 3 && IsCharacterWord(words[0]) && IsStatWord(words[1]);
            if (statBeforeDifficulty)
                analysis.KeywordCompletion(lastText, At(last.Start), SceneVocabulary.Difficulty,
                    completionSuffix: " ");
            return;
        }

        var hasStat = words.Count == 1 && IsStatWord(words[0]) ||
            words.Count == 2 && IsCharacterWord(words[0]) && IsStatWord(words[1]);
        if (!hasStat)
            return;

        var completionPosition = specEnd;
        while (completionPosition < _lineLength && char.IsWhiteSpace(_text[_lineStart + completionPosition]))
            completionPosition++;
        if (completionPosition != _lineLength)
            return;

        var prefix = completionPosition == last.End ? " " : "";
        analysis.KeywordCompletion("", At(completionPosition), SceneVocabulary.Difficulty, prefix, " ");
    }

    private bool IsStatWord((int Start, int End) word) =>
        _symbols.World.Ruleset.HasStat(new StatId(_text[(_lineStart + word.Start)..(_lineStart + word.End)]));

    private bool IsCharacterWord((int Start, int End) word) =>
        _symbols.World.Characters.ContainsKey(
            new EntityId(_text[(_lineStart + word.Start)..(_lineStart + word.End)]));

    private bool IsReusable => _sceneSyntax is { DeclarationKind: not TaleDeclarationKind.Scene };

    private SceneId? SceneOwner => IsReusable ? null : _scene?.Id;

    private Func<EntityId, StatId, SkillCheckIdentity>? SkillCheckIdentityFactory =>
        IsReusable ? null : CreateSkillCheckIdentity;

    private SkillCheckIdentity CreateSkillCheckIdentity(EntityId actor, StatId skill)
    {
        var scene = _scene?.Id ?? throw new InvalidOperationException("Skill checks must belong to a scene.");
        var key = (scene, actor, skill);
        var occurrence = _checkOccurrences.GetValueOrDefault(key);
        _checkOccurrences[key] = occurrence + 1;
        return new SkillCheckIdentity(scene, actor, skill, occurrence);
    }

    /// <summary>
    /// Binds the outcome lines syntax attached to the check just bound, moving past them and the closing fence.
    /// </summary>
    private (CheckOutcome? Success, CheckOutcome? Failure) BindOutcomes()
    {
        CheckOutcome? success = null;
        CheckOutcome? failure = null;
        while (TryPeekLine(out var next) && next.IsAttached)
        {
            MoveTo(_lineCursor + 1);
            CountLine();
            if (next.Kind == TaleLineKind.SuccessOutcome)
                success = BindOutcome(next);
            else if (next.Kind == TaleLineKind.FailureOutcome)
                failure = BindOutcome(next);
        }

        return (success, failure);
    }

    private CheckOutcome? BindOutcome(TaleLineSyntax syntax)
    {
        IReadOnlyList<Effect> effects = [];
        DivertTarget? divert = null;
        foreach (var clause in Clauses(syntax))
        {
            switch (clause.Kind)
            {
                case TaleClauseKind.Effects:
                    effects = ExpressionParser.ParseEffects(Value(syntax, clause), At(clause.ValueStart), _symbols,
                        _diagnostics, CreateSkillCheckIdentity, _scene!.Id) ?? [];
                    break;
                case TaleClauseKind.UnclosedEffects:
                    _symbols.Analysis?.Expression(ExpressionContextKind.Effects, Value(syntax, clause),
                        At(clause.ValueStart), loopNames: _symbols.LoopBindings);
                    break;
                case TaleClauseKind.Divert:
                    divert = BindDivert(syntax, clause);
                    break;
            }
        }

        return syntax.IsInvalid ? null : new CheckOutcome(effects, divert);
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------

    private static void NoteDroppedChoice(SceneBuilder scene)
    {
        if (scene.DroppedMalformedChoice)
            return;
        foreach (var frame in scene.Frames)
        {
            if (frame.Condition is BoolLiteral literal && literal.Value == frame.InElse)
                return;
        }
        scene.DroppedMalformedChoice = true;
    }

    private (Expr? Requirement, ShownDefinition? Shown) BindRequirement(string value, SourceLocation location,
        string diagnosticCode, bool highlightUnexpectedTokens = false, SourceLocation? authoringLocation = null)
    {
        var parsed = RequirementClauseSyntax.Parse(value, _cancellationToken, _symbols.World.TalemarkVersion);
        var sourceLocation = authoringLocation ?? location;
        _symbols.Analysis?.RequirementSuffix(value, sourceLocation, parsed);
        foreach (var error in parsed.Errors)
        {
            var message = error.Kind switch
            {
                RequirementClauseErrorKind.ExpectedShown =>
                    $"Expected '{SceneVocabulary.Shown}' after the requirement comma.",
                RequirementClauseErrorKind.DuplicateShown =>
                    $"Duplicate '{SceneVocabulary.Shown}' clause. A requirement accepts it only once.",
                RequirementClauseErrorKind.MissingTextQuote =>
                    $"The optional text after '{SceneVocabulary.Shown}' must be a closed double-quoted reader-text string.",
                RequirementClauseErrorKind.UnexpectedAfterShown =>
                    $"After '{SceneVocabulary.Shown}', use only an optional double-quoted reader-text string.",
                _ => throw new ArgumentOutOfRangeException(nameof(error)),
            };
            _diagnostics.Error(diagnosticCode, message, sourceLocation.Offset(error.Offset));
        }

        var requirementText = value[..parsed.ExpressionLength];
        var requirement = ExpressionParser.ParseCondition(requirementText, location, _symbols, _diagnostics,
            authoringLocation ?? location, highlightUnexpectedTokens: highlightUnexpectedTokens,
            allowSkillChecks: true, createSkillCheckIdentity: CreateSkillCheckIdentity, sceneOwner: _scene!.Id);
        if (!parsed.HasShown)
            return (requirement, null);

        IReadOnlyList<TemplateInline>? text = null;
        if (parsed.Text is { } slot)
        {
            var quoted = QuotedReaderTextSyntax.Read(SourceText.Single(value, sourceLocation), slot.QuoteOffset,
                slot.End, _cancellationToken);
            if (quoted.Authored.Length == 0)
                _diagnostics.Warning(diagnosticCode,
                    $"An empty '{SceneVocabulary.Shown}' text will display no text while the requirement is false.",
                    sourceLocation.Offset(slot.QuoteOffset));
            text = InlineParser.Parse(quoted.ToSource(), _symbols, _diagnostics,
                cancellationToken: _cancellationToken,
                createSkillCheckIdentity: CreateSkillCheckIdentity, sceneOwner: _scene!.Id);
        }

        return (requirement, new ShownDefinition(text));
    }

    private enum FrameKind
    {
        Conditional,
        Loop,
    }

    private sealed class Frame(FrameKind kind, SourceLocation location, Expr? condition,
        string? loopName = null,
        IReadOnlyList<LoopBinding>? previousLoopBindings = null, LoopSource? loopSource = null)
    {
        public FrameKind Kind { get; } = kind;
        public Expr? Condition { get; } = condition;
        public SourceLocation Location { get; } = location;
        public string? LoopName { get; } = loopName;
        public IReadOnlyList<LoopBinding>? PreviousLoopBindings { get; } = previousLoopBindings;
        public LoopSource? LoopSource { get; } = loopSource;
        public List<SceneStep> Then { get; } = [];
        public List<SceneStep> Else { get; } = [];
        public bool InElse { get; set; }
    }

    private sealed class SceneBuilder(SceneId id, SourceLocation location)
    {
        public SceneId Id { get; } = id;
        public SourceLocation Location { get; } = location;
        public string? Title { get; set; }
        public IReadOnlyList<TemplateInline>? ChoiceLabel { get; set; }
        public bool ContinuesPrevious { get; set; }
        public bool ClearsPrevious { get; set; }
        public Expr? Requires { get; set; }
        public ShownDefinition? Shown { get; set; }
        public HashSet<string> Tags { get; } = [];
        public int Priority { get; set; }
        public bool HasExplicitPriority { get; set; }
        public bool Once { get; set; }
        public Talewright.Rules.Storylets.StoryletTags? Hub { get; set; }
        public int? HubLimit { get; set; }
        public IReadOnlyList<Effect> HubEffects { get; set; } = [];
        public SourceLocation? HubEffectLocation { get; set; }
        public List<SceneStep> Steps { get; } = [];
        public int ChoiceCount { get; set; }
        public bool DroppedMalformedChoice { get; set; }
        public bool HasPartialUse { get; set; }
        public bool HasBlankLines { get; set; }
        public int ConsecutiveBlankLines { get; set; }
        public Stack<Frame> Frames { get; } = new();
        public SourceText Paragraph { get; set; } = new();

        public List<SceneStep> CurrentSteps =>
            Frames.Count == 0 ? Steps : Frames.Peek().InElse ? Frames.Peek().Else : Frames.Peek().Then;

        public SceneDefinition Build(int talemarkVersion) => new()
        {
            Id = Id,
            TalemarkVersion = talemarkVersion,
            Title = Title,
            ChoiceLabel = ChoiceLabel,
            ContinuesPrevious = ContinuesPrevious,
            ClearsPrevious = ClearsPrevious,
            Requires = Requires,
            Shown = Shown,
            Tags = Tags,
            Priority = Priority,
            Once = Once,
            Hub = Hub,
            HubLimit = HubLimit,
            HubEffects = HubEffects,
            Steps = Steps,
        };
    }
}
