using Talewright.Core.Rulesets;
using Talewright.Rules.Expressions;
using Talewright.Talemark.Analysis;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Vocabulary;

namespace Talewright.Authoring.Tests;

public sealed class StoryCompletionTests
{
    private const string Manifest = """
        game:
          id: complete
          title: Complete
          start: first
          ruleset: rpg
        characters:
          player: {first-name: Ada}
          guide: {first-name: Bea}
        items:
          rope: {name: Rope}
          first-name: Token
        factions:
          guild: {name: Guild}
        flags: [ready, door-open]
        vars: {coins: 0}
        """;
    private static readonly string VersionTwoManifest =
        Manifest.Replace("  start: first", "  talemark: 2\n  start: first", StringComparison.Ordinal);
    private const string LoopManifest = """
        game: {id: loops, title: Loops, start: first, talemark: 2}
        characters: {player: {first-name: Ada}}
        items:
          rope: {name: Rope, weight: 2, material: hemp}
          sword: {name: Sword, weight: 4, material: iron}
        vars: {chosen: item:rope}
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false, "partial")]
    [InlineData(true, "partial")]
    public void Fragment_tags_are_not_offered_to_hubs(bool currentFile, string kind = "fragment")
    {
        const string prefix = "=== first\n@hub |";
        var caret = prefix.IndexOf('|');
        var text = prefix.Remove(caret, 1) + $"\n-> END\n=== prose\n@{kind} hidden\nText";
        var source = new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = Manifest,
            ["main.tale"] = text,
            ["other.tale"] = "=== other\n@tags visible\n-> END",
        });
        var snapshot = StoryAnalyzer.Analyze(source);
        var analysis = currentFile
            ? new StoryWorkspace(source, CompilerOptions.Default).AnalyzeCurrentFile(
                "main.tale", text, snapshot, CancellationToken.None)
            : snapshot;
        var completions = StoryCompletion.Complete(analysis, Position("main.tale", prefix[..caret]));
        Assert.Contains(completions, item => item.Label == "visible");
        Assert.DoesNotContain(completions, item => item.Label == "hidden");
    }

    [Theory]
    [InlineData("{fragment   |", "reuse-fragment", "fragment")]
    [InlineData("{fragment reu|", "reuse-fragment", "fragment")]
    [InlineData("{fragment reu|}", "reuse-fragment", "fragment")]
    [InlineData("{partial   |", "reuse-partial", "partial")]
    [InlineData("{partial reu|", "reuse-partial", "partial")]
    [InlineData("{partial reu|}", "reuse-partial", "partial")]
    public void Reusable_name_completion_uses_the_matching_kind_and_replaces_only_the_name(
        string marked, string expected, string keyword)
    {
        var (analysis, position, source) = AnalyzeReusable(marked);
        var completions = StoryCompletion.Complete(analysis, position);
        var completion = Assert.Single(completions,
            item => item.Label == expected);
        Assert.All(completions, item => Assert.Equal(expected, item.Label));

        var caret = marked.IndexOf('|');
        var nameStart = 1 + keyword.Length;
        while (nameStart < caret && char.IsWhiteSpace(marked[nameStart]))
            nameStart++;
        var sourceLine = source.Files["main.tale"].Split('\n')[1];
        Assert.Equal(nameStart, completion.Range.Start.Column - 1);
        Assert.Equal(caret, completion.Range.End.Column - 1);
        Assert.Equal(sourceLine[..nameStart] + expected + sourceLine[caret..],
            Apply(sourceLine, completion.Range.Start.Column, completion.Range.End.Column, completion.NewText));
    }

    [Theory]
    [InlineData("-> reuse|", "reuse-scene")]
    public void Scene_completion_does_not_offer_reusable_declarations(string marked, string expected)
    {
        var (analysis, position, _) = AnalyzeReusable(marked);
        Assert.Equal(expected, Assert.Single(StoryCompletion.Complete(analysis, position)).Label);
    }

    [Theory]
    [InlineData("=== start\nText {partial reuse|}")]
    [InlineData("=== start\n@choice-label {partial reuse|")]
    [InlineData("=== start\n> guide: {partial reuse|")]
    [InlineData("=== start\n> guide: Hello\n> {partial reuse|")]
    [InlineData("=== start\n* [{partial reuse|] -> END")]
    [InlineData("=== start\n-> END\n=== fragment-body\n@fragment\n{partial reuse|}")]
    [InlineData("=== start\n-> END\n=== partial-body\n@partial\n{partial reuse|}")]
    public void Partial_completion_is_limited_to_scene_level_own_line_uses(string tale)
    {
        var caret = tale.IndexOf('|');
        var source = new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = Manifest,
            ["main.tale"] = tale.Remove(caret, 1),
            ["other.tale"] = """
                === reuse-scene
                -> END
                === reuse-fragment
                @fragment
                Reusable prose.
                === reuse-partial
                @partial
                ~ set flag:ready
                """,
        });
        var position = Position("main.tale", tale[..caret]);
        Assert.Empty(StoryCompletion.Complete(StoryAnalyzer.Analyze(source), position));
    }

    [Theory]
    [InlineData("  {partial reu|", "reuse-partial")]
    [InlineData("Text\n  {partial reu|", "reuse-partial")]
    [InlineData("@choice-label {fragment reu|", "reuse-fragment")]
    [InlineData("> guide: {fragment reu|", "reuse-fragment")]
    public void Reusable_completion_preserves_valid_receiving_slots(string marked, string expected)
    {
        var (analysis, position, _) = AnalyzeReusable(marked);
        Assert.Equal(expected, Assert.Single(StoryCompletion.Complete(analysis, position)).Label);
    }

    [Fact]
    public void Current_file_reusable_completion_uses_current_symbols_over_the_previous_snapshot()
    {
        var source = new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = Manifest,
            ["main.tale"] = """
                === start
                {partial shared-old}
                -> END
                === shared-old
                @partial
                ~ set flag:ready
                """,
        });
        var snapshot = StoryAnalyzer.Analyze(source);
        const string marked = """
            === start
            {partial shared-ne|}
            -> END
            === shared-new
            @partial
            ~ set flag:ready
            """;
        var caret = marked.IndexOf('|');
        var text = marked.Remove(caret, 1);
        var current = new StoryWorkspace(source, CompilerOptions.Default)
            .AnalyzeCurrentFile("main.tale", text, snapshot, CancellationToken.None);
        var position = Position("main.tale", marked[..caret]);

        Assert.Contains(current.Symbols, symbol =>
            symbol.Kind == AuthoringSymbolKind.Partial && symbol.Name == "shared-new");
        Assert.DoesNotContain(current.Symbols, symbol =>
            symbol.Kind == AuthoringSymbolKind.Partial && symbol.Name == "shared-old");
        Assert.Equal("shared-new", Assert.Single(StoryCompletion.Complete(current, position)).Label);
    }

    [Theory]
    [InlineData("-> sec|", "second")]
    [InlineData("* [Go] -> sec|", "second")]
    [InlineData("* -> sec|", "second")]
    [InlineData("* (requires flag:re|) -> END", "ready")]
    [InlineData("* { set flag:re| } -> END", "ready")]
    [InlineData("-> |", "END")]
    [InlineData("> gu|", "guide")]
    [InlineData("@req|", "requires")]
    [InlineData("@con|", "continues")]
    [InlineData("@hub-eff|", "hub-effect")]
    [InlineData("@requires player:h|", "hp")]
    [InlineData("@requires flag:re|", "ready")]
    [InlineData("@hub-effect set flag:re|", "ready")]
    [InlineData("@requires flag:ready, sh|", "shown")]
    [InlineData("* [Go] (requires flag:ready, sh|) -> END", "shown")]
    [InlineData("@requires var:co|", "coins")]
    [InlineData("@hub-effect var:co|", "coins")]
    [InlineData("@requires faction:gu|", "guild")]
    [InlineData("@requires player has ro|", "rope")]
    [InlineData("@requires player |", "visited")]
    [InlineData("@requires player visited |", "first")]
    [InlineData("@requires player visited sec|", "second")]
    [InlineData("@requires player |", "first-visit")]
    [InlineData("@requires player fir|", "first-visit")]
    [InlineData("@requires player first-visit |", "first")]
    [InlineData("@requires player first-visit sec|", "second")]
    [InlineData("{if not player first-visit sec|}", "second")]
    [InlineData("@requires scene:|", "player:")]
    [InlineData("@requires scene:player:|", "visits")]
    [InlineData("@requires second:player:|", "visits")]
    [InlineData("{|}", "scene:")]
    [InlineData("{sce|}", "scene:")]
    [InlineData("{1 + sce|}", "scene:")]
    [InlineData("{scene:|}", "player:")]
    [InlineData("{scene:player:|}", "visits")]
    [InlineData("> guide: {sce|}", "scene:")]
    [InlineData("* [Seen {sce|}] -> END", "scene:")]
    [InlineData("""{image("map", "Visits: {sce|}")}""", "scene:")]
    [InlineData("~ give player ro|", "rope")]
    [InlineData("~ give gu|", "guide")]
    [InlineData("~ give |", "guide")]
    [InlineData("@requires   |", "flag:")]
    [InlineData("::: skill-check athletics dc   |", "var:")]
    [InlineData("::: skill-check athletics dc sce|", "scene:")]
    [InlineData("~ var:coins = sce|", "scene:")]
    [InlineData("~ give player rope sce|", "scene:")]
    [InlineData("~ give player rope 1 + sce|", "scene:")]
    [InlineData("~ take player rope sce|", "scene:")]
    [InlineData("~ set flag:re|", "ready")]
    [InlineData("{player:first-name#cap|", "capitalize")]
    [InlineData("{gu|", "guide")]
    [InlineData("::: skill-check athletics dc var:co|", "coins")]
    [InlineData("::: skill-check player h|", "hp")]
    [InlineData("::: skill-check player |", "hp")]
    [InlineData("::: skill-check |", "guide")]
    [InlineData("{player:pronoun:ob|", "object")]
    [InlineData("{player:pronoun:|}", "reflexive")]
    [InlineData("{player:pronoun#|}", "capitalize")]
    [InlineData("{player:pronoun:possessive-pronoun:|}", "independent")]
    [InlineData("{if (player:pronoun:ob| == \"her\")}Yes{/if}", "object")]
    [InlineData("~ var:word = (player:pronoun:possessive-pronoun:in|)", "independent")]
    [InlineData("{if player:pro| == \"she\"}Yes{/if}", "pronoun")]
    [InlineData("{player:first-name# cap|", "capitalize")]
    [InlineData("{item:ro|}", "rope")]
    [InlineData("{player:inventory:rope#one-|}", "one-many")]
    [InlineData("{player:inventory:rope:name#one-|}", "one-many")]
    [InlineData("{player:inventory:first-name:|}", "count")]
    [InlineData("{player:inventory:first-name:na|me}", "name")]
    [InlineData("{if guide:inventory:first-name:co| > 0}Yes{/if}", "count")]
    [InlineData("~ give player rope guide:inventory:first-name:|", "count")]
    [InlineData("{ima|", "image(")]
    [InlineData("@requires item:ro| == \"Rope\"", "rope")]
    [InlineData("~ give player rope |", "var:")]
    [InlineData("~ take player rope |", "guide")]
    [InlineData("~ take player rope va|", "var:")]
    public void Completes_only_parser_recognized_reference_slots(string line, string expected)
    {
        var (analysis, position) = Analyze("=== first\n" + line);
        Assert.Contains(StoryCompletion.Complete(analysis, position), item => item.Label == expected);
    }

    [Theory]
    [InlineData(":::|", "::: skill-check ", " skill-check ")]
    [InlineData("::: |", "::: skill-check ", "skill-check ")]
    [InlineData("  :::|", "  ::: skill-check ", " skill-check ")]
    [InlineData(":::ski|ll-che", "::: skill-check ", " skill-check ")]
    [InlineData("::: ski|ll-che", "::: skill-check ", "skill-check ")]
    [InlineData("  ::: ski|ll-che dc 10", "  ::: skill-check dc 10", "skill-check")]
    public void Entry_skill_check_completion_creates_a_usable_block_without_disturbing_text(
        string marked, string expected, string expectedNewText)
    {
        var (analysis, position) = Analyze("=== first\n" + marked);
        var item = Assert.Single(StoryCompletion.Complete(analysis, position),
            completion => completion.Label == "skill-check");

        var completed = Apply(marked.Replace("|", ""), item.Range.Start.Column,
            item.Range.End.Column, item.NewText);
        Assert.Equal(expected, completed);
        Assert.Equal(expectedNewText, item.NewText);

        if (completed == "::: skill-check ")
        {
            var (completedAnalysis, completedPosition) = Analyze("=== first\n" + completed + "|");
            Assert.Contains(StoryCompletion.Complete(completedAnalysis, completedPosition),
                completion => completion.Label == "guide");
        }
    }

    [Theory]
    [InlineData(":::|")]
    [InlineData("::: |")]
    public void Closing_skill_check_fence_does_not_offer_entry_keyword(string markedFence)
    {
        var (analysis, position) = Analyze(
            "=== first\n::: skill-check guide grit dc 10\nsuccess: -> END\nfailure: -> END\n" + markedFence);
        Assert.Empty(StoryCompletion.Complete(analysis, position));
    }

    [Theory]
    [InlineData("::: skill-check perception dc 12\n    suc| { set flag:ready } -> END", "success:",
        "    success: { set flag:ready } -> END")]
    [InlineData("::: skill-check perception dc 12\n  success: -> END\n    fai| -> END", "failure:",
        "    failure: -> END")]
    [InlineData("::: skill-check perception dc 12\n  success: -> END\n    |", "failure:",
        "    failure:")]
    public void Entry_skill_check_outcomes_complete_only_missing_keywords_and_preserve_line_text(
        string marked, string expectedKeyword, string expectedLine)
    {
        var (analysis, position) = Analyze("=== first\n" + marked);
        var completions = StoryCompletion.Complete(analysis, position);
        var completion = Assert.Single(completions, item => item.Label == expectedKeyword);
        var sourceLine = marked.Split('\n')[^1].Replace("|", "");

        Assert.Equal(expectedKeyword, completion.NewText);
        Assert.Equal(expectedLine, Apply(sourceLine, completion.Range.Start.Column,
            completion.Range.End.Column, completion.NewText));
        var otherKeyword = expectedKeyword == "success:" ? "failure:" : "success:";
        Assert.DoesNotContain(completions, item => item.Label == otherKeyword);
    }

    [Theory]
    [InlineData("suc|")]
    [InlineData("::: skill-check perception dc 12\n:::\nsuc|")]
    [InlineData("::: skill-check perception dc 12\nordinary prose|")]
    public void Skill_check_outcome_keywords_are_not_completed_outside_the_open_entry_block(string marked)
    {
        var (analysis, position) = Analyze("=== first\n" + marked);
        Assert.DoesNotContain(StoryCompletion.Complete(analysis, position),
            item => item.Label is "success:" or "failure:");
    }

    [Theory]
    [InlineData("::: skill-check guide | dc 10", "::: skill-check guide hp dc 10")]
    [InlineData("::: skill-check guide |dc 10", "::: skill-check guide hp dc 10")]
    [InlineData("::: skill-check guide  | dc 10", "::: skill-check guide  hp dc 10")]
    [InlineData("::: skill-check guide  |dc 10", "::: skill-check guide  hp dc 10")]
    [InlineData("::: skill-check guide h|p dc 10", "::: skill-check guide hp dc 10")]
    public void Explicit_actor_stat_completion_preserves_difficulty_and_whitespace(string marked, string expected)
    {
        var (analysis, position) = Analyze("=== first\n" + marked);
        var completions = StoryCompletion.Complete(analysis, position);
        var completion = Assert.Single(completions, item => item.Label == "hp");

        Assert.All(completions, item => Assert.Contains(analysis.Symbols,
            symbol => symbol.Kind == AuthoringSymbolKind.Stat && symbol.Name == item.Label));
        Assert.DoesNotContain(completions, item => item.Label is "guide" or "player");
        Assert.Equal(expected, Apply(marked.Replace("|", ""), completion.Range.Start.Column,
            completion.Range.End.Column, completion.NewText));
    }

    [Theory]
    [InlineData("::: skill-check perception |", "::: skill-check perception dc ", "dc ")]
    [InlineData("::: skill-check guide perception |", "::: skill-check guide perception dc ", "dc ")]
    [InlineData("::: skill-check perception d|", "::: skill-check perception dc ", "dc ")]
    [InlineData("::: skill-check guide perception d|", "::: skill-check guide perception dc ", "dc ")]
    [InlineData("::: skill-check perception    |", "::: skill-check perception    dc ", "dc ")]
    public void Difficulty_keyword_completion_follows_a_declared_stat(string marked, string expected, string newText)
    {
        var (analysis, position) = Analyze("=== first\n" + marked);
        var completion = Assert.Single(StoryCompletion.Complete(analysis, position),
            item => item.Label == "dc");

        Assert.Equal(newText, completion.NewText);
        Assert.Equal(expected, Apply(marked.Replace("|", ""), completion.Range.Start.Column,
            completion.Range.End.Column, completion.NewText));
    }

    [Theory]
    [InlineData("::: skill-check perception dc |")]
    [InlineData("::: skill-check guide perception dc |")]
    public void Difficulty_keyword_completion_does_not_duplicate_an_existing_dc(string marked)
    {
        var (analysis, position) = Analyze("=== first\n" + marked);
        Assert.DoesNotContain(StoryCompletion.Complete(analysis, position), item => item.Label == "dc");
    }

    [Theory]
    [InlineData(">|", "player", "> player: ")]
    [InlineData(">pl|", "player", "> player: ")]
    [InlineData("> |", "player", "> player: ")]
    [InlineData(">   pl|", "player", ">   player: ")]
    [InlineData("> pla| ", "player", "> player: ")]
    [InlineData("> pl|ayer: words", "player", "> player: words")]
    [InlineData("> pl|ayer:", "player", "> player: ")]
    [InlineData("> pl|ayer:  words", "player", "> player:  words")]
    [InlineData("> pla|yer:words", "player", "> player: words")]
    public void Speaker_completion_inserts_a_header_and_preserves_surrounding_spacing(
        string marked, string speaker, string expected)
    {
        var (analysis, position) = Analyze("=== first\n" + marked);
        var item = Assert.Single(StoryCompletion.Complete(analysis, position),
            completion => completion.Label == speaker);
        var source = marked.Replace("|", "");

        Assert.Equal(expected, Apply(source, item.Range.Start.Column, item.Range.End.Column, item.NewText));
    }

    [Theory]
    [InlineData("> guide.f|riend: words", "guide.friend", "> guide.friend: words")]
    [InlineData("> guide-f|riend", "guide-friend", "> guide-friend: ")]
    public void Speaker_completion_replaces_dotted_and_hyphenated_ids(
        string marked, string speaker, string expected)
    {
        var manifest = Manifest.Replace("  guide: {first-name: Bea}",
            "  guide: {first-name: Bea}\n  guide.friend: {first-name: Dot}\n  guide-friend: {first-name: Hyphen}",
            StringComparison.Ordinal);
        var (analysis, position) = Analyze("=== first\n" + marked, manifest);
        var item = Assert.Single(StoryCompletion.Complete(analysis, position),
            completion => completion.Label == speaker);
        var source = marked.Replace("|", "");

        Assert.Equal(expected, Apply(source, item.Range.Start.Column, item.Range.End.Column, item.NewText));
    }

    [Theory]
    [InlineData("> guide: First.\n> pla|")]
    [InlineData("> guide: First.\n>\n>|")]
    public void Speaker_completion_is_not_offered_in_continuation_or_paragraph_lines(string marked)
    {
        var (analysis, position) = Analyze("=== first\n" + marked);

        Assert.Empty(StoryCompletion.Complete(analysis, position));
    }

    [Fact]
    public void Speaker_completion_is_available_after_the_previous_speech_block_ends()
    {
        var (analysis, position) = Analyze("=== first\n> guide: First.\n\n> gui|");

        var item = Assert.Single(StoryCompletion.Complete(analysis, position),
            completion => completion.Label == "guide");
        Assert.Equal("guide: ", item.NewText);
    }

    [Theory]
    [InlineData("{|", "{if ")]
    [InlineData("{i|", "{if ")]
    [InlineData("{|}", "{if }")]
    [InlineData("{i|}", "{if }")]
    [InlineData("Hello {|}", "Hello {if }")]
    [InlineData("> guide: {|}", "> guide: {if }")]
    [InlineData("* [Go {|] -> END", "* [Go {if ] -> END")]
    public void Offers_and_applies_conditional_completion_at_inline_openings(string marked, string expected)
    {
        var (analysis, position) = Analyze("=== first\n" + marked);

        var items = StoryCompletion.Complete(analysis, position);
        var matches = items.Where(item => item.Label == SceneVocabulary.If).ToArray();
        Assert.True(matches.Length == 1,
            $"At {position}; completion sites: {string.Join("; ", analysis.CompletionSitesAt(position).Select(site =>
                $"{site.Text} [{string.Join(",", site.Keywords)}] {site.Range}"))}");
        var conditional = Assert.Single(matches);

        Assert.Equal(SceneVocabulary.IfPrefix, conditional.NewText);
        Assert.Equal(expected, Apply(marked.Replace("|", ""), conditional.Range.Start.Column,
            conditional.Range.End.Column, conditional.NewText));
        if (marked is "{|" or "{|}")
        {
            Assert.Contains(items, item => item.Label == ExpressionVocabulary.ImageCall);
            Assert.Contains(items, item => item.Label == ExpressionVocabulary.VarPrefix);
        }
    }

    [Fact]
    public void Escaped_literal_opening_brace_does_not_offer_conditional_completion()
    {
        var (analysis, position) = Analyze("=== first\n\\{|}");

        Assert.DoesNotContain(StoryCompletion.Complete(analysis, position),
            item => item.Label == SceneVocabulary.If);
    }

    [Fact]
    public void Character_named_if_keeps_its_original_completion_edit()
    {
        var marked = "=== first\n{i|f:first-name}";
        var caret = marked.IndexOf('|');
        var manifest = Manifest.Replace("  guide: {first-name: Bea}",
            "  guide: {first-name: Bea}\n  if: {first-name: If}");
        var source = new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = manifest,
            ["main.tale"] = marked.Remove(caret, 1),
            ["other.tale"] = "=== second\n-> END"
        });
        var position = Position("main.tale", marked[..caret]);
        var analysis = StoryAnalyzer.Analyze(source);

        var completion = Assert.Single(StoryCompletion.Complete(analysis, position),
            item => item.Label == "if" && item.Detail.StartsWith("Character:", StringComparison.Ordinal));

        Assert.Equal("if", completion.NewText);
    }

    [Fact]
    public void Scene_named_if_keeps_its_original_completion_edit()
    {
        var (analysis, position) = Analyze("=== first\n-> i|f\n=== if\n-> END");

        var completion = Assert.Single(StoryCompletion.Complete(analysis, position),
            item => item.Label == SceneVocabulary.If);

        Assert.Equal(SceneVocabulary.If, completion.NewText);
    }

    [Theory]
    [InlineData("{if |")]
    [InlineData("* [Go {if |] -> END")]
    public void Condition_completion_works_at_an_incomplete_inline_conditional(string line)
    {
        var (analysis, position) = Analyze("=== first\n" + line);

        var items = StoryCompletion.Complete(analysis, position);
        Assert.True(items.Any(item => item.Label == ExpressionVocabulary.True),
            $"At {position}; completion sites: {string.Join("; ", analysis.CompletionSitesAt(position).Select(site =>
                $"{site.Text} [{string.Join(",", site.Keywords)}] {site.Range}"))}");
    }

    [Theory]
    [InlineData("::: skill-check athletics dc player:|")]
    [InlineData("::: skill-check athletics dc guide:|")]
    public void Numeric_character_reference_completion_offers_inventory_but_not_text_properties(string marked)
    {
        var (analysis, position) = Analyze("=== first\n" + marked);

        var labels = StoryCompletion.Complete(analysis, position).Select(item => item.Label).ToArray();

        Assert.Contains("inventory", labels);
        Assert.Contains("hp", labels);
        Assert.DoesNotContain("first-name", labels);
        Assert.DoesNotContain("pronoun", labels);
    }

    [Fact]
    public void Custom_item_properties_complete_with_type_details_and_numeric_context_filtering()
    {
        var manifest = VersionTwoManifest.Replace("  rope: {name: Rope}",
            "  rope: {name: Rope, weight: 1.25, fragile: false, color: blue}", StringComparison.Ordinal);
        var (analysis, position) = Analyze("=== first\n@requires item:rope:|", manifest);
        var completions = StoryCompletion.Complete(analysis, position);

        Assert.Contains(completions, item => item.Label == "name");
        Assert.Contains(completions, item => item.Label == "weight" &&
            item.Detail.Contains("number): 1.25", StringComparison.Ordinal));
        Assert.Contains(completions, item => item.Label == "fragile" &&
            item.Detail.Contains("boolean): false", StringComparison.Ordinal));
        Assert.Contains(completions, item => item.Label == "color" &&
            item.Detail.Contains("text): blue", StringComparison.Ordinal));

        (analysis, position) = Analyze("=== first\n~ item:rope:|", manifest);
        var assignment = StoryCompletion.Complete(analysis, position);
        Assert.Contains(assignment, item => item.Label == "weight");
        Assert.Contains(assignment, item => item.Label == "fragile");

        (analysis, position) = Analyze("=== first\n::: skill-check athletics dc item:rope:|", manifest);
        var numericLabels = StoryCompletion.Complete(analysis, position).Select(item => item.Label).ToArray();
        Assert.Contains("weight", numericLabels);
        Assert.DoesNotContain("name", numericLabels);
        Assert.DoesNotContain("fragile", numericLabels);
        Assert.DoesNotContain("color", numericLabels);
    }

    [Theory]
    [InlineData("{player:inventory:|}")]
    [InlineData("{guide:inventory:|}")]
    public void Inventory_item_completion_uses_the_declared_item_ids(string marked)
    {
        var (analysis, position) = Analyze("=== first\n" + marked);

        var completions = StoryCompletion.Complete(analysis, position);

        Assert.Equal(["first-name", "rope"], completions.Select(item => item.Label));
        Assert.All(completions, item => Assert.Equal(item.Label, item.NewText));
    }

    [Theory]
    [InlineData("{player:inventory:rope:|}")]
    [InlineData("{guide:inventory:first-name:|}")]
    public void Inventory_item_property_completion_offers_name_and_count(string marked)
    {
        var (analysis, position) = Analyze("=== first\n" + marked);

        var labels = StoryCompletion.Complete(analysis, position).Select(item => item.Label).ToArray();

        Assert.Contains("name", labels);
        Assert.Contains("count", labels);
    }

    [Fact]
    public void Numeric_inventory_item_property_completion_offers_count_but_not_name()
    {
        var (analysis, position) = Analyze("=== first\n::: skill-check athletics dc player:inventory:rope:|");

        var labels = StoryCompletion.Complete(analysis, position).Select(item => item.Label).ToArray();

        Assert.Contains("count", labels);
        Assert.DoesNotContain("name", labels);
    }

    [Theory]
    [InlineData("{if skill-check |}", "guide")]
    [InlineData("{if skill-check |}", "athletics")]
    [InlineData("{if skill-check |}", "dc")]
    [InlineData("{if skill-check player |}", "athletics")]
    [InlineData("{if skill-check perception |}", "dc")]
    [InlineData("{if skill-check perception dc |}", "var:")]
    [InlineData("{if skill-check guide perception dc |}", "var:")]
    [InlineData("{if skill-check perception, |}", "hidden")]
    public void Skill_check_expression_completion_offers_actors_stats_and_modifiers(string marked, string expected)
    {
        var (analysis, position) = Analyze("=== first\n" + marked);

        Assert.Contains(StoryCompletion.Complete(analysis, position), item => item.Label == expected);
    }

    [Fact]
    public void Hub_selector_completes_and_hovers_sentence_operators()
    {
        var (analysis, position) = Analyze("=== first\n@hub camp a|nd night");

        var completion = Assert.Single(StoryCompletion.Complete(analysis, position), item => item.Label == "and");
        Assert.Contains("every listed tag", completion.Detail);
        Assert.Contains("every listed tag", StoryHover.Get(analysis, position)!.PlainText);

        (analysis, position) = Analyze("=== first\n@hub camp |");
        Assert.Contains(StoryCompletion.Complete(analysis, position), item => item.Label == "and");
        Assert.Contains(StoryCompletion.Complete(analysis, position), item => item.Label == "or");
    }

    [Theory]
    [InlineData("@hub |", "camp,forest")]
    [InlineData("@hub camp and |", "camp,forest")]
    [InlineData("@hub camp or |", "camp,forest")]
    [InlineData("@tags |", "camp,forest")]
    [InlineData("@tags camp, |", "camp,forest")]
    [InlineData("@hub fo|", "forest")]
    public void Tag_completion_suggests_only_story_tags_in_tag_slots(string marked, string expected)
    {
        var prefix = "=== first\n@tags camp\n-> END\n=== completion\n" + marked;
        var caret = prefix.IndexOf('|');
        var source = new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = Manifest,
            ["main.tale"] = prefix.Remove(caret, 1) + "\n-> END",
            ["other.tale"] = "=== other\n@tags forest\n-> END",
        });
        var analysis = StoryAnalyzer.Analyze(source);

        var completions = StoryCompletion.Complete(analysis,
            Position("main.tale", prefix[..caret]));

        Assert.Equal(expected.Split(','), completions.Select(item => item.Label));
        Assert.All(completions, item => Assert.Equal(item.Label, item.NewText));
    }

    [Theory]
    [InlineData("bold", "bold formatting")]
    [InlineData("italic", "italic formatting")]
    public void Formatting_modifier_completion_and_hover_explain_the_style(string modifier, string expected)
    {
        var partial = "{player:first-name#" + modifier[..2] + "|" + modifier[2..] + "}";
        var (completionAnalysis, completionPosition) = Analyze("=== first\n" + partial);
        var completion = Assert.Single(StoryCompletion.Complete(completionAnalysis, completionPosition),
            item => item.Label == modifier);
        Assert.Contains(expected, completion.Detail);

        var (hoverAnalysis, hoverPosition) = Analyze("=== first\n" + partial);
        var hover = Assert.IsType<AuthoringHover>(StoryHover.Get(hoverAnalysis, hoverPosition));
        Assert.Contains(expected, hover.PlainText);
    }

    [Theory]
    [InlineData("@requires 0.6#rou|")]
    [InlineData("{0.6#rou|}")]
    [InlineData("@requires var:coins > 0.6#rou|")]
    [InlineData("@requires 1 <= var:coins#rou|")]
    [InlineData("@requires flag:ready and var:coins#rou|")]
    [InlineData("@requires var:coins#round == var:coins#rou|")]
    [InlineData("@requires (var:coins#rou|)")]
    [InlineData("@requires var:coins#rou|")]
    [InlineData("{var:coins#rou|}")]
    [InlineData("{player:hp#rou|}")]
    [InlineData("{(player:hp * 0.1)#rou|}")]
    [InlineData("~ var:coins = 0.6#rou|")]
    [InlineData("~ var:coins += 0.6#rou|")]
    [InlineData("~ var:coins = 1; var:coins += 0.6#rou|")]
    [InlineData("~ give player rope 1.5#rou|")]
    [InlineData("~ take player rope (var:coins * 0.1)#rou|")]
    [InlineData("* [Go] { var:coins = 0.6#rou| } -> second")]
    [InlineData("{faction:guild:standing#rou|}")]
    [InlineData("{(var:coins + 1 * 2)#rou|}")]
    [InlineData("{1#round#rou|}")]
    [InlineData("{var:coins#round-up#rou|}")]
    public void Numeric_modifier_completion_is_offered_in_version_two_expression_slots(string line)
    {
        var (analysis, position) = Analyze("=== first\n" + line, VersionTwoManifest);
        var completions = StoryCompletion.Complete(analysis, position);

        Assert.Equal(["round", "round-down", "round-up"], completions.Select(item => item.Label));
        Assert.All(completions, item => Assert.Contains("Talemark 2", item.Detail));
    }

    [Fact]
    public void Numeric_modifier_completion_is_offered_in_manifest_conditions()
    {
        var markedManifest = VersionTwoManifest.Replace("vars: {coins: 0}",
            """
            vars: {coins: 0}
            triggers:
              - id: rounding
                when: "var:coins > 0.6#rou|"
                do: set flag:ready
            """, StringComparison.Ordinal);
        var caret = markedManifest.IndexOf('|');
        var source = new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = markedManifest.Remove(caret, 1),
            ["main.tale"] = "=== first\n-> END",
        });
        var analysis = StoryAnalyzer.Analyze(source);

        var completions = StoryCompletion.Complete(analysis,
            Position(StorySource.ManifestFileName, markedManifest[..caret]));

        Assert.Equal(["round", "round-down", "round-up"],
            completions.Select(item => item.Label));
    }

    [Theory]
    [InlineData("{player:first-name#rou|}")]
    [InlineData("{\"text\"#rou|}")]
    [InlineData("{true#rou|}")]
    [InlineData("@requires \"text\"#rou|")]
    [InlineData("@requires flag:ready#rou|")]
    [InlineData("@requires friendly#rou|")]
    [InlineData("{faction:guild:tier#rou|}")]
    [InlineData("{(var:coins + var:missing)#rou|}")]
    [InlineData("{(var:missing + var:coins)#rou|}")]
    [InlineData("{(var:coins + \"text\")#rou|}")]
    [InlineData("{\"text\"#round#rou|}")]
    [InlineData("{\"text\"#round-up#rou|}")]
    [InlineData("{\"text\"#round-down#rou|}")]
    public void Numeric_modifier_completion_is_not_offered_for_nonnumeric_values(string line)
    {
        var (analysis, position) = Analyze("=== first\n" + line, VersionTwoManifest);

        Assert.DoesNotContain(StoryCompletion.Complete(analysis, position),
            item => item.Label is "round" or "round-up" or "round-down");
    }

    [Fact]
    public void Numeric_modifier_completion_handles_long_arithmetic_with_unknown_operand()
    {
        var expression = "var:missing" + string.Concat(Enumerable.Repeat(" + 1", 40));
        var (analysis, position) = Analyze("=== first\n{(" + expression + ")#rou|}", VersionTwoManifest);

        Assert.DoesNotContain(StoryCompletion.Complete(analysis, position),
            item => item.Label is "round" or "round-up" or "round-down");
    }

    [Fact]
    public void Numeric_modifier_completion_is_offered_without_an_explicit_version()
    {
        var (analysis, position) = Analyze("=== first\n@requires 1#rou|");

        Assert.Contains(StoryCompletion.Complete(analysis, position),
            item => item.Label is "round" or "round-up" or "round-down");
    }

    [Theory]
    [InlineData("@req|", "requires", "@req|uires flag:ready", "@requires", 2, 5)]
    [InlineData("@requires fla|", "flag:", "@requires fla|g:ready", "@requires flag:", 11, 14)]
    [InlineData("@requires player vis|", "visited", "@requires player vis|ited second", "@requires player visited", 18, 21)]
    [InlineData("{sce|}", "scene:", "{sce|ne:player:visits}", "{scene:}", 2, 5)]
    [InlineData("-> |", "END", "-> E|ND", "-> END", 4, 4)]
    [InlineData("{player:pro|}", "pronoun", "{player:pro|noun}", "{player:pronoun}", 9, 12)]
    [InlineData("{player:pronoun:ob|}", "object", "{player:pronoun:ob|ject}", "{player:pronoun:object}", 17, 19)]
    [InlineData("{item:rope#one-|}", "one-many", "{item:rope#one-|many(\"is\", \"are\")}", "{item:rope#one-many}", 12, 16)]
    [InlineData("{ima|", "image(", "{im|age(\"maps/camp\", \"Map\")}", "{image(", 2, 5)]
    public void Syntax_completion_and_hover_share_the_same_help(string partial, string label, string complete,
        string edited, int startColumn, int endColumn)
    {
        var (completionAnalysis, completionPosition) = Analyze("=== first\n" + partial);
        var completion = Assert.Single(StoryCompletion.Complete(completionAnalysis, completionPosition),
            item => item.Label == label);
        var (hoverAnalysis, hoverPosition) = Analyze("=== first\n" + complete);
        var hover = Assert.IsType<AuthoringHover>(StoryHover.Get(hoverAnalysis, hoverPosition));

        Assert.EndsWith("\n\n" + completion.Detail, hover.PlainText);
        Assert.Equal(new SourceLocation("main.tale", 2, startColumn), completion.Range.Start);
        Assert.Equal(new SourceLocation("main.tale", 2, endColumn), completion.Range.End);
        var source = partial.Replace("|", "");
        Assert.Equal(edited, Apply(source, startColumn, endColumn, completion.NewText));
    }

    [Theory]
    [InlineData("Normal prose sec|")]
    [InlineData("// -> sec|")]
    [InlineData("=== sec|")]
    [InlineData("@title sec|")]
    [InlineData("@requires \"sec|\" == \"second\"")]
    [InlineData("{unknown:h|}")]
    [InlineData("~ give |")]
    public void Avoids_irrelevant_scene_suggestions(string line)
    {
        var (analysis, position) = Analyze("=== first\n" + line);
        Assert.DoesNotContain(StoryCompletion.Complete(analysis, position), item => item.Label == "second");
    }

    [Theory]
    [InlineData("~ sce|")]
    [InlineData("~ give sce|")]
    [InlineData("~ set sce|")]
    [InlineData("~ set flag:ready; sce|")]
    public void Visit_counts_are_not_suggested_as_effect_targets(string line)
    {
        var (analysis, position) = Analyze("=== first\n" + line);
        Assert.DoesNotContain(StoryCompletion.Complete(analysis, position), item => item.Label == "scene:");
    }

    [Theory]
    [InlineData("flag", "@requires flag:|", "ready")]
    [InlineData("flag", "@requires flag:|", "player:")]
    [InlineData("var", "{var:|}", "coins")]
    [InlineData("var", "{var:|}", "player:")]
    [InlineData("faction", "{faction:|}", "guild")]
    [InlineData("faction", "{faction:|}", "player:")]
    [InlineData("item", "{item:|}", "rope")]
    [InlineData("item", "{item:|}", "player:")]
    [InlineData("flag", "@requires flag:player:|", "visits")]
    [InlineData("var", "{var:player:|}", "visits")]
    [InlineData("faction", "{faction:player:|}", "visits")]
    [InlineData("faction", "{faction:player:|}", "name")]
    [InlineData("item", "{item:player:|}", "visits")]
    [InlineData("item", "{item:player:|}", "name")]
    [InlineData("true", "{true:|}", "player:")]
    [InlineData("true", "{true:player:|}", "visits")]
    [InlineData("false", "{false:|}", "player:")]
    [InlineData("not", "@requires not:player:|", "visits")]
    public void Scene_ids_matching_builtin_words_complete_correctly(
        string scene, string line, string expected)
    {
        var (analysis, position) = Analyze($"=== first\n{line}\n=== {scene}\n-> END");
        Assert.Contains(StoryCompletion.Complete(analysis, position), item => item.Label == expected);
    }

    [Fact]
    public void Image_paths_do_not_offer_expression_completions()
    {
        var (analysis, position) = Analyze("=== first\n{image(\"sec|ond\", \"Map\")}");
        Assert.Empty(StoryCompletion.Complete(analysis, position));
    }

    [Theory]
    [InlineData("""{image("map", "{player:|}")}""")]
    [InlineData("""{image("map", "{player:|}")""")]
    [InlineData("""{image("map", "{player:|""")]
    [InlineData("""{image("map", "{player:|}""")]
    [InlineData("""{image("map", "{player:|)""")]
    [InlineData("""> guide: {image("map", "{player:|""")]
    [InlineData("""> guide: {image("map", "{player:|}""")]
    [InlineData("""* [Go {image("map", "{player:|""")]
    [InlineData("""* [Go {image("map", "{player:|}""")]
    public void Image_alt_text_offers_the_same_substitutions_as_prose(string marked)
    {
        var (analysis, position) = Analyze("=== first\n" + marked);
        Assert.Contains(StoryCompletion.Complete(analysis, position), item => item.Label == "first-name");
    }

    [Theory]
    [InlineData("""{image("map", "{player:fir""")]
    [InlineData("""{image("map", "{player:fir}""")]
    [InlineData("""{image("map", "{player:fir)""")]
    [InlineData("""> guide: {image("map", "{player:fir""")]
    [InlineData("""* [Go {image("map", "{player:fir""")]
    public void Unclosed_alt_quote_reports_only_the_missing_quote(string line)
    {
        var (analysis, _) = Analyze("=== first\n" + line + "|\n-> END");
        var errors = analysis.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        if (line.StartsWith("*", StringComparison.Ordinal))
        {
            Assert.Equal(["TW1011", "TW1014"], errors.Select(diagnostic => diagnostic.Code).Order());
        }
        else
        {
            var diagnostic = Assert.Single(errors);
            Assert.Equal("TW1014", diagnostic.Code);
        }

        var quote = Assert.Single(errors, diagnostic => diagnostic.Code == "TW1014");
        Assert.Contains("closing double quote", quote.Message);
        Assert.DoesNotContain(errors, diagnostic => diagnostic.Code is "TW1004" or "TW2001");
    }

    [Theory]
    [InlineData("""{"a \" #| literal"}""")]
    [InlineData("""{"a \\ #| literal"}""")]
    [InlineData("""{"a \" player:| literal"}""")]
    [InlineData("""{"a \" player:|""")]
    [InlineData("""{"bad\q player:|"}""")]
    [InlineData("""{player:pronoun#one-many("a \" player:|", "other")}""")]
    public void Escaped_string_source_extents_do_not_offer_expression_completions(string marked)
    {
        var (analysis, position) = Analyze("=== first\n" + marked);
        Assert.Empty(StoryCompletion.Complete(analysis, position));
    }

    [Theory]
    [InlineData("""{("a \" # literal")#cap|}""", "capitalize")]
    [InlineData("""{if "a \" player:" == player:fir|}yes{/if}""", "first-name")]
    public void Escapes_do_not_hide_completions_after_the_string(string marked, string expected)
    {
        var (analysis, position) = Analyze("=== first\n" + marked);
        Assert.Contains(StoryCompletion.Complete(analysis, position), item => item.Label == expected);
    }

    [Theory]
    [InlineData("game:\n  start: sec|", "second")]
    [InlineData("game:\n  start: |", "second")]
    [InlineData("game:\n  start: \"sec|ond\"", "second")]
    [InlineData("game:\n  start: \"\\u0073ec|ond\"", "second")]
    [InlineData("game:\n  ruleset: {base: rp|}", "rpg")]
    [InlineData("game:\n  ruleset: {base: rpg, disable: [h|]}", "hp")]
    [InlineData("characters:\n  player:\n    first-name: Ada\n    inventory: [ro|]", "rope")]
    [InlineData("characters:\n  player:\n    first-name: Ada\n    stats: {h|: 10}", "hp")]
    [InlineData("items:\n  rope:\n    name: Rope\n    modifiers: {h|: 1}", "hp")]
    [InlineData("game:\n  creation:\n    stats: {h|: [10, 15]}", "hp")]
    [InlineData("game:\n  creation:\n    presets:\n      strong:\n        stats: {h|: 15}", "hp")]
    [InlineData("characters:\n  player:\n    first-name: Ada\n    inventory: {ro|: 1}", "rope")]
    [InlineData("triggers:\n  - id: check\n    when: 'flag:re|'\n    do: set flag:ready", "ready")]
    [InlineData("triggers:\n  - id: redirect\n    when: true\n    do:\n      divert: sec|", "second")]
    [InlineData("triggers:\n  - id: redirect\n    when: true\n    do:\n      divert: \"sec|ond\"", "second")]
    [InlineData("triggers:\n  - id: redirect\n    when: true\n    do:\n      divert: \"\\u0073ec|ond\"", "second")]
    [InlineData("triggers:\n  - id: redirect\n    when: true\n    do:\n      divert: |", "second")]
    [InlineData("triggers:\n  - id: redirect\n    when: true\n    do:\n      divert: |", "END")]
    [InlineData("triggers:\n  - id: redirect\n    when: true\n    do:\n      divert: E|", "END")]
    public void Completes_manifest_story_values_and_expressions(string fragment, string expected)
    {
        // Replace duplicate top-level declarations so YAML remains parseable.
        var fragmentLines = fragment.Split('\n');
        var yaml = string.Join('\n', Manifest.Split('\n').TakeWhile(line => line != ""));
        var lines = yaml.Split('\n').ToList();
        if (fragmentLines[0] == "game:")
        {
            var property = fragmentLines[1].TrimStart().Split(':')[0];
            var start = lines.FindIndex(line => line.StartsWith($"  {property}:", StringComparison.Ordinal));
            if (start >= 0)
            {
                var end = start + 1;
                while (end < lines.Count && (lines[end].StartsWith("    ", StringComparison.Ordinal) || lines[end].Length == 0)) end++;
                lines.RemoveRange(start, end - start);
            }
            var gameEnd = lines.FindIndex(line => line == "game:") + 1;
            while (gameEnd < lines.Count &&
                (lines[gameEnd].StartsWith("  ", StringComparison.Ordinal) || lines[gameEnd].Length == 0)) gameEnd++;
            lines.InsertRange(gameEnd, fragmentLines.Skip(1));
            yaml = string.Join('\n', lines);
        }
        else
        {
            var key = fragmentLines[0].Split(':')[0];
            var start = lines.FindIndex(line => line.StartsWith(key + ":", StringComparison.Ordinal));
            if (start >= 0)
            {
                var end = start + 1;
                while (end < lines.Count && (lines[end].StartsWith(' ') || lines[end].Length == 0)) end++;
                lines.RemoveRange(start, end - start);
            }
            yaml = string.Join('\n', lines) + "\n" + fragment;
        }
        var caret = yaml.IndexOf('|');
        var text = yaml.Remove(caret, 1);
        var position = Position(StorySource.ManifestFileName, yaml[..caret]);
        var source = new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = text,
            ["main.tale"] = "=== first\n-> second\n=== second\n-> END"
        });
        var analysis = StoryAnalyzer.Analyze(source);
        Assert.True(StoryCompletion.Complete(analysis, position).Any(item => item.Label == expected),
            $"At {position}: {string.Join("; ", analysis.CompletionSitesAt(position).Select(site => $"{site.Text} {site.Range}"))}");
    }

    [Fact]
    public void Replaces_the_entire_token_and_preserves_utf16_and_crlf_positions()
    {
        var (analysis, position) = Analyze("=== first\r\nA 🦑 {player:first-name#cap|italize}\r\n-> END");
        var item = Assert.Single(StoryCompletion.Complete(analysis, position), item => item.Label == "capitalize");
        Assert.Equal(new SourceLocation("main.tale", 2, 25), item.Range.Start);
        Assert.Equal(new SourceLocation("main.tale", 2, 35), item.Range.End);
    }

    [Fact]
    public void Missing_project_metadata_is_explicitly_unavailable()
    {
        var (analysis, position) = Analyze("=== first\n-> sec|");
        analysis = analysis.WithDiagnostic(new(DiagnosticSeverity.Error, "TW5001", "Missing metadata", new(StorySource.ManifestFileName, 1, 1)));
        Assert.Throws<InvalidOperationException>(() => StoryCompletion.Complete(analysis, position));
    }

    [Fact]
    public void Broken_yaml_has_no_fabricated_manifest_completions()
    {
        var source = new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = "game:\n  start: \"sec",
            ["main.tale"] = "=== second\n-> END"
        });
        var analysis = StoryAnalyzer.Analyze(source);
        Assert.NotEmpty(analysis.Diagnostics);
        Assert.Empty(StoryCompletion.Complete(analysis, new(StorySource.ManifestFileName, 1, 12)));
    }

    [Fact]
    public void Numeric_effect_operands_do_not_offer_new_effect_commands()
    {
        var (analysis, position) = Analyze("=== first\n~ player:hp += |");
        var items = StoryCompletion.Complete(analysis, position);
        Assert.Contains(items, item => item.Label == "var:");
        Assert.DoesNotContain(items, item => item.Label is "set" or "clear" or "give" or "take");
    }

    [Theory]
    [InlineData("give")]
    [InlineData("take")]
    public void Inventory_quantity_is_a_numeric_operand_not_an_item_or_effect_slot(string command)
    {
        var (analysis, position) = Analyze($"=== first\n~ {command} player rope |");
        var items = StoryCompletion.Complete(analysis, position);
        Assert.Contains(items, item => item.Label == "var:");
        Assert.Contains(items, item => item.Label == "player");
        Assert.DoesNotContain(items, item => item.Label is "rope" or "set" or "clear" or "give" or "take" or "flag:");
    }

    [Fact]
    public void Pronoun_property_completion_offers_forms_and_explicit_possessive_properties()
    {
        var (analysis, position) = Analyze("=== first\n{player:pronoun:|}");
        var forms = StoryCompletion.Complete(analysis, position);
        Assert.Equal(["object", "possessive-pronoun", "reflexive", "subject"], forms.Select(item => item.Label));
        Assert.Contains("Possessive pronoun", Assert.Single(forms, item => item.Label == "possessive-pronoun").Detail);

        (analysis, position) = Analyze("=== first\n{player:pronoun:possessive-pronoun:|}");
        var values = StoryCompletion.Complete(analysis, position);
        Assert.Equal(["determiner", "independent"], values.Select(item => item.Label));
        Assert.Contains("before a noun", Assert.Single(values, item => item.Label == "determiner").Detail);
        Assert.Contains("stands alone", Assert.Single(values, item => item.Label == "independent").Detail);
    }

    [Theory]
    [InlineData("{player:first-name#|}")]
    [InlineData("{player:pronoun#capitalize#|}")]
    public void Pronoun_forms_are_not_offered_as_modifiers(string line)
    {
        var (analysis, position) = Analyze("=== first\n" + line);
        Assert.DoesNotContain(StoryCompletion.Complete(analysis, position), item => item.Label is "object" or "reflexive" or "subject");
    }

    [Theory]
    [InlineData("{player:pronoun#|}", true)]
    [InlineData("{player:pronoun#one-|}", true)]
    [InlineData("{player:pronoun:object#|}", true)]
    [InlineData("{player:pronoun:subject#|}", true)]
    [InlineData("{player:pronoun:reflexive#capitalize#|}", true)]
    [InlineData("{player:pronoun:possessive-pronoun:determiner#|}", true)]
    [InlineData("{(player:pronoun:possessive-pronoun:independent)#|}", true)]
    [InlineData("{player:pronoun:unknown#|}", false)]
    [InlineData("{\"#literal\"#|}", false)]
    [InlineData("{player:first-name#|}", false)]
    [InlineData("{item:rope#|}", true)]
    [InlineData("{(item:rope)#upper#|}", true)]
    [InlineData("{item:missing#|}", false)]
    public void One_many_completion_requires_a_pronoun_or_item_reference(string line, bool offered)
    {
        var (analysis, position) = Analyze("=== first\n" + line);
        var matches = StoryCompletion.Complete(analysis, position).Where(item => item.Label == "one-many").ToArray();
        Assert.Equal(offered ? 1 : 0, matches.Length);
        if (offered) Assert.Contains("singular", matches[0].Detail);
    }

    [Theory]
    [InlineData("~ player:h|p-=3", "hp", "~ player:hp-=3")]
    [InlineData("~ player:h|p+=3", "hp", "~ player:hp+=3")]
    [InlineData("{player:pronoun:|}", "object", "{player:pronoun:object}")]
    [InlineData("{item:rope#one-|many}", "one-many", "{item:rope#one-many}")]
    [InlineData("{item:rope#th|at}", "that", "{item:rope#that}")]
    [InlineData("{player:pronoun:pos|:", "possessive-pronoun", "{player:pronoun:possessive-pronoun:")]
    [InlineData("{player:pronoun:possessive-pronoun:in|dependent}", "independent", "{player:pronoun:possessive-pronoun:independent}")]
    [InlineData("{if (player:pronoun:ob|ject == \"them\")}yes{/if}", "object", "{if (player:pronoun:object == \"them\")}yes{/if}")]
    [InlineData("~ var:word = (player:pronoun:possessive-pronoun:in|dependent)", "independent", "~ var:word = (player:pronoun:possessive-pronoun:independent)")]
    [InlineData("@requires flag:door-|", "door-open", "@requires flag:door-open")]
    [InlineData("~ player:hp|-=3", "hp", "~ player:hp-=3")]
    [InlineData("~ player:hp| - 3", "hp", "~ player:hp - 3")]
    [InlineData("~ player:hp|- 3", "hp", "~ player:hp- 3")]
    [InlineData("~ player:hp -= player:h|p-", "hp", "~ player:hp -= player:hp-")]
    [InlineData("~ player:hp -= var:co|ins-", "coins", "~ player:hp -= var:coins-")]
    [InlineData("~ player:hp -= faction:gu|ild-", "guild", "~ player:hp -= faction:guild-")]
    [InlineData("~ faction:guild:sta|nding += 1", "standing", "~ faction:guild:standing += 1")]
    [InlineData("{faction:gu|ild:name}", "guild", "{faction:guild:name}")]
    [InlineData("{faction:gu|ild:tier}", "guild", "{faction:guild:tier}")]
    [InlineData("{faction:gu|ild:standing}", "guild", "{faction:guild:standing}")]
    [InlineData("@requires faction:gu|ild:tier == hostile", "guild", "@requires faction:guild:tier == hostile")]
    [InlineData("{faction:guild:na|me}", "name", "{faction:guild:name}")]
    [InlineData("{faction:guild:sta|nding}", "standing", "{faction:guild:standing}")]
    [InlineData("{faction:guild:|}", "name", "{faction:guild:name}")]
    [InlineData("{item:rope:na|me}", "name", "{item:rope:name}")]
    [InlineData("{item:rope:|}", "name", "{item:rope:name}")]
    [InlineData("@requires va|r:coins > 0", "var:", "@requires var:coins > 0")]
    [InlineData("@requires player vis|ited first", "visited", "@requires player visited first")]
    [InlineData("@requires va|", "var:", "@requires var:")]
    [InlineData("@requires player vis|", "visited", "@requires player visited")]
    [InlineData("{sce|ne:player:visits}", "scene:", "{scene:player:visits}")]
    [InlineData("{1 + sce|}", "scene:", "{1 + scene:}")]
    [InlineData("{scene:pla|yer:visits}", "player:", "{scene:player:visits}")]
    [InlineData("{scene:player:vis|its}", "visits", "{scene:player:visits}")]
    [InlineData("::: skill-check athletics dc sce|", "scene:", "::: skill-check athletics dc scene:")]
    [InlineData("~ var:coins = sce|", "scene:", "~ var:coins = scene:")]
    [InlineData("~ give player rope sce|", "scene:", "~ give player rope scene:")]
    [InlineData("{item:ro|pe}", "rope", "{item:rope}")]
    [InlineData("~ give player rope va|", "var:", "~ give player rope var:")]
    [InlineData("~ take player rope gu|", "guide", "~ take player rope guide")]
    public void Applying_completion_preserves_operators_and_existing_delimiters(string marked, string label, string expected)
    {
        var (analysis, position) = Analyze("=== first\n" + marked);
        var item = Assert.Single(StoryCompletion.Complete(analysis, position), item => item.Label == label);
        var original = marked.Replace("|", "");
        Assert.Equal(expected, Apply(original, item.Range.Start.Column, item.Range.End.Column, item.NewText));
    }

    [Theory]
    [InlineData("va|r\\u003acoins > 0", "var:", "var\\u003acoins > 0")]
    [InlineData("player vis|ited first", "visited", "player visited first")]
    [InlineData("va|", "var:", "var:")]
    [InlineData("flag:door\\u002d|", "door-open", "flag:door-open")]
    [InlineData("faction:gu|ild\\u003aname == item:rope", "guild", "faction:guild\\u003aname == item:rope")]
    public void Applying_yaml_completion_preserves_decoded_delimiters(string expression, string label, string expected)
    {
        var marked = Manifest + "\ntriggers:\n  - id: check\n    when: \"" + expression + "\"\n    do: set flag:ready";
        var caret = marked.IndexOf('|');
        var position = Position(StorySource.ManifestFileName, marked[..caret]);
        var yaml = marked.Remove(caret, 1);
        var source = new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = yaml, ["main.tale"] = "=== first\n-> END"
        });
        var analysis = StoryAnalyzer.Analyze(source);
        var item = Assert.Single(StoryCompletion.Complete(analysis, position), item => item.Label == label);
        var line = yaml.Split('\n')[position.Line - 1];
        Assert.Equal("    when: \"" + expected + "\"",
            Apply(line, item.Range.Start.Column, item.Range.End.Column, item.NewText));
    }

    [Theory]
    [InlineData("hp")]
    [InlineData("focus")]
    public void Disable_candidates_use_selected_base_not_final_story_stats(string disabled)
    {
        var options = new CompilerOptions
        {
            Rulesets = new Dictionary<string, Func<Ruleset>>(CompilerOptions.DefaultRulesets())
            {
                ["project"] = () => new RulesetBuilder("project")
                    .AddStat(new(new("focus"), "Focus", StatCategory.Custom, 0, 10, 5)).Build()
            }
        };
        var baseName = disabled == "hp" ? "rpg" : "project";
        var yaml = Manifest.Replace("  start: first\n  ruleset: rpg", $"  start: first\n  ruleset:\n    base: {baseName}\n    disable: [{disabled}]\n    stats:\n      - id: added\n        min: 0\n        max: 10");
        var source = new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = yaml, ["main.tale"] = "=== first\n{player:added}\n-> END"
        });
        var analysis = AuthoringProjectMetadata.Export(options).Analyze(source);
        var disabledIndex = yaml.IndexOf($"[{disabled}]", StringComparison.Ordinal) + 1;
        var items = StoryCompletion.Complete(analysis,
            Position(StorySource.ManifestFileName, yaml[..disabledIndex]));
        Assert.Contains(items, item => item.Label == disabled);
        Assert.DoesNotContain(items, item => item.Label == "added");
        if (baseName == "project") Assert.DoesNotContain(items, item => item.Label == "hp");
        var ordinary = StoryCompletion.Complete(analysis, new("main.tale", 2, 9));
        Assert.Contains(ordinary, item => item.Label == "added");
        Assert.DoesNotContain(ordinary, item => item.Label == disabled);
    }

    [Theory]
    [InlineData("|")]
    [InlineData("gr|")]
    [InlineData("\"gr|\"")]
    public void Governing_attribute_completion_uses_only_final_enabled_attributes(string markedValue)
    {
        var marked = Manifest.Replace("  start: first\n  ruleset: rpg", """
              start: first
              ruleset:
                base: rpg
                disable: [str]
                stats:
                  - {id: tracking, category: skill, governing-attribute: VALUE}
                  - {id: grit, category: attribute}
                  - {id: courage, category: custom}
            """.Replace("VALUE", markedValue));
        var caret = marked.IndexOf('|');
        var analysis = StoryAnalyzer.Analyze(new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = marked.Remove(caret, 1),
            ["main.tale"] = "=== first\n-> END",
        }));
        var items = StoryCompletion.Complete(analysis, Position(StorySource.ManifestFileName, marked[..caret]));
        var grit = Assert.Single(items, item => item.Label == "grit");
        Assert.Contains("attribute", grit.Detail);
        Assert.DoesNotContain(items, item => item.Label is "str" or "tracking" or "courage" or "hp");
        if (markedValue == "|") Assert.Contains(items, item => item.Label == "dex");
    }

    [Theory]
    [InlineData("characters:\n  player: {first-name: Ada, inventory: [|]}", "rope", "[rope]")]
    [InlineData("characters:\n  player: {first-name: Ada, inventory: [ | ]}", "rope", "[ rope ]")]
    [InlineData("characters:\n  player: {first-name: Ada, inventory: [  |]}", "rope", "[  rope]")]
    [InlineData("characters:\n  player: {first-name: Ada, inventory: [\n    |]}", "rope", "    rope]")]
    [InlineData("ruleset: {base: rpg, disable: [|]}", "hp", "[hp]")]
    [InlineData("ruleset: {base: rpg, disable: [ | ]}", "hp", "[ hp ]")]
    [InlineData("ruleset: {base: rpg, disable: [|  ]}", "hp", "[hp  ]")]
    [InlineData("ruleset: {base: rpg, disable: [\n  |]}", "hp", "  hp]")]
    public void Empty_flow_reference_lists_offer_insertion_edits(string fragment, string label, string expectedList)
    {
        var marked = "game:\n  id: flow\n  title: Flow\n  start: first\n" +
            (fragment.StartsWith("ruleset", StringComparison.Ordinal)
                ? "  " + fragment.Replace("\n", "\n  ", StringComparison.Ordinal)
                : "items: {rope: Rope}\n" + fragment);
        var caret = marked.IndexOf('|');
        var position = Position(StorySource.ManifestFileName, marked[..caret]);
        var yaml = marked.Remove(caret, 1);
        var analysis = StoryAnalyzer.Analyze(new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = yaml, ["main.tale"] = "=== first\n-> END"
        }));
        var item = Assert.Single(StoryCompletion.Complete(analysis, position), item => item.Label == label);
        Assert.Equal(position, item.Range.Start);
        Assert.Equal(position, item.Range.End);
        var line = yaml.Split('\n')[position.Line - 1];
        Assert.Contains(expectedList, Apply(line, item.Range.Start.Column, item.Range.End.Column, item.NewText));
    }

    [Fact]
    public void Empty_disable_list_retains_base_only_candidates()
    {
        var options = new CompilerOptions
        {
            Rulesets = new Dictionary<string, Func<Ruleset>>(CompilerOptions.DefaultRulesets())
            {
                ["project"] = () => new RulesetBuilder("project")
                    .AddStat(new(new("focus"), "Focus", StatCategory.Custom, 0, 10, 5)).Build()
            }
        };
        var marked = Manifest.Replace("  start: first\n  ruleset: rpg",
            "  start: first\n  ruleset:\n    base: project\n    disable: [ | ]\n    stats: [{id: added, min: 0, max: 10}]");
        var caret = marked.IndexOf('|');
        var analysis = AuthoringProjectMetadata.Export(options).Analyze(new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = marked.Remove(caret, 1), ["main.tale"] = "=== first\n-> END"
        }));
        var items = StoryCompletion.Complete(analysis, Position(StorySource.ManifestFileName, marked[..caret]));
        Assert.Equal("focus", Assert.Single(items).Label);
    }

    private static string Apply(string line, int start, int end, string newText) =>
        line[..(start - 1)] + newText + line[(end - 1)..];

    [Theory]
    [InlineData("Can.", "Can.Open-door")]
    [InlineData("Can.Op", "Can.Open-door")]
    [InlineData("Can-", "Can-Go")]
    public void Predicate_completion_replaces_the_whole_dotted_or_hyphenated_name(string prefix, string expected)
    {
        var marked = $"=== first\n@requires @{prefix}|";
        var caret = marked.IndexOf('|');
        var options = new CompilerOptions
        {
            Predicates = new NamedPredicateRegistry()
                .Register("Can.Open-door", _ => throw new InvalidOperationException("Must not execute during analysis."))
                .Register("Can-Go", _ => true),
        };
        var analysis = AuthoringProjectMetadata.Export(options).Analyze(new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = Manifest,
            ["main.tale"] = marked.Remove(caret, 1),
        }));
        var item = Assert.Single(StoryCompletion.Complete(analysis, Position("main.tale", marked[..caret])),
            completion => completion.Label == expected);
        Assert.Equal($"@requires @{expected}",
            Apply(marked.Split('\n')[1].Replace("|", ""), item.Range.Start.Column, item.Range.End.Column, item.NewText));
    }

    [Fact]
    public void Loop_names_complete_only_inside_the_inventory_loop()
    {
        var (analysis, position) = Analyze(
            "=== first\n{for gear in player:inventory}\n{g|}\n{/for}", LoopManifest);
        var completion = Assert.Single(StoryCompletion.Complete(analysis, position),
            item => item.Label == "gear");
        Assert.Equal("Variable: loop item (player:inventory)", completion.Detail);

        (analysis, position) = Analyze(
            "=== first\n{for gear in player:inventory}\n{g|", LoopManifest);
        Assert.Contains(StoryCompletion.Complete(analysis, position), item => item.Label == "gear");

        (analysis, position) = Analyze(
            "=== first\n{for gear in player:inventory}\n{|}\n{/for}", LoopManifest);
        Assert.Contains(StoryCompletion.Complete(analysis, position),
            item => item.Label == "gear" && item.Detail == "Variable: loop item (player:inventory)");

        (analysis, position) = Analyze(
            "=== first\n{gear|}\n{for gear in player:inventory}\n{gear}\n{/for}", LoopManifest);
        Assert.Empty(StoryCompletion.Complete(analysis, position));

        (analysis, position) = Analyze(
            "=== first\n{for gear in player:inventory}\n{gear}\n{/for}\n{gear|}", LoopManifest);
        Assert.Empty(StoryCompletion.Complete(analysis, position));

        (analysis, position) = Analyze(
            "=== first\n{for 3}\n{g|}\n{/for}", LoopManifest);
        Assert.Empty(StoryCompletion.Complete(analysis, position));
    }

    [Theory]
    [InlineData("{gear:|}")]
    [InlineData("{var:chosen:|}")]
    public void Loop_and_item_variable_property_completion_offer_name_and_common_item_properties(string marked)
    {
        var (analysis, position) = Analyze(
            $"=== first\n{{for gear in player:inventory}}\n{marked}\n{{/for}}", LoopManifest);
        var labels = StoryCompletion.Complete(analysis, position).Select(item => item.Label).ToArray();
        Assert.Contains("name", labels);
        Assert.Contains("weight", labels);
        Assert.Contains("material", labels);
    }

    [Theory]
    [InlineData("{if player has ge|}")]
    [InlineData("~ take player ge|")]
    [InlineData("~ give player ge|")]
    [InlineData("{player:inventory:ge|}")]
    public void Loop_names_complete_in_item_operand_positions(string marked)
    {
        var (analysis, position) = Analyze(
            $"=== first\n{{for gear in player:inventory}}\n{marked}\n{{/for}}", LoopManifest);
        Assert.Contains(StoryCompletion.Complete(analysis, position), item => item.Label == "gear");
    }

    [Theory]
    [InlineData("{gear#|}")]
    [InlineData("{gear:name#|}")]
    public void Loop_item_agreement_modifier_completes_after_its_name_reference(string marked)
    {
        var (analysis, position) = Analyze(
            $"=== first\n{{for gear in player:inventory}}\n{marked}\n{{/for}}", LoopManifest);
        Assert.Contains(StoryCompletion.Complete(analysis, position), item => item.Label == "one-many");
    }

    private static (StoryAnalysis Analysis, SourceLocation Position) Analyze(string marked, string manifest = Manifest)
    {
        var caret = marked.IndexOf('|');
        var position = Position("main.tale", marked[..caret]);
        var source = new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = manifest,
            ["main.tale"] = marked.Remove(caret, 1),
            ["other.tale"] = "=== second\n-> END"
        });
        return (StoryAnalyzer.Analyze(source), position);
    }

    private static (StoryAnalysis Analysis, SourceLocation Position, StorySource Source) AnalyzeReusable(string marked)
    {
        var caret = marked.IndexOf('|');
        var source = new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = Manifest,
            ["main.tale"] = $"=== start\n{marked.Remove(caret, 1)}\n-> END",
            ["other.tale"] = """
                === reuse-scene
                -> END
                === reuse-fragment
                @fragment
                Reusable prose.
                === reuse-partial
                @partial
                ~ set flag:ready
                """,
        });
        return (StoryAnalyzer.Analyze(source), Position("main.tale", $"=== start\n{marked[..caret]}"), source);
    }

    private static SourceLocation Position(string file, string prefix)
    {
        var lines = prefix.ReplaceLineEndings("\n").Split('\n');
        return new(file, lines.Length, lines[^1].Length + 1);
    }
}
