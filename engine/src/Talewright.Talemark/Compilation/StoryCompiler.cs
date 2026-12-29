using Talewright.Core.Identity;
using Talewright.Core.Randomness;
using Talewright.Core.World;
using Talewright.Rules.Effects;
using Talewright.Rules.Expressions;
using Talewright.Rules.Triggers;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Model;
using Talewright.Talemark.Parsing;
using Talewright.Talemark.Vocabulary;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Talewright.Talemark.Analysis;

namespace Talewright.Talemark.Compilation;

/// <summary>
/// Compiles a story (story.talewright.yaml plus <c>.tale</c> files) into a validated <see cref="StoryDefinition"/>.
/// </summary>
/// <remarks>
/// Pipeline:
/// <list type="number">
/// <item>Read story.talewright.yaml into a <see cref="WorldDefinition"/> (ruleset, characters, items, factions…).</item>
/// <item>Parse each <c>.tale</c> file's syntax once, then collect scene ids and effect assignment targets from it
/// with the expression lexer, so forward references and auto-declared flags/variables resolve.</item>
/// <item>Bind each file's syntax (expressions are type-checked and resolved as they are bound).</item>
/// <item>Parse triggers, then run the whole-story <see cref="StoryValidator"/>.</item>
/// </list>
/// Any error means no story is produced; all diagnostics are returned either way.
/// </remarks>
public static class StoryCompiler
{
    private const string ReplayVersion = "talewright-replay-v3";

    /// <summary>Compiles <paramref name="source"/>.</summary>
    public static CompilationResult Compile(StorySource source, CompilerOptions? options = null)
        => CompileCore(source, options ?? CompilerOptions.Default, null, CancellationToken.None);

    internal static CompilationResult CompileForAnalysis(StorySource source, CompilerOptions options, AnalysisCollector collector,
        CancellationToken cancellationToken, Func<string, string, int, CancellationToken, TaleFileSyntax>? syntax = null)
        => CompileCore(source, options, collector, cancellationToken, syntax);

