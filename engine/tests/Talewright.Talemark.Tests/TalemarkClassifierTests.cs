using Talewright.Talemark.Analysis;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Parsing;

namespace Talewright.Talemark.Tests;

public sealed class TalemarkClassifierTests
{
    [Theory]
    [InlineData("fragment")]
    [InlineData("partial")]
    public void Fragment_metadata_classifies_the_marker_and_each_tag(string kind)
    {
        var tale = $"=== shared\n@{kind} prose, city\nText";
        var tokens = TalemarkClassifier.Classify("main.tale", tale);
        Assert.Contains(tokens, token => TextOf(tale, token) == kind &&
            token.Kind == TalemarkClassificationKind.Keyword);
        Assert.Contains(tokens, token => TextOf(tale, token) == "prose" &&
            token.Kind == TalemarkClassificationKind.Identifier);
        Assert.Contains(tokens, token => TextOf(tale, token) == "city" &&
            token.Kind == TalemarkClassificationKind.Identifier);
    }

    [Fact]
    public void Choice_effect_metadata_classifies_the_directive_and_effect_references()
    {
        const string tale = """
            === start
            @choice-effect var:coins += 1; set flag:ready
            """;
        var tokens = TalemarkClassifier.Classify("main.tale", tale);

        Assert.Contains(tokens, token => TextOf(tale, token) == "choice-effect" &&
            token.Kind == TalemarkClassificationKind.Keyword);
        Assert.Contains(tokens, token => TextOf(tale, token) == "var" &&
            token.Kind == TalemarkClassificationKind.Namespace);
        Assert.Contains(tokens, token => TextOf(tale, token) == "coins" &&
            token.Kind == TalemarkClassificationKind.Identifier);
        Assert.Contains(tokens, token => TextOf(tale, token) == "flag" &&
            token.Kind == TalemarkClassificationKind.Namespace);
        Assert.Contains(tokens, token => TextOf(tale, token) == "ready" &&
            token.Kind == TalemarkClassificationKind.Identifier);
    }

    [Fact]
    public void One_many_argument_substitutions_are_classified_in_talemark_two()
    {
        const string tale = """
            === start
            {3#one-many("{player:first-name#lower}", "{player:first-name#upper}")}
            -> END
            """;
        var tokens = TalemarkClassifier.Classify("main.tale", tale, talemarkVersion: 2);
        Assert.Contains(tokens, token => TextOf(tale, token) == "first-name" &&
            token.Kind == TalemarkClassificationKind.Property);
        Assert.Contains(tokens, token => TextOf(tale, token) == "lower" &&
            token.Kind == TalemarkClassificationKind.Modifier);
        Assert.Contains(tokens, token => TextOf(tale, token) == "upper" &&
            token.Kind == TalemarkClassificationKind.Modifier);
    }

    [Fact]
    public void Incomplete_one_many_substitution_is_classified()
    {
        const string tale = "=== start\n{3#one-many(\"one\", \"{player:first-name\")}\n-> END";
        var tokens = TalemarkClassifier.Classify("main.tale", tale, talemarkVersion: 2);
        Assert.Contains(tokens, token => TextOf(tale, token) == "first-name" &&
            token.Kind == TalemarkClassificationKind.Property);
    }

    [Fact]
    public void Item_variables_keep_namespace_name_and_property_categories_in_each_slot()
    {
        const string tale = """
            === start
            ~ var:chosen = item:sword
            {var:chosen:sharpness} {player:inventory:var:chosen:count}
            * [Use {var:chosen}] (requires player has var:chosen and var:chosen == sword) { take player var:chosen } -> END
            """;
        var tokens = TalemarkClassifier.Classify("main.tale", tale, talemarkVersion: 2);
        Assert.All(tokens.Where(token => TextOf(tale, token) == "chosen"),
            token => Assert.Equal(TalemarkClassificationKind.Identifier, token.Kind));
        Assert.All(tokens.Where(token => TextOf(tale, token) == "var"),
            token => Assert.Equal(TalemarkClassificationKind.Namespace, token.Kind));
        Assert.All(tokens.Where(token => TextOf(tale, token) is "sharpness" or "count"),
            token => Assert.Equal(TalemarkClassificationKind.Property, token.Kind));
        Assert.Equal(7, tokens.Count(token => TextOf(tale, token) == "chosen"));
    }

