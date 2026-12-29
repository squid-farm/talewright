using Talewright.Core.Identity;
using Talewright.Rules.Effects;
using Talewright.Rules.Expressions;
using Talewright.Talemark.Analysis;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Model;
using Talewright.Talemark.Parsing;

namespace Talewright.Talemark.Tests;

public sealed class PartialInsertionTests
{
    private const string Manifest = """
        game: {id: partials, title: Partials, start: start}
        characters:
          player: {first-name: Ada}
          guide: {first-name: Bea}
        flags: [ready]
        vars: {count: 0}
        """;

    private const string Shore = """
        === shore
        @partial
        The tide turns.
        ~ var:count += 1
        {if flag:ready}
        ~ var:count += scene:player:visits
        Ready.
        {else}
        ~ var:count -= 1
        {/if}
        """;

    private static StorySource Source(IReadOnlyDictionary<string, string> tales)
    {
        var files = new Dictionary<string, string>(tales, StringComparer.Ordinal)
        {
            [StorySource.ManifestFileName] = Manifest,
        };
        return new StorySource(files);
    }

    private static CompilationResult Compile(IReadOnlyDictionary<string, string> tales) =>
        StoryCompiler.Compile(Source(tales));

    [Fact]
    public void Repeated_partial_uses_splice_steps_with_distinct_ids_and_partial_sources()
    {
        var result = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = """
                === start
                Before.
                {partial shore}
                Between.
                {if true}
                {partial shore}
                {/if}
                -> END
                """,
            ["parts.tale"] = Shore,
        });
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));

        var steps = result.Story!.GetScene(new("start")).Steps;
        Assert.DoesNotContain(SceneSteps.Walk(steps), step => step is PartialUseStep);
        Assert.Equal(["step:2:1", "step:3:1/step:3:1", "step:3:1/step:4:1", "step:3:1/step:5:1", "step:4:1",
            "step:5:1", "step:8:1"], steps.Select(step => step.Id));

        var first = Assert.IsType<ConditionalStep>(steps[3]);
        Assert.Equal(["step:3:1/step:6:1", "step:3:1/step:7:1"], first.Then.Select(step => step.Id));
        Assert.Equal(["step:3:1/step:9:1"], first.Else.Select(step => step.Id));
        var nested = Assert.IsType<ConditionalStep>(Assert.IsType<ConditionalStep>(steps[5]).Then[^1]);
        Assert.Equal(["step:6:1/step:6:1", "step:6:1/step:7:1"], nested.Then.Select(step => step.Id));
        Assert.Equal(["step:6:1/step:9:1"], nested.Else.Select(step => step.Id));

        var ids = SceneSteps.Walk(steps).Select(step => step.Id).ToArray();
        Assert.Equal(ids.Length, ids.Distinct().Count());
        Assert.Equal(new SourceLocation("parts.tale", 6, 1), first.Then[0].Source.Start);
        Assert.Equal(new SourceLocation("parts.tale", 6, 1), nested.Then[0].Source.Start);

        // Effects bound in the partial read the receiving scene's visits.
        var visits = Assert.IsType<SceneVisitCountRef>(
            Assert.IsType<ChangeVariable>(Assert.Single(Assert.IsType<EffectStep>(first.Then[0]).Effects)).Amount);
        Assert.Equal(new SceneId("start"), visits.Scene);
    }

    [Fact]
    public void Partial_uses_capture_enclosing_loop_names_for_prose_effects_and_variable_discovery()
    {
        const string partial = """
            === show-gear
            @partial
            Held: {gear}
            ~ var:chosen = gear
            ~ take player gear
            """;
        var source = Source(new Dictionary<string, string>
        {
            ["main.tale"] = """
                === start
                {for gear in player:inventory}
                {partial show-gear}
                {/for}
                {for gear in player:inventory}
                {if true}
                {partial show-gear}
                {/if}
                {/for}
                Stored: {var:chosen:name}
                -> END
                """,
            ["parts.tale"] = partial,
        });
        var analysis = StoryAnalyzer.Analyze(source);
        Assert.Empty(analysis.Diagnostics);
        Assert.Contains("chosen", analysis.ItemVariables);
        var takes = SceneSteps.Walk(analysis.Story!.GetScene(new("start")).Steps)
            .OfType<EffectStep>().SelectMany(step => step.Effects).OfType<TakeItem>().ToArray();
        Assert.Equal(2, takes.Length);
        Assert.All(takes, take => Assert.Equal(new ResolvedItemOperand(new LoopItemRef("gear")), take.Item));

        var currentFile = StoryAnalyzer.AnalyzeCurrentFile(source, "parts.tale", TaleSyntaxParser.Parse(partial),
            analysis, CompilerOptions.Default, CancellationToken.None);
        Assert.Empty(currentFile.Diagnostics);
        Assert.Contains("chosen", currentFile.ItemVariables);

        const string editedScene = "=== start\n{partial show-gear}\n-> END";
        var files = source.Files.ToDictionary();
        files["main.tale"] = editedScene;
        var movedUse = StoryAnalyzer.AnalyzeCurrentFile(new StorySource(files), "main.tale",
            TaleSyntaxParser.Parse(editedScene), analysis, CompilerOptions.Default, CancellationToken.None);
        Assert.DoesNotContain("chosen", movedUse.ItemVariables);
    }

    [Fact]
    public void A_partial_cannot_use_a_loop_name_missing_at_one_insertion()
    {
        var result = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = """
                === start
                {for gear in player:inventory}
                {partial show-gear}
                {/for}
                {partial show-gear}
                -> END
                """,
            ["parts.tale"] = "=== show-gear\n@partial\n{gear}",
        });

        var error = Assert.Single(result.Errors);
        Assert.Equal(CompilerDiagnosticCodes.UnknownNameOrProperty, error.Code);
        Assert.Equal(new SourceLocation("parts.tale", 3, 2), error.Location);
    }

    [Theory]
    [InlineData("Before {partial shore} after.", 8, 22)]
    [InlineData("* [{partial shore}] -> END", 4, 18)]
    [InlineData("{partial shore} trailing", 1, 15)]
    [InlineData("> guide: {partial shore}", 10, 24)]
    public void Inline_partial_uses_are_rejected(string line, int column, int end)
    {
        var result = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = $"=== start\n{line}" + (line.StartsWith('*') ? "" : "\n-> END"),
            ["parts.tale"] = Shore,
        });

        var error = Assert.Single(result.Errors);
        Assert.Equal(CompilerDiagnosticCodes.InvalidPartialUse, error.Code);
        Assert.Equal("A partial use must be on its own line.", error.Message);
        Assert.Equal(new SourceLocation("main.tale", 2, column), error.Location);
        Assert.Equal(new SourceLocation("main.tale", 2, end + 1), error.EndLocation);
    }

    [Theory]
    [InlineData("{partial}")]
    [InlineData("{partial shore extra}")]
    [InlineData("{partial bad..name}")]
    public void Malformed_partial_uses_are_rejected(string line)
    {
        var result = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = $"=== start\n{line}\n-> END",
            ["parts.tale"] = Shore,
        });

        var error = Assert.Single(result.Errors);
        Assert.Equal(CompilerDiagnosticCodes.InvalidPartialUse, error.Code);
        Assert.Equal("'partial' expects one bare partial name.", error.Message);
        Assert.Equal(new SourceLocation("main.tale", 2, 1), error.Location);
    }

    [Theory]
    [InlineData("missing", "Unknown partial 'missing'.")]
    [InlineData("ordinary", "'ordinary' is a scene, not a partial.")]
    [InlineData("passage", "'passage' is a fragment, not a partial.")]
    public void Unknown_and_wrong_kind_targets_point_at_the_name(string name, string message)
    {
        var result = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = $"=== start\n{{fragment passage}}\n  {{partial {name}}}\n-> END\n=== ordinary\n-> END",
            ["parts.tale"] = "=== passage\n@fragment\nWords.",
        });

        var error = Assert.Single(result.Errors);
        Assert.Equal(CompilerDiagnosticCodes.InvalidPartialReference, error.Code);
        Assert.Equal(message, error.Message);
        Assert.Equal(new SourceLocation("main.tale", 3, 12), error.Location);
        Assert.Equal(error.Location.Offset(name.Length), error.EndLocation);
    }

    [Theory]
    [InlineData("fragment", "{partial shore}")]
    [InlineData("fragment", "{if flag:ready}\n{partial shore}\n{/if}")]
    [InlineData("partial", "{partial shore}")]
    [InlineData("partial", "{if flag:ready}\n{else}\n{partial shore}\n{/if}")]
    public void Reusable_declarations_cannot_use_partials(string kind, string body)
    {
        var result = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = $"=== start\n{(kind == "fragment" ? "{fragment holder}" : "{partial holder}")}\n-> END",
            ["holder.tale"] = $"=== holder\n@{kind}\n{body}",
            ["parts.tale"] = Shore,
        });

        var error = Assert.Single(result.Errors);
        Assert.Equal(CompilerDiagnosticCodes.InvalidReusableDeclarationContent, error.Code);
        Assert.Equal($"A {kind} cannot contain partial uses.", error.Message);
        Assert.Equal("holder.tale", error.Location.File);
    }

    [Fact]
    public void Partials_can_use_fragments_and_unused_partials_warn_in_whole_story_analysis()
    {
        var used = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = "=== start\n{partial greeting}\n-> END",
            ["parts.tale"] = "=== greeting\n@partial\nHello, {fragment name}.\n=== name\n@fragment\nAda",
        });
        Assert.True(used.Success, string.Join("\n", used.Diagnostics));
        Assert.Empty(used.Diagnostics);

        var unused = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = "=== start\n-> END",
            ["parts.tale"] = "=== greeting\n@partial\nHello, {fragment name}.\n=== name\n@fragment\nAda",
        });
        var warning = Assert.Single(unused.Diagnostics);
        Assert.Equal(CompilerDiagnosticCodes.UnusedPartial, warning.Code);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.Equal("Partial 'greeting' is never used.", warning.Message);
        Assert.Equal(new SourceLocation("parts.tale", 1, 5), warning.Location);
    }

    [Fact]
    public void Current_file_analysis_resolves_names_without_cross_file_expansion()
    {
        var source = Source(new Dictionary<string, string>
        {
            ["main.tale"] = "=== start\n{partial shore}\n-> END",
            ["parts.tale"] = Shore,
        });
        var snapshot = StoryAnalyzer.Analyze(source);
        Assert.Empty(snapshot.Diagnostics);

        var edited = "=== start\n{partial shore}\n{partial missing}\n-> END";
        var files = source.Files.ToDictionary();
        files["main.tale"] = edited;
        var currentFile = StoryAnalyzer.AnalyzeCurrentFile(new StorySource(files), "main.tale",
            TaleSyntaxParser.Parse(edited), snapshot, CompilerOptions.Default, CancellationToken.None);

        var error = Assert.Single(currentFile.Diagnostics);
        Assert.Equal(CompilerDiagnosticCodes.InvalidPartialReference, error.Code);
        Assert.Equal(new SourceLocation("main.tale", 3, 10), error.Location);
        var scene = Assert.Single(currentFile.Scenes, scene => scene.Definition.Id == new SceneId("start"));
        Assert.DoesNotContain(SceneSteps.Walk(scene.Definition.Steps), step => step is PartialUseStep);
    }

    [Fact]
    public void Scene_validation_checks_inserted_steps()
    {
        var result = Compile(new Dictionary<string, string>
        {
            ["main.tale"] = "=== start\n* [Finish] -> END\n{partial shore}",
            ["parts.tale"] = Shore,
        });

        Assert.All(result.Errors, error => Assert.Equal(CompilerDiagnosticCodes.StepAfterChoice, error.Code));
        Assert.Equal(new SourceLocation("parts.tale", 3, 1), result.Errors.First().Location);
    }

    [Fact]
    public void Partial_use_syntax_is_classified()
    {
        const string tale = "=== start\n  {partial name}\nText {partial inline}\n-> END";
        var classifications = TalemarkClassifier.Classify("main.tale", tale);
        Assert.Equal(2, classifications.Count(token =>
            token.Kind == TalemarkClassificationKind.Keyword && TextOf(tale, token) == "partial"));
        Assert.Contains(classifications, token =>
            token.Kind == TalemarkClassificationKind.Identifier && TextOf(tale, token) == "name");
        Assert.Contains(classifications, token =>
            token.Kind == TalemarkClassificationKind.Identifier && TextOf(tale, token) == "inline");
        Assert.Equal(4, classifications.Count(token =>
            token.Kind == TalemarkClassificationKind.Punctuation && TextOf(tale, token) is "{" or "}"));
    }

    private static string TextOf(string source, TalemarkClassification classification)
    {
        var start = source.Split('\n').Take(classification.Range.Start.Line - 1).Sum(line => line.Length + 1)
            + classification.Range.Start.Column - 1;
        var length = classification.Range.End.Column - classification.Range.Start.Column;
        return source.Substring(start, length);
    }
}