    private static CompilationResult CompileCore(StorySource source, CompilerOptions options, AnalysisCollector? analysis,
        CancellationToken cancellationToken,
        Func<string, string, int, CancellationToken, TaleFileSyntax>? parseSyntax = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        parseSyntax ??= static (_, text, version, token) => TaleSyntaxParser.Parse(text, token, version);
        var diagnostics = new DiagnosticBag();
        analysis?.Registrations();

        if (!source.Files.ContainsKey(StorySource.ManifestFileName))
        {
            diagnostics.Error(CompilerDiagnosticCodes.MissingRequiredConfiguration, "The story has no story.talewright.yaml at its root.", new SourceLocation(StorySource.ManifestFileName, 0, 0));
            analysis?.DiscoverWithoutManifest(cancellationToken, parseSyntax);
            return new CompilationResult(null, diagnostics.Items);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var statGuidance = new StatDiagnosticGuidance(options);
        var manifest = StoryYamlReader.Read(source, diagnostics, options, statGuidance, analysis);
        cancellationToken.ThrowIfCancellationRequested();
        if (manifest is null)
        {
            analysis?.DiscoverWithoutManifest(cancellationToken, parseSyntax);
            return new CompilationResult(null, diagnostics.Items);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var taleFiles = source.TaleFiles.ToList();
        cancellationToken.ThrowIfCancellationRequested();
        if (taleFiles.Count == 0)
        {
            diagnostics.Error(CompilerDiagnosticCodes.TextOutsideSceneOrNoFiles, "The story has no .tale files.", new SourceLocation(StorySource.ManifestFileName, 0, 0));
        }

        var scenes = new Dictionary<SceneId, SourceLocation>();
        var fragmentSyntax = new FragmentSyntaxIndex();
        var declarationsByName = new Dictionary<SceneId, TaleDeclarationInfo>();
        var flags = manifest.World.Flags.ToHashSet();
        var variables = manifest.World.ExactVariables.ToDictionary();
        var textVariables = manifest.World.TextVariables.ToDictionary();
        var declarations = new List<VariableDeclaration>();
        var partialUses = new List<PartialUseScope>();
        var discoveredNumbers = new Dictionary<VarId, Talewright.Core.ExactNumber>();
        void DiscoverEffects(string text, SourceLocation location, IReadOnlyList<string> loopNames, SceneId? partial)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ExpressionParser.CollectDeclarations(text, flags, discoveredNumbers,
                typedDeclaration: declaration => declarations.Add(declaration with { Partial = partial }),
                location: location, talemarkVersion: manifest.TalemarkVersion,
                loopNames: loopNames);
        }
        var syntaxes = new List<(string Path, TaleFileSyntax Syntax)>(taleFiles.Count);
        foreach (var (path, text) in taleFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var syntax = parseSyntax(path, text, manifest.TalemarkVersion, cancellationToken);
            syntaxes.Add((path, syntax));
            analysis?.ClassificationSources.Add((path, syntax));
            analysis?.SkillCheckOutcomeSites(path, syntax);
            TaleDeclarations.CollectScoped(path, syntax, declaration =>
            {
                var (id, location) = (declaration.Id, declaration.Location);
                analysis?.Declaration(declaration);
                if (!declarationsByName.TryAdd(id, new(declaration.Syntax.DeclarationKind, location)))
                {
                    var first = declarationsByName[id];
                    var label = first.Kind == TaleDeclarationKind.Scene &&
                                declaration.Syntax.DeclarationKind == TaleDeclarationKind.Scene
                        ? "Scene" : "Declaration";
                    diagnostics.Error(CompilerDiagnosticCodes.DuplicateScene,
                        $"{label} '{id}' is declared more than once (first at {first.Location}).", location);
                }
                else
                {
                    if (declaration.Syntax.DeclarationKind == TaleDeclarationKind.Scene)
                        scenes.Add(id, location);
                    fragmentSyntax.Add(path, syntax, declaration.Syntax);
                }
            }, DiscoverEffects, cancellationToken, partialUses.Add);
        }

        foreach (var (scene, location) in scenes)
        {
            if (manifest.CharacterLocations.TryGetValue(new EntityId(scene.Value), out var characterLocation))
            {
                diagnostics.Error(CompilerDiagnosticCodes.SceneCharacterIdCollision,
                    $"Scene '{scene}' and character '{scene}' use the same id; character declared at {characterLocation}.",
                    location);
            }
        }

        foreach (var trigger in manifest.Triggers)
        {
            if (trigger.Effect is { } effect)
            {
                DiscoverEffects(effect, trigger.EffectLocation!.Value, [], null);
            }
        }

        var itemVariables = manifest.InitialItemVariables.Keys.ToHashSet();
        var partialLoopNames = TaleDeclarations.CommonPartialLoopNames(partialUses);
        var unresolved = VariableDiscovery.Resolve(manifest.World, flags, scenes.Keys.ToHashSet(),
            declarations, variables, textVariables, options, diagnostics, itemVariables, partialLoopNames);
        var variableTypeOrigins = manifest.World.ExactVariables.Keys.Concat(manifest.World.TextVariables.Keys)
            .ToDictionary(id => id, _ => (SourceLocation?)null);
        foreach (var declaration in declarations)
            variableTypeOrigins.TryAdd(declaration.Id, declaration.Location);
        var world = new WorldDefinition(manifest.World.Ruleset, manifest.World.Characters.Values,
            manifest.World.ItemsInDeclarationOrder, manifest.World.Factions.Values, flags, variables, textVariables,
            manifest.World.InitialFlags, manifest.TalemarkVersion);
        analysis?.World(world, unresolved);
        var symbols = new StorySymbols
        {
            World = world,
            Flags = world.Flags,
            Variables = world.Variables.Keys.Concat(world.TextVariables.Keys).Concat(unresolved).ToHashSet(),
            UnresolvedVariables = unresolved,
            ItemVariables = itemVariables,
            InitialItemVariables = manifest.InitialItemVariables,
            VariableTypeOrigins = variableTypeOrigins,
            VariableDeclarations = analysis is null ? [] : declarations.ToArray(),
            Scenes = scenes.Keys.ToHashSet(),
            Declarations = declarationsByName,
            Predicates = options.Predicates,
            Modifiers = options.Modifiers,
            StatGuidance = statGuidance,
            Analysis = analysis,
            ImageSource = source,
            Fragments = fragmentSyntax,
            PartialUses = partialUses,
            PartialLoopNames = partialLoopNames,
        };
        if (analysis is not null) analysis.SymbolContext = symbols;

        var characterSheet = CompileCharacterSheet(manifest, symbols, diagnostics);
        if (analysis is not null && !diagnostics.HasErrors)
            analysis.CharacterSheet = characterSheet;

        var parsed = new List<ParsedScene>();
        var parsedFragments = new List<ParsedFragment>();
        var seen = new HashSet<SceneId>();
        foreach (var (path, syntax) in syntaxes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var scene in TaleBinder.Parse(path, syntax, symbols, diagnostics, cancellationToken,
                         parsedFragments.Add))
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Discovery reported duplicates; keep the first so the rest still validates.
                if (scenes.TryGetValue(scene.Definition.Id, out var first) && first == scene.Location &&
                    seen.Add(scene.Definition.Id))
                {
                    parsed.Add(scene);
                }
            }
        }