    [Fact]
    public void Interpolated_expression_strings_classify_braces_and_nested_expression_syntax()
    {
        const string tale = """
            === start
            ~ var:label = "M16 ({var:bullets#one-many("{item:stone#lower}", "{item:stone#lower}s")})"
            -> END
            """;
        var tokens = TalemarkClassifier.Classify("main.tale", tale, talemarkVersion: 2);

        Assert.Equal(6, tokens.Count(token => TextOf(tale, token) is "{" or "}"));
        Assert.Contains(tokens, token => TextOf(tale, token) == "var" &&
            token.Kind == TalemarkClassificationKind.Namespace);
        Assert.Contains(tokens, token => TextOf(tale, token) == "bullets" &&
            token.Kind == TalemarkClassificationKind.Identifier);
        Assert.Contains(tokens, token => TextOf(tale, token) == "one-many" &&
            token.Kind == TalemarkClassificationKind.Modifier);
        Assert.Contains(tokens, token => TextOf(tale, token) == "lower" &&
            token.Kind == TalemarkClassificationKind.Modifier);
        Assert.Contains(tokens, token => TextOf(tale, token) == "stone" &&
            token.Kind == TalemarkClassificationKind.Identifier);
    }

    [Fact]
    public void Item_variable_property_targets_and_reads_have_matching_classifications()
    {
        const string tale = "=== start\n~ var:chosen:sharpness -= 1\n{var:chosen:sharpness}\n-> END";
        var tokens = TalemarkClassifier.Classify("main.tale", tale, talemarkVersion: 2);
        foreach (var (text, kind) in new[]
                 {
                     ("var", TalemarkClassificationKind.Namespace),
                     ("chosen", TalemarkClassificationKind.Identifier),
                     ("sharpness", TalemarkClassificationKind.Property),
                 })
        {
            var matches = tokens.Where(token => TextOf(tale, token) == text).ToArray();
            Assert.Equal(2, matches.Length);
            Assert.All(matches, token => Assert.Equal(kind, token.Kind));
        }
    }

    [Fact]
    public void Indented_prose_and_speech_keep_inline_token_source_ranges()
    {
        const string tale = "=== start\n  **Bold** {player:first-name}\n\t> guide:  \t{player:first-name}\n  -> END";
        var classifications = TalemarkClassifier.Classify("main.tale", tale);
        var properties = classifications
            .Where(item => item.Kind == TalemarkClassificationKind.Property && TextOf(tale, item) == "first-name")
            .Select(item => (item.Range.Start.Line, item.Range.Start.Column))
            .ToArray();

        Assert.Equal([(2, 20), (3, 21)], properties);
        var formatting = classifications.Where(item => item.Kind == TalemarkClassificationKind.Formatting)
            .Select(item => (item.Range.Start.Line, item.Range.Start.Column)).ToArray();
        Assert.Equal([(2, 3), (2, 9)], formatting);
    }

    [Fact]
    public void Item_definition_assignment_uses_existing_property_token_category()
    {
        const string tale = """
            === start
            ~ item:sword:sharpness = 8
            {item:sword:sharpness}
            -> END
            """;
        var classifications = TalemarkClassifier.Classify("main.tale", tale);
        Assert.Equal(2, classifications.Count(classification =>
            classification.Kind == TalemarkClassificationKind.Property && TextOf(tale, classification) == "sharpness"));
    }

    [Fact]
    public void Held_item_property_names_use_the_existing_property_token_category()
    {
        const string tale = """
            === start
            {player:inventory:sword:sharpness}
            ~ player:inventory:sword:sharpness -= 10
            -> END
            """;
        var classifications = TalemarkClassifier.Classify("main.tale", tale);

        Assert.Equal(2, classifications.Count(classification =>
            classification.Kind == TalemarkClassificationKind.Property && TextOf(tale, classification) == "sharpness"));
    }

