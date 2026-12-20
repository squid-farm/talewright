using Talewright.Core.Events;
using Talewright.Core.Identity;
using Talewright.Core.State;
using Talewright.Narrative.Grammar;
using Talewright.Narrative.Rendering;
using Talewright.Rules.Effects;
using Talewright.Rules.Expressions;
using Talewright.Talemark.Analysis;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Model;

namespace Talewright.Talemark.Tests;

public sealed class QuotedFragmentInsertionTests
{
    private const string Manifest = """
        game: {id: quoted-fragments, title: Quoted fragments, start: start, talemark: 2}
        characters:
          player: {first-name: Ada}
        vars: {word: "Ada", count: 1, label: ""}
        """;

    private const string Parts = """
        === greeting
        @fragment
        hello, {var:word}{fragment punctuation}
        === punctuation
        @fragment
        !
        === one
        @fragment
        {var:word}'s coin
        === many
        @fragment
        {var:word}'s coins
        """;

    [Fact]
    public void Cross_file_forward_uses_in_quoted_slots_stay_live()
    {
        var result = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = """
                === start
                ~ var:label = "Say {fragment greeting}"
                {var:label}
                {var:count} {var:count#one-many("{fragment one}", "{fragment many}")}
                {if var:label == "Say {fragment greeting}"}Current.{/if}
                -> END
                """,
            ["parts.tale"] = Parts,
        });
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));

        var story = result.Story!;
        var log = new EventLog(story.World, 1);
        Execute(story, log);
        Assert.Equal("Say hello, Ada!", log.State.GetTextVariable(new("label")));
        Assert.Equal("Say hello, Ada!\n1 Ada's coin\nCurrent.", Render(story, log.State));

        log.State.Apply(new TextVariableChanged(new("word"), "Ada", "Bea"));
        log.State.Apply(new VariableChanged(new("count"), 1, 2));
        Assert.Equal("Say hello, Ada!\n2 Bea's coins", Render(story, log.State));

        Execute(story, log);
        Assert.Equal("Say hello, Bea!", log.State.GetTextVariable(new("label")));
        Assert.Equal("Say hello, Bea!\n2 Bea's coins\nCurrent.", Render(story, log.State));
    }

    [Fact]
    public void Inserted_text_is_plain_and_keeps_both_escape_rules()
    {
        var result = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = """
                === start
                ~ var:label = "[\"{fragment escapes}\" \\ \{fragment escapes\}]"
                -> END
                === escapes
                @fragment
                Braces \{x\}, slash \\, quote " and \*star\*
                """,
        });
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));

        var story = result.Story!;
        var log = new EventLog(story.World, 1);
        Execute(story, log);
        Assert.Equal("""["Braces {x}, slash \, quote " and *star*" \ {fragment escapes}]""",
            log.State.GetTextVariable(new("label")));
    }

    [Fact]
    public void Plain_text_modifiers_and_typed_substitutions_are_preserved()
    {
        var result = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = """
                === start
                ~ var:label = "{fragment shout} x{var:count}"
                -> END
                === shout
                @fragment
                {var:word#upper}
                """,
        });
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));

        var story = result.Story!;
        var effect = Assert.IsType<SetTextVariable>(Assert.Single(EffectSteps(story)).Effects.Single());
        var template = Assert.IsType<InterpolatedTextExpr>(effect.Value).Template;
        Assert.Collection(template.Parts,
            part => Assert.Equal("upper", Assert.Single(Assert.IsType<PlainTextSubstitutionPart>(part).Modifiers).Name),
            part => Assert.Equal(" x", Assert.IsType<PlainTextLiteralPart>(part).Text),
            part => Assert.Equal(ExprType.Number, Assert.IsType<PlainTextSubstitutionPart>(part).Value.Type));

        var log = new EventLog(story.World, 1);
        Execute(story, log);
        Assert.Equal("ADA x1", log.State.GetTextVariable(new("label")));
    }

    [Theory]
    [InlineData("~ var:label = \"{fragment visits}\"")]
    [InlineData("~ var:label = \"{var:count#one-many(\"{fragment visits}\", \"many\")}\"")]
    public void Inserted_scene_aliases_name_the_scene_that_owns_the_slot(string effect)
    {
        var result = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = $"""
                === start
                {effect}
                -> END
                === other
                -> END
                === visits
                @fragment
                {"{scene:player:visits}"}
                """,
        });
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));

        var story = result.Story!;
        var log = new EventLog(story.World, 1);
        log.State.Apply(new SceneEntered(new("start")));
        log.State.Apply(new SceneEntered(new("start")));
        log.State.Apply(new SceneEntered(new("other")));
        Execute(story, log);
        Assert.Equal("2", log.State.GetTextVariable(new("label")));
    }

    [Theory]
    [InlineData("**Bold** text.")]
    [InlineData("{var:word#bold}")]
    [InlineData("{if true}Maybe{/if}")]
    [InlineData("""{image("map.png")}""")]
    [InlineData("> player: Spoken.")]
    [InlineData("First paragraph.\n\nSecond paragraph.")]
    [InlineData("First line.\nSecond line.")]
    [InlineData("{fragment styled}")]
    public void Incompatible_bodies_fail_at_the_quoted_use(string body)
    {
        var result = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = "=== start\n~ var:label = \"Before {fragment body} after\"\n-> END",
            ["parts.tale"] = $"=== body\n@fragment\n{body}\n=== styled\n@fragment\n*Styled*",
        }, ["images/map.png"]);

        var error = Assert.Single(result.Errors);
        Assert.Equal(CompilerDiagnosticCodes.InvalidFragmentUse, error.Code);
        Assert.Equal("Fragment 'body' must be empty or a single paragraph of plain text here.", error.Message);
        Assert.Equal(new SourceLocation("main.tale", 2, 23), error.Location);
        Assert.Equal(error.Location.Offset("{fragment body}".Length), error.EndLocation);
    }

    [Fact]
    public void Empty_fragment_inserts_nothing()
    {
        var result = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = "=== start\n~ var:label = \"[{fragment nothing}]\"\n-> END\n=== nothing\n@fragment\n",
        });
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));

        var log = new EventLog(result.Story!.World, 1);
        Execute(result.Story!, log);
        Assert.Equal("[]", log.State.GetTextVariable(new("label")));
    }

    [Theory]
    [InlineData("{fragment missing}", "TW2009", "Unknown fragment 'missing'.", 26, 7)]
    [InlineData("{fragment start}", "TW2009", "'start' is a scene, not a fragment.", 26, 5)]
    [InlineData("{fragment}", "TW1020", "'fragment' expects one bare fragment name.", 16, 10)]
    [InlineData("{partial shared}", "TW1023", "A partial use must be on its own line.", 16, 16)]
    public void Invalid_references_in_quoted_slots_are_reported(string use, string code, string message,
        int column, int length)
    {
        var result = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = $"=== start\n~ var:label = \"{use}\"\n-> END\n=== shared\n@partial\nShared.",
        });

        var error = Assert.Single(result.Errors);
        Assert.Equal(code, error.Code);
        Assert.Equal(message, error.Message);
        Assert.Equal(new SourceLocation("main.tale", 2, column), error.Location);
        Assert.Equal(error.Location.Offset(length), error.EndLocation);
    }

    [Fact]
    public void Body_errors_stay_at_the_declaration_and_are_not_reported_as_incompatible()
    {
        var result = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = "=== start\n~ var:label = \"{fragment broken}\"\n-> END\n=== broken\n@fragment\n{var:missing}",
        });

        Assert.NotEmpty(result.Errors);
        Assert.All(result.Errors, error => Assert.Equal(6, error.Location.Line));
        Assert.DoesNotContain(result.Errors, error => error.Code == CompilerDiagnosticCodes.InvalidFragmentUse);
    }

    [Theory]
    [InlineData("=== start\n~ var:label = \"{fragment loop}\"\n-> END\n")]
    [InlineData("=== start\n-> END\n")]
    public void Cycles_through_quoted_slots_are_reported_once(string scene)
    {
        var result = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = scene + "=== loop\n@fragment\n{var:count#one-many(\"{fragment loop}\", \"x\")}",
        });

        var error = Assert.Single(result.Errors);
        Assert.Equal(CompilerDiagnosticCodes.FragmentCycle, error.Code);
        Assert.Equal("Fragment reference 'loop' creates a cycle.", error.Message);
        Assert.Equal(new SourceLocation("main.tale", scene.Count(c => c == '\n') + 3, 32), error.Location);
    }

    [Fact]
    public void Quoted_depth_64_succeeds_and_depth_65_reports_the_offending_use()
    {
        var atLimit = Compile(new Dictionary<string, string> { ["main.tale"] = QuotedChain(64) });
        Assert.True(atLimit.Success, string.Join("\n", atLimit.Diagnostics));

        var overLimit = Compile(new Dictionary<string, string> { ["main.tale"] = QuotedChain(65) });
        var error = Assert.Single(overLimit.Errors);
        Assert.Equal(CompilerDiagnosticCodes.FragmentDepthExceeded, error.Code);
        Assert.Equal(new SourceLocation("main.tale", 195, 32), error.Location);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Prose_and_quoted_uses_share_one_depth_limit(bool proseFirst)
    {
        bool IsQuoted(int index) => index >= 0 && (index < 32) != proseFirst;

        var atLimit = Compile(new Dictionary<string, string> { ["main.tale"] = FragmentChain(64, IsQuoted) });
        Assert.True(atLimit.Success, string.Join("\n", atLimit.Diagnostics));

        var overLimit = Compile(new Dictionary<string, string> { ["main.tale"] = FragmentChain(65, IsQuoted) });
        var error = Assert.Single(overLimit.Errors);
        Assert.Equal(CompilerDiagnosticCodes.FragmentDepthExceeded, error.Code);
        Assert.Equal(new SourceLocation("main.tale", 195, IsQuoted(63) ? 32 : 11), error.Location);
    }

    [Fact]
    public void Quoted_uses_count_for_the_unused_fragment_check()
    {
        var result = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = "=== start\n~ var:label = \"{fragment used}\"\n-> END\n=== used\n@fragment\nText.",
        });

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == CompilerDiagnosticCodes.UnusedFragment);
    }

    [Fact]
    public void Ordinary_strings_and_modifier_arguments_bind_as_before()
    {
        var result = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = """
                === start
                ~ var:label = "plain"
                ~ var:label = "{var:word}"
                {var:count#one-many("coin", "coins")}
                -> END
                """,
        });
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));

        var effects = EffectSteps(result.Story!).Select(step => Assert.IsType<SetTextVariable>(step.Effects.Single()))
            .ToArray();
        Assert.Equal(new TextLiteral("plain"), effects[0].Value);
        Assert.IsType<PlainTextSubstitutionPart>(
            Assert.Single(Assert.IsType<InterpolatedTextExpr>(effects[1].Value).Template.Parts));
    }

    [Fact]
    public void Quoted_uses_are_classified_and_analysed_like_prose_uses()
    {
        const string tale = """
            === start
            ~ var:label = "{fragment name} \{fragment escaped\}"
            -> END
            === name
            @fragment
            Name
            """;
        var classifications = TalemarkClassifier.Classify("main.tale", tale, talemarkVersion: 2);
        Assert.Contains(classifications, token => token.Kind == TalemarkClassificationKind.Keyword &&
            token.Range.Start == new SourceLocation("main.tale", 2, 17));
        Assert.Contains(classifications, token => token.Kind == TalemarkClassificationKind.Identifier &&
            token.Range.Start == new SourceLocation("main.tale", 2, 26));
        Assert.DoesNotContain(classifications, token => token.Kind == TalemarkClassificationKind.Keyword &&
            token.Range.Start.Line == 2 && token.Range.Start.Column > 26);

        var analysis = StoryAnalyzer.Analyze(new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = Manifest,
            ["main.tale"] = tale,
        }));
        Assert.DoesNotContain(analysis.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Contains(analysis.Tokens, token => token.Kind == AuthoringTokenKind.Fragment &&
            token.Range.Start == new SourceLocation("main.tale", 2, 17));
    }

    [Fact]
    public void Current_file_analysis_resolves_quoted_uses_declared_in_other_files()
    {
        var source = new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = Manifest,
            ["main.tale"] = "=== start\n-> END",
            ["parts.tale"] = Parts,
        });
        var snapshot = StoryAnalyzer.Analyze(source);
        const string edited = "=== start\n~ var:label = \"{fragment greeting}\"\n-> END";
        var files = source.Files.ToDictionary();
        files["main.tale"] = edited;

        var analysis = StoryAnalyzer.AnalyzeCurrentFile(new StorySource(files), "main.tale",
            Parsing.TaleSyntaxParser.Parse(edited), snapshot, CompilerOptions.Default, CancellationToken.None);
        Assert.DoesNotContain(analysis.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    private static CompilationResult Compile(IReadOnlyDictionary<string, string> tales,
        IEnumerable<string>? images = null)
    {
        var files = new Dictionary<string, string>(tales, StringComparer.Ordinal)
        {
            [StorySource.ManifestFileName] = Manifest,
        };
        return StoryCompiler.Compile(new StorySource(files, images));
    }

    private static IEnumerable<EffectStep> EffectSteps(StoryDefinition story) =>
        story.GetScene(new("start")).Steps.OfType<EffectStep>();

    private static TemplateRenderer Renderer(StoryDefinition story) =>
        new(EnglishGrammar.Instance, story.Predicates, story.Modifiers);

    private static void Execute(StoryDefinition story, EventLog log)
    {
        var renderer = Renderer(story);
        foreach (var batch in EffectSteps(story))
            EffectExecutor.ExecuteAll(batch.Effects, log, story.Predicates,
                resolveSkillCheck: null, observeExpression: null, renderPlainText: renderer.RenderPlainText);
    }

    private static string Render(StoryDefinition story, GameState state) =>
        Renderer(story).Render(CompilerTests.Templates(story.GetScene(new("start"))), state).ToPlainText();

    private static string QuotedChain(int fragmentCount) => FragmentChain(fragmentCount, _ => true);

    // isQuoted(index) chooses how fragment-index uses the next fragment; index -1 is the start scene's use.
    private static string FragmentChain(int fragmentCount, Func<int, bool> isQuoted)
    {
        var lines = new List<string>
        {
            "=== start", isQuoted(-1) ? "~ var:label = \"{fragment fragment-0}\"" : "{fragment fragment-0}", "-> END",
        };
        for (var index = 0; index < fragmentCount; index++)
        {
            lines.Add($"=== fragment-{index}");
            lines.Add("@fragment");
            lines.Add(index + 1 == fragmentCount ? "deep"
                : isQuoted(index) ? $"{{var:count#one-many(\"{{fragment fragment-{index + 1}}}\", \"x\")}}"
                : $"{{fragment fragment-{index + 1}}}");
        }

        return string.Join('\n', lines);
    }
}