        var fragments = DeclaredAs(TaleDeclarationKind.Fragment);
        var partials = DeclaredAs(TaleDeclarationKind.Partial);
        if (analysis is not null)
            analysis.Fragments.AddRange(fragments);
        parsed = FragmentExpander.Expand(parsed, fragments, partials, diagnostics, cancellationToken,
            validateWholeStory: true, fragmentSyntax);
        if (analysis is not null)
            analysis.Scenes.AddRange(parsed.Select(scene =>
                new AuthoredScene(scene.Definition, scene.HasExplicitPriority)));

        var triggers = new List<TriggerDefinition>();
        var triggerSources = new Dictionary<string, SourceLocation>(StringComparer.Ordinal);
        foreach (var raw in manifest.Triggers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var when = ExpressionParser.ParseCondition(raw.When, raw.WhenLocation, symbols, diagnostics);
            var triggerScene = new SceneId($"trigger-{raw.Id}");
            var checkOccurrences = new Dictionary<(EntityId Actor, StatId Skill), int>();
            SkillCheckIdentity CreateSkillCheckIdentity(EntityId actor, StatId skill)
            {
                var key = (actor, skill);
                var occurrence = checkOccurrences.GetValueOrDefault(key);
                checkOccurrences[key] = occurrence + 1;
                return new SkillCheckIdentity(triggerScene, actor, skill, occurrence);
            }

            IReadOnlyList<Effect>? effects = raw.Effect is { } effectText
                ? ExpressionParser.ParseEffects(effectText, raw.EffectLocation!.Value, symbols, diagnostics,
                    CreateSkillCheckIdentity)
                : [];
            var divert = raw.Divert is null ? null : BindTriggerDivert(raw, symbols, diagnostics);
            if (when is not null && effects is not null && (raw.Divert is null || divert is not null))
            {
                triggers.Add(new TriggerDefinition(raw.Id, when, effects, raw.Once)
                {
                    Save = raw.Save,
                    Divert = divert,
                });
                triggerSources.Add(raw.Id, raw.Source);
            }
        }

        var reachability = StoryValidator.Validate(manifest, parsed, diagnostics, cancellationToken, triggers, triggerSources,
            declarationsByName);
        cancellationToken.ThrowIfCancellationRequested();

