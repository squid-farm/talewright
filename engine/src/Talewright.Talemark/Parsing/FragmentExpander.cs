using Talewright.Core.Identity;
using Talewright.Narrative.Templates;
using Talewright.Rules.Effects;
using Talewright.Rules.Expressions;
using Talewright.Talemark.Analysis;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Model;

namespace Talewright.Talemark.Parsing;

/// <summary>
/// Expands fragment and partial uses in bound scenes before validation. Partial uses are replaced by the
/// partial's steps, with IDs prefixed by the use step's ID; unresolved partial uses are removed.
/// </summary>
internal static class FragmentExpander
{
    private const int MaximumDepth = FragmentSyntaxIndex.MaximumDepth;

    internal static List<ParsedScene> Expand(List<ParsedScene> scenes,
        IReadOnlyList<ParsedFragment> fragments, IReadOnlyList<ParsedFragment> partials, DiagnosticBag diagnostics,
        CancellationToken cancellationToken, bool validateWholeStory, FragmentSyntaxIndex? quotedUses = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (fragments.Count == 0 && partials.Count == 0 && !scenes.Any(scene => scene.HasPartialUse))
            return scenes;

        var byId = new Dictionary<SceneId, ParsedFragment>();
        foreach (var fragment in fragments)
            byId.TryAdd(fragment.Definition.Id, fragment);
        var partialsById = new Dictionary<SceneId, ParsedFragment>();
        foreach (var partial in partials)
            partialsById.TryAdd(partial.Definition.Id, partial);

        var reportedUseErrors = new HashSet<(string Code, SourceLocation Location)>();
        if (validateWholeStory)
        {
            foreach (var fragment in byId.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ValidateGraph(fragment, 1, [fragment.Definition.Id]);
            }
        }

        var used = quotedUses is null ? new HashSet<SceneId>() : new HashSet<SceneId>(quotedUses.Used);
        var expanded = new List<ParsedScene>(scenes.Count);
        foreach (var scene in scenes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var definition = ExpandScene(scene.Definition, scene.Definition.Id, []);
            expanded.Add(scene with { Definition = definition });
        }

        if (validateWholeStory)
        {
            foreach (var fragment in byId.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var use in EnumerateUses(fragment.Definition))
                    used.Add(use.Fragment);
            }
            foreach (var partial in partialsById.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var use in EnumerateUses(partial.Definition))
                    used.Add(use.Fragment);
            }
            foreach (var scene in scenes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var use in EnumerateUses(scene.Definition))
                    used.Add(use.Fragment);
                foreach (var step in SceneSteps.Walk(scene.Definition.Steps))
                    if (step is PartialUseStep partialUse)
                        used.Add(partialUse.Partial);
            }
            foreach (var fragment in byId.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!used.Contains(fragment.Definition.Id))
                    diagnostics.Warning(CompilerDiagnosticCodes.UnusedFragment,
                        $"Fragment '{fragment.Definition.Id}' is never used.", fragment.NameRange.Start);
            }
            foreach (var partial in partialsById.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!used.Contains(partial.Definition.Id))
                    diagnostics.Warning(CompilerDiagnosticCodes.UnusedPartial,
                        $"Partial '{partial.Definition.Id}' is never used.", partial.NameRange.Start);
            }
        }

        return expanded;

        void ValidateGraph(ParsedFragment fragment, int depth, List<SceneId> path)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Quoted uses were flattened at binding; follow them here too so mixed chains share one depth.
            var quoted = quotedUses?.QuotedUsesOf(fragment.Definition.Id) ?? [];
            foreach (var use in EnumerateUses(fragment.Definition).Concat(quoted))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!byId.TryGetValue(use.Fragment, out var target))
                    continue;

                if (path.Contains(use.Fragment))
                {
                    ReportUseError(CompilerDiagnosticCodes.FragmentCycle,
                        $"Fragment reference '{use.Fragment}' creates a cycle.", use.NameRange);
                    continue;
                }

                if (depth + 1 > MaximumDepth)
                {
                    ReportUseError(CompilerDiagnosticCodes.FragmentDepthExceeded,
                        $"Fragment nesting exceeds the maximum depth of {MaximumDepth}.", use.NameRange);
                    continue;
                }

                path.Add(use.Fragment);
                ValidateGraph(target, depth + 1, path);
                path.RemoveAt(path.Count - 1);
            }
        }

        void ReportUseError(string code, string message, SourceRange range)
        {
            // Quoted-slot binding may already have reported the same use.
            if (validateWholeStory && reportedUseErrors.Add((code, range.Start)))
                diagnostics.AddOnce(new Diagnostic(DiagnosticSeverity.Error, code, message, range.Start)
                    { EndLocation = range.End });
        }

        SceneDefinition ExpandScene(SceneDefinition scene, SceneId owner, List<SceneId> path)
        {
            var choiceLabel = ExpandInlines(scene.ChoiceLabel, owner, path, allowImages: true,
                allowFormattedOutput: true);
            var shown = scene.Shown is null ? null : scene.Shown with
            {
                Text = ExpandInlines(scene.Shown.Text, owner, path, allowImages: true,
                    allowFormattedOutput: true),
            };
            return new SceneDefinition
            {
                Id = scene.Id,
                TalemarkVersion = scene.TalemarkVersion,
                Title = scene.Title,
                ChoiceLabel = choiceLabel,
                ContinuesPrevious = scene.ContinuesPrevious,
                ClearsPrevious = scene.ClearsPrevious,
                Requires = scene.Requires is null ? null : RewriteExpression(scene.Requires, owner),
                Shown = shown,
                Tags = scene.Tags,
                Priority = scene.Priority,
                Once = scene.Once,
                Hub = scene.Hub,
                HubLimit = scene.HubLimit,
                HubEffects = scene.HubEffects,
                Steps = ExpandSteps(scene.Steps, owner, path),
                ReplayIdentityCache = scene.ReplayIdentityCache,
            };
        }

        IReadOnlyList<SceneStep> ExpandSteps(IReadOnlyList<SceneStep> steps, SceneId owner,
            List<SceneId> path, string? insertionPath = null)
        {
            var result = new List<SceneStep>(steps.Count);
            foreach (var authored in steps)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var step = insertionPath is null ? authored : authored with { Id = $"{insertionPath}/{authored.Id}" };
                if (step is ProseStep { Block: ParagraphTemplate paragraph } prose)
                {
                    ExpandParagraph(prose, paragraph.Inlines, owner, path, result);
                    continue;
                }

                if (step is PartialUseStep partialUse)
                {
                    // Uses of unknown partials were reported at binding; current-file analysis does not expand.
                    if (partialsById.TryGetValue(partialUse.Partial, out var partial))
                        result.AddRange(ExpandSteps(partial.Definition.Steps, owner, path, partialUse.Id));
                    continue;
                }

                result.Add(step switch
                {
                    ProseStep otherProse => otherProse with { Block = ExpandBlock(otherProse.Block, owner, path) },
                    ConditionalStep conditional => conditional with
                    {
                        Condition = RewriteExpression(conditional.Condition, owner),
                        Then = ExpandSteps(conditional.Then, owner, path, insertionPath),
                        Else = ExpandSteps(conditional.Else, owner, path, insertionPath),
                    },
                    LoopStep loop => loop with
                    {
                        Body = ExpandSteps(loop.Body, owner, path, insertionPath),
                    },
                    ChoiceStep choiceStep => ExpandChoiceStep(choiceStep, owner, path),
                    // Only inserted partials have effects bound without a scene owner.
                    EffectStep effectStep when insertionPath is not null => effectStep with
                    {
                        Effects = effectStep.Effects.Select(effect => RewriteEffect(effect, owner)).ToArray(),
                    },
                    _ => step,
                });
            }

            return result.AsReadOnly();
        }

        void ExpandParagraph(ProseStep host, IReadOnlyList<TemplateInline> inlines, SceneId owner,
            List<SceneId> path, List<SceneStep> result)
        {
            var pending = new List<TemplateInline>(inlines.Count);
            ProseStep? pendingFragment = null;
            var split = false;
            var piece = 0;
            for (var index = 0; index < inlines.Count; index++)
            {
                var inline = inlines[index];
                if (inline is not FragmentUseTemplate use)
                {
                    AppendInline(pending, inline, owner, path, allowImages: true, allowFormattedOutput: true);
                    continue;
                }

                if (ResolveUse(use, path) is not { } fragment)
                    continue;
                path.Add(use.Fragment);
                var steps = ExpandSteps(fragment.Definition.Steps, owner, path, $"{host.Id}/fragment:{index}");
                path.RemoveAt(path.Count - 1);

                if (steps.Count == 0)
                    continue;
                if (steps is [ProseStep { Block: ParagraphTemplate single }])
                {
                    pending.AddRange(single.Inlines);
                    continue;
                }

                split = true;
                var first = 0;
                // Text between two uses belongs to the preceding fragment's last paragraph, if it has one.
                if (pendingFragment is null && steps[0] is ProseStep { Block: ParagraphTemplate opening } start)
                {
                    pendingFragment = start;
                    pending.AddRange(opening.Inlines);
                    first = 1;
                }
                Flush();

                for (var i = first; i < steps.Count; i++)
                {
                    if (i == steps.Count - 1 && steps[i] is ProseStep { Block: ParagraphTemplate closing } end)
                    {
                        pendingFragment = end;
                        pending.AddRange(closing.Inlines);
                    }
                    else
                    {
                        result.Add(steps[i]);
                    }
                }
            }
            Flush();

            void Flush()
            {
                if (split && pending.Count == 0 && pendingFragment is null)
                    return;
                var step = pendingFragment ?? (split ? host with { Id = $"{host.Id}/piece:{piece++}" } : host);
                result.Add(step with { Block = new ParagraphTemplate(Array.AsReadOnly(pending.ToArray())) });
                pending.Clear();
                pendingFragment = null;
            }
        }

        ChoiceStep ExpandChoiceStep(ChoiceStep step, SceneId owner, List<SceneId> path)
        {
            var choice = step.Choice;
            var label = ExpandInlines(choice.Label, owner, path, allowImages: true,
                allowFormattedOutput: true);
            if (validateWholeStory && label is not null && ContainsDecorativeMedia(label) &&
                IsCertainlyNameless(label) && FindFragmentUse(choice.Label) is { } fragmentUse)
            {
                diagnostics.Error(CompilerDiagnosticCodes.MissingAccessibleChoiceLabel,
                    "A choice label with only decorative images has no accessible name. Add label text or use a descriptive image.",
                    fragmentUse.Range.Start);
            }

            var shown = choice.Shown is null ? null : choice.Shown with
            {
                Text = ExpandInlines(choice.Shown.Text, owner, path, allowImages: true,
                    allowFormattedOutput: true),
            };
            return step with
            {
                Choice = new ChoiceDefinition
                {
                    Key = choice.Key,
                    Label = label,
                    Requires = choice.Requires is null ? null : RewriteExpression(choice.Requires, owner),
                    Shown = shown,
                    Effects = choice.Effects,
                    Check = choice.Check,
                    Divert = choice.Divert,
                },
            };
        }

        TemplateBlock ExpandBlock(TemplateBlock block, SceneId owner, List<SceneId> path) =>
            block switch
            {
                ParagraphTemplate paragraph => paragraph with
                {
                    Inlines = ExpandInlines(paragraph.Inlines, owner, path, true, true)!,
                },
                SpeechTemplate speech => speech with
                {
                    Paragraphs = speech.Paragraphs.Select(paragraph =>
                        ExpandInlines(paragraph, owner, path, true, true)!).ToArray(),
                },
                ConditionalBlockTemplate conditional => conditional with
                {
                    Condition = RewriteExpression(conditional.Condition, owner),
                    Then = conditional.Then.Select(child => ExpandBlock(child, owner, path)).ToArray(),
                    Else = conditional.Else.Select(child => ExpandBlock(child, owner, path)).ToArray(),
                },
                _ => block,
            };

        IReadOnlyList<TemplateInline>? ExpandInlines(IReadOnlyList<TemplateInline>? inlines, SceneId owner,
            List<SceneId> path, bool allowImages, bool allowFormattedOutput)
        {
            if (inlines is null)
                return null;
            var result = new List<TemplateInline>(inlines.Count);
            foreach (var inline in inlines)
                AppendInline(result, inline, owner, path, allowImages, allowFormattedOutput);

            return Array.AsReadOnly(result.ToArray());
        }

        void AppendInline(List<TemplateInline> result, TemplateInline inline, SceneId owner, List<SceneId> path,
            bool allowImages, bool allowFormattedOutput, FragmentUseTemplate? slotUse = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (inline is FragmentUseTemplate use)
            {
                if (ResolveUse(use, path) is not { } fragment)
                    return;
                var body = InlineFragmentBody(fragment.Definition.Steps);
                if (body is null || HasIncompatibleOutput(body, allowImages, allowFormattedOutput))
                {
                    // A direct nested use can be valid in prose but not at the enclosing inline use.
                    var invalidUse = body is null ? slotUse ?? use : use;
                    ReportUseError(CompilerDiagnosticCodes.InvalidFragmentUse,
                        $"Fragment '{invalidUse.Fragment}' must be empty or a single paragraph here.", invalidUse.Range);
                    return;
                }

                path.Add(use.Fragment);
                foreach (var child in body)
                    AppendInline(result, child, owner, path, allowImages, allowFormattedOutput, slotUse ?? use);
                path.RemoveAt(path.Count - 1);
                return;
            }

            result.Add(inline switch
            {
                StyledTemplate styled => styled with
                {
                    Children = ExpandInlines(styled.Children, owner, path, allowImages, allowFormattedOutput)!,
                },
                ConditionalInlineTemplate conditional => conditional with
                {
                    Condition = RewriteExpression(conditional.Condition, owner),
                    Then = ExpandInlines(conditional.Then, owner, path, allowImages, allowFormattedOutput)!,
                    Else = ExpandInlines(conditional.Else, owner, path, allowImages, allowFormattedOutput)!,
                },
                MediaTemplate media => media with
                {
                    AltTemplate = ExpandInlines(media.AltTemplate, owner, path,
                        allowImages: false, allowFormattedOutput: false),
                },
                SubstitutionTemplate substitution => substitution with
                {
                    Value = RewriteExpression(substitution.Value, owner),
                    Modifiers = RewriteModifiers(substitution.Modifiers, owner),
                },
                _ => inline,
            });
        }

        ParsedFragment? ResolveUse(FragmentUseTemplate use, List<SceneId> path)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!byId.TryGetValue(use.Fragment, out var fragment))
                return null;

            if (path.Contains(use.Fragment))
            {
                ReportUseError(CompilerDiagnosticCodes.FragmentCycle,
                    $"Fragment reference '{use.Fragment}' creates a cycle.", use.NameRange);
                return null;
            }
            if (path.Count >= MaximumDepth)
            {
                ReportUseError(CompilerDiagnosticCodes.FragmentDepthExceeded,
                    $"Fragment nesting exceeds the maximum depth of {MaximumDepth}.", use.NameRange);
                return null;
            }

            return fragment;
        }
    }

    private static IReadOnlyList<TemplateInline>? InlineFragmentBody(IReadOnlyList<SceneStep> steps) => steps switch
    {
        [] => [],
        [ProseStep { Block: ParagraphTemplate paragraph }] => paragraph.Inlines,
        _ => null,
    };

    private static bool HasIncompatibleOutput(IReadOnlyList<TemplateInline> inlines, bool allowImages,
        bool allowFormattedOutput)
    {
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case MediaTemplate when !allowImages:
                    return true;
                case StyledTemplate styled:
                    if (!allowFormattedOutput && styled.Style != TextStyle.None ||
                        HasIncompatibleOutput(styled.Children, allowImages, allowFormattedOutput))
                        return true;
                    break;
                case SubstitutionTemplate substitution:
                    if (!allowFormattedOutput && substitution.Modifiers.Any(modifier =>
                            modifier.OutputKind == TextModifierValueKind.FormattedText))
                        return true;
                    break;
                case ConditionalInlineTemplate conditional:
                    if (HasIncompatibleOutput(conditional.Then, allowImages, allowFormattedOutput) ||
                        HasIncompatibleOutput(conditional.Else, allowImages, allowFormattedOutput))
                        return true;
                    break;
            }
        }

        return false;
    }

    private static FragmentUseTemplate? FindFragmentUse(IReadOnlyList<TemplateInline>? inlines)
    {
        if (inlines is null)
            return null;

        foreach (var inline in inlines)
        {
            var use = inline switch
            {
                FragmentUseTemplate fragmentUse => fragmentUse,
                StyledTemplate styled => FindFragmentUse(styled.Children),
                ConditionalInlineTemplate conditional =>
                    FindFragmentUse(conditional.Then) ?? FindFragmentUse(conditional.Else),
                MediaTemplate media => FindFragmentUse(media.AltTemplate),
                _ => null,
            };
            if (use is not null)
                return use;
        }

        return null;
    }

    private static IEnumerable<FragmentUseTemplate> EnumerateUses(SceneDefinition scene)
    {
        foreach (var use in EnumerateUses(scene.ChoiceLabel))
            yield return use;
        if (scene.Shown?.Text is { } shown)
            foreach (var use in EnumerateUses(shown))
                yield return use;
        foreach (var step in SceneSteps.Walk(scene.Steps))
        {
            switch (step)
            {
                case ProseStep prose:
                    foreach (var use in EnumerateUses(prose.Block))
                        yield return use;
                    break;
                case ChoiceStep choice:
                    foreach (var use in EnumerateUses(choice.Choice.Label))
                        yield return use;
                    if (choice.Choice.Shown?.Text is { } choiceShown)
                        foreach (var use in EnumerateUses(choiceShown))
                            yield return use;
                    break;
            }
        }
    }

    private static IEnumerable<FragmentUseTemplate> EnumerateUses(TemplateBlock block)
    {
        switch (block)
        {
            case ParagraphTemplate paragraph:
                foreach (var use in EnumerateUses(paragraph.Inlines))
                    yield return use;
                break;
            case SpeechTemplate speech:
                foreach (var paragraph in speech.Paragraphs)
                    foreach (var use in EnumerateUses(paragraph))
                        yield return use;
                break;
            case ConditionalBlockTemplate conditional:
                foreach (var child in conditional.Then.Concat(conditional.Else))
                    foreach (var use in EnumerateUses(child))
                        yield return use;
                break;
        }
    }

    private static IEnumerable<FragmentUseTemplate> EnumerateUses(IReadOnlyList<TemplateInline>? inlines)
    {
        if (inlines is null)
            yield break;
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case FragmentUseTemplate use:
                    yield return use;
                    break;
                case StyledTemplate styled:
                    foreach (var use in EnumerateUses(styled.Children))
                        yield return use;
                    break;
                case ConditionalInlineTemplate conditional:
                    foreach (var use in EnumerateUses(conditional.Then.Concat(conditional.Else).ToArray()))
                        yield return use;
                    break;
                case MediaTemplate { AltTemplate: { } alt }:
                    foreach (var use in EnumerateUses(alt))
                        yield return use;
                    break;
            }
        }
    }

    private static bool ContainsDecorativeMedia(IReadOnlyList<TemplateInline> inlines) =>
        inlines.Any(inline => inline switch
        {
            MediaTemplate { Accessibility: MediaAccessibility.Decorative } => true,
            StyledTemplate styled => ContainsDecorativeMedia(styled.Children),
            ConditionalInlineTemplate conditional =>
                ContainsDecorativeMedia(conditional.Then) || ContainsDecorativeMedia(conditional.Else),
            _ => false,
        });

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

    private static IReadOnlyList<ITextModifier> RewriteModifiers(IReadOnlyList<ITextModifier> modifiers,
        SceneId owner) =>
        modifiers.Select(modifier => modifier is OneManyTextModifier
            {
                SingularTemplate: { } singular,
                PluralTemplate: { } plural,
            } oneMany
                ? oneMany with
                {
                    SingularTemplate = RewriteExpressions(singular, owner),
                    PluralTemplate = RewriteExpressions(plural, owner),
                }
                : modifier).ToArray();

    private static IReadOnlyList<TemplateInline> RewriteExpressions(IReadOnlyList<TemplateInline> inlines,
        SceneId owner) =>
        inlines.Select(inline => inline switch
        {
            SubstitutionTemplate substitution => substitution with
            {
                Value = RewriteExpression(substitution.Value, owner),
                Modifiers = RewriteModifiers(substitution.Modifiers, owner),
            },
            StyledTemplate styled => styled with { Children = RewriteExpressions(styled.Children, owner) },
            ConditionalInlineTemplate conditional => conditional with
            {
                Condition = RewriteExpression(conditional.Condition, owner),
                Then = RewriteExpressions(conditional.Then, owner),
                Else = RewriteExpressions(conditional.Else, owner),
            },
            _ => inline,
        }).ToArray();

    private static Effect RewriteEffect(Effect effect, SceneId owner) => effect switch
    {
        ChangeStat change => change with { Amount = RewriteExpression(change.Amount, owner) },
        ChangeStanding change => change with { Amount = RewriteExpression(change.Amount, owner) },
        ChangeVariable change => change with { Amount = RewriteExpression(change.Amount, owner) },
        SetTextVariable set => set with { Value = RewriteExpression(set.Value, owner) },
        ChangeItemProperty change => change with { Amount = RewriteExpression(change.Amount, owner) },
        ChangeItemDefinitionProperty change => change with { Amount = RewriteExpression(change.Amount, owner) },
        ChangeItemReferenceProperty change => change with
        {
            ItemVariable = RewriteExpression(change.ItemVariable, owner),
            Amount = RewriteExpression(change.Amount, owner),
        },
        GiveItem give => give with
        {
            Item = RewriteItemOperand(give.Item, owner),
            Quantity = RewriteExpression(give.Quantity, owner),
        },
        TakeItem take => take with
        {
            Item = RewriteItemOperand(take.Item, owner),
            Quantity = RewriteExpression(take.Quantity, owner),
        },
        _ => effect,
    };

    private static Expr RewriteExpression(Expr expression, SceneId owner) => expression switch
    {
        SceneVisitCountRef { IsSceneAlias: true } visits => visits with { Scene = owner },
        InterpolatedTextExpr text => text with { Template = RewriteExpressionTemplate(text.Template, owner) },
        HasItem hasItem => hasItem with
        {
            Item = RewriteItemOperand(hasItem.Item, owner),
            Quantity = hasItem.Quantity is null ? null : RewriteExpression(hasItem.Quantity, owner),
        },
        ItemNameRef itemName => itemName with { Item = RewriteItemOperand(itemName.Item, owner) },
        ItemComparison comparison => comparison with { Item = RewriteItemOperand(comparison.Item, owner) },
        ItemReferencePropertyRef property => property with { Item = RewriteItemOperand(property.Item, owner) },
        InventoryCountRef count => count with { Item = RewriteItemOperand(count.Item, owner) },
        InventoryItemNameRef itemName => itemName with { Item = RewriteItemOperand(itemName.Item, owner) },
        SkillCheckExpr check => check with
        {
            Difficulty = check.Difficulty is null ? null : RewriteExpression(check.Difficulty, owner),
        },
        UnaryExpr unary => unary with { Operand = RewriteExpression(unary.Operand, owner) },
        BinaryExpr binary => binary with
        {
            Left = RewriteExpression(binary.Left, owner),
            Right = RewriteExpression(binary.Right, owner),
        },
        _ => expression,
    };

    private static PlainTextTemplate RewriteExpressionTemplate(PlainTextTemplate template, SceneId owner) =>
        new(template.Parts.Select(part => part is PlainTextSubstitutionPart substitution
            ? substitution with
            {
                Value = RewriteExpression(substitution.Value, owner),
                Modifiers = substitution.Modifiers.Select(modifier => modifier with
                {
                    Singular = modifier.Singular is null
                        ? null : RewriteExpressionTemplate(modifier.Singular, owner),
                    Plural = modifier.Plural is null
                        ? null : RewriteExpressionTemplate(modifier.Plural, owner),
                }).ToArray(),
            }
            : part).ToArray());

    private static ItemOperand RewriteItemOperand(ItemOperand item, SceneId owner) =>
        item is ResolvedItemOperand resolved
            ? resolved with { Expression = RewriteExpression(resolved.Expression, owner) }
            : item;
}