    [Fact]
    public void Classifies_documented_file_constructs_without_binding_story_symbols()
    {
        const string tale = """
            // preamble comment
            === entry
            @title The Door
            @requires not flag:ready or player:strength >= 10 and player:strength < 20 and scene:player:visits <= 10 and player has rope and @CanPickLock and true, shown "Unavailable: {var:count}"
            @tags crypt, hidden
            @hub crypt or hidden
            @priority 10
            @hub-limit 4
            @once
            // scene comment
            Narrative *emphasis* and **strong**.
            {if player visited entry}Here {player:first-name#upper} {player:pronoun#one-many("has", "have")} {item:rope:weight > 2}{else}{image("maps/old", "A {player:first-name} map")}{/if}
            > guide: Hello, {player:name}.
            ~ set flag:ready; var:count += 2; var:count = var:count + 1 * 2 - 3 / 4
            ~ take player key; clear flag:ready
            * [Open {item:key#the}] (requires player:strength > 0, shown "Need {var:count}") { give player key } -> unresolved-scene-id
            * -> END
            * [Climb] skill-check strength dc 12
              success: -> exit
              failure: -> exit
            ::: skill-check [player] strength dc 10
            success: { set flag:passed }
            failure: { clear flag:passed }
            :::
            === exit
            @continues
            @continues
            @once
            -> END
            """;

        var classifications = TalemarkClassifier.Classify("main.tale", tale);
        var lineCount = tale.Count(character => character == '\n') + 1;
        Assert.All(classifications, classification =>
            Assert.True(classification.Range.Start.Line >= 1 && classification.Range.End.Line >= 1 &&
                        classification.Range.End.Line <= lineCount,
                $"{classification.Kind}: {classification.Range}"));

        void Has(TalemarkClassificationKind kind, string text) =>
            Assert.Contains(classifications, classification =>
                classification.Kind == kind && TextOf(tale, classification) == text);

        Has(TalemarkClassificationKind.Comment, "// preamble comment");
        Has(TalemarkClassificationKind.Keyword, "===");
        Has(TalemarkClassificationKind.Keyword, "title");
        Has(TalemarkClassificationKind.Keyword, "requires");
        Has(TalemarkClassificationKind.Keyword, "shown");
        Has(TalemarkClassificationKind.Keyword, "tags");
        Has(TalemarkClassificationKind.Keyword, "hub");
        Has(TalemarkClassificationKind.Keyword, "priority");
        Has(TalemarkClassificationKind.Keyword, "hub-limit");
        Has(TalemarkClassificationKind.Keyword, "and");
        Has(TalemarkClassificationKind.Keyword, "or");
        Has(TalemarkClassificationKind.Keyword, "once");
        Has(TalemarkClassificationKind.Keyword, "continues");
        Has(TalemarkClassificationKind.Keyword, "if");
        Has(TalemarkClassificationKind.Keyword, "else");
        Has(TalemarkClassificationKind.Keyword, "/if");
        Has(TalemarkClassificationKind.Keyword, "visited");
        Has(TalemarkClassificationKind.Keyword, "has");
        Has(TalemarkClassificationKind.Keyword, "set");
        Has(TalemarkClassificationKind.Keyword, "give");
        Has(TalemarkClassificationKind.Keyword, "clear");
        Has(TalemarkClassificationKind.Keyword, "take");
        Has(TalemarkClassificationKind.Keyword, "skill-check");
        Has(TalemarkClassificationKind.Keyword, "dc");
        Has(TalemarkClassificationKind.Keyword, "success");
        Has(TalemarkClassificationKind.Keyword, "failure");
        Has(TalemarkClassificationKind.Keyword, "END");
        Has(TalemarkClassificationKind.StructuralMarker, ">");
        Has(TalemarkClassificationKind.StructuralMarker, "~");
        Has(TalemarkClassificationKind.StructuralMarker, "*");
        Has(TalemarkClassificationKind.Divert, "->");
        Has(TalemarkClassificationKind.Operator, "+=");
        Has(TalemarkClassificationKind.Operator, "+");
        Has(TalemarkClassificationKind.Operator, "-");
        Has(TalemarkClassificationKind.Operator, "*");
        Has(TalemarkClassificationKind.Operator, "/");
        Has(TalemarkClassificationKind.Operator, ">=");
        Has(TalemarkClassificationKind.Operator, "<=");
        Has(TalemarkClassificationKind.Namespace, "player");
        Has(TalemarkClassificationKind.Namespace, "scene");
        Has(TalemarkClassificationKind.Namespace, "flag");
        Has(TalemarkClassificationKind.Property, "strength");
        Has(TalemarkClassificationKind.Property, "first-name");
        Has(TalemarkClassificationKind.Property, "weight");
        Has(TalemarkClassificationKind.Property, "visits");
        Has(TalemarkClassificationKind.Function, "image");
        Has(TalemarkClassificationKind.Function, "@CanPickLock");
        Has(TalemarkClassificationKind.String, "\"maps/old\"");
        Has(TalemarkClassificationKind.Number, "10");
        Has(TalemarkClassificationKind.SceneIdentifier, "unresolved-scene-id");
        Has(TalemarkClassificationKind.Modifier, "upper");
        Has(TalemarkClassificationKind.Modifier, "the");
        Has(TalemarkClassificationKind.Modifier, "one-many");
        Has(TalemarkClassificationKind.Formatting, "*");
        Has(TalemarkClassificationKind.Punctuation, "{");

        Assert.Contains(classifications, classification =>
            classification.Kind == TalemarkClassificationKind.SceneIdentifier &&
            classification.Modifiers == TalemarkClassificationModifiers.Declaration &&
            TextOf(tale, classification) == "entry");
    }