        if (diagnostics.HasErrors)
        {
            return new CompilationResult(null, diagnostics.Items);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var sceneDefinitions = parsed.Select(p => p.Definition).ToList();
        // Editor analysis never replays; a story it produces builds its identities on first playback instead.
        var replayIdentities = analysis is null ? ChoiceReplayIdentity.Assign(sceneDefinitions, triggers) : null;
        var story = new StoryDefinition
        {
            Id = manifest.Id,
            Title = manifest.Title,
            Version = manifest.Version,
            TalemarkVersion = manifest.TalemarkVersion,
            ContentFingerprint = Fingerprint(source, options.CompatibilityId),
            ReplayCompatibilityId = string.IsNullOrWhiteSpace(options.CompatibilityId)
                ? null : $"{ReplayVersion}\n{options.CompatibilityId}",
            UndoEnabled = manifest.UndoEnabled,
            AutosaveEnabled = manifest.AutosaveEnabled,
            Theme = manifest.Theme,
            CharacterSheet = characterSheet,
            Creation = manifest.Creation,
            Start = new SceneId(manifest.Start),
            Randomness = manifest.Randomness,
            Seed = manifest.Seed,
            World = world,
            Scenes = sceneDefinitions,
            Triggers = triggers,
            TriggerSources = triggerSources,
            Predicates = options.Predicates,
            Modifiers = options.Modifiers.Snapshot(),
            UsesCustomInterpolatedModifiers = symbols.UsesCustomInterpolatedModifiers,
            Reachability = reachability,
            ReplayIdentities = replayIdentities,
        };
        return new CompilationResult(story, diagnostics.Items)
        {
            SourceMap = new StorySourceMap(source, parsed.ToDictionary(scene => scene.Definition.Id,
                scene => new SceneSourceRange(scene.Location.File, scene.Location.Line, scene.EndLine))),
        };

        ParsedFragment[] DeclaredAs(TaleDeclarationKind kind) =>
            parsedFragments.Where(fragment =>
                    declarationsByName.TryGetValue(fragment.Definition.Id, out var declaration) &&
                    declaration.Kind == kind && declaration.Location == fragment.Location)
                .ToArray();
    }

    private static TriggerDestination? BindTriggerDivert(RawTrigger raw, StorySymbols symbols, DiagnosticBag diagnostics)
    {
        var target = raw.Divert!;
        if (target == SceneVocabulary.End)
        {
            return TriggerDestination.End;
        }

        var scene = new SceneId(target);
        if (!symbols.Scenes.Contains(scene))
        {
            var message = symbols.Declarations.TryGetValue(scene, out var declaration) && declaration.Kind != TaleDeclarationKind.Scene
                ? symbols.NotSceneMessage(target)
                : $"Trigger '{raw.Id}' diverts to unknown scene '{target}'.";
            diagnostics.Error(CompilerDiagnosticCodes.UnknownScene, message, raw.DivertLocation ?? raw.Source);
            return null;
        }

        return new TriggerDestination(scene);
    }

    private static CharacterSheetVisibility CompileCharacterSheet(StoryManifest manifest, StorySymbols symbols,
        DiagnosticBag diagnostics)
    {
        if (manifest.CharacterSheetStatRules.Count == 0)
        {
            return manifest.CharacterSheet;
        }

        var rules = new Dictionary<StatId, Expr>();
        foreach (var rule in manifest.CharacterSheetStatRules)
        {
            var condition = rule.Visible is { } visible
                ? new BoolLiteral(visible)
                : ExpressionParser.ParseCondition(rule.Condition!, rule.Location, symbols, diagnostics);
            if (condition is not null)
            {
                rules.Add(rule.Stat, condition);
            }
        }

        return manifest.CharacterSheet with { StatRules = new System.Collections.ObjectModel.ReadOnlyDictionary<StatId, Expr>(rules) };
    }

    private static string? Fingerprint(StorySource source, string? compatibilityId)
    {
        if (string.IsNullOrWhiteSpace(compatibilityId))
        {
            return null;
        }

        // Saves store this fingerprint: the hashed bytes must stay identical to length-prefixed UTF-8.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var encoder = Encoding.UTF8.GetEncoder();
        void Append(string text)
        {
            Span<byte> length = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(length, Encoding.UTF8.GetByteCount(text));
            hash.AppendData(length);

            Span<byte> buffer = stackalloc byte[4096];
            var remaining = text.AsSpan();
            encoder.Reset();
            bool completed;
            do
            {
                encoder.Convert(remaining, buffer, flush: true, out var charsUsed, out var bytesUsed, out completed);
                hash.AppendData(buffer[..bytesUsed]);
                remaining = remaining[charsUsed..];
            } while (!completed);
        }

        Append(ReplayVersion);
        Append(compatibilityId);
        foreach (var (path, text) in source.Files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            Append(path);
            Append(text);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

}
