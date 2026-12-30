using Talewright.Core.Identity;
using Talewright.Rules.Triggers;
using Talewright.Rules.Storylets;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Model;
using Talewright.Talemark.Parsing;
using Talewright.Talemark.Vocabulary;

namespace Talewright.Talemark.Compilation;

/// <summary>
/// Whole-story structural checks that need every scene at once (<c>TW3xxx</c>): the start scene exists, no
/// scene is a dead end, choices have explicit targets, hubs have content, and every scene is reachable.
/// Reference checks (unknown scenes, stats, items…) already happened while parsing. Whether a choice
/// requirement holds depends on play, so these checks never predict which choices will be available.
/// </summary>
internal static class StoryValidator
{
    /// <summary>Returns the reachability TW3009 used, or null when the story has errors.</summary>
    public static StoryReachability? Validate(StoryManifest manifest, IReadOnlyList<ParsedScene> scenes, DiagnosticBag diagnostics,
        CancellationToken cancellationToken, IReadOnlyList<TriggerDefinition>? triggers = null,
        IReadOnlyDictionary<string, SourceLocation>? triggerSources = null,
        IReadOnlyDictionary<SceneId, TaleDeclarationInfo>? declarations = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var checkpoint = cancellationToken.CanBeCanceled ? new CancellationCheckpoint(cancellationToken) : null;
        var byId = new Dictionary<SceneId, ParsedScene>();
        foreach (var scene in scenes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            byId.TryAdd(scene.Definition.Id, scene);
        }

        var start = new SceneId(manifest.Start);
        if (manifest.Start.Length > 0 && !byId.ContainsKey(start))
        {
            if (declarations?.TryGetValue(start, out var declaration) == true &&
                declaration.Kind != TaleDeclarationKind.Scene)
            {
                diagnostics.Error(CompilerDiagnosticCodes.UnknownScene,
                    $"'{manifest.Start}' is a {SceneVocabulary.KindSpelling(declaration.Kind)}, not a scene.", manifest.StartLocation);
            }
            else
            {
                diagnostics.Error(CompilerDiagnosticCodes.MissingStartScene, $"Start scene '{manifest.Start}' does not exist.", manifest.StartLocation);
            }
        }

        var byTag = new Dictionary<string, HashSet<SceneId>>(StringComparer.Ordinal);
        foreach (var (scene, _) in scenes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var tag in scene.Tags)
            {
                checkpoint?.Check();
                if (!byTag.TryGetValue(tag, out var ids))
                {
                    byTag[tag] = ids = [];
                }
                ids.Add(scene.Id);
            }
        }

        foreach (var parsed in scenes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (scene, location) = parsed;
            CheckExits(scene, location, parsed.DroppedMalformedChoice, diagnostics, cancellationToken, checkpoint);
            if (scene.HubLimit is not null && scene.Hub is null)
            {
                diagnostics.Error(CompilerDiagnosticCodes.InvalidSceneMetadata, "@hub-limit requires @hub in the same scene.", location);
            }
            if (scene.Hub is { } hub && !StoryDiverts.ResolveTags(hub, byTag, checkpoint).Any(id => id != scene.Id))
            {
                diagnostics.Warning(CompilerDiagnosticCodes.EmptyHub, $"Hub '{scene.Id}' has no other scenes matching its tags, so it offers nothing.", location);
            }
        }

