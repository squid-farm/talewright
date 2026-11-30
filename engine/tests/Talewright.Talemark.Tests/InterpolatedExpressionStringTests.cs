using Talewright.Core.Identity;
using Talewright.Core.State;
using Talewright.Narrative.Grammar;
using Talewright.Narrative.Rendering;
using Talewright.Rules.Effects;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Model;

namespace Talewright.Talemark.Tests;

public sealed class InterpolatedExpressionStringTests
{
    private const string Manifest = """
        game:
          id: interpolated-expression-strings
          title: Interpolated expression strings
          start: start
          talemark: 2
        characters:
          player: { first-name: Ada }
        items:
          m16: { name: M16 }
          fire-pit: { name: Fire pit, stones-required: 3 }
          stone: { name: Stone }
        vars:
          bullets: 3
          label: ""
          display: ""
        """;

    [Fact]
    public void Interpolates_expression_strings_and_one_many_arguments_with_nested_quotes()
    {
        var result = Compile("""
            === start
            ~ give player m16
            ~ give player fire-pit
            ~ var:label = "M16 ({var:bullets} {var:bullets#one-many("bullet", "bullets")})"
            ~ player:inventory:m16:name = "M16 ({var:bullets} {var:bullets#one-many("bullet", "bullets")})"
            ~ var:display = "{player:inventory:fire-pit:stones-required} {player:inventory:fire-pit:stones-required#one-many("{item:stone#lower}", "{item:stone#lower}s")}"
            ~ var:bullets = 1
            ~ var:label = "M16 ({var:bullets} {var:bullets#one-many("bullet", "bullets")})"
            ~ player:inventory:m16:name = "M16 ({var:bullets} {var:bullets#one-many("bullet", "bullets")})"
            ~ player:inventory:fire-pit:stones-required = 1
            ~ var:display = "{player:inventory:fire-pit:stones-required} {player:inventory:fire-pit:stones-required#one-many("{item:stone#lower}", "{item:stone#lower}s")}"
            {player:inventory:m16:name}
            {var:display}
            {var:bullets} {var:bullets#one-many("{item:stone#lower}", "{item:stone#lower}s")}
            {if var:label == "M16 ({var:bullets} {var:bullets#one-many("bullet", "bullets")})"}Verified.{/if}
            -> END
            """);

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var story = result.Story!;
        var scene = story.GetScene(new("start"));
        var log = new EventLog(story.World, 1);
        var renderer = Renderer(story);
        var batches = scene.Steps.OfType<EffectStep>().ToArray();

        foreach (var batch in batches.Take(5))
            EffectExecutor.ExecuteAll(batch.Effects, log, story.Predicates,
                resolveSkillCheck: null, observeExpression: null, renderPlainText: renderer.RenderPlainText);

        Assert.Equal("M16 (3 bullets)", log.State.GetItemName(EntityId.Player, new("m16")));
        Assert.Equal("3 stones", log.State.GetTextVariable(new("display")));

        foreach (var batch in batches.Skip(5))
            EffectExecutor.ExecuteAll(batch.Effects, log, story.Predicates,
                resolveSkillCheck: null, observeExpression: null, renderPlainText: renderer.RenderPlainText);

        Assert.Equal("M16 (1 bullet)", log.State.GetItemName(EntityId.Player, new("m16")));
        Assert.Equal("1 stone", log.State.GetTextVariable(new("display")));
        var rendered = renderer.Render(CompilerTests.Templates(scene), log.State).ToPlainText();
        Assert.Contains("M16 (1 bullet)\n1 stone\n1 stone", rendered);
        Assert.Contains("Verified.", rendered);
    }