    [Fact]
    public void Classifies_block_conditionals_on_separate_lines()
    {
        const string tale = """
            === start
            {if player visited entry}
            First path.
            {else}
            Other path.
            {/if}
            """;

        var classifications = TalemarkClassifier.Classify("main.tale", tale);

        void Has(TalemarkClassificationKind kind, string text, int line, int column) =>
            Assert.Contains(classifications, classification =>
                classification.Kind == kind &&
                TextOf(tale, classification) == text &&
                classification.Range.Start.Line == line &&
                classification.Range.Start.Column == column &&
                classification.Range.End.Column == column + text.Length);

        Has(TalemarkClassificationKind.Punctuation, "{", 2, 1);
        Has(TalemarkClassificationKind.Keyword, "if", 2, 2);
        Has(TalemarkClassificationKind.Identifier, "player", 2, 5);
        Has(TalemarkClassificationKind.Keyword, "visited", 2, 12);
        Has(TalemarkClassificationKind.Identifier, "entry", 2, 20);
        Has(TalemarkClassificationKind.Punctuation, "}", 2, 25);
        Has(TalemarkClassificationKind.Punctuation, "{", 4, 1);
        Has(TalemarkClassificationKind.Keyword, "else", 4, 2);
        Has(TalemarkClassificationKind.Punctuation, "}", 4, 6);
        Has(TalemarkClassificationKind.Punctuation, "{", 6, 1);
        Has(TalemarkClassificationKind.Keyword, "/if", 6, 2);
        Has(TalemarkClassificationKind.Punctuation, "}", 6, 5);
    }

    [Fact]
    public void First_visit_is_a_keyword_only_in_its_predicate_position()
    {
        const string tale = """
            === start
            @requires not player first-visit camp or flag:first-visit
            {if (player first-visit camp) and player visited first-visit}New.{/if}
            * [Go] (requires player first-visit first-visit) -> first-visit
            ~ give player first-visit
            """;

        var classifications = TalemarkClassifier.Classify("main.tale", tale);

        TalemarkClassificationKind KindAt(int line, int column) =>
            Assert.Single(classifications, classification =>
                classification.Range.Start.Line == line && classification.Range.Start.Column == column &&
                TextOf(tale, classification) == "first-visit").Kind;

        Assert.Equal(TalemarkClassificationKind.Keyword, KindAt(2, 22));
        Assert.Equal(TalemarkClassificationKind.Identifier, KindAt(2, 47));
        Assert.Equal(TalemarkClassificationKind.Keyword, KindAt(3, 13));
        Assert.Equal(TalemarkClassificationKind.Identifier, KindAt(3, 50));
        Assert.Equal(TalemarkClassificationKind.Keyword, KindAt(4, 25));
        Assert.Equal(TalemarkClassificationKind.Identifier, KindAt(4, 37));
        Assert.Equal(TalemarkClassificationKind.Identifier, KindAt(5, 15));
    }

    [Fact]
    public void Version_two_decimal_classifications_preserve_authored_ranges()
    {
        const string tale = "=== start\n@requires .25 == 0.25 and player:hp - 3 > 0\n";
        var classifications = TalemarkClassifier.Classify("main.tale", tale,
            talemarkVersion: 2);

        Assert.Contains(classifications, classification =>
            classification.Kind == TalemarkClassificationKind.Number && TextOf(tale, classification) == ".25");
        Assert.Contains(classifications, classification =>
            classification.Kind == TalemarkClassificationKind.Number && TextOf(tale, classification) == "0.25");
        Assert.Contains(classifications, classification =>
            classification.Kind == TalemarkClassificationKind.Operator && TextOf(tale, classification) == "-");
    }

