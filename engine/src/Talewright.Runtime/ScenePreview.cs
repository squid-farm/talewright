using Talewright.Core.Identity;
using Talewright.Core.State;
using Talewright.Narrative.Grammar;
using Talewright.Narrative.Rendering;
using Talewright.Narrative.Templates;
using Talewright.Rules.Expressions;
using Talewright.Talemark.Model;
using Talewright.Talemark.Formatting;

namespace Talewright.Runtime;

/// <summary>Builds a read-only, effect-free preview of a scene as a normal story frame.</summary>
public static class ScenePreview
{
    /// <summary>
    /// Renders the scene's prose and builds its menu using the supplied state, without changing that state,
    /// running effects or skill checks, or following diverts.
    /// </summary>
    /// <param name="story">The compiled story containing the scene.</param>
    /// <param name="scene">The scene to preview.</param>
    /// <param name="state">The read-only state against which prose and conditions are evaluated.</param>
    public static StoryFrame Build(StoryDefinition story, SceneId scene, IGameStateView state)
    {
        ArgumentNullException.ThrowIfNull(story);
        ArgumentNullException.ThrowIfNull(state);

        var definition = story.GetScene(scene);
        var renderer = new TemplateRenderer(new EnglishGrammar(), story.Predicates, story.Modifiers);
        var context = renderer.WithPlainTextRenderer(new EvaluationContext(state, story.Predicates));
        var blocks = new List<RenderedBlock>();
        var choices = new List<VisibleChoice>();

        void Render(TemplateBlock block, EvaluationContext scope) =>
            blocks.AddRange(renderer.Render([block], scope).Blocks);

        void Walk(IEnumerable<SceneStep> steps, EvaluationContext scope, ItemReference? loopItem = null,
            int groupIndex = 0)
        {
            foreach (var step in steps)
            {
                switch (step)
                {
                    case ConditionalStep branch:
                        if (SkillCheckPreview.TryDescribe(branch.Condition, out var description))
                        {
                            Render(SkillCheckPreview.Marker(description), scope);
                        }
                        else
                        {
                            Walk(ExpressionEvaluator.IsTrue(branch.Condition, scope) ? branch.Then : branch.Else,
                                scope, loopItem, groupIndex);
                        }
                        break;
                    case LoopStep { Collection: InventoryLoopSource source } loop:
                    {
                        var groupIndices = new Dictionary<string, int>(StringComparer.Ordinal);
                        foreach (var item in state.GetHeldItems(source.Character))
                        {
                            var itemGroupIndex = groupIndices.GetValueOrDefault(item.Item.Value);
                            groupIndices[item.Item.Value] = itemGroupIndex + 1;
                            Walk(loop.Body, scope with
                            {
                                LoopBindings = LoopBindings.ForPass(scope.LoopBindings, loop.Name, LoopBindings.Item(item)),
                            }, item, itemGroupIndex);
                        }
                        break;
                    }
                    case LoopStep { Collection: CountLoopSource source } loop:
                        blocks.Add(new RenderedParagraph([
                            new RenderedText($"Repeats {ExpressionFormatter.Format(source.Count)} times.", TextStyle.None),
                        ]));
                        Walk(loop.Body, scope with
                        {
                            LoopBindings = LoopBindings.ForPass(scope.LoopBindings, loop.Name, LoopBindings.PassNumber(0)),
                        });
                        break;
                    case LoopStep loop:
                        throw new NotSupportedException($"Unknown loop source '{loop.Collection.GetType().Name}'.");
                    case ProseStep prose:
                        Render(SkillCheckPreview.Sanitize(prose.Block), scope);
                        break;
                    case ChoiceStep choiceStep:
                    {
                        var choice = choiceStep.Choice;
                        var key = loopItem is { } item
                            ? LoopChoiceKey.For(choice.Key, item.Item.Value, groupIndex)
                            : choice.Key;
                        var replayIdentity = loopItem is { } passItem
                            ? ChoiceReplayIdentity.ForLoopPass(story.ReplayIdentities.For(choice), passItem)
                            : story.ReplayIdentities.For(choice);
                        var requiresCheck = SkillCheckPreview.TryDescribe(choice.Requires, out var choiceDescription);
                        Func<IReadOnlyList<RenderedInline>> label;
                        if (choice.Label is { } text)
                        {
                            label = () => renderer.RenderInlines(SkillCheckPreview.Sanitize(text), scope);
                        }
                        else if (choice.Check is null && choice.Divert?.Scene is { } target &&
                                 story.GetScene(target).ChoiceLabel is { } choiceLabel)
                        {
                            label = () => renderer.RenderInlines(SkillCheckPreview.Sanitize(choiceLabel), state);
                        }
                        else
                        {
                            label = static () => ChoiceView.ContinueLabel;
                        }

                        var candidate = new ChoiceCandidate(
                            key,
                            requiresCheck ? new BoolLiteral(false) : choice.Requires,
                            label,
                            requiresCheck
                                ? () => [new RenderedText(choiceDescription, TextStyle.None)]
                                : ChoiceAvailability.ShownLabelSource(choice.Shown, label,
                                    text => renderer.RenderInlines(SkillCheckPreview.Sanitize(text), scope)),
                            static _ => { },
                            replayIdentity);
                        var offered = ChoiceAvailability.Evaluate(candidate, scope, capture: false, out _);
                        if (offered is not null)
                        {
                            choices.Add(offered);
                        }
                        break;
                    }
                }
            }
        }

        Walk(definition.Steps, context);
        var menu = StoryMenuBuilder.Build(story, definition, choices, context,
            storylet => CreateHubCandidate(story, definition, storylet, renderer, state),
            observer: null, eventIndex: 0, previewSkillChecks: true);
        return new StoryFrame(definition.Id, definition.Title, new RenderedDocument(blocks).TrimUnboundedBlankLines(),
            menu.AvailableChoices, IsEnded: false)
        {
            ContinuesPrevious = definition.ContinuesPrevious,
            ClearsPrevious = definition.ClearsPrevious,
            Menu = menu.Entries,
        };
    }

