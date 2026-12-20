using Talewright.Core.Events;
using Talewright.Core.Identity;
using Talewright.Core.State;
using Talewright.Narrative.Rendering;
using Talewright.Narrative.Templates;
using Talewright.Talemark.Analysis;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Model;
using Talewright.Talemark.Parsing;

namespace Talewright.Talemark.Tests;

public sealed class FragmentInsertionTests
{
    private const string Manifest = """
        game: {id: fragments, title: Fragments, start: start}
        characters:
          player: {first-name: Ada}
          guide: {first-name: Bea}
        vars: {word: "Ada"}
        """;

    private static CompilationResult Compile(IReadOnlyDictionary<string, string> tales,
        IEnumerable<string>? images = null)
    {
        var files = new Dictionary<string, string>(tales, StringComparer.Ordinal)
        {
            [StorySource.ManifestFileName] = Manifest,
        };
        return StoryCompiler.Compile(new StorySource(files, images));
    }

    private static string Render(SceneDefinition scene, GameState state) =>
        new TemplateRenderer().Render(CompilerTests.Templates(scene), state).ToPlainText();

    [Fact]
    public void Cross_file_fragment_substitutions_remain_live()
    {
        var result = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = "=== start\nYou see {fragment greetings}\n-> END",
            ["parts.tale"] = "=== greetings\n@fragment\nHello, {var:word}.",
        });
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));

        var story = result.Story!;
        var state = GameState.CreateInitial(story.World, 1);
        Assert.Equal("You see Hello, Ada.", Render(story.GetScene(new("start")), state));
        state.Apply(new TextVariableChanged(new("word"), "Ada", "Bea"));
        Assert.Equal("You see Hello, Bea.", Render(story.GetScene(new("start")), state));
    }

    [Fact]
    public void Nested_and_repeated_fragment_uses_expand_in_order()
    {
        var result = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = """
                === start
                {fragment outer}
                -> END
                === outer
                @fragment
                ({fragment inner}, {fragment inner})
                === inner
                @fragment
                word
                """,
        });
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Equal("(word, word)", Render(result.Story!.GetScene(new("start")),
            GameState.CreateInitial(result.Story.World, 1)));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" meanwhile ")]
    public void Consecutive_multi_paragraph_uses_keep_their_boundaries_when_nested(string between)
    {
        var result = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = $$"""
                === start
                Before {fragment outer}{{between}}{fragment inner} after.
                -> END
                """,
            ["parts.tale"] = """
                === outer
                @fragment
                Start({fragment inner})end.
                === inner
                @fragment
                First {image("map.png", "A route")}.


                Second
                """,
        }, ["images/map.png"]);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var story = result.Story!;
        var scene = story.GetScene(new("start"));
        var blocks = new TemplateRenderer().Render(CompilerTests.Templates(scene),
            GameState.CreateInitial(story.World, 1)).Blocks;

        Assert.Equal(["Before Start(First .", "\n", "Second)end." + between, "First .", "\n", "Second after."],
            blocks.Select(block => block.ToPlainText()));
        Assert.Equal([6, 8, 9, 6, 8, 9], scene.Steps.OfType<ProseStep>().Select(step => step.Source.Start.Line));
        Assert.All(scene.Steps.OfType<ProseStep>(), step => Assert.Equal("parts.tale", step.Source.Start.File));
        Assert.IsType<RenderedBlankLine>(blocks[1]);
        Assert.IsType<RenderedBlankLine>(blocks[4]);
        foreach (var index in new[] { 0, 3 })
        {
            var paragraph = Assert.IsType<RenderedParagraph>(blocks[index]);
            Assert.Equal("A route", Assert.Single(paragraph.Inlines.OfType<RenderedMedia>()).AltText);
        }
    }

    [Fact]
    public void Empty_fragment_disappears_without_a_runtime_placeholder()
    {
        var result = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = "=== start\nleft{fragment empty}right\n-> END\n=== empty\n@fragment",
        });
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Equal("leftright", Render(result.Story!.GetScene(new("start")),
            GameState.CreateInitial(result.Story.World, 1)));
    }

    [Fact]
    public void Fragment_insertion_preserves_the_receiving_scene_for_scene_aliases()
    {
        var result = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = """
                === start
                {fragment visits}
                -> other
                === other
                -> END
                === visits
                @fragment
                {scene:player:visits}
                """,
        });
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));

        var story = result.Story!;
        var state = GameState.CreateInitial(story.World, 1);
        state.Apply(new SceneEntered(new("start")));
        state.Apply(new SceneEntered(new("start")));
        state.Apply(new SceneEntered(new("other")));
        Assert.Equal("2", Render(story.GetScene(new("start")), state));
    }

    [Fact]
    public void Fragment_uses_expand_in_speech_labels_and_shown_text()
    {
        var result = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = """
                === start
                @requires false, shown "Wait for {fragment greeting}"
                @choice-label Speak to {fragment greeting}
                {if true}
                A block says {fragment greeting}.
                {/if}
                > guide: {fragment greeting}
                * [Ask {fragment greeting}] (requires false, shown "Wait for {fragment greeting}") -> END
                === greeting
                @fragment
                Ada
                """,
        });
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var story = result.Story!;
        var scene = story.GetScene(new("start"));
        Assert.Equal("Wait for Ada", RenderedInline.ToPlainText(
            new TemplateRenderer().RenderInlines(scene.Shown!.Text!,
                GameState.CreateInitial(story.World, 1))));
        Assert.Equal("Speak to Ada", RenderedInline.ToPlainText(
            new TemplateRenderer().RenderInlines(scene.ChoiceLabel!, GameState.CreateInitial(story.World, 1))));
        Assert.Equal("Ask Ada", RenderedInline.ToPlainText(
            new TemplateRenderer().RenderInlines(scene.Choices.Single().Label!, GameState.CreateInitial(story.World, 1))));
        Assert.Equal("Wait for Ada", RenderedInline.ToPlainText(
            new TemplateRenderer().RenderInlines(scene.Choices.Single().Shown!.Text!,
                GameState.CreateInitial(story.World, 1))));
        Assert.Contains("Bea: Ada", Render(story.GetScene(new("start")), GameState.CreateInitial(story.World, 1)));
        Assert.Contains("A block says Ada.", Render(story.GetScene(new("start")),
            GameState.CreateInitial(story.World, 1)));
    }

    [Fact]
    public void Decorative_only_choice_label_from_fragment_reports_at_the_use()
    {
        var result = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = """
                === start
                * [{fragment ornament}] -> END
                === ornament
                @fragment
                {image("ornament.png")#decorative}
                """,
        }, ["images/ornament.png"]);

        var diagnostic = Assert.Single(result.Errors,
            item => item.Code == CompilerDiagnosticCodes.MissingAccessibleChoiceLabel);
        Assert.Equal(new SourceLocation("main.tale", 2, 4), diagnostic.Location);
    }

    [Fact]
    public void Fragment_uses_expand_inside_styled_and_conditional_text()
    {
        var result = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = """
                === start
                Before **hello {if true}{fragment greeting}{/if} there**
                -> END
                === greeting
                @fragment
                Hello
                """,
        });
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var paragraph = Assert.IsType<ParagraphTemplate>(
            Assert.Single(CompilerTests.Templates(result.Story!.GetScene(new("start")))));
        var styled = Assert.IsType<StyledTemplate>(paragraph.Inlines[1]);
        var conditional = Assert.IsType<ConditionalInlineTemplate>(styled.Children[1]);
        Assert.Equal("Hello", RenderedInline.ToPlainText(
            new TemplateRenderer().RenderInlines(conditional.Then, GameState.CreateInitial(result.Story.World, 1))));
    }

    [Fact]
    public void Fragment_alt_text_expands_but_rejects_images_and_formatting()
    {
        var valid = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = """
                === start
                {image("map.png", "A {fragment alt}")}
                -> END
                === alt
                @fragment
                map
                """,
        }, ["images/map.png"]);
        Assert.True(valid.Success, string.Join("\n", valid.Diagnostics));
        var image = Assert.IsType<MediaTemplate>(Assert.Single(Assert.IsType<ParagraphTemplate>(
            Assert.Single(CompilerTests.Templates(valid.Story!.GetScene(new("start"))))).Inlines));
        Assert.Equal("A map", RenderedInline.ToPlainText(
            new TemplateRenderer().RenderInlines(image.AltTemplate!, GameState.CreateInitial(valid.Story.World, 1))));

        foreach (var fragmentBody in new[] { "**bold**", """{image("map.png", "Nested")}""" })
        {
            var invalid = Compile(new Dictionary<string, string>
            {
                ["main.tale"] = $$"""
                    === start
                    {image("map.png", "{fragment alt}")}
                    -> END
                    === alt
                    @fragment
                    {{fragmentBody}}
                    """,
            }, ["images/map.png"]);
            var error = Assert.Single(invalid.Errors);
            Assert.Equal(CompilerDiagnosticCodes.InvalidFragmentUse, error.Code);
            Assert.Contains("must be empty or a single paragraph here", error.Message);
        }
    }

    [Theory]
    [InlineData("unknown", "Unknown fragment 'missing'.")]
    [InlineData("scene", "'ordinary' is a scene, not a fragment.")]
    public void Unknown_and_wrong_kind_references_point_at_the_fragment_name(string kind, string message)
    {
        var tale = kind == "unknown"
            ? "=== start\n{fragment missing}\n-> END"
            : "=== start\n{fragment ordinary}\n-> END\n=== ordinary\n-> END";
        var result = Compile(new Dictionary<string, string> { ["main.tale"] = tale });
        var error = Assert.Single(result.Errors);
        Assert.Equal(CompilerDiagnosticCodes.InvalidFragmentReference, error.Code);
        Assert.Equal(message, error.Message);
        Assert.Equal(11, error.Location.Column);
        Assert.Equal(error.Location.Offset(kind == "unknown" ? 7 : 8), error.EndLocation);
    }

    [Theory]
    [InlineData("""
        === start
        {fragment loop}
        -> END
        === loop
        @fragment
        {fragment loop}
        """, "TW1021")]
    [InlineData("""
        === start
        {fragment first}
        -> END
        === first
        @fragment
        {fragment second}
        === second
        @fragment
        {fragment first}
        """, "TW1021")]
    public void Cycles_are_rejected_even_when_the_cycle_is_unreferenced(string tale, string code)
    {
        var result = Compile(new Dictionary<string, string> { ["main.tale"] = tale });
        Assert.Contains(result.Errors, diagnostic => diagnostic.Code == code);
    }

    [Fact]
    public void Fragment_depth_64_succeeds_and_depth_65_reports_the_offending_use()
    {
        var atLimit = Compile(new Dictionary<string, string> { ["main.tale"] = FragmentChain(64) });
        Assert.True(atLimit.Success, string.Join("\n", atLimit.Diagnostics));

        var overLimit = Compile(new Dictionary<string, string> { ["main.tale"] = FragmentChain(65) });
        var error = Assert.Single(overLimit.Errors, diagnostic =>
            diagnostic.Code == CompilerDiagnosticCodes.FragmentDepthExceeded);
        Assert.Equal(new SourceLocation("main.tale", 195, 11), error.Location);
    }

    [Fact]
    public void Current_file_analysis_defers_fragment_graph_errors_to_whole_story_analysis()
    {
        var source = new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = Manifest,
            ["main.tale"] = """
                === start
                {fragment loop}
                -> END
                === loop
                @fragment
                Body.
                """,
        });
        var snapshot = StoryAnalyzer.Analyze(source);
        var edited = source.Files["main.tale"].Replace("Body.", "{fragment loop}", StringComparison.Ordinal);
        var files = source.Files.ToDictionary();
        files["main.tale"] = edited;
        var updatedSource = new StorySource(files);

        var wholeStory = StoryAnalyzer.Analyze(updatedSource);
        Assert.Contains(wholeStory.Diagnostics, diagnostic =>
            diagnostic.Code == CompilerDiagnosticCodes.FragmentCycle);

        var currentFile = StoryAnalyzer.AnalyzeCurrentFile(updatedSource, "main.tale",
            TaleSyntaxParser.Parse(edited), snapshot, CompilerOptions.Default, CancellationToken.None);
        Assert.DoesNotContain(currentFile.Diagnostics, diagnostic =>
            diagnostic.Code is CompilerDiagnosticCodes.FragmentCycle or CompilerDiagnosticCodes.FragmentDepthExceeded);
        Assert.Contains(currentFile.CompletionSitesAt(new SourceLocation("main.tale", 2, 11)),
            site => site.Text == "loop" && site.Kinds.Contains(AuthoringSymbolKind.Fragment));
    }

    [Fact]
    public void Unused_fragments_warn()
    {
        var unused = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = "=== start\n-> END\n=== spare\n@fragment\nUnused.",
        });
        var warning = Assert.Single(unused.Diagnostics, diagnostic =>
            diagnostic.Code == CompilerDiagnosticCodes.UnusedFragment &&
            diagnostic.Severity == DiagnosticSeverity.Warning);
        Assert.Equal(new SourceLocation("main.tale", 3, 5), warning.Location);
    }

    [Theory]
    [InlineData("* [{fragment multi}] -> END", 4, "multi")]
    [InlineData("@choice-label {fragment multi}", 15, "multi")]
    [InlineData("""{image("map.png", "{fragment multi}")}""", 20, "multi")]
    [InlineData("> guide: {fragment multi}", 10, "multi")]
    [InlineData("Before **{fragment multi}** after.", 10, "multi")]
    [InlineData("Before {if true}{fragment multi}{/if} after.", 17, "multi")]
    [InlineData("* [{fragment wrapper}] -> END", 4, "wrapper")]
    public void Multi_block_fragments_fail_at_the_inline_use(string line, int column, string fragment)
    {
        var result = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = $"=== start\n{line}" +
                (line.StartsWith('*') ? "" : "\n-> END"),
            ["parts.tale"] = """
                === wrapper
                @fragment
                {fragment multi}
                === multi
                @fragment
                First paragraph.

                Second paragraph.
                """,
        }, ["images/map.png"]);
        var error = Assert.Single(result.Errors);
        Assert.Equal(CompilerDiagnosticCodes.InvalidFragmentUse, error.Code);
        Assert.Equal($"Fragment '{fragment}' must be empty or a single paragraph here.", error.Message);
        Assert.Equal(new SourceLocation("main.tale", 2, column), error.Location);
        Assert.Equal(error.Location.Offset($"{{fragment {fragment}}}".Length), error.EndLocation);
    }

    [Fact]
    public void Scene_validation_checks_inserted_steps()
    {
        var result = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = "=== start\n* [Finish] -> END\n{fragment speech}",
            ["parts.tale"] = "=== speech\n@fragment\n> guide: Too late.",
        });

        var error = Assert.Single(result.Errors);
        Assert.Equal(CompilerDiagnosticCodes.StepAfterChoice, error.Code);
        Assert.Equal(new SourceLocation("parts.tale", 3, 1), error.Location);
    }

    [Fact]
    public void Fragment_use_syntax_is_classified_and_escapes_remain_literal()
    {
        const string tale = "=== start\n{fragment name}\n\\{fragment name}\n-> END";
        var classifications = TalemarkClassifier.Classify("main.tale", tale);
        Assert.Contains(classifications, token =>
            token.Kind == TalemarkClassificationKind.Keyword &&
            TextOf(tale, token) == "fragment");
        Assert.Contains(classifications, token =>
            token.Kind == TalemarkClassificationKind.Identifier &&
            TextOf(tale, token) == "name");
        Assert.Single(classifications, token => TextOf(tale, token) == "fragment");

        const string incomplete = "=== start\n{fragment unfinished";
        var partial = TalemarkClassifier.Classify("main.tale", incomplete);
        Assert.Contains(partial, token =>
            token.Kind == TalemarkClassificationKind.Keyword &&
            TextOf(incomplete, token) == "fragment");
        Assert.Contains(partial, token =>
            token.Kind == TalemarkClassificationKind.Identifier &&
            TextOf(incomplete, token) == "unfinished");
    }

    private static string TextOf(string source, TalemarkClassification classification)
    {
        var start = source.Split('\n').Take(classification.Range.Start.Line - 1).Sum(line => line.Length + 1)
            + classification.Range.Start.Column - 1;
        var length = classification.Range.End.Column - classification.Range.Start.Column;
        return source.Substring(start, length);
    }

    private static string FragmentChain(int fragmentCount)
    {
        var lines = new List<string> { "=== start", "{fragment fragment-0}", "-> END" };
        for (var index = 0; index < fragmentCount; index++)
        {
            lines.Add($"=== fragment-{index}");
            lines.Add("@fragment");
            lines.Add(index + 1 == fragmentCount
                ? "deep"
                : $"{{fragment fragment-{index + 1}}}");
        }

        return string.Join('\n', lines);
    }
}
