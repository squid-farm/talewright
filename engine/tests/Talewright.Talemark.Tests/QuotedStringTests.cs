using Talewright.Core.State;
using Talewright.Narrative.Rendering;
using Talewright.Narrative.Templates;
using Talewright.Rules.Effects;
using Talewright.Rules.Expressions;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Model;

namespace Talewright.Talemark.Tests;

public class QuotedStringTests
{
    private const string Value = "say \"hi\" \\ {x}, # ] ) ;";
    private const string Encoded = "\"say \\\"hi\\\" \\\\ {x}, # ] ) ;\"";
    private const string Manifest = """
        game: { id: strings, title: Strings, start: a }
        characters:
          player: { first-name: Ada, pronouns: she }
        vars: { word: "" }
        flags: [ready]
        """;

    private static CompilationResult Compile(string body) =>
        StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            ["story.talewright.yaml"] = Manifest,
            ["main.tale"] = "=== a\n" + body,
        }));

    [Fact]
    public void Every_enclosing_context_respects_strings_and_values_are_decoded_once()
    {
        var result = Compile($$"""
            @requires {{Encoded}} == {{Encoded}}
            ~ var:word = {{Encoded}}
            {if (var:word == {{Encoded}})}
            {var:word}
            {/if}
            {if var:word != ""}{({{Encoded}})#capitalize}{/if}
            {player:pronoun#one-many({{Encoded}}, "other")#capitalize}
            * [{({{Encoded}})}] (requires (var:word == {{Encoded}})) { var:word = {{Encoded}}; set flag:ready } -> END
            """);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var story = result.Story!;
        var scene = story.Scenes[0];
        var log = new EventLog(story.World, 1);
        foreach (var batch in scene.Steps.OfType<EffectStep>())
            EffectExecutor.ExecuteAll(batch.Effects, log, story.Predicates);
        Assert.Equal(Value, log.State.GetTextVariable(new("word")));
        var renderer = new TemplateRenderer();
        var text = renderer.Render(CompilerTests.Templates(scene), log.State).ToPlainText();
        Assert.Contains(Value, text);
        Assert.Equal(2, text.Split("Say \"hi\" \\ {x}, # ] ) ;").Length - 1);
        var choice = Assert.Single(scene.Steps.OfType<ChoiceStep>()).Choice;
        Assert.True(ExpressionEvaluator.IsTrue(choice.Requires!, EvaluationContext.For(log.State)));
        Assert.NotNull(choice.Label);
        Assert.Equal(Value, Assert.IsType<RenderedText>(Assert.Single(renderer.RenderInlines(choice.Label, log.State))).Text);
        EffectExecutor.ExecuteAll(choice.Effects, log, story.Predicates);
        Assert.Equal(Value, log.State.GetTextVariable(new("word")));
    }

    [Fact]
    public void Talemark_two_expression_strings_remain_literal_before_expression_interpolation()
    {
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            ["story.talewright.yaml"] = Manifest.Replace("start: a }", "start: a, talemark: 2 }",
                StringComparison.Ordinal),
            ["main.tale"] = """
                === a
                @requires "{literal" == "{literal"
                ~ var:word = "{literal"
                {if var:word == "{literal"}yes{/if}
                * [Go] (requires var:word == "{literal") { var:word = "{other" } -> END
                """,
        }));

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var story = result.Story!;
        var scene = story.Scenes[0];
        var log = new EventLog(story.World, 1);
        foreach (var batch in scene.Steps.OfType<EffectStep>())
            EffectExecutor.ExecuteAll(batch.Effects, log, story.Predicates);
        Assert.Equal("{literal", log.State.GetTextVariable(new("word")));
        var choice = Assert.Single(scene.Steps.OfType<ChoiceStep>()).Choice;
        Assert.True(ExpressionEvaluator.IsTrue(choice.Requires!, EvaluationContext.For(log.State)));
        EffectExecutor.ExecuteAll(choice.Effects, log, story.Predicates);
        Assert.Equal("{other", log.State.GetTextVariable(new("word")));
    }

    [Theory]
    [InlineData(1, "1 stone")]
    [InlineData(3, "3 stones")]
    public void Talemark_two_one_many_arguments_interpolate_plain_text(int count, string expected)
    {
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            ["story.talewright.yaml"] = """
                game: { id: strings, title: Strings, start: a, talemark: 2 }
                characters: { player: { first-name: Ada } }
                items: { stone: { name: Stone } }
                vars: { count: 0 }
                """,
            ["main.tale"] = $$"""
                === a
                ~ var:count = {{count}}
                {var:count} {var:count#one-many("{item:stone#lower}", "{item:stone#lower}s")}
                -> END
                """,
        }));

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var story = result.Story!;
        var scene = story.Scenes[0];
        var log = new EventLog(story.World, 1);
        foreach (var batch in scene.Steps.OfType<EffectStep>())
            EffectExecutor.ExecuteAll(batch.Effects, log, story.Predicates);
        Assert.Equal(expected, new TemplateRenderer().Render(CompilerTests.Templates(scene), log.State).ToPlainText());
    }

    [Theory]
    [InlineData("""{3#one-many("{player:first-name}", "{player:first-name}s")}""", "Adas")]
    [InlineData("""{3#one-many("one", "{3#one-many("one", "many")}")}""", "many")]
    [InlineData("""{3#one-many("one", "\{literal\}")}""", "{literal}")]
    [InlineData("""{3#one-many("one", " a {player:first-name} b ")}""", " a Ada b ")]
    [InlineData("""{3#one-many("one", "{"{literal"}")}""", "{literal")]
    public void One_many_arguments_support_nested_substitutions_and_literal_braces(string text, string expected)
    {
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            ["story.talewright.yaml"] = Manifest.Replace("start: a }", "start: a, talemark: 2 }",
                StringComparison.Ordinal),
            ["main.tale"] = $"=== a\n{text}\n-> END",
        }));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var story = result.Story!;
        var state = new EventLog(story.World, 1).State;
        Assert.Equal(expected, new TemplateRenderer().Render(CompilerTests.Templates(story.Scenes[0]), state).ToPlainText());
    }

    [Theory]
    [InlineData("""{3#one-many("one", "{player:first-name#bold}")}""", "TW2006")]
    [InlineData("""{3#one-many("one", "{image("test.png")}")}""", "TW2006")]
    public void One_many_arguments_reject_non_plain_text(string text, string code)
    {
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            ["story.talewright.yaml"] = Manifest.Replace("start: a }", "start: a, talemark: 2 }",
                StringComparison.Ordinal),
            ["main.tale"] = $"=== a\n{text}\n-> END",
        }));
        Assert.False(result.Success);
        Assert.Contains(result.Errors, diagnostic => diagnostic.Code == code);
    }

    [Fact]
    public void Talemark_one_one_many_arguments_remain_literal()
    {
        var result = Compile("""{player:pronoun#one-many("{player:first-name}", "other")}""" + "\n-> END");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var story = result.Story!;
        var state = new EventLog(story.World, 1).State;
        Assert.Equal("{player:first-name}",
            new TemplateRenderer().Render(CompilerTests.Templates(story.Scenes[0]), state).ToPlainText());
    }

    [Theory]
    [InlineData("""{3#one-many("one", "{player:first-name")}""", "TW1004")]
    [InlineData("""{3#one-many("one", "\q")}""", "TW2006")]
    public void One_many_argument_errors_identify_the_authored_location(string text, string code)
    {
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            ["story.talewright.yaml"] = Manifest.Replace("start: a }", "start: a, talemark: 2 }",
                StringComparison.Ordinal),
            ["main.tale"] = $"=== a\n{text}\n-> END",
        }));
        Assert.False(result.Success);
        var errorColumn = text.IndexOf(code == "TW1004" ? "{player" : "\\q", StringComparison.Ordinal) + 1;
        Assert.Contains(result.Errors, diagnostic => diagnostic.Code == code &&
            diagnostic.Location.Line == 2 && diagnostic.Location.Column == errorColumn);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void One_many_argument_nesting_is_bounded(bool choice)
    {
        var nested = "text";
        for (var index = 0; index < 260; index++)
            nested = "{3#one-many(\"one\", \"" + nested + "\")}";
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            ["story.talewright.yaml"] = Manifest.Replace("start: a }", "start: a, talemark: 2 }",
                StringComparison.Ordinal),
            ["main.tale"] = choice ? $"=== a\n* [{nested}] -> END" : $"=== a\n{nested}\n-> END",
        }));
        Assert.False(result.Success);
        Assert.Contains(result.Errors, diagnostic => diagnostic.Code == "TW1016");
    }

    [Theory]
    [InlineData("@requires \"bad\\q\" == \"\"", "TW1001")]
    [InlineData("""~ var:word = "bad\q" """, "TW1001")]
    [InlineData("""~ var:implicit = "bad\q" """, "TW1001")]
    [InlineData("""{"bad\q"}""", "TW1001")]
    [InlineData("""{if "bad\q" == ""}yes{/if}""", "TW1001")]
    [InlineData("""{player:pronoun#one-many("bad\q", "ok")}""", "TW2006")]
    [InlineData("""{player:pronoun#one-many("ok", "bad\q")}""", "TW2006")]
    [InlineData("""* [{"bad\q"}] -> END""", "TW1001")]
    [InlineData("""* [Go] (requires "bad\q" == "") -> END""", "TW1001")]
    [InlineData("""* [Go] { var:word = "bad\q" } -> END""", "TW1001")]
    public void Invalid_escapes_report_the_authored_backslash(string line, string code)
    {
        var result = Compile(line + (line.StartsWith('*') ? "" : "\n-> END"));
        Assert.False(result.Success);
        Assert.Contains(result.Errors, diagnostic => diagnostic.Code == code &&
            diagnostic.Message.Contains("Unknown string escape") &&
            diagnostic.Location.Line == 2 && diagnostic.Location.Column == line.IndexOf('\\') + 1);
    }

    [Fact]
    public void Invalid_escape_diagnostic_names_valid_spellings()
    {
        var result = Compile("""~ var:word = "bad\q" """ + "\n-> END");
        var error = Assert.Single(result.Errors, diagnostic => diagnostic.Code == "TW1001");

        Assert.Equal("""Unknown string escape. Use '\"' for a quote or '\\' for a backslash.""", error.Message);
    }

    [Theory]
    [InlineData("~ var:word = \"unfinished")]
    [InlineData("{\"unfinished}")]
    [InlineData("* [{\"unfinished}] -> END")]
    [InlineData("* [Go] (requires \"unfinished) -> END")]
    [InlineData("* [Go] { var:word = \"unfinished } -> END")]
    public void Unclosed_strings_report_the_opening_quote(string line)
    {
        var result = Compile(line);
        Assert.False(result.Success);
        Assert.Contains(result.Errors, diagnostic => diagnostic.Code == "TW1001" &&
            diagnostic.Message.Contains("closing double quote") &&
            diagnostic.Location.Line == 2 && diagnostic.Location.Column == line.IndexOf('"') + 1);
    }

    [Theory]
    [InlineData("\\")]
    [InlineData("\\n\"")]
    [InlineData("\\u0041\"")]
    public void Trailing_and_unsupported_escapes_do_not_succeed(string suffix)
    {
        var result = Compile("~ var:word = \"bad" + suffix);
        Assert.False(result.Success);
        Assert.Contains(result.Errors, diagnostic => diagnostic.Code == "TW1001" &&
            diagnostic.Location.Line == 2 && diagnostic.Location.Column == 18);
    }

    [Theory]
    [InlineData("{(\n  \"bad\\q\")}", "TW1001", 7)]
    [InlineData("{if true and\n  \"bad\\q\" == \"\"}yes{/if}", "TW1001", 7)]
    [InlineData("{player:pronoun#one-many(\"ok\",\n  \"bad\\q\")}", "TW2006", 7)]
    public void String_diagnostics_in_multiline_templates_use_authored_positions(string text, string code, int column)
    {
        var result = Compile(text + "\n-> END");
        Assert.False(result.Success);
        Assert.Contains(result.Errors, diagnostic => diagnostic.Code == code &&
            diagnostic.Location.Line == 3 && diagnostic.Location.Column == column);
    }
}