    private static ChoiceCandidate CreateHubCandidate(
        StoryDefinition story,
        SceneDefinition scene,
        SceneDefinition storylet,
        TemplateRenderer renderer,
        IGameStateView state)
    {
        var key = StorySession.StoryletKeyPrefix + storylet.Id.Value;
        Func<IReadOnlyList<RenderedInline>> label = storylet.ChoiceLabel is { } choiceLabel
            ? () => renderer.RenderInlines(SkillCheckPreview.Sanitize(choiceLabel), state)
            : () => [new RenderedText(storylet.Title ?? storylet.Id.Value, TextStyle.None)];
        var requiresCheck = SkillCheckPreview.TryDescribe(storylet.Requires, out var description);
        return new ChoiceCandidate(key, requiresCheck ? new BoolLiteral(false) : storylet.Requires, label,
            ChoiceAvailability.ShownLabelSource(storylet.Shown, label,
                text => renderer.RenderInlines(SkillCheckPreview.Sanitize(text), state)),
            static _ => { },
            story.ReplayIdentities.ForHubOffer(scene.Id, storylet));
    }
}

internal static class SkillCheckPreview
{
    public static bool TryDescribe(Expr? expression, out string description)
    {
        var skills = new SortedSet<string>(StringComparer.Ordinal);
        if (expression is not null)
        {
            var pending = new Stack<Expr>();
            pending.Push(expression);
            while (pending.TryPop(out var current))
            {
                switch (current)
                {
                    case SkillCheckExpr check:
                        skills.Add(check.Skill.Value);
                        if (check.Difficulty is { } difficulty)
                            pending.Push(difficulty);
                        break;
                    case UnaryExpr unary:
                        pending.Push(unary.Operand);
                        break;
                    case BinaryExpr binary:
                        pending.Push(binary.Right);
                        pending.Push(binary.Left);
                        break;
                }
            }
        }

        if (skills.Count == 0)
        {
            description = string.Empty;
            return false;
        }

        var names = string.Join(" and ", skills);
        description = skills.Count == 1
            ? $"Preview depends on a {names} check."
            : $"Preview depends on {names} checks.";
        return true;
    }

    public static ParagraphTemplate Marker(string description) =>
        new([new TextTemplate(description)]);

    public static TemplateBlock Sanitize(TemplateBlock block) => block switch
    {
        ParagraphTemplate paragraph => paragraph with { Inlines = Sanitize(paragraph.Inlines) },
        BlankLineTemplate => block,
        SpeechTemplate speech => speech with { Paragraphs = speech.Paragraphs.Select(Sanitize).ToArray() },
        ConditionalBlockTemplate conditional when TryDescribe(conditional.Condition, out var description) =>
            Marker(description),
        ConditionalBlockTemplate conditional => conditional with
        {
            Then = conditional.Then.Select(Sanitize).ToArray(),
            Else = conditional.Else.Select(Sanitize).ToArray(),
        },
        _ => throw new NotSupportedException($"Unknown template block '{block.GetType().Name}'."),
    };

    public static IReadOnlyList<TemplateInline> Sanitize(IReadOnlyList<TemplateInline> inlines)
    {
        var result = new List<TemplateInline>(inlines.Count);
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case SubstitutionTemplate substitution:
                    result.Add(TryDescribe(substitution.Value, out var valueDescription)
                        ? new TextTemplate(valueDescription)
                        : substitution);
                    break;
                case StyledTemplate styled:
                    result.Add(styled with { Children = Sanitize(styled.Children) });
                    break;
                case MediaTemplate { AltTemplate: { } alt } media:
                    result.Add(media with { AltTemplate = Sanitize(alt) });
                    break;
                case ConditionalInlineTemplate conditional:
                    result.Add(TryDescribe(conditional.Condition, out var conditionDescription)
                        ? new TextTemplate(conditionDescription)
                        : conditional with
                        {
                            Then = Sanitize(conditional.Then),
                            Else = Sanitize(conditional.Else),
                        });
                    break;
                default:
                    result.Add(inline);
                    break;
            }
        }

        return result.AsReadOnly();
    }
}
