using Talewright.Core.Identity;
using Talewright.Core.State;
using Talewright.Narrative.Rendering;
using Talewright.Narrative.Templates;
using Talewright.Rules.Effects;
using Talewright.Rules.Expressions;
using Talewright.Talemark.Analysis;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Formatting;
using Talewright.Talemark.Model;
using Talewright.Talemark.Parsing;
using Talewright.Talemark.Vocabulary;
using Talewright.Testing;

namespace Talewright.Talemark.Tests;

public sealed class InventoryLoopSyntaxTests
{
    private const string Manifest = """
        game:
          id: inventory-loops
          title: Inventory loops
          start: camp
        characters:
          player: {first-name: Ada}
          guide: {first-name: Tomas}
        items:
          rope: {name: rope}
          torch: {name: torch}
        """;

    private static CompilationResult Compile(string tale, string? manifest = null) =>
        StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = manifest ?? Manifest,
            ["main.tale"] = tale,
        }));

    [Fact]
    public void Camp_loop_compiles_to_an_inventory_loop_step()
    {
        var result = Compile("""
            === camp
            You unpack your bag by the fire.
            {for gear in player:inventory}
            You set something down.
            {/for}
            -> END
            """);

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var loop = Assert.Single(result.Story!.GetScene(new SceneId("camp")).Steps.OfType<LoopStep>());
        Assert.Equal("gear", loop.Name);
        Assert.Equal(new InventoryLoopSource(EntityId.Player), loop.Collection);
        Assert.Contains(loop.Body, step => step is ProseStep);
        Assert.Equal(2, result.Story.TalemarkVersion);
    }

    [Fact]
    public void Inventory_loops_go_through_any_declared_characters_inventory()
    {
        var result = Compile("=== camp\n{for gear in guide:inventory}\n{gear:name}\n{/for}\n-> END");

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var loop = Assert.Single(result.Story!.GetScene(new SceneId("camp")).Steps.OfType<LoopStep>());
        Assert.Equal(new InventoryLoopSource(new EntityId("guide")), loop.Collection);
    }

    [Fact]
    public void Inventory_loops_through_an_unknown_character_report_the_character()
    {
        var result = Compile("=== camp\n{for gear in stranger:inventory}\n{/for}\n-> END");

        var diagnostic = Assert.Single(result.Errors);
        Assert.Equal(CompilerDiagnosticCodes.UnknownNameOrProperty, diagnostic.Code);
        Assert.Equal("Unknown character 'stranger'.", diagnostic.Message);
    }

    [Fact]
    public void Counted_loop_headers_bind_number_literals_variables_and_arithmetic()
    {
        var result = Compile("""
            === camp
            {for 3}
            Literal.
            {/for}
            {for var:rounds}
            Variable.
            {/for}
            {for var:rounds + 1}
            Arithmetic.
            {/for}
            {for player:level + 1}
            Stat arithmetic.
            {/for}
            -> END
            """, Manifest.Replace("start: camp", "start: camp\n  ruleset: rpg", StringComparison.Ordinal)
                + "\nvars: {rounds: 3}");

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var loops = result.Story!.GetScene(new SceneId("camp")).Steps.OfType<LoopStep>().ToArray();
        Assert.Equal(4, loops.Length);
        Assert.All(loops, loop =>
        {
            Assert.Null(loop.Name);
            Assert.IsType<CountLoopSource>(loop.Collection);
        });
        Assert.Equal(new NumberLiteral(3), Assert.IsType<CountLoopSource>(loops[0].Collection).Count);
        Assert.Equal(new VarRef(new VarId("rounds")),
            Assert.IsType<CountLoopSource>(loops[1].Collection).Count);
        Assert.IsType<BinaryExpr>(Assert.IsType<CountLoopSource>(loops[2].Collection).Count);
    }

    [Fact]
    public void Conditional_blocks_and_inventory_loops_can_contain_each_other()
    {
        var result = Compile("""
            === camp
            {for gear in player:inventory}
            {if true}
            Inside the loop.
            {/if}
            {/for}
            {if true}
            {for gear in player:inventory}
            Inside the condition.
            {/for}
            {/if}
            -> END
            """);

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var steps = result.Story!.GetScene(new SceneId("camp")).Steps;
        var loop = Assert.IsType<LoopStep>(steps[0]);
        Assert.IsType<ConditionalStep>(Assert.Single(loop.Body));
        var conditional = Assert.IsType<ConditionalStep>(steps[1]);
        Assert.IsType<LoopStep>(Assert.Single(conditional.Then));
    }

    [Fact]
    public void Inventory_loop_choices_compile_with_conditional_choices_and_fallbacks()
    {
        var result = Compile("""
            === camp
            {for gear in player:inventory}
            {if true}
            * [{gear#a}] {var:chosen = gear} -> END
            {/if}
            {/for}
            * [Never mind] -> END
            """, Manifest + "\nvars: {chosen: item:rope}");

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var loop = Assert.IsType<LoopStep>(Assert.Single(result.Story!.GetScene(new SceneId("camp")).Steps
            .OfType<LoopStep>()));
        Assert.IsType<ChoiceStep>(Assert.Single(Assert.IsType<ConditionalStep>(Assert.Single(loop.Body)).Then));
    }

    [Theory]
    [InlineData("{else}\n", 1, "without a matching")]
    [InlineData("{for gear in player:inventory}\n", 1, "never closed")]
    [InlineData("{for gear in player:inventory}\n{/if}\n{/for}\n", 2, "opened on line 2")]
    [InlineData("{if true}\n{/for}\n{/if}\n", 2, "opened on line 2")]
    [InlineData("{for gear in player:inventory}\n{else}\n{/for}\n", 2, "belongs to")]
    [InlineData("{/for}\n", 1, "without a matching")]
    public void Malformed_block_directives_report_unbalanced_block_at_the_closing_or_opening_line(
        string body, int line, string message)
    {
        var scene = TaleSyntaxParser.Parse("=== camp\n" + body).Scenes[0];

        var diagnostic = Assert.Single(scene.Diagnostics);
        Assert.Equal(CompilerDiagnosticCodes.UnbalancedBlock, diagnostic.Code);
        Assert.Equal(line, diagnostic.Line);
        Assert.Contains(message, diagnostic.Message);
    }

    [Fact]
    public void Mixed_condition_and_loop_blocks_share_the_depth_limit()
    {
        var openingConditions = string.Concat(Enumerable.Repeat("{if true}\n", 63));
        var closingConditions = string.Concat(Enumerable.Repeat("{/if}\n", 63));
        var atLimit = TaleSyntaxParser.Parse("=== camp\n" + openingConditions +
            "{for gear in player:inventory}\n{/for}\n" + closingConditions).Scenes[0];
        Assert.Empty(atLimit.Diagnostics);

        openingConditions = string.Concat(Enumerable.Repeat("{if true}\n", 64));
        closingConditions = string.Concat(Enumerable.Repeat("{/if}\n", 64));
        var overLimit = TaleSyntaxParser.Parse("=== camp\n" + openingConditions +
            "{for gear in player:inventory}\n{/for}\n" + closingConditions).Scenes[0];
        Assert.Equal(CompilerDiagnosticCodes.NestingLimitExceeded, Assert.Single(overLimit.Diagnostics).Code);
    }

    [Fact]
    public void A_nested_loop_reports_one_loop_diagnostic_and_keeps_blocks_balanced()
    {
        var scene = TaleSyntaxParser.Parse("""
            === camp
            {for outer in player:inventory}
            {if true}
            {for inner in player:inventory}
            Body.
            {/for}
            {/if}
            {/for}
            """).Scenes[0];

        Assert.Equal(CompilerDiagnosticCodes.InvalidLoop, Assert.Single(scene.Diagnostics).Code);
    }

    [Theory]
    [InlineData("{for var:gear in player:inventory}\n{/for}", "A loop name is a bare name")]
    [InlineData("{for 2.5}\n{/for}", "whole number")]
    [InlineData("{for round in 2.5}\n{/for}", "whole number")]
    [InlineData("{for round in 10001}\n{/for}", "can't be more than 10,000")]
    [InlineData("{for round in }\n{/for}", "needs a number expression")]
    [InlineData("{for 2 in 3}\n{/for}", "bare name")]
    [InlineData("{for rope in 3}\n{/for}", "reserved word")]
    [InlineData("{for true in player:inventory}\n{/for}", "reserved word")]
    [InlineData("{for guide in player:inventory}\n{/for}", "reserved word")]
    [InlineData("{for rope in player:inventory}\n{/for}", "reserved word")]
    [InlineData("{for camp in player:inventory}\n{/for}", "reserved word")]
    [InlineData("{for friendly in player:inventory}\n{/for}", "reserved word")]
    public void Invalid_loop_forms_report_the_loop_diagnostic(string loop, string message)
    {
        var result = Compile($"=== camp\n{loop}\n-> END");

        var diagnostic = Assert.Single(result.Errors);
        Assert.Equal(CompilerDiagnosticCodes.InvalidLoop, diagnostic.Code);
        Assert.Contains(message, diagnostic.Message);
    }

    [Theory]
    [InlineData("Before.\n* [Choose] -> END")]
    [InlineData("* [Choose] -> END\n~ var:count += 1")]
    public void Inventory_loops_with_choices_reject_nonchoice_steps(string body)
    {
        var result = Compile($"=== camp\n{{for gear in player:inventory}}\n{body}\n{{/for}}\n-> END",
            Manifest + "\nvars: {count: 0}");

        Assert.Contains(result.Errors, diagnostic => diagnostic.Code == CompilerDiagnosticCodes.StepAfterChoice);
    }

    [Fact]
    public void A_step_after_a_loop_with_choices_reports_step_after_choice()
    {
        var result = Compile("""
            === camp
            {for gear in player:inventory}
            * [Choose] -> END
            {/for}
            After.
            -> END
            """);

        Assert.Contains(result.Errors, diagnostic => diagnostic.Code == CompilerDiagnosticCodes.StepAfterChoice);
    }

    [Theory]
    [InlineData("{for 10001}", CompilerDiagnosticCodes.InvalidLoop, "can't be more than 10,000")]
    [InlineData("{for 2147483648}", CompilerDiagnosticCodes.InvalidLoop, "can't be more than 10,000")]
    [InlineData("{for \"three\"}", CompilerDiagnosticCodes.TypeMismatch, "number")]
    [InlineData("{for round in \"three\"}", CompilerDiagnosticCodes.TypeMismatch, "number")]
    [InlineData("{for var:x in player:inventory}", CompilerDiagnosticCodes.InvalidLoop, "loop name is a bare name")]
    [InlineData("{for scene:player:visits in player:inventory}", CompilerDiagnosticCodes.InvalidLoop, "loop name is a bare name")]
    public void Invalid_counted_loop_headers_report_clear_diagnostics(string loop, string code, string message)
    {
        var result = Compile($"=== camp\n{loop}\nBody.\n{{/for}}\n-> END", Manifest + "\nvars: {x: 1}");

        var diagnostic = Assert.Single(result.Errors);
        Assert.Equal(code, diagnostic.Code);
        Assert.Contains(message, diagnostic.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("3")]
    [InlineData("round in 3")]
    public void Counted_loop_choices_report_the_loop_diagnostic(string header)
    {
        var result = Compile($$"""
            === camp
            {for {{header}}}
            * [Choose] -> END
            {/for}
            -> END
            """);

        var diagnostic = Assert.Single(result.Errors);
        Assert.Equal(CompilerDiagnosticCodes.InvalidLoop, diagnostic.Code);
        Assert.Contains("Choices can't be inside a counted loop", diagnostic.Message);
    }

    [Theory]
    [InlineData("~ round = 9", CompilerDiagnosticCodes.InvalidLoop, "read-only", 3, 5)]
    [InlineData("{round:name}", CompilerDiagnosticCodes.TypeMismatch, "no item properties", 8, 4)]
    [InlineData("~ take player round", CompilerDiagnosticCodes.TypeMismatch, "not an item", 15, 5)]
    public void Invalid_pass_number_uses_point_to_the_offending_text(string body, string code, string message,
        int column, int length)
    {
        var result = Compile($"=== camp\n{{for round in 3}}\n{body}\n{{/for}}\n-> END");
        var diagnostic = Assert.Single(result.Errors);
        Assert.Equal(code, diagnostic.Code);
        Assert.Contains(message, diagnostic.Message);
        Assert.Equal(new SourceLocation("main.tale", 3, column), diagnostic.Location);
        Assert.Equal(diagnostic.Location.Offset(length), diagnostic.EndLocation);
    }

    [Fact]
    public void Loop_item_name_is_read_only_like_every_loop_binding()
    {
        var result = Compile("=== camp\n{for gear in player:inventory}\n~ gear = 9\n{/for}\n-> END");
        var diagnostic = Assert.Single(result.Errors);
        Assert.Equal(CompilerDiagnosticCodes.InvalidLoop, diagnostic.Code);
        Assert.Equal("Loop item 'gear' is read-only.", diagnostic.Message);
        Assert.Equal(new SourceLocation("main.tale", 3, 3), diagnostic.Location);
        Assert.Equal(diagnostic.Location.Offset(4), diagnostic.EndLocation);
    }

    [Fact]
    public void Pass_number_is_not_visible_in_its_count_inserted_content_or_after_the_loop()
    {
        var result = Compile("""
            === camp
            {for round in round + 1}
            {round}
            {partial sidebar}
            See {fragment aside}.
            {/for}
            {round}
            -> END
            === sidebar
            @partial
            Partial: {round}.
            === aside
            @fragment
            Fragment: {round}.
            """);

        Assert.Equal([2, 7, 11, 14], result.Errors
            .Where(diagnostic => diagnostic.Code == CompilerDiagnosticCodes.UnknownNameOrProperty &&
                diagnostic.Message.Contains("'round'", StringComparison.Ordinal))
            .Select(diagnostic => diagnostic.Location.Line).Order());
    }

    [Fact]
    public void Loop_item_reads_bind_and_round_trip()
    {
        var item = new ResolvedItemOperand(new LoopBindingRef("gear", ExprType.Text));
        AssertRead("gear", new ItemNameRef(item));
        AssertRead("gear:name", new ItemNameRef(item));
        AssertRead("gear:wet", new ItemReferencePropertyRef(item, "wet", ItemPropertyValueKind.Boolean));
        AssertRead("gear:inventory", new ItemReferencePropertyRef(item, "inventory", ItemPropertyValueKind.Text));
        AssertRead("player:inventory:gear:count", new InventoryCountRef(EntityId.Player, item));
        AssertRead("player has gear", new HasItem(EntityId.Player, item));
        AssertRead("gear == rope", new ItemComparison(item, BinaryOp.Equal, new ItemId("rope")));

        void AssertRead(string expression, Expr expected)
        {
            Assert.Equal(expected, CompileRead(expression));
            Assert.Equal(expected, CompileRead(ExpressionFormatter.Format(expected)));
        }

        Expr CompileRead(string expression)
        {
            var result = Compile($"=== camp\n{{for gear in player:inventory}}\n{{{expression}}}\n{{/for}}\n-> END",
                Manifest + "\n  socks: {name: socks, wet: true, inventory: \"spare\"}");
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            var loop = Assert.IsType<LoopStep>(result.Story!.GetScene(result.Story.Start).Steps[0]);
            var prose = Assert.IsType<ProseStep>(Assert.Single(loop.Body));
            var paragraph = Assert.IsType<ParagraphTemplate>(prose.Block);
            return Assert.IsType<SubstitutionTemplate>(Assert.Single(paragraph.Inlines)).Value;
        }
    }

    [Theory]
    [InlineData("fragment", "fragment:name")]
    [InlineData("partial", "partial:name")]
    [InlineData("else", "else:name")]
    [InlineData("gear", "gear")]
    public void Loop_item_name_formatting_round_trips_in_quoted_text_and_prose(string name, string spelling)
    {
        var (label, chosen, prose) = CompileBody($"\"Packed {{{name}:name}}.\"", name, $"{name}:name");
        var formattedLabel = ExpressionFormatter.Format(label);
        var formattedChosen = ExpressionFormatter.Format(chosen);
        var formattedProse = ExpressionFormatter.Format(prose);

        var (reparsedLabel, reparsedChosen, reparsedProse) = CompileBody(formattedLabel, formattedChosen, formattedProse);
        Assert.Equal($"\"Packed {{{spelling}}}.\"", formattedLabel);
        Assert.Equal(spelling, formattedProse);
        Assert.Equal(name, formattedChosen);
        Assert.Equal(chosen, reparsedChosen);
        Assert.Equal(prose, reparsedProse);
        var quotedSubstitution = Assert.Single(reparsedLabel.Template.Parts.OfType<PlainTextSubstitutionPart>());
        Assert.Equal(prose, quotedSubstitution.Value);

        (InterpolatedTextExpr Label, LoopBindingRef Chosen, Expr Prose) CompileBody(
            string label, string operand, string substitution)
        {
            var result = Compile($$"""
                === camp
                {for {{name}} in player:inventory}
                ~ var:label = {{label}}; var:chosen = {{operand}}
                { {{substitution}} }
                {/for}
                -> END
                """);
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            var loop = Assert.IsType<LoopStep>(result.Story!.GetScene(result.Story.Start).Steps[0]);
            var effects = Assert.IsType<EffectStep>(loop.Body[0]).Effects;
            var proseStep = Assert.IsType<ProseStep>(loop.Body[1]);
            var paragraph = Assert.IsType<ParagraphTemplate>(proseStep.Block);
            return (
                Assert.IsType<InterpolatedTextExpr>(Assert.IsType<SetTextVariable>(effects[0]).Value),
                Assert.IsType<LoopBindingRef>(Assert.IsType<SetTextVariable>(effects[1]).Value),
                Assert.IsType<SubstitutionTemplate>(Assert.Single(paragraph.Inlines)).Value);
        }
    }

    [Theory]
    [InlineData("gear")]
    [InlineData("take")]
    public void Loop_item_effects_bind_through_group_operands_and_discover_item_variables(string loopName)
    {
        const string template = """
            === camp
            {for gear in player:inventory}
            {if gear:uses > 0}
            ~ give player gear; take player gear; gear:uses -= 1; var:chosen = gear
            {/if}
            {/for}
            {var:chosen:uses}
            -> END
            """;
        var tale = template.Replace("gear", loopName, StringComparison.Ordinal);
        var source = new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = Manifest + "\n  tool: {name: tool, uses: 2}",
            ["main.tale"] = tale,
        });
        var analysis = StoryAnalyzer.Analyze(source);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("chosen", analysis.ItemVariables);
        Assert.False(analysis.StaticallyKnownItemVariables.ContainsKey("chosen"));
        var loop = Assert.IsType<LoopStep>(analysis.Story!.GetScene(analysis.Story.Start).Steps[0]);
        var branch = Assert.IsType<ConditionalStep>(Assert.Single(loop.Body));
        var item = new LoopBindingRef(loopName, ExprType.Text);
        Assert.Equal(new ItemReferencePropertyRef(item, "uses", ItemPropertyValueKind.Number),
            Assert.IsType<BinaryExpr>(branch.Condition).Left);
        var effects = Assert.IsType<EffectStep>(Assert.Single(branch.Then)).Effects;
        Assert.Collection(effects,
            effect => Assert.Equal(new ResolvedItemOperand(item), Assert.IsType<GiveItem>(effect).Item),
            effect => Assert.Equal(new ResolvedItemOperand(item), Assert.IsType<TakeItem>(effect).Item),
            effect => Assert.Equal(item, Assert.IsType<ChangeItemReferenceProperty>(effect).ItemVariable),
            effect => Assert.Equal(new SetTextVariable(new VarId("chosen"), item), effect));

        var edited = template.Replace("gear", "supply", StringComparison.Ordinal);
        var files = source.Files.ToDictionary();
        files["main.tale"] = edited;
        var current = StoryAnalyzer.AnalyzeCurrentFile(new StorySource(files), "main.tale", TaleSyntaxParser.Parse(edited),
            analysis, CompilerOptions.Default, CancellationToken.None);
        Assert.DoesNotContain(current.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("chosen", current.ItemVariables);
    }

    [Theory]
    [InlineData("{for }")]
    [InlineData("{ for\t}")]
    public void Empty_loop_headers_report_one_loop_diagnostic_and_keep_the_close_balanced(string header)
    {
        var result = Compile($"=== camp\n{header}\nBody.\n{{/for}}\n-> END");

        var diagnostic = Assert.Single(result.Errors);
        Assert.Equal(CompilerDiagnosticCodes.InvalidLoop, diagnostic.Code);
        Assert.Equal(new SourceLocation("main.tale", 2, header.Length), diagnostic.Location);
    }

    public static IEnumerable<object[]> ReservedNames =>
    [
        [ExpressionVocabulary.Var],
        [ExpressionVocabulary.Flag],
        [ExpressionVocabulary.Item],
        [ExpressionVocabulary.Faction],
        [ExpressionVocabulary.Scene],
        [ExpressionVocabulary.True],
        [ExpressionVocabulary.False],
        [ExpressionVocabulary.And],
        [ExpressionVocabulary.Or],
        [ExpressionVocabulary.Not],
        [ExpressionVocabulary.Has],
        [ExpressionVocabulary.Visited],
        [SceneVocabulary.SkillCheck],
        [SceneVocabulary.Difficulty],
        [SceneVocabulary.Hidden],
        [SceneVocabulary.For],
        [SceneVocabulary.In],
        [SceneVocabulary.End],
    ];

    [Theory]
    [MemberData(nameof(ReservedNames))]
    public void Loop_names_cannot_collide_with_syntax_words(string name)
    {
        var result = Compile($"=== camp\n{{for {name} in player:inventory}}\nBody.\n{{/for}}\n-> END");

        Assert.Contains(result.Errors, diagnostic => diagnostic.Code == CompilerDiagnosticCodes.InvalidLoop);
    }

    [Fact]
    public void A_loop_name_is_out_of_scope_after_its_block()
    {
        var result = Compile("""
            === camp
            {for gear in player:inventory}
            Inside.
            {/for}
            Outside: {gear}.
            -> END
            """);

        var diagnostic = Assert.Single(result.Errors);
        Assert.Equal(CompilerDiagnosticCodes.UnknownNameOrProperty, diagnostic.Code);
    }

    [Theory]
    [InlineData("Text {for gear in player:inventory} here.")]
    [InlineData("> player: Text {for gear in player:inventory} here.")]
    [InlineData("* [Text {for gear in player:inventory}] -> END")]
    [InlineData("Text {/for} here.")]
    [InlineData("@requires \"Text {for gear in player:inventory}\" == \"text\"")]
    public void Inline_loop_directives_report_unbalanced_block_without_expression_errors(string content)
    {
        var result = Compile($"=== camp\n{content}\n-> END");

        var diagnostic = Assert.Single(result.Errors,
            item => item.Code == CompilerDiagnosticCodes.UnbalancedBlock);
        var directive = content.Contains("{/for}", StringComparison.Ordinal) ? "{/for}" : "{for";
        Assert.Equal(2, diagnostic.Location.Line);
        Assert.Equal(content.IndexOf(directive, StringComparison.Ordinal) + 1, diagnostic.Location.Column);
        Assert.DoesNotContain(result.Errors, diagnostic => diagnostic.Code == CompilerDiagnosticCodes.InvalidExpression);
    }

    [Theory]
    [InlineData("{ for gear in player:inventory }")]
    [InlineData("{ /for }")]
    [InlineData("{for }")]
    public void Inline_loop_directives_in_expression_strings_preserve_the_source_range(string directive)
    {
        const string prefix = "~ var:label = \"before ";
        var result = Compile($"=== camp\n{prefix}{directive}\"\n-> END", Manifest + "\nvars: {label: ''}");

        var diagnostic = Assert.Single(result.Errors);
        Assert.Equal(CompilerDiagnosticCodes.UnbalancedBlock, diagnostic.Code);
        Assert.Equal(new SourceLocation("main.tale", 2, prefix.Length + 1), diagnostic.Location);
        Assert.Equal(new SourceLocation("main.tale", 2, prefix.Length + directive.Length + 1),
            diagnostic.EndLocation);
    }

    [Fact]
    public void A_character_named_for_keeps_its_explicit_property_reference_meaning()
    {
        const string manifest = """
            game: {id: compatibility, title: Compatibility, start: camp}
            characters:
              player: {first-name: Ada}
              for: {first-name: For}
            """;
        var result = Compile("""
            === camp
            Character: {for:first-name}.
            -> END
            """, manifest);

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var scene = result.Story!.GetScene(new SceneId("camp"));
        var rendered = new TemplateRenderer().Render(CompilerTests.Templates(scene),
            GameState.CreateInitial(result.Story.World, 1)).ToPlainText();
        Assert.Equal("Character: For.", rendered);
    }

    [Fact]
    public void A_bare_for_expression_remains_outside_loop_block_classification()
    {
        const string manifest = """
            game: {id: compatibility, title: Compatibility, start: camp}
            characters:
              player: {first-name: Ada}
              for: {first-name: For}
            """;
        var result = Compile("=== camp\n{for}\n-> END", manifest);

        Assert.Contains(result.Errors, diagnostic =>
            diagnostic.Code == CompilerDiagnosticCodes.UnknownNameOrProperty);
        Assert.DoesNotContain(result.Errors, diagnostic => diagnostic.Code == CompilerDiagnosticCodes.InvalidLoop);
    }

    [Fact]
    public void Loop_keywords_and_the_declaration_name_have_compiler_classifications()
    {
        const string tale = """
            === camp
            {for gear in player:inventory}
            Body.
            {/for}
            """;

        var tokens = TalemarkClassifier.Classify("main.tale", tale);
        Assert.Contains(tokens, token => TextOf(tale, token) == "for" &&
            token.Kind == TalemarkClassificationKind.Keyword);
        Assert.Contains(tokens, token => TextOf(tale, token) == "in" &&
            token.Kind == TalemarkClassificationKind.Keyword);
        Assert.Contains(tokens, token => TextOf(tale, token) == "/for" &&
            token.Kind == TalemarkClassificationKind.Keyword);
        Assert.Contains(tokens, token => TextOf(tale, token) == "gear" &&
            token.Kind == TalemarkClassificationKind.Identifier &&
            token.Modifiers == TalemarkClassificationModifiers.Declaration);
        Assert.Contains(tokens, token => TextOf(tale, token) == "player" &&
            token.Kind == TalemarkClassificationKind.Namespace);
        Assert.Contains(tokens, token => TextOf(tale, token) == "inventory" &&
            token.Kind == TalemarkClassificationKind.Property);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Counted_loop_header_classifies_its_expression(bool named)
    {
        var tale = $$"""
            === camp
            {for {{(named ? "round in " : "")}}var:rounds + 1}
            Body.
            {/for}
            """;

        var tokens = TalemarkClassifier.Classify("main.tale", tale);

        Assert.Contains(tokens, token => TextOf(tale, token) == "var" &&
            token.Kind == TalemarkClassificationKind.Namespace);
        Assert.Contains(tokens, token => TextOf(tale, token) == "rounds" &&
            token.Kind == TalemarkClassificationKind.Identifier);
        Assert.Contains(tokens, token => TextOf(tale, token) == "+" &&
            token.Kind == TalemarkClassificationKind.Operator);
        Assert.Contains(tokens, token => TextOf(tale, token) == "1" &&
            token.Kind == TalemarkClassificationKind.Number);
        if (named)
        {
            Assert.Contains(tokens, token => TextOf(tale, token) == "round" &&
                token.Kind == TalemarkClassificationKind.Identifier &&
                token.Modifiers.HasFlag(TalemarkClassificationModifiers.Declaration));
            Assert.Contains(tokens, token => TextOf(tale, token) == "in" &&
                token.Kind == TalemarkClassificationKind.Keyword);
        }
    }

    private static string TextOf(string source, TalemarkClassification classification)
    {
        var start = classification.Range.Start;
        var end = classification.Range.End;
        return source.Split('\n')[start.Line - 1][(start.Column - 1)..(end.Column - 1)];
    }
}