    [Fact]
    public void Numeric_modifiers_receive_modifier_classifications_in_talemark_two()
    {
        const string tale = "=== start\n@requires 0.6#round-up > 0\n{(0.6)#round#one-many(\"one\", \"many\")}\n";
        var classifications = TalemarkClassifier.Classify("main.tale", tale, talemarkVersion: 2);

        foreach (var modifier in new[] { "round-up", "round", "one-many" })
            Assert.Contains(classifications, classification =>
                classification.Kind == TalemarkClassificationKind.Modifier &&
                TextOf(tale, classification) == modifier);
    }

    [Fact]
    public void Item_quantity_expression_is_classified()
    {
        const string tale = "=== start\n@requires player has rope var:price + 2\n";
        var classifications = TalemarkClassifier.Classify("main.tale", tale);
        Assert.Contains(classifications, classification =>
            classification.Kind == TalemarkClassificationKind.Keyword && TextOf(tale, classification) == "has");
        Assert.Contains(classifications, classification =>
            classification.Kind == TalemarkClassificationKind.Identifier && TextOf(tale, classification) == "price");
        Assert.Contains(classifications, classification =>
            classification.Kind == TalemarkClassificationKind.Number && TextOf(tale, classification) == "2");
    }

    [Fact]
    public void Story_analysis_uses_the_manifest_version_for_decimal_classifications()
    {
        const string tale = "=== start\n@requires .25 == 0.25\n-> END\n";
        var analysis = StoryAnalyzer.Analyze(new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = """
                game:
                  id: decimal-classification
                  title: Decimal Classification
                  talemark: 2
                  start: start
                characters:
                  player: { first-name: Ada }
                """,
            ["main.tale"] = tale,
        }));

        Assert.Equal(2, analysis.TalemarkVersion);
        Assert.Equal([".25", "0.25"], analysis.Classifications
            .Where(classification => classification.Kind == TalemarkClassificationKind.Number)
            .Select(classification => TextOf(tale, classification)).ToArray());
    }

    [Fact]
    public void Formatting_ranges_match_the_inline_renderers_pairing_rules()
    {
        const string tale = """
            === start
            word*inner*word
            **bold**text
            __snake__case__
            *a **b* c**
            """;

        var formatting = TalemarkClassifier.Classify("main.tale", tale)
            .Where(classification => classification.Kind == TalemarkClassificationKind.Formatting)
            .ToArray();

        Assert.Equal(["__", "__", "**", "**"], formatting.Select(classification => TextOf(tale, classification)));
        Assert.DoesNotContain(formatting, classification => classification.Range.Start.Line is 2 or 3);
    }

    [Fact]
    public void Expression_members_are_distinguished_from_owner_names()
    {
        const string tale = """
            === start
            @requires player:name == "Ada" and var:name == "Ada" and flag:first-name and var:and == "word"
            """;

        var classifications = TalemarkClassifier.Classify("main.tale", tale);

        void Has(TalemarkClassificationKind kind, string text) =>
            Assert.Contains(classifications, classification =>
                classification.Kind == kind && TextOf(tale, classification) == text);

        Has(TalemarkClassificationKind.Property, "name");
        Has(TalemarkClassificationKind.Identifier, "name");
        Has(TalemarkClassificationKind.Identifier, "first-name");
        Has(TalemarkClassificationKind.Keyword, "and");
        Has(TalemarkClassificationKind.Identifier, "and");
        Assert.DoesNotContain(classifications, classification =>
            classification.Kind == TalemarkClassificationKind.Property &&
            TextOf(tale, classification) == "first-name");
    }

    [Fact]
    public void Image_alt_text_classification_maps_back_to_authored_source()
    {
        const string tale = """
            === start
            A {image("map", "A {player:first-name} \*literal")} waits.
            """;

        var classifications = TalemarkClassifier.Classify("main.tale", tale);

        var property = Assert.Single(classifications, classification =>
            classification.Kind == TalemarkClassificationKind.Property &&
            TextOf(tale, classification) == "first-name");
        var escape = Assert.Single(classifications, classification =>
            classification.Kind == TalemarkClassificationKind.Escape &&
            TextOf(tale, classification) == @"\*");
        Assert.Equal(2, property.Range.Start.Line);
        Assert.Equal(2, escape.Range.Start.Line);
    }

    [Theory]
    [InlineData("A {image(\"map\", \"%\")} waits.")]
    [InlineData("* [Go] (requires true, shown \"%\") -> END")]
    public void Quoted_reader_text_classifies_the_same_in_every_syntax(string template)
    {
        var tale = "=== start\n" + template.Replace("%", @"Say \""hi\"" \{ {var:count}", StringComparison.Ordinal);

        var classifications = TalemarkClassifier.Classify("main.tale", tale);
        var texts = classifications.Select(classification => (classification.Kind, TextOf(tale, classification)))
            .ToArray();

        Assert.Equal(2, texts.Count(item => item == (TalemarkClassificationKind.Escape, @"\""")));
        Assert.Contains((TalemarkClassificationKind.Escape, @"\{"), texts);
        Assert.Contains((TalemarkClassificationKind.Identifier, "count"), texts);
        Assert.Contains((TalemarkClassificationKind.Punctuation, "}"), texts);
        Assert.DoesNotContain(texts, item => item.Item2 == "}\"");
    }

    [Fact]
    public void Story_analysis_exposes_classifications_from_its_parsed_syntax()
    {
        var source = new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = """
                game: {id: classifier, title: Classifier, start: start}
                characters: {player: {first-name: Ada}}
                """,
            ["main.tale"] = "=== start\n* -> END\n",
        });

        var analysis = StoryAnalyzer.Analyze(source);

        Assert.Contains(analysis.Classifications, classification =>
            classification.Kind == TalemarkClassificationKind.SceneIdentifier &&
            classification.Modifiers == TalemarkClassificationModifiers.Declaration &&
            classification.Range.Start.File == "main.tale");
    }

    [Fact]
    public void Incomplete_substitution_in_closed_choice_label_has_non_overlapping_classifications()
    {
        const string tale = "=== start\n* [my {var:count] (requires flag:ready) -> finish\n=== finish\n-> END";
        var classifications = TalemarkClassifier.Classify("main.tale", tale)
            .OrderBy(item => item.Range.Start.Line)
            .ThenBy(item => item.Range.Start.Column)
            .ThenBy(item => item.Range.End.Column)
            .ToArray();

        for (var index = 1; index < classifications.Length; index++)
        {
            var previous = classifications[index - 1];
            var current = classifications[index];
            Assert.False(previous.Range.Start.Line == current.Range.Start.Line &&
                current.Range.Start.Column < previous.Range.End.Column,
                $"Overlapping classifications: {previous} and {current}");
        }

        Assert.Single(classifications, item => TextOf(tale, item) == "var");
        Assert.Single(classifications, item => TextOf(tale, item) == "count");
        Assert.Contains(classifications, item =>
            item.Kind == TalemarkClassificationKind.Keyword && TextOf(tale, item) == "requires");
        Assert.Contains(classifications, item =>
            item.Kind == TalemarkClassificationKind.Divert && TextOf(tale, item) == "->");
    }

    [Theory]
    [InlineData("game: {id: classifier, title: Classifier, start: start}")]
    [InlineData(null)]
    [InlineData("game: [")]
    public void Analysis_classifications_are_cached_from_the_parsed_snapshot(string? manifest)
    {
        const string tale = "=== start\n* -> END\n";
        var files = new Dictionary<string, string> { ["main.tale"] = tale };
        if (manifest is not null)
            files[StorySource.ManifestFileName] = manifest;
        using var cancellation = new CancellationTokenSource();
        var parses = 0;
        var analysis = StoryAnalyzer.Analyze(new StorySource(files), null, cancellation.Token,
            (_, text, version, token) =>
            {
                parses++;
                return TaleSyntaxParser.Parse(text, token, version);
            });
        cancellation.Cancel();
        var annotated = analysis.WithDiagnostic(new(DiagnosticSeverity.Warning, "HOST001", "Host warning.",
            SourceLocation.None));

        Assert.Equal(TalemarkClassifier.Classify("main.tale", tale), analysis.Classifications);
        Assert.Same(analysis.Classifications, analysis.Classifications);
        Assert.Same(analysis.Classifications, annotated.Classifications);
        Assert.Equal(1, parses);
    }

    private static string TextOf(string source, TalemarkClassification classification)
    {
        var starts = new List<int> { 0 };
        for (var index = 0; index < source.Length; index++)
            if (source[index] == '\n')
                starts.Add(index + 1);
        var start = starts[classification.Range.Start.Line - 1] + classification.Range.Start.Column - 1;
        var end = starts[classification.Range.End.Line - 1] + classification.Range.End.Column - 1;
        return source[start..end];
    }
}
