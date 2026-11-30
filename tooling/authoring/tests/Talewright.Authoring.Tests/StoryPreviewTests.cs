using Talewright.Core.Identity;
using Talewright.Core.Rulesets;
using Talewright.Core.State;
using Talewright.Narrative.Rendering;
using Talewright.Narrative.Templates;
using Talewright.Rulesets.Generic;
using Talewright.Talemark.Analysis;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Model;

namespace Talewright.Authoring.Tests;

public sealed class StoryPreviewTests
{
    private const string Manifest = """
        game:
          id: preview
          title: Preview
          start: start
          ruleset: rpg
        characters:
          player: {first-name: Mara, last-name: Burns, pronouns: she}
        vars: {weather: "sunny", coins: 3}
        items: {rope: Rope}
        """;

    [Fact]
    public void The_authors_passage_has_exact_transformed_previews_matching_gameplay()
    {
        const string passage = """
            The clerk writes **{player:name#upper}**, then carefully corrects the entry to
            {player:name}. The margin says: "{player:pronoun#capitalize} signed
            {player:pronoun:possessive-pronoun:determiner} own name; this copy is {player:pronoun:possessive-pronoun:independent}.
            Ask {player:pronoun:object} to check it {player:pronoun:reflexive}."
            """;
        var source = Source("=== start\n" + passage + "\n-> END");
        var analysis = StoryAnalyzer.Analyze(source);
        Assert.DoesNotContain(analysis.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var previews = StoryPreview.Get(analysis, "main.tale");
        Assert.Equal(["MARA BURNS", "Mara Burns", "She", "her", "hers", "her", "herself"],
            previews.Select(preview => preview.Value));
        var story = Assert.IsType<Talewright.Talemark.Model.StoryDefinition>(StoryCompiler.Compile(source).Story);
        var state = GameState.CreateInitial(story.World, 0);
        var renderer = new TemplateRenderer();
        foreach (var (substitution, preview) in analysis.Substitutions.Zip(previews))
        {
            var rendered = Assert.IsType<RenderedText>(Assert.Single(renderer.RenderInlines([substitution.Template], state)));
            Assert.Equal(rendered.Text, preview.Value);
            Assert.Contains("(default)", preview.PlainText);
            Assert.Contains("not current gameplay state", preview.PlainText);
        }
        Assert.Equal(new PreviewStep("#upper", "MARA BURNS"), previews[0].Steps[1]);
    }

    [Theory]
    [InlineData("true", "true", 1)]
    [InlineData("false", "false", 1)]
    [InlineData("friendly", "Friendly", 1)]
    [InlineData("hostile", "Hostile", 1)]
    [InlineData("0.995", "1", 2)]
    [InlineData("-0.995", "-1", 2)]
    [InlineData("true#upper", "TRUE", 1)]
    [InlineData("friendly#lower", "friendly", 1)]
    public void Constant_literals_preview_exact_rendered_values_and_hover(
        string expression, string expected, int talemarkVersion)
    {
        var manifest = Manifest.Replace(
            "  start: start",
            $"  start: start\n  talemark: {talemarkVersion}",
            StringComparison.Ordinal);
        var analysis = StoryAnalyzer.Analyze(Source("=== start\n{" + expression + "}\n-> END", manifest));
        Assert.Equal(talemarkVersion, analysis.TalemarkVersion);
        Assert.DoesNotContain(analysis.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var substitution = Assert.Single(analysis.Substitutions);
        var preview = Assert.Single(StoryPreview.Get(analysis, "main.tale"));
        Assert.Equal(expected, preview.Value);
        Assert.Null(preview.UnavailableReason);
        var rendered = Assert.IsType<RenderedText>(Assert.Single(new TemplateRenderer().RenderInlines(
            [substitution.Template], GameState.CreateInitial(analysis.World!, 0))));
        Assert.Equal(rendered.Text, preview.Value);
        Assert.Equal($"\"{expected}\"", StoryPreview.HintLabel(preview.Value!));
        var hover = Assert.IsType<AuthoringHover>(StoryHover.Get(analysis, new("main.tale", 2, 2)));
        Assert.Contains($"Result: \"{expected}\" (default)", hover.PlainText);
        Assert.DoesNotContain("Preview unavailable", hover.PlainText);
    }

    [Fact]
    public void Numeric_modifier_previews_use_exact_expression_results_and_match_gameplay()
    {
        var manifest = Manifest.Replace(
            "  start: start",
            "  start: start\n  talemark: 2",
            StringComparison.Ordinal);
        var analysis = StoryAnalyzer.Analyze(Source("""
            === start
            {0.6#round}
            {(var:coins / 2)#round-up}
            {0.6#round#one-many("one", "many")}
            -> END
            """, manifest));
        Assert.DoesNotContain(analysis.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        var previews = StoryPreview.Get(analysis, "main.tale");

        Assert.Equal(["1", "2", "one"], previews.Select(preview => preview.Value));
        Assert.Equal(["1", "2", "1"], previews.Select(preview => preview.Steps[0].Value));
        var state = GameState.CreateInitial(analysis.World!, 0);
        foreach (var (substitution, preview) in analysis.Substitutions.Zip(previews))
        {
            var rendered = Assert.IsType<RenderedText>(Assert.Single(
                new TemplateRenderer().RenderInlines([substitution.Template], state)));
            Assert.Equal(rendered.Text, preview.Value);
        }
    }

    [Fact]
    public void One_many_argument_preview_matches_rendering_and_does_not_run_custom_modifiers()
    {
        var manifest = Manifest.Replace("  start: start", "  start: start\n  talemark: 2", StringComparison.Ordinal);
        var source = Source("""
            === start
            {var:coins#one-many("one", "{player:first-name#lower}s")}
            -> END
            """, manifest);
        var analysis = StoryAnalyzer.Analyze(source);
        var preview = Assert.Single(StoryPreview.Get(analysis, "main.tale"));
        Assert.Equal("maras", preview.Value);
        var hover = Assert.IsType<AuthoringHover>(StoryHover.Get(analysis, new("main.tale", 2, 40)));
        Assert.Contains("first-name", hover.PlainText);

        var calls = 0;
        var options = new CompilerOptions
        {
            Modifiers = TextModifierRegistry.CreateDefault().Register(new DelegateTextModifier("lower", (_, _) =>
            {
                calls++;
                throw new InvalidOperationException("Must not execute");
            })),
        };
        var customAnalysis = StoryAnalyzer.Analyze(source, options);
        var customPreview = Assert.Single(StoryPreview.Get(customAnalysis, "main.tale"));
        Assert.Null(customPreview.Value);
        Assert.Contains("not executed", customPreview.UnavailableReason);
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData("""{"Hi {player:first-name#lower}"}""")]
    [InlineData("""{"Hi {"{player:first-name#lower}"}"}""")]
    public void Interpolated_expression_preview_never_runs_custom_modifiers(string expression)
    {
        var manifest = Manifest.Replace("  start: start", "  start: start\n  talemark: 2", StringComparison.Ordinal);
        var calls = 0;
        var options = new CompilerOptions
        {
            Modifiers = TextModifierRegistry.CreateDefault().Register(new DelegateTextModifier("lower", (_, _) =>
            {
                calls++;
                throw new InvalidOperationException("Must not execute");
            })),
        };
        var analysis = StoryAnalyzer.Analyze(Source("=== start\n" + expression + "\n-> END", manifest), options);
        Assert.DoesNotContain(analysis.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var preview = Assert.Single(StoryPreview.Get(analysis, "main.tale"));
        Assert.Null(preview.Value);
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData("player:inventory:sword")]
    [InlineData("item:sword")]
    public void Item_property_previews_match_declared_defaults_and_gameplay(string reference)
    {
        var manifest = Manifest.Replace("  start: start", "  start: start\n  talemark: 2")
            .Replace("items: {rope: Rope}", """
                items:
                  sword:
                    name: sword
                    sharpness: 1.25
                    material: iron
                    magical: false
                """);
        var analysis = StoryAnalyzer.Analyze(Source($$"""
            === start
            ~ var:implicit = 3
            {{{reference}}:sharpness}
            {{{reference}}:material#upper}
            {{{reference}}:magical}
            {{{reference}}:sharpness#round}
            {{{reference}}:sharpness#one-many("one", "many")}
            {{{reference}}:sharpness#round#one-many("one", "many")}
            {({{reference}}:sharpness + 1)#round-up}
            {({{reference}}:sharpness + var:implicit)#round}
            -> END
            """, manifest));
        Assert.DoesNotContain(analysis.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        var previews = StoryPreview.Get(analysis, "main.tale");
        Assert.Equal(["1.25", "IRON", "false", "1", "many", "one", "3", null],
            previews.Select(preview => preview.Value));
        Assert.Contains("gameplay state", previews[^1].UnavailableReason);
        var state = GameState.CreateInitial(analysis.World!, 0);
        foreach (var (substitution, preview) in analysis.Substitutions.Zip(previews).SkipLast(1))
        {
            var rendered = Assert.IsType<RenderedText>(Assert.Single(
                new TemplateRenderer().RenderInlines([substitution.Template], state)));
            Assert.Equal(rendered.Text, preview.Value);
        }
        var hover = Assert.IsType<AuthoringHover>(StoryHover.Get(analysis, new("main.tale", 3, 5)));
        Assert.Contains("Result: \"1.25\" (default)", hover.PlainText);
    }

    [Theory]
    [InlineData("she", "has", "her")]
    [InlineData("they", "have", "them")]
    public void Pronoun_agreement_and_builtin_chains_use_engine_implementations(string pronoun, string verb, string obj)
    {
        var source = Source("=== start\n{player:pronoun#one-many(\"has\", \"have\")} {player:pronoun:object#upper#lower}",
            Manifest.Replace("pronouns: she", "pronouns: " + pronoun));
        var previews = StoryPreview.Get(StoryAnalyzer.Analyze(source), "main.tale");
        Assert.Equal([verb, obj], previews.Select(preview => preview.Value));
        Assert.Equal(3, previews[1].Steps.Count);
    }

    [Fact]
    public void Hints_have_utf16_ranges_after_closing_braces_in_multiline_styled_speech_and_choices()
    {
        const string tale = "=== start\r\n🦑 **{player:name}** {player:\r\npronoun:object}\r\n> player: {player:name}\r\n* [{player:name}] -> END";
        var analysis = StoryAnalyzer.Analyze(Source(tale));
        var previews = StoryPreview.Get(analysis, "main.tale");
        Assert.Equal(4, previews.Count);
        Assert.Equal(new SourceLocation("main.tale", 2, 6), previews[0].Range.Start);
        Assert.Equal(new SourceLocation("main.tale", 2, 19), previews[0].Range.End);
        Assert.Equal(new SourceLocation("main.tale", 3, 16), previews[1].Range.End);
        var lines = tale.ReplaceLineEndings("\n").Split('\n');
        foreach (var preview in previews)
            Assert.Equal('}', lines[preview.Range.End.Line - 1][preview.Range.End.Column - 2]);
    }

    [Fact]
    public void Unknown_incomplete_escaped_and_commented_substitutions_have_no_hints()
    {
        var analysis = StoryAnalyzer.Analyze(Source("""
            === start
            // {player:name}
            \{player:name}
            {missing:name} {player:unknown} {player:name#unknown}
            {player:name
            """));
        Assert.Empty(StoryPreview.Get(analysis, "main.tale"));
    }

    [Fact]
    public void Gameplay_values_and_implicit_initialization_are_not_guessed()
    {
        var analysis = StoryAnalyzer.Analyze(Source("""
            === start
            ~ var:implicit = "later"; var:weather = "rainy"
            {var:weather} {var:coins} {item:rope} {var:implicit} {player:hp}
            """));
        var previews = StoryPreview.Get(analysis, "main.tale");
        Assert.Equal(["sunny", "3", "Rope", null, null], previews.Select(preview => preview.Value));
        Assert.All(previews.Skip(3), preview => Assert.Contains("gameplay state", preview.UnavailableReason));
    }

    [Fact]
    public void Item_variable_names_are_gameplay_dependent_but_fixed_item_names_have_previews()
    {
        var manifest = Manifest.Replace("  start: start", "  start: start\n  talemark: 2");
        var analysis = StoryAnalyzer.Analyze(Source("""
            === start
            ~ var:chosen = item:rope
            {var:chosen} {var:chosen#upper} {item:rope#upper}
            -> END
            """, manifest));
        Assert.DoesNotContain(analysis.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        var previews = StoryPreview.Get(analysis, "main.tale");
        Assert.Equal([null, null, "ROPE"], previews.Select(preview => preview.Value));
        Assert.All(previews.Take(2), preview =>
        {
            Assert.Empty(preview.Steps);
            Assert.Contains("gameplay state", preview.UnavailableReason);
        });
        Assert.Null(previews[2].UnavailableReason);
        var hover = Assert.IsType<AuthoringHover>(StoryHover.Get(analysis, new("main.tale", 3, 5)));
        Assert.Contains("Preview unavailable", hover.PlainText);
        Assert.Contains("no default example", hover.PlainText);
    }

    [Fact]
    public void Item_name_previews_keep_plural_and_uncountable_grammar_through_modifier_chains()
    {
        var manifest = Manifest.Replace("items: {rope: Rope}", """
            items:
              rope: Rope
              pants: {name: pants, name-agreement: plural}
              armor: {name: armor, uncountable: true}
            """);
        var source = Source("""
            === start
            {item:pants#that#capitalize} {item:pants#one-many("is", "are")} / {item:armor#upper#a#capitalize}
            -> END
            """, manifest);
        var analysis = StoryAnalyzer.Analyze(source);
        Assert.DoesNotContain(analysis.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var previews = StoryPreview.Get(analysis, "main.tale");
        Assert.Equal(["Those pants", "are", "Some ARMOR"], previews.Select(preview => preview.Value));
        var story = Assert.IsType<Talewright.Talemark.Model.StoryDefinition>(StoryCompiler.Compile(source).Story);
        var rendered = new TemplateRenderer().Render(story.GetScene(new("start")).Steps.OfType<ProseStep>().Select(step => step.Block),
            GameState.CreateInitial(story.World, 0)).ToPlainText();
        Assert.Contains("Those pants are / Some ARMOR", rendered);
    }

    [Fact]
    public void Numeric_one_many_hovers_show_the_selected_default_wording()
    {
        var analysis = StoryAnalyzer.Analyze(Source("""
            === start
            {player:inventory:rope:count#one-many("rope remains", "ropes remain")}
            {var:coins + 1#one-many("one", "many")}
            {player:hp#one-many("one", "many")}
            -> END
            """));
        Assert.DoesNotContain(analysis.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        var previews = StoryPreview.Get(analysis, "main.tale");
        Assert.Equal(["ropes remain", "many", "many"], previews.Select(preview => preview.Value));
        Assert.Equal(["0", "4", "10"], previews.Select(preview => preview.Steps[0].Value));
        var hover = Assert.IsType<AuthoringHover>(StoryHover.Get(analysis, new("main.tale", 2, 5)));
        Assert.Contains("Result: \"ropes remain\" (default)", hover.PlainText);
        Assert.Contains("Input: \"0\"", hover.PlainText);
        Assert.Contains("#one-many: \"ropes remain\"", hover.PlainText);
    }

    [Fact]
    public void Numeric_one_many_previews_include_standing_and_scene_visit_defaults()
    {
        var source = Source("""
            === start
            {faction:guild:standing#one-many("one", "many")}
            {scene:player:visits#one-many("one", "many")}
            {scene:player:visits + faction:guild:standing#one-many("one", "many")}
            -> END
            """, Manifest + "\nfactions:\n  guild: {name: Guild, standing: 1}\n");
        var analysis = StoryAnalyzer.Analyze(source);
        Assert.DoesNotContain(analysis.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        var previews = StoryPreview.Get(analysis, "main.tale");

        Assert.Equal(["one", "many", "one"], previews.Select(preview => preview.Value));
        Assert.Equal(["1", "0", "1"], previews.Select(preview => preview.Steps[0].Value));
        Assert.All(previews, preview => Assert.Null(preview.UnavailableReason));
    }

    [Fact]
    public async Task Unsaved_supporting_character_changes_and_close_update_defaults_without_mutating_sources()
    {
        var source = Source("=== start\n{player:name} {player:pronoun:object}", Manifest[..Manifest.IndexOf("characters:", StringComparison.Ordinal)]);
        var files = source.Files.ToDictionary();
        files["characters/player.talewright.yaml"] = "characters:\n  player: {first-name: Mara, pronouns: she}";
        var workspace = new StoryWorkspace(new(files));
        await workspace.AnalyzeAsync(TimeSpan.Zero);
        Assert.Equal("Mara", StoryPreview.Get(workspace.Current!, "main.tale")[0].Value);
        workspace.Open("characters/player.talewright.yaml", 1, "characters:\n  player: {first-name: Alex, pronouns: they}");
        await workspace.AnalyzeAsync(TimeSpan.Zero);
        Assert.Equal(["Alex", "them"], StoryPreview.Get(workspace.Current!, "main.tale").Select(preview => preview.Value));
        workspace.Close("characters/player.talewright.yaml");
        await workspace.AnalyzeAsync(TimeSpan.Zero);
        Assert.Equal(["Mara", "her"], StoryPreview.Get(workspace.Current!, "main.tale").Select(preview => preview.Value));
        Assert.Equal(source.Files["main.tale"], workspace.Current!.Source.Files["main.tale"]);
    }

    [Fact]
    public void Custom_modifiers_even_with_builtin_names_never_execute()
    {
        var calls = 0;
        var options = new CompilerOptions
        {
            Modifiers = TextModifierRegistry.CreateDefault().Register(new DelegateTextModifier("upper", (_, _) =>
            {
                calls++;
                throw new InvalidOperationException("Must not execute");
            })),
        };
        var source = Source("=== start\n{player:name#upper} {player:name#lower}");
        var analysis = StoryAnalyzer.Analyze(source, options);
        var previews = StoryPreview.Get(analysis, "main.tale");
        Assert.Null(previews[0].Value);
        Assert.Contains("not executed", previews[0].UnavailableReason);
        Assert.Equal("mara burns", previews[1].Value);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void Metadata_roundtrip_retains_only_proven_engine_builtins_and_old_metadata_stays_safe()
    {
        var source = Source("=== start\n{player:name#upper} {player:name#custom}");
        var options = new CompilerOptions
        {
            Modifiers = TextModifierRegistry.CreateDefault().Register(new DelegateTextModifier("custom", (_, _) =>
                throw new InvalidOperationException("Must not execute"))),
        };
        var metadata = AuthoringProjectMetadata.FromJson(AuthoringProjectMetadata.Export(options).ToJson());
        var previews = StoryPreview.Get(metadata.Analyze(source), "main.tale");
        Assert.Equal("MARA BURNS", previews[0].Value);
        Assert.Null(previews[1].Value);
        Assert.All(StoryPreview.Get((metadata with { BuiltInModifiers = [] }).Analyze(source), "main.tale"),
            preview => Assert.Null(preview.Value));
        Assert.Throws<InvalidDataException>(() => (metadata with { BuiltInModifiers = ["custom"] }).ToJson());
    }

    [Fact]
    public void Empty_whitespace_control_characters_and_long_results_are_visible_bounded_and_exact_on_hover()
    {
        foreach (var value in new[] { "", "  ", "a\nb\tc", new string('x', 100), new string('x', 35) + "🦑🦑" })
        {
            var hint = StoryPreview.HintLabel(value);
            Assert.InRange(hint.Length, 2, StoryPreview.MaximumHintLength);
            Assert.DoesNotContain('\n', hint);
            Assert.DoesNotContain('\t', hint);
            for (var index = 0; index < hint.Length; index++)
                if (char.IsHighSurrogate(hint[index]))
                    Assert.True(index + 1 < hint.Length && char.IsLowSurrogate(hint[index + 1]));
        }
        var analysis = StoryAnalyzer.Analyze(Source("=== start\n{var:weather}", Manifest.Replace("\"sunny\"", "\"\"")));
        var preview = Assert.Single(StoryPreview.Get(analysis, "main.tale"));
        Assert.Equal("", preview.Value);
        Assert.Equal("\"\"", StoryPreview.HintLabel(preview.Value!));
    }

    [Fact]
    public void Character_hover_is_a_default_card_and_expression_hover_keeps_existing_help()
    {
        var analysis = StoryAnalyzer.Analyze(Source("=== start\n> player: {player:pronoun:object#capitalize}"));
        var character = Assert.IsType<AuthoringHover>(StoryHover.Get(analysis, new("main.tale", 2, 4)));
        Assert.Contains("Name (default): \"Mara Burns\"", character.PlainText);
        Assert.Contains("Independent possessive: \"hers\"", character.PlainText);
        var hover = Assert.IsType<AuthoringHover>(StoryHover.Get(analysis, new("main.tale", 2, 34)));
        Assert.Contains("Result: \"Her\" (default)", hover.PlainText);
        Assert.Contains("#capitalize: \"Her\"", hover.PlainText);
        Assert.Contains("Declared at", character.PlainText);
    }

    [Fact]
    public void Hidden_stat_values_are_withheld_from_preview_and_hover()
    {
        var manifest = Manifest.Replace("  ruleset: rpg",
            "  ruleset: rpg\n  character-sheet:\n    stats:\n      str: false");
        var analysis = StoryAnalyzer.Analyze(Source("=== start\n{player:str}\n-> END", manifest));

        var preview = Assert.Single(StoryPreview.Get(analysis, "main.tale"));
        Assert.Null(preview.Value);
        Assert.Contains("hidden from the player", preview.UnavailableReason);
        var hover = Assert.IsType<AuthoringHover>(StoryHover.Get(analysis, new("main.tale", 2, 10)));
        Assert.Contains("hidden from the player", hover.PlainText);
        Assert.DoesNotContain("Input:", hover.PlainText);
    }

    [Fact]
    public void Current_file_analysis_does_not_disclose_stats_without_visibility_context()
    {
        var manifest = Manifest.Replace("  ruleset: rpg",
            "  ruleset: rpg\n  character-sheet:\n    stats:\n      str: false");
        var tale = "=== start\n{player:str#one-many(\"one\", \"many\")}\n-> END";
        var source = Source(tale, manifest);
        var workspace = new StoryWorkspace(source);
        var initial = workspace.AnalyzeCurrentFile("main.tale", tale, null, CancellationToken.None);
        Assert.All(StoryPreview.Get(initial, "main.tale"), preview => Assert.Null(preview.Value));
        var snapshot = StoryAnalyzer.Analyze(source);
        var analysis = workspace.AnalyzeCurrentFile("main.tale", tale, snapshot, CancellationToken.None);

        Assert.Null(analysis.Story);
        var preview = Assert.Single(StoryPreview.Get(analysis, "main.tale"));
        Assert.Null(preview.Value);
        var hover = Assert.IsType<AuthoringHover>(StoryHover.Get(analysis, new("main.tale", 2, 10)));
        Assert.DoesNotContain("Input:", hover.PlainText);
        Assert.DoesNotContain("Default:", hover.PlainText);
    }

    [Fact]
    public void Current_file_analysis_inherits_the_snapshot_talemark_version()
    {
        var manifest = Manifest.Replace("  start: start", "  start: start\n  talemark: 2");
        var tale = "=== start\n@requires .25 == 0.25\n-> END";
        var source = Source(tale, manifest);
        var snapshot = StoryAnalyzer.Analyze(source);
        var workspace = new StoryWorkspace(source);

        var analysis = workspace.AnalyzeCurrentFile("main.tale", tale, snapshot, CancellationToken.None);

        Assert.Equal(2, snapshot.TalemarkVersion);
        Assert.Equal(2, analysis.TalemarkVersion);
        Assert.DoesNotContain(analysis.Diagnostics,
            diagnostic => diagnostic.Code == "TW1001" && diagnostic.Message.Contains("Unexpected ."));
    }

    [Fact]
    public void Metadata_predicate_visibility_does_not_execute_project_code_during_analysis_or_hover()
    {
        var manifest = Manifest.Replace("  ruleset: rpg",
            "  ruleset: rpg\n  character-sheet:\n    stats:\n      str: \"not @Ready\"\n  creation:\n    stats:\n      str: [8, 12]");
        var source = Source("=== start\n{player:str#one-many(\"one\", \"many\")}\n~ player:str += 1\n-> END", manifest);
        var metadata = AuthoringProjectMetadata.Export(CompilerOptions.Default) with { Predicates = ["Ready"] };

        var analysis = metadata.Analyze(source);
        Assert.NotNull(analysis.Story);
        var preview = Assert.Single(StoryPreview.Get(analysis, "main.tale"));
        Assert.Null(preview.Value);
        var hover = Assert.IsType<AuthoringHover>(StoryHover.Get(analysis, new("main.tale", 2, 10)));
        Assert.DoesNotContain("Input:", hover.PlainText);
        Assert.DoesNotContain("Default:", hover.PlainText);
        var statHover = Assert.IsType<AuthoringHover>(StoryHover.Get(analysis, new("main.tale", 3, 11)));
        Assert.DoesNotContain("Default:", statHover.PlainText);
        Assert.DoesNotContain("Starting values:", statHover.PlainText);
    }

    [Theory]
    [InlineData(true, "many")]
    [InlineData(false, null)]
    public void Built_in_flag_visibility_is_evaluated_when_context_is_available(bool revealed, string? expected)
    {
        var manifest = Manifest.Replace("  ruleset: rpg",
            $"  ruleset: rpg\n  character-sheet:\n    stats:\n      str: flag:revealed") +
            $"\nflags: {{ revealed: {revealed.ToString().ToLowerInvariant()} }}";
        var analysis = StoryAnalyzer.Analyze(Source(
            "=== start\n{player:str#one-many(\"one\", \"many\")}\n-> END", manifest));

        Assert.Equal(expected, Assert.Single(StoryPreview.Get(analysis, "main.tale")).Value);
    }

    [Theory]
    [InlineData("player:inventory:sword:sharpness >= 5", true)]
    [InlineData("player:inventory:sword:sharpness > 5", false)]
    [InlineData("player:inventory:sword:material == \"iron\"", true)]
    [InlineData("player:inventory:sword:magical", false)]
    [InlineData("not player:inventory:sword:magical", true)]
    [InlineData("item:sword:sharpness >= 5", true)]
    [InlineData("item:sword:material == \"wood\"", false)]
    [InlineData("not item:sword:magical", true)]
    public void Held_item_property_visibility_matches_gameplay_for_previews_and_stat_hover(
        string condition, bool visible)
    {
        var manifest = Manifest.Replace("  start: start", "  start: start\n  talemark: 2")
            .Replace("  ruleset: rpg",
                $"  ruleset: rpg\n  character-sheet:\n    stats:\n      str: '{condition}'")
            .Replace("items: {rope: Rope}", """
                items:
                  sword:
                    name: sword
                    sharpness: 5
                    material: iron
                    magical: false
                """);
        var analysis = StoryAnalyzer.Analyze(Source(
            "=== start\n{player:str#one-many(\"one\", \"many\")}\n~ player:str += 1\n-> END", manifest));
        Assert.DoesNotContain(analysis.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var story = Assert.IsType<StoryDefinition>(analysis.Story);
        var state = GameState.CreateInitial(story.World, 0);
        Assert.Equal(visible, story.IsStatVisible(new StatId("str"), state));

        var preview = Assert.Single(StoryPreview.Get(analysis, "main.tale"));
        Assert.Equal(visible ? "many" : null, preview.Value);
        var statHover = Assert.IsType<AuthoringHover>(StoryHover.Get(analysis, new("main.tale", 3, 11)));
        Assert.Equal(visible, statHover.PlainText.Contains("Default:", StringComparison.Ordinal));
    }

    [Fact]
    public void Visibility_and_previews_do_not_evaluate_project_stat_modifiers()
    {
        var ruleset = GenericRuleset.Create().ToBuilder("custom").AddModifier(new ThrowingStatModifier()).Build();
        var options = new CompilerOptions
        {
            Rulesets = new Dictionary<string, Func<Ruleset>>(CompilerOptions.DefaultRulesets())
            {
                ["custom"] = () => ruleset,
            },
        };
        var manifest = Manifest.Replace("  ruleset: rpg",
            "  ruleset: custom\n  character-sheet:\n    stats:\n      str: player:dex >= 10");
        var analysis = StoryAnalyzer.Analyze(Source(
            "=== start\n{player:str#one-many(\"one\", \"many\")}\n-> END", manifest), options);

        Assert.NotNull(analysis.Story);
        Assert.Null(Assert.Single(StoryPreview.Get(analysis, "main.tale")).Value);
        var hover = Assert.IsType<AuthoringHover>(StoryHover.Get(analysis, new("main.tale", 2, 10)));
        Assert.DoesNotContain("Input:", hover.PlainText);
        Assert.DoesNotContain("Default:", hover.PlainText);

        var metadataAnalysis = AuthoringProjectMetadata.Export(options).Analyze(Source(
            "=== start\n{player:str#one-many(\"one\", \"many\")}\n-> END", manifest));
        Assert.NotNull(metadataAnalysis.Story);
        Assert.Null(Assert.Single(StoryPreview.Get(metadataAnalysis, "main.tale")).Value);
    }

    private sealed class ThrowingStatModifier : IStatModifier
    {
        public int GetModifier(IGameStateView state, EntityId character, StatId stat) =>
            throw new InvalidOperationException("Authoring must not execute project stat modifiers.");
    }

    private static StorySource Source(string tale, string manifest = Manifest) => new(new Dictionary<string, string>
    {
        [StorySource.ManifestFileName] = manifest, ["main.tale"] = tale,
    });
}