        // Broken references distort the scene graph, so a single bad divert would flag everything after it as
        // unreachable. Only report reachability once the story is otherwise error-free.
        if (!byId.ContainsKey(start) || diagnostics.HasErrors)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var definitions = scenes.Select(scene => scene.Definition).ToArray();
        var reachability = StoryReachability.Find(definitions,
            StoryDiverts.From(definitions, triggers ?? Array.Empty<TriggerDefinition>(), triggerSources, checkpoint,
                manifest.TalemarkVersion),
            start, checkpoint);
        foreach (var (scene, location) in scenes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!reachability.IsReached(scene.Id))
            {
                diagnostics.Warning(CompilerDiagnosticCodes.UnreachableScene, $"Scene '{scene.Id}' can never be reached from '{start}'.", location);
            }
        }

        return reachability;
    }

    private static void CheckExits(SceneDefinition scene, SourceLocation location, bool droppedMalformedChoice,
        DiagnosticBag diagnostics, CancellationToken cancellationToken, CancellationCheckpoint? checkpoint)
    {
        var seenChoice = false;
        CheckSteps(scene.Steps, ref seenChoice, diagnostics, checkpoint);
        cancellationToken.ThrowIfCancellationRequested();
        var hasReachableChoice = SceneSteps.Reachable(scene.Steps, checkpoint).OfType<ChoiceStep>().Any();
        cancellationToken.ThrowIfCancellationRequested();
        if (!droppedMalformedChoice && !SceneSteps.Targets(scene.Steps, checkpoint).Any()
            && !hasReachableChoice && scene.Hub is null)
        {
            diagnostics.Error(CompilerDiagnosticCodes.DeadEndScene, $"Scene '{scene.Id}' is a dead end: add choices, a '-> target', or '-> END'.", location);
        }
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static void CheckSteps(IReadOnlyList<SceneStep> steps, ref bool seenChoice, DiagnosticBag diagnostics,
        CancellationCheckpoint? checkpoint, bool choiceLoopBody = false)
    {
        var reachable = true;
        foreach (var step in steps)
        {
            checkpoint?.Check();
            if (!reachable)
            {
                diagnostics.Warning(CompilerDiagnosticCodes.UnreachableStep, "This line cannot run: an earlier step always leaves this block.", step.Source.Start);
            }
            if (seenChoice && step is not (ChoiceStep or ConditionalStep) && !choiceLoopBody)
            {
                diagnostics.Error(CompilerDiagnosticCodes.StepAfterChoice, "Choices must be the final block of a scene. Move prose, effects, diverts and checks before the first choice.", step.Source.Start);
            }
            if (step is ConditionalStep branch)
            {
                CheckSteps(branch.Then, ref seenChoice, diagnostics, checkpoint, choiceLoopBody);
                CheckSteps(branch.Else, ref seenChoice, diagnostics, checkpoint, choiceLoopBody);
            }
            else if (step is LoopStep loop)
            {
                var containsChoice = SceneSteps.Walk(loop.Body).Any(nested => nested is ChoiceStep);
                if (containsChoice)
                {
                    CheckChoiceLoopSteps(loop.Body, diagnostics, checkpoint);
                }
                CheckSteps(loop.Body, ref seenChoice, diagnostics, checkpoint, choiceLoopBody || containsChoice);
            }
            if (step is ChoiceStep choice)
            {
                seenChoice = true;
                var missingTarget = choice.Choice.Check is { } check
                    ? check.Success.Divert is null || check.Failure.Divert is null
                    : choice.Choice.Divert is null;
                if (missingTarget)
                {
                    diagnostics.Error(CompilerDiagnosticCodes.MissingChoiceTarget, "Every choice and each choice skill-check outcome needs its own '-> target' or '-> END'. There is no scene fallback.", step.Source.Start);
                }
            }
            reachable &= SceneSteps.CanContinue(step, checkpoint);
        }
    }

    private static void CheckChoiceLoopSteps(IReadOnlyList<SceneStep> steps, DiagnosticBag diagnostics,
        CancellationCheckpoint? checkpoint)
    {
        foreach (var step in steps)
        {
            checkpoint?.Check();
            switch (step)
            {
                case ChoiceStep:
                    break;
                case ConditionalStep branch:
                    CheckChoiceLoopSteps(branch.Then, diagnostics, checkpoint);
                    CheckChoiceLoopSteps(branch.Else, diagnostics, checkpoint);
                    break;
                default:
                    diagnostics.Error(CompilerDiagnosticCodes.StepAfterChoice,
                        "Choices must be the final block of a scene. Move prose, effects, diverts and checks before the first choice.",
                        step.Source.Start);
                    break;
            }
        }
    }
}