    [Fact]
    public void Talemark_one_keeps_expression_strings_and_one_many_arguments_literal()
    {
        var manifest = Manifest.Replace("talemark: 2", "talemark: 1", StringComparison.Ordinal);
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = manifest,
            ["main.tale"] = """
                === start
                ~ var:label = "{var:bullets}"
                {var:label}
                {var:bullets#one-many("{item:stone#lower}", "{item:stone#lower}s")}
                -> END
                """,
        }));

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var story = result.Story!;
        var log = new EventLog(story.World, 1);
        foreach (var batch in story.GetScene(new("start")).Steps.OfType<EffectStep>())
            EffectExecutor.ExecuteAll(batch.Effects, log, story.Predicates);

        Assert.Equal("{var:bullets}", log.State.GetTextVariable(new("label")));
        Assert.Equal("{var:bullets}\n{item:stone#lower}s",
            Renderer(story)
                .Render(CompilerTests.Templates(story.GetScene(new("start"))), log.State).ToPlainText());
    }

    [Fact]
    public void Talemark_two_brace_escapes_remain_literal_text()
    {
        var result = Compile(@"=== start
            ~ var:label = ""\{literal\}""
            -> END");

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var story = result.Story!;
        var log = new EventLog(story.World, 1);
        var renderer = Renderer(story);
        foreach (var batch in story.GetScene(new("start")).Steps.OfType<EffectStep>())
            EffectExecutor.ExecuteAll(batch.Effects, log, story.Predicates,
                resolveSkillCheck: null, observeExpression: null, renderPlainText: renderer.RenderPlainText);

        Assert.Equal("{literal}", log.State.GetTextVariable(new("label")));
    }

    [Fact]
    public void Image_paths_remain_literal_even_with_unmatched_braces()
    {
        var result = Compile("""
            === start
            {image("{guide", "Alt")}
            -> END
            """);
        Assert.Contains(result.Errors, diagnostic => diagnostic.Code == "TW2012" &&
            diagnostic.Message.Contains("{guide", StringComparison.Ordinal));
    }

    [Fact]
    public void Talemark_one_does_not_accept_brace_escapes_in_expression_strings_or_arguments()
    {
        var manifest = Manifest.Replace("talemark: 2", "talemark: 1", StringComparison.Ordinal);
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = manifest,
            ["main.tale"] = """
                === start
                ~ var:label = "\{literal\}"
                {var:bullets#one-many("\{literal\}", "plural")}
                -> END
                """,
        }));

        Assert.False(result.Success);
        Assert.Contains(result.Errors, diagnostic => diagnostic.Code == "TW1001");
        Assert.Contains(result.Errors, diagnostic => diagnostic.Code == "TW2006");
    }

    [Theory]
    [InlineData("""~ var:label = "before {var:bullets" """, "TW1004")]
    [InlineData("""~ var:label = "{var:bullets#bold}" """, "TW2006")]
    [InlineData("""~ var:label = "{image("path.png")}" """, "TW2006")]
    public void Invalid_plain_text_interpolation_is_diagnosed(string effect, string expectedCode)
    {
        var result = Compile("=== start\n" + effect + "\n-> END");

        Assert.False(result.Success);
        Assert.Contains(result.Errors, diagnostic => diagnostic.Code == expectedCode);
        if (expectedCode == "TW1004")
            Assert.Contains(result.Errors, diagnostic => diagnostic.Location ==
                new SourceLocation("main.tale", 2, effect.IndexOf('{') + 1));
    }

    [Fact]
    public void Excessive_interpolation_nesting_reports_the_nesting_limit()
    {
        var nested = "{" + new string('(', 258) + "var:bullets" + new string(')', 258) + "}";
        var result = Compile($"=== start\n~ var:label = \"{nested}\"\n-> END");

        Assert.False(result.Success);
        Assert.Contains(result.Errors, diagnostic => diagnostic.Code == "TW1016");
    }

    [Fact]
    public void Excessive_nested_string_interpolation_reports_the_nesting_limit()
    {
        var nested = "text";
        for (var index = 0; index < 260; index++)
            nested = "{\"" + nested + "\"}";
        var result = Compile($"=== start\n~ var:label = \"{nested}\"\n-> END");
        Assert.False(result.Success);
        Assert.Contains(result.Errors, diagnostic => diagnostic.Code == "TW1016");
    }

    private static CompilationResult Compile(string tale) =>
        StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = Manifest,
            ["main.tale"] = tale,
        }));

    private static TemplateRenderer Renderer(StoryDefinition story) =>
        new(EnglishGrammar.Instance, story.Predicates, story.Modifiers);
}
