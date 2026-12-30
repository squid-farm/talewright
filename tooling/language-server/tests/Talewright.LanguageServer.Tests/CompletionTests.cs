using System.Text.Json;
using Talewright.Authoring;
using Talewright.Talemark.Analysis;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Vocabulary;

namespace Talewright.LanguageServer.Tests;

public sealed partial class ServerTests
{
    [Fact]
    public async Task Manifest_item_initializer_completes_dotted_item_ids_without_replacing_prefix()
    {
        await using var client = new Client();
        const string marked = """
            game: { id: item-completion, title: Item completion, start: start, talemark: 2 }
            characters: { player: { first-name: Ada } }
            items: { weapon.knife: Knife, weapon.sword: Sword, rope: Rope }
            vars: { chosen: item:weapon.k|ni }
            """;
        File.WriteAllText(client.PathOf(StorySource.ManifestFileName), marked.Replace("|", "", StringComparison.Ordinal));
        File.WriteAllText(client.PathOf("start.tale"), "=== start\n-> END");
        await client.Initialize();
        await client.Open(StorySource.ManifestFileName, marked.Replace("|", "", StringComparison.Ordinal), 1);
        var completions = Items(await Completion(client, StorySource.ManifestFileName, marked));
        var knife = Assert.Single(completions, HasLabel("weapon.knife"));
        Assert.DoesNotContain(completions, HasLabel("rope"));
        var edit = knife.GetProperty("textEdit");
        Assert.Equal("weapon.knife", edit.GetProperty("newText").GetString());
        var line = marked.Split('\n')[3].Replace("|", "", StringComparison.Ordinal);
        var start = line.IndexOf("weapon.kni", StringComparison.Ordinal);
        Assert.Equal(start, edit.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
        Assert.Equal(start + "weapon.kni".Length, edit.GetProperty("range").GetProperty("end").GetProperty("character").GetInt32());
    }

    [Fact]
    public async Task Manifest_initialized_item_variable_completion_reports_item_type()
    {
        await using var client = new Client();
        File.WriteAllText(client.PathOf(StorySource.ManifestFileName), """
            game: { id: item-completion, title: Item completion, start: start, talemark: 2 }
            characters: { player: { first-name: Ada } }
            items: { sword: Sword }
            vars: { chosen: item:sword }
            """);
        const string marked = "=== start\n{var:cho|}\n-> END";
        File.WriteAllText(client.PathOf("start.tale"), marked.Replace("|", "", StringComparison.Ordinal));
        await client.Initialize();
        await client.Open("start.tale", marked.Replace("|", "", StringComparison.Ordinal), 1);
        var chosen = Assert.Single(Items(await Completion(client, "start.tale", marked)), HasLabel("chosen"));
        Assert.Equal("Variable: item", chosen.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Item_variable_properties_complete_in_reads_and_effects_with_whole_token_replacement()
    {
        await using var client = new Client();
        File.WriteAllText(client.PathOf(StorySource.ManifestFileName), """
            game: { id: item-completion, title: Item completion, start: start, talemark: 2 }
            characters: { player: { first-name: Ada } }
            items:
              sword: { name: Sword, weapon.sharpness: 5 }
              shield: { name: Shield, material: iron }
            vars: { chosen: item:sword, ordinary: 1 }
            """);
        const string source = "=== start\n{var:chosen:weapon.sha}\n~ var:chosen:weapon.sha = 3\n~ var:ordinary:\n-> END";
        await client.Initialize();
        await client.Open("start.tale", source, 1);
        foreach (var marked in new[]
                 {
                     source.Replace("weapon.sha}", "weapon.s|ha}", StringComparison.Ordinal),
                     source.Replace("weapon.sha = 3", "weapon.s|ha = 3", StringComparison.Ordinal),
                 })
        {
            var items = Items(await Completion(client, "start.tale", marked));
            var completion = Assert.Single(items, HasLabel("weapon.sharpness"));
            Assert.DoesNotContain(items, HasLabel("material"));
            var range = completion.GetProperty("textEdit").GetProperty("range");
            var line = source.Split('\n')[range.GetProperty("start").GetProperty("line").GetInt32()];
            var start = line.IndexOf("weapon.sha", StringComparison.Ordinal);
            Assert.Equal(start, range.GetProperty("start").GetProperty("character").GetInt32());
            Assert.Equal(start + "weapon.sha".Length, range.GetProperty("end").GetProperty("character").GetInt32());
        }
        var names = Items(await Completion(client, "start.tale",
            source.Replace("var:ordinary:", "var:ordinary:|", StringComparison.Ordinal)));
        Assert.DoesNotContain(names, HasLabel("name"));
    }

    [Fact]
    public async Task Held_item_property_completion_uses_declared_properties()
    {
        await using var client = new Client();
        File.WriteAllText(client.PathOf(StorySource.ManifestFileName), """
            game: { id: held-item-completion, title: Held item completion, start: start, talemark: 2 }
            characters:
              player: { first-name: Ada }
            items:
              sword: { name: Sword, sharpness: 5, material: iron }
            """);
        await client.Initialize();
        const string marked = "=== start\n{player:inventory:sword:sha|}\n-> END";
        await client.Open("start.tale", marked.Replace("|", "", StringComparison.Ordinal), 1);

        var items = Items(await Completion(client, "start.tale", marked));
        var sharpness = Assert.Single(items, HasLabel("sharpness"));

        Assert.Equal("sharpness", sharpness.GetProperty("textEdit").GetProperty("newText").GetString());
    }

    [Fact]
    public async Task Held_item_completion_matches_declared_properties_for_divisible_and_non_divisible_items()
    {
        await using var client = new Client();
        File.WriteAllText(client.PathOf(StorySource.ManifestFileName), """
            game: { id: held-item-properties, title: Held item properties, start: start, talemark: 2 }
            characters:
              player: { first-name: Ada }
            items:
              sword: { name: Sword, sharpness: 5, material: iron }
              gold: { name: Gold, divisible: true, purity: 99 }
            """);
        await client.Initialize();
        const string source = "=== start\n{player:inventory:sword:}\n{item:sword:}\n{player:inventory:gold:pur}\n-> END";
        await client.Open("start.tale", source, 1);

        var heldLabels = Items(await Completion(client, "start.tale",
                source.Replace("{player:inventory:sword:}", "{player:inventory:sword:|}", StringComparison.Ordinal)))
            .Select(item => item.GetProperty("label").GetString()).ToArray();
        var declaredLabels = Items(await Completion(client, "start.tale",
                source.Replace("{item:sword:}", "{item:sword:|}", StringComparison.Ordinal)))
            .Select(item => item.GetProperty("label").GetString()).ToArray();
        var divisibleLabels = Items(await Completion(client, "start.tale",
                source.Replace("{player:inventory:gold:pur}", "{player:inventory:gold:pur|}", StringComparison.Ordinal)))
            .Select(item => item.GetProperty("label").GetString()).ToArray();

        Assert.Equal(new[] { "count", "material", "name", "sharpness" }, heldLabels);
        Assert.Equal(new[] { "material", "name", "sharpness" }, declaredLabels);
        Assert.Collection(divisibleLabels, label => Assert.Equal("purity", label));
    }

    [Fact]
    public async Task Completion_can_use_the_request_snapshot_after_a_newer_document_change()
    {
        await using var client = new Client();
        DeclareRpg(client);
        await client.Initialize();
        const string prefix = "=== start\n::: skill-check player perception dc 12\n    ";
        const string suffix = " { set flag:ready } -> END\n";
        await client.Open("start.tale", prefix + "su" + suffix, 1);
        await client.Change("start.tale", prefix + "suc" + suffix, 2);
        var response = await client.Request("textDocument/completion", new
        {
            textDocument = new { uri = client.UriOf("start.tale") },
            position = new { line = 2, character = 6 },
            talewrightCompletionText = prefix + "su" + suffix
        });
        var item = Assert.Single(Items(response), HasLabel("success:"));
        Assert.Equal(6, item.GetProperty("textEdit").GetProperty("range").GetProperty("end")
            .GetProperty("character").GetInt32());

        var current = Assert.Single(Items(await Completion(client, "start.tale", prefix + "suc|" + suffix)),
            HasLabel("success:"));
        Assert.Equal(7, current.GetProperty("textEdit").GetProperty("range").GetProperty("end")
            .GetProperty("character").GetInt32());

        await client.Change("start.tale", prefix + "success" + suffix, 3);
        response = await client.Request("textDocument/completion", new
        {
            textDocument = new { uri = client.UriOf("start.tale") },
            position = new { line = 2, character = 7 },
            talewrightCompletionText = prefix + "succes" + suffix
        });
        item = Assert.Single(Items(response), HasLabel("success:"));
        Assert.Equal(10, item.GetProperty("textEdit").GetProperty("range").GetProperty("end")
            .GetProperty("character").GetInt32());
    }

    [Fact]
    public async Task Fragment_and_partial_completions_keep_name_edits_and_receiving_slots_separate()
    {
        await using var client = new Client();
        File.WriteAllText(client.PathOf("reusable.tale"), """
            === reuse-scene
            -> END
            === reuse-fragment
            @fragment
            Shared prose.
            === reuse-partial
            @partial
            ~ set flag:ready
            """);
        await client.Initialize();

        const string fragmentMarked = "=== start\n{fragment reu|se-fragment}\n-> END";
        await client.Open("start.tale", fragmentMarked.Replace("|", "", StringComparison.Ordinal), 1);
        var fragment = Assert.Single(Items(await Completion(client, "start.tale", fragmentMarked)),
            HasLabel("reuse-fragment"));
        Assert.Equal("reuse-fragment", fragment.GetProperty("textEdit").GetProperty("newText").GetString());
        var fragmentRange = fragment.GetProperty("textEdit").GetProperty("range");
        Assert.Equal(10, fragmentRange.GetProperty("start").GetProperty("character").GetInt32());
        Assert.Equal(24, fragmentRange.GetProperty("end").GetProperty("character").GetInt32());

        const string partialMarked = "=== start\n{partial reu|se-partial}\n-> END";
        await client.Change("start.tale", partialMarked.Replace("|", "", StringComparison.Ordinal), 2);
        var partial = Assert.Single(Items(await Completion(client, "start.tale", partialMarked)),
            HasLabel("reuse-partial"));
        Assert.Equal("reuse-partial", partial.GetProperty("textEdit").GetProperty("newText").GetString());
        var partialRange = partial.GetProperty("textEdit").GetProperty("range");
        Assert.Equal(9, partialRange.GetProperty("start").GetProperty("character").GetInt32());
        Assert.Equal(22, partialRange.GetProperty("end").GetProperty("character").GetInt32());

        const string sceneMarked = "=== start\n-> reuse|scene\n-> END";
        await client.Change("start.tale", sceneMarked.Replace("|", "", StringComparison.Ordinal), 3);
        var scene = Assert.Single(Items(await Completion(client, "start.tale", sceneMarked)));
        Assert.Equal("reuse-scene", scene.GetProperty("label").GetString());

        const string emptyFragment = "=== start\n{fragment   |";
        await client.Change("start.tale", emptyFragment.Replace("|", "", StringComparison.Ordinal), 4);
        var emptyFragmentItem = Assert.Single(Items(await Completion(client, "start.tale", emptyFragment)),
            HasLabel("reuse-fragment"));
        var emptyFragmentRange = emptyFragmentItem.GetProperty("textEdit").GetProperty("range");
        Assert.Equal(emptyFragmentRange.GetProperty("start").GetProperty("character").GetInt32(),
            emptyFragmentRange.GetProperty("end").GetProperty("character").GetInt32());

        const string emptyPartial = "=== start\n{partial   |";
        await client.Change("start.tale", emptyPartial.Replace("|", "", StringComparison.Ordinal), 5);
        Assert.Contains(Items(await Completion(client, "start.tale", emptyPartial)), HasLabel("reuse-partial"));

        const string choiceLabelPartial = "=== start\n@choice-label {partial reu|";
        await client.Change("start.tale", choiceLabelPartial.Replace("|", "", StringComparison.Ordinal), 6);
        Assert.DoesNotContain(Items(await Completion(client, "start.tale", choiceLabelPartial)),
            HasLabel("reuse-partial"));
    }

    [Fact]
    public async Task Multiline_yaml_identifiers_are_not_returned_as_primary_completion_edits()
    {
        await using var client = new Client();
        await client.Initialize();
        var marked = Manifest.Replace("start: start", "start: \"sta\\\n    |rt\"");
        var text = marked.Replace("|", "");
        var source = new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = text, ["start.tale"] = Valid
        });
        var scalarLines = text.Split('\n');
        var scalarLine = Array.FindIndex(scalarLines, line => line.Contains("start: \"sta", StringComparison.Ordinal));
        var scalarStart = new SourceLocation(StorySource.ManifestFileName, scalarLine + 1,
            scalarLines[scalarLine].IndexOf("\"sta", StringComparison.Ordinal) + 2);
        Assert.Contains(StoryAnalyzer.Analyze(source).CompletionSitesAt(scalarStart), site =>
            site.Text == "start" && site.Range.Start.Line != site.Range.End.Line);
        await client.Open(StorySource.ManifestFileName, text, 1);
        Assert.Empty(Items(await Completion(client, StorySource.ManifestFileName, marked)));
        // Single-line scalar edits remain available after the same unsaved buffer changes.
        marked = Manifest.Replace("start: start", "start: \"sta|rt\"");
        await client.Change(StorySource.ManifestFileName, marked.Replace("|", ""), 2);
        var item = Assert.Single(Items(await Completion(client, StorySource.ManifestFileName, marked)), HasLabel("start"));
        var range = item.GetProperty("textEdit").GetProperty("range");
        Assert.Equal(range.GetProperty("start").GetProperty("line").GetInt32(),
            range.GetProperty("end").GetProperty("line").GetInt32());
    }

    [Theory]
    [InlineData("-> sta|", "start")]
    [InlineData("@req|", "requires")]
    [InlineData("@choice-lab|", "choice-label")]
    [InlineData("@hub-eff|", "hub-effect")]
    [InlineData("@requires player:h|", "hp")]
    [InlineData("@requires flag:re|", "ready")]
    [InlineData("@hub-effect set flag:re|", "ready")]
    [InlineData("@requires var:co|", "coins")]
    [InlineData("@hub-effect var:co|", "coins")]
    [InlineData("@requires faction:gu|", "guild")]
    [InlineData("@requires player has ro|", "rope")]
    [InlineData("@requires player has rope |", "var:")]
    [InlineData("@requires player has rope var:co|", "coins")]
    [InlineData("@requires player has var:chosen |", "var:")]
    [InlineData("{item:ro|}", "rope")]
    [InlineData("{ima|", "image(")]
    [InlineData("@requires item:ro| == \"Rope\"", "rope")]
    [InlineData("~ give player rope |", "var:")]
    [InlineData("~ take player rope |", "player")]
    [InlineData("@requires @IsH|", "IsHero")]
    [InlineData("@requires flag:door-|", "door-open")]
    [InlineData("@hub camp a|nd cave", "and")]
    [InlineData("@hub camp o|r cave", "or")]
    [InlineData("{player:pronoun:|}", "reflexive")]
    [InlineData("{player:pronoun#one-|}", "one-many")]
    [InlineData("{item:rope#one-|}", "one-many")]
    [InlineData("{player:pronoun:possessive-pronoun:|}", "independent")]
    [InlineData("{if (player:pronoun:ob| == \"them\")}yes{/if}", "object")]
    [InlineData("~ var:word = (player:pronoun:possessive-pronoun:in|)", "independent")]
    [InlineData("{player:inventory:|}", "first-name")]
    [InlineData("{player:inventory:first-name:|}", "count")]
    [InlineData("{player:first-name#cus|", "custom")]
    public async Task Completion_categories_use_the_same_stdio_contract(string line, string expected)
    {
        await using var client = new Client();
        DeclareRpg(client);
        var registrations = AuthoringProjectMetadata.Export(CompilerOptions.Default) with
        {
            Predicates = ["IsHero"],
            Modifiers = ["custom"], BuiltInModifiers = []
        };
        File.WriteAllText(client.PathOf("project.authoring.json"), registrations.ToJson());
        File.AppendAllText(client.PathOf("story.talewright.yaml"),
            "flags: [ready, door-open]\nvars: {coins: 1}\nitems:\n  rope: {name: Rope}\n  first-name: Token\nfactions:\n  guild: {name: Guild}\n");
        var initialized = await client.Initialize(new { metadataPath = "project.authoring.json" });
        Assert.False(initialized.GetProperty("result").GetProperty("capabilities").GetProperty("completionProvider")
            .GetProperty("resolveProvider").GetBoolean());
        var marked = "=== start\n" + line;
        await client.Open("start.tale", marked.Replace("|", ""), 1);
        var response = await Completion(client, "start.tale", marked);
        Assert.False(response.GetProperty("result").GetProperty("isIncomplete").GetBoolean());
        var item = Assert.Single(Items(response), item => item.GetProperty("label").GetString() == expected);
        Assert.Equal(expected, item.GetProperty("textEdit").GetProperty("newText").GetString());
        Assert.Equal(1, item.GetProperty("textEdit").GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());
    }

    [Fact]
    public async Task Loop_name_completes_inside_an_inventory_loop_choice_label()
    {
        await using var client = new Client();
        File.WriteAllText(client.PathOf(StorySource.ManifestFileName), """
            game: {id: loop-completion, title: Loop completion, start: start, talemark: 2}
            characters: {player: {first-name: Ada}}
            items: {rope: {name: Rope}}
            """);
        await client.Initialize();
        const string tale = """
            === start
            {for gear in player:inventory}
            * [{ge|ar}] (requires player has gear) -> END
            {/for}
            """;
        await client.Open("start.tale", tale.Replace("|", "", StringComparison.Ordinal), 1);

        var completion = Assert.Single(Items(await Completion(client, "start.tale", tale)), HasLabel("gear"));
        Assert.Equal("Variable: loop item (player:inventory)", completion.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Loop_name_completes_in_an_unclosed_substitution()
    {
        await using var client = new Client();
        File.WriteAllText(client.PathOf(StorySource.ManifestFileName), """
            game: {id: loop-completion, title: Loop completion, start: start, talemark: 2}
            characters: {player: {first-name: Ada}}
            items: {rope: {name: Rope}}
            """);
        await client.Initialize();
        const string marked = """
            === start
            {for gear in player:inventory}
            {ge|
            """;
        await client.Open("start.tale", marked.Replace("|", "", StringComparison.Ordinal), 1);

        var completion = Assert.Single(Items(await Completion(client, "start.tale", marked)), HasLabel("gear"));
        Assert.Equal("Variable: loop item (player:inventory)", completion.GetProperty("detail").GetString());
    }

    [Theory]
    [InlineData("{for pass in 3}\n{pa|}\n{/for}", "pass", true)]
    [InlineData("{for pass in 3}\n~ var:coins = pa|\n{/for}", "pass", true)]
    [InlineData("{for pass in 3}\n{(pass + 1)#|}\n{/for}", "round-up", true)]
    [InlineData("{for pass in 3}\n{pass:|}\n{/for}", "name", false)]
    [InlineData("{for pass in 3}\n{if player has pa|}\n{/if}\n{/for}", "pass", false)]
    [InlineData("{for pass in 3}\n~ give player rope pa|\n{/for}", "pass", true)]
    [InlineData("{for pass in 3}\n{/for}\n{pa|}", "pass", false)]
    [InlineData("{for pass in pa|}\n{/for}", "pass", false)]
    [InlineData("{for pass in var:co|", "coins", true)]
    public async Task Named_counted_loop_completion_obeys_type_and_scope(string body, string label, bool present)
    {
        await using var client = new Client();
        File.WriteAllText(client.PathOf(StorySource.ManifestFileName), """
            game: {id: loop-completion, title: Loop completion, start: start}
            characters: {player: {first-name: Ada}}
            items: {rope: {name: Rope, weight: 1}}
            vars: {coins: 3}
            """);
        await client.Initialize();
        var marked = $"=== start\n{body}";
        await client.Open("start.tale", marked.Replace("|", "", StringComparison.Ordinal), 1);

        var matches = Array.FindAll(Items(await Completion(client, "start.tale", marked)), HasLabel(label));
        if (!present)
            Assert.Empty(matches);
        else if (label == "pass")
            Assert.Equal("Variable: number (loop pass)", Assert.Single(matches).GetProperty("detail").GetString());
        else
            Assert.Single(matches);
    }

    [Theory]
    [InlineData(":::|", "::: skill-check ", " skill-check ", 3, 3)]
    [InlineData("::: |", "::: skill-check ", "skill-check ", 4, 4)]
    [InlineData(":::ski|ll-che", "::: skill-check ", " skill-check ", 3, 12)]
    [InlineData("::: ski|ll-che", "::: skill-check ", "skill-check ", 4, 13)]
    [InlineData("  ::: ski|ll-che dc 10", "  ::: skill-check dc 10", "skill-check", 6, 15)]
    public async Task Entry_skill_check_completion_uses_whole_keyword_range_and_preserves_surrounding_text(
        string line, string expected, string expectedNewText, int expectedStart, int expectedEnd)
    {
        await using var client = new Client();
        DeclareRpg(client);
        await client.Initialize();
        var marked = "=== start\n" + line;
        await client.Open("start.tale", marked.Replace("|", ""), 1);

        var item = Assert.Single(Items(await Completion(client, "start.tale", marked)), HasLabel("skill-check"));
        var edit = item.GetProperty("textEdit");
        Assert.Equal(expectedNewText, edit.GetProperty("newText").GetString());
        var range = edit.GetProperty("range");
        var start = range.GetProperty("start");
        var end = range.GetProperty("end");
        Assert.Equal(1, start.GetProperty("line").GetInt32());
        Assert.Equal(1, end.GetProperty("line").GetInt32());
        Assert.Equal(expectedStart, start.GetProperty("character").GetInt32());
        Assert.Equal(expectedEnd, end.GetProperty("character").GetInt32());

        var sourceLine = line.Replace("|", "");
        Assert.Equal(expected, sourceLine[..expectedStart] + expectedNewText + sourceLine[expectedEnd..]);
    }

    [Theory]
    [InlineData(":::|")]
    [InlineData("::: |")]
    public async Task Closing_skill_check_fence_does_not_offer_entry_keyword(string closingFence)
    {
        await using var client = new Client();
        DeclareRpg(client);
        await client.Initialize();
        var marked = "=== start\n::: skill-check guide grit dc 10\nsuccess: -> END\nfailure: -> END\n" + closingFence;
        await client.Open("start.tale", marked.Replace("|", ""), 1);

        Assert.Empty(Items(await Completion(client, "start.tale", marked)));
    }

    [Theory]
    [InlineData("::: skill-check perception dc 12\n    suc| { set flag:ready } -> END",
        "success:", "    success: { set flag:ready } -> END", 4, 7)]
    [InlineData("::: skill-check perception dc 12\n  success: -> END\n    fai| -> END",
        "failure:", "    failure: -> END", 4, 7)]
    [InlineData("::: skill-check perception dc 12\n  success: -> END\n    |",
        "failure:", "    failure:", 4, 4)]
    public async Task Entry_skill_check_outcomes_complete_missing_keywords_with_exact_ranges(
        string source, string expectedLabel, string expectedLine, int expectedStart, int expectedEnd)
    {
        await using var client = new Client();
        DeclareRpg(client);
        await client.Initialize();
        var marked = "=== start\n" + source;
        await client.Open("start.tale", marked.Replace("|", ""), 1);

        var completions = Items(await Completion(client, "start.tale", marked));
        var item = Assert.Single(completions, HasLabel(expectedLabel));
        var edit = item.GetProperty("textEdit");
        Assert.Equal(expectedLabel, edit.GetProperty("newText").GetString());
        var range = edit.GetProperty("range");
        var start = range.GetProperty("start");
        var end = range.GetProperty("end");
        var completionLine = source.Split('\n').Length;
        Assert.Equal(completionLine, start.GetProperty("line").GetInt32());
        Assert.Equal(completionLine, end.GetProperty("line").GetInt32());
        Assert.Equal(expectedStart, start.GetProperty("character").GetInt32());
        Assert.Equal(expectedEnd, end.GetProperty("character").GetInt32());

        var sourceLine = source.Split('\n')[^1].Replace("|", "");
        Assert.Equal(expectedLine, sourceLine[..expectedStart] + edit.GetProperty("newText").GetString() +
            sourceLine[expectedEnd..]);
        var otherLabel = expectedLabel == "success:" ? "failure:" : "success:";
        Assert.DoesNotContain(completions, HasLabel(otherLabel));
    }

    [Theory]
    [InlineData("suc|")]
    [InlineData("::: skill-check perception dc 12\n:::\nsuc|")]
    [InlineData("::: skill-check perception dc 12\nordinary prose|")]
    public async Task Entry_skill_check_outcomes_are_not_completed_outside_the_open_block(string source)
    {
        await using var client = new Client();
        DeclareRpg(client);
        await client.Initialize();
        var marked = "=== start\n" + source;
        await client.Open("start.tale", marked.Replace("|", ""), 1);

        var completions = Items(await Completion(client, "start.tale", marked));
        Assert.DoesNotContain(completions, item =>
            item.GetProperty("label").GetString() is "success:" or "failure:");
    }

    [Theory]
    [InlineData("::: skill-check guide | dc 10", "::: skill-check guide hp dc 10", "hp")]
    [InlineData("::: skill-check guide |dc 10", "::: skill-check guide hp dc 10", "hp ")]
    [InlineData("::: skill-check guide  | dc 10", "::: skill-check guide  hp dc 10", "hp")]
    [InlineData("::: skill-check guide  |dc 10", "::: skill-check guide  hp dc 10", "hp ")]
    [InlineData("::: skill-check guide h|p dc 10", "::: skill-check guide hp dc 10", "hp")]
    public async Task Explicit_actor_stat_completion_preserves_difficulty_and_replacement_range(
        string line, string expected, string expectedNewText)
    {
        await using var client = new Client();
        File.WriteAllText(client.PathOf(StorySource.ManifestFileName), """
            game:
              id: lsp-test
              title: LSP test
              start: start
              ruleset: rpg
            characters:
              player: {first-name: Ada}
              guide: {first-name: Bea}
            """);
        await client.Initialize();
        var marked = "=== start\n" + line;
        await client.Open("start.tale", marked.Replace("|", ""), 1);

        var items = Items(await Completion(client, "start.tale", marked));
        var item = Assert.Single(items, HasLabel("hp"));
        Assert.DoesNotContain(items, HasLabel("guide"));
        Assert.DoesNotContain(items, HasLabel("player"));
        var edit = item.GetProperty("textEdit");
        Assert.Equal(expectedNewText, edit.GetProperty("newText").GetString());
        var range = edit.GetProperty("range");
        var start = range.GetProperty("start");
        var end = range.GetProperty("end");
        Assert.Equal(1, start.GetProperty("line").GetInt32());
        Assert.Equal(1, end.GetProperty("line").GetInt32());
        var sourceLine = line.Replace("|", "");
        var markedCaret = line.IndexOf('|');
        var expectedStart = markedCaret > 0 && line[markedCaret - 1] == 'h' ? markedCaret - 1 : markedCaret;
        Assert.Equal(expectedStart, start.GetProperty("character").GetInt32());
        Assert.Equal(expectedStart + (expectedStart == markedCaret ? 0 : 2),
            end.GetProperty("character").GetInt32());
        Assert.Equal(expected, sourceLine[..start.GetProperty("character").GetInt32()] +
            edit.GetProperty("newText").GetString() +
            sourceLine[end.GetProperty("character").GetInt32()..]);
    }

    [Theory]
    [InlineData("::: skill-check perception |", "::: skill-check perception dc ", "dc ")]
    [InlineData("::: skill-check guide perception |", "::: skill-check guide perception dc ", "dc ")]
    [InlineData("::: skill-check perception d|", "::: skill-check perception dc ", "dc ")]
    [InlineData("::: skill-check guide perception d|", "::: skill-check guide perception dc ", "dc ")]
    [InlineData("::: skill-check perception    |", "::: skill-check perception    dc ", "dc ")]
    [InlineData("::: skill-check perception|", "::: skill-check perception dc ", " dc ")]
    public async Task Difficulty_keyword_completion_follows_a_declared_stat(
        string line, string expected, string expectedNewText)
    {
        await using var client = new Client();
        DeclareRpgWithGuideForDifficultyCompletion(client);
        await client.Initialize();
        var marked = "=== start\n" + line;
        await client.Open("start.tale", marked.Replace("|", ""), 1);

        var item = Assert.Single(Items(await Completion(client, "start.tale", marked)), HasLabel("dc"));
        var edit = item.GetProperty("textEdit");
        Assert.Equal(expectedNewText, edit.GetProperty("newText").GetString());
        var range = edit.GetProperty("range");
        var start = range.GetProperty("start");
        var end = range.GetProperty("end");
        Assert.Equal(1, start.GetProperty("line").GetInt32());
        Assert.Equal(1, end.GetProperty("line").GetInt32());
        var sourceLine = line.Replace("|", "");
        Assert.Equal(expected, sourceLine[..start.GetProperty("character").GetInt32()] +
            edit.GetProperty("newText").GetString() +
            sourceLine[end.GetProperty("character").GetInt32()..]);
    }

    [Theory]
    [InlineData("::: skill-check perception dc |")]
    [InlineData("::: skill-check guide perception dc |")]
    public async Task Difficulty_keyword_completion_does_not_duplicate_an_existing_dc(string line)
    {
        await using var client = new Client();
        DeclareRpgWithGuideForDifficultyCompletion(client);
        await client.Initialize();
        var marked = "=== start\n" + line;
        await client.Open("start.tale", marked.Replace("|", ""), 1);

        Assert.DoesNotContain(Items(await Completion(client, "start.tale", marked)), HasLabel("dc"));
    }

    private static void DeclareRpgWithGuideForDifficultyCompletion(Client client) =>
        File.WriteAllText(client.PathOf(StorySource.ManifestFileName), """
            game:
              id: lsp-test
              title: LSP test
              start: start
              ruleset: rpg
            characters:
              player: {first-name: Ada}
              guide: {first-name: Bea}
            """);

    [Theory]
    [InlineData("->|", "start", "->start")]
    [InlineData("-> |", "start", "-> start")]
    [InlineData("->  |", "start", "->  start")]
    [InlineData("->    |", "start", "->    start")]
    [InlineData("->\t|", "start", "->\tstart")]
    [InlineData("~ give |", "player", "~ give player")]
    [InlineData("~ give  |", "player", "~ give  player")]
    [InlineData("~ give    |", "player", "~ give    player")]
    [InlineData("~ give player |", "rope", "~ give player rope")]
    [InlineData("~ give player  |", "rope", "~ give player  rope")]
    [InlineData("~ give player    |", "rope", "~ give player    rope")]
    [InlineData("~ give player\t|", "rope", "~ give player\trope")]
    [InlineData("@requires player visited |", "start", "@requires player visited start")]
    [InlineData("@requires player visited  |", "start", "@requires player visited  start")]
    [InlineData("@requires player visited    |", "start", "@requires player visited    start")]
    [InlineData("@requires player visited\t|", "start", "@requires player visited\tstart")]
    public async Task Completion_after_legal_horizontal_whitespace_preserves_spacing(
        string line, string label, string expected)
    {
        await using var client = new Client();
        DeclareRpg(client);
        File.AppendAllText(client.PathOf(StorySource.ManifestFileName), "items: {rope: Rope}\n");
        await client.Initialize();
        var marked = "=== start\n" + line;
        await client.Open("start.tale", marked.Replace("|", ""), 1);

        var item = Assert.Single(Items(await Completion(client, "start.tale", marked)), HasLabel(label));
        var edit = item.GetProperty("textEdit");
        var range = edit.GetProperty("range");
        var rangeStart = range.GetProperty("start");
        var rangeEnd = range.GetProperty("end");
        var start = rangeStart.GetProperty("character").GetInt32();
        var end = rangeEnd.GetProperty("character").GetInt32();
        var source = line.Replace("|", "");

        Assert.Equal(1, rangeStart.GetProperty("line").GetInt32());
        Assert.Equal(1, rangeEnd.GetProperty("line").GetInt32());
        Assert.Equal(line.IndexOf('|'), start);
        Assert.Equal(start, end);
        Assert.Equal(label, edit.GetProperty("newText").GetString());
        Assert.Equal(expected, source[..start] + edit.GetProperty("newText").GetString() + source[end..]);
    }

    [Theory]
    [InlineData(">|", "> player: ")]
    [InlineData(">pl|", "> player: ")]
    [InlineData("> |", "> player: ")]
    [InlineData(">   pl|", ">   player: ")]
    [InlineData("> pla| ", "> player: ")]
    [InlineData("> pl|ayer: words", "> player: words")]
    [InlineData("> pl|ayer:", "> player: ")]
    [InlineData("> pl|ayer:  words", "> player:  words")]
    public async Task Speaker_completion_edits_create_valid_headers_without_losing_spacing(
        string line, string expected)
    {
        await using var client = new Client();
        DeclareRpg(client);
        await client.Initialize();
        var marked = "=== start\n" + line;
        await client.Open("start.tale", marked.Replace("|", ""), 1);
        var item = Assert.Single(Items(await Completion(client, "start.tale", marked)), HasLabel("player"));
        var edit = item.GetProperty("textEdit");
        var range = edit.GetProperty("range");
        var start = range.GetProperty("start").GetProperty("character").GetInt32();
        var end = range.GetProperty("end").GetProperty("character").GetInt32();
        var source = line.Replace("|", "");

        Assert.Equal(expected, source[..start] + edit.GetProperty("newText").GetString() + source[end..]);
    }

    [Theory]
    [InlineData("=== start\n> player: Hello\n> pla|")]
    [InlineData("=== start\n> player: Hello\n>\n>|")]
    public async Task Speaker_completion_is_not_offered_on_open_speech_continuations(string marked)
    {
        await using var client = new Client();
        DeclareRpg(client);
        await client.Initialize();
        await client.Open("start.tale", marked.Replace("|", ""), 1);

        Assert.Empty(Items(await Completion(client, "start.tale", marked)));
    }

    [Fact]
    public async Task Speaker_completion_returns_after_the_previous_speech_block_ends()
    {
        await using var client = new Client();
        DeclareRpg(client);
        await client.Initialize();
        const string marked = "=== start\n> player: Hello\n\n> pla|";
        await client.Open("start.tale", marked.Replace("|", ""), 1);

        var item = Assert.Single(Items(await Completion(client, "start.tale", marked)), HasLabel("player"));
        Assert.Equal("player: ", item.GetProperty("textEdit").GetProperty("newText").GetString());
    }

    [Theory]
    [InlineData("{|", "{if ")]
    [InlineData("{i|", "{if ")]
    [InlineData("{|}", "{if }")]
    [InlineData("> guide: {|}", "> guide: {if }")]
    [InlineData("* [Go {|] -> END", "* [Go {if ] -> END")]
    public async Task Conditional_completion_edits_preserve_the_opening_brace_and_caret_prefix(
        string line, string expected)
    {
        await using var client = new Client();
        await client.Initialize();
        var marked = "=== start\n" + line;
        await client.Open("start.tale", marked.Replace("|", ""), 1);

        Assert.True(AuthoringSyntaxVocabulary.TryGetHelp(AuthoringTokenKind.If, out var conditionalHelp));
        var item = Assert.Single(Items(await Completion(client, "start.tale", marked)),
            item => item.GetProperty("label").GetString() == conditionalHelp.Spelling);
        var edit = item.GetProperty("textEdit");
        Assert.Equal(conditionalHelp.Spelling + " ", edit.GetProperty("newText").GetString());
        var range = edit.GetProperty("range");
        var start = range.GetProperty("start").GetProperty("character").GetInt32();
        var end = range.GetProperty("end").GetProperty("character").GetInt32();
        var sourceLine = line.Replace("|", "");
        Assert.Equal(expected, sourceLine[..start] + edit.GetProperty("newText").GetString() + sourceLine[end..]);
    }

    [Theory]
    [InlineData("{if |")]
    [InlineData("* [Go {if |] -> END")]
    public async Task Conditional_expression_completion_remains_available_before_a_choice_label_end(string line)
    {
        await using var client = new Client();
        await client.Initialize();
        var marked = "=== start\n" + line;
        await client.Open("start.tale", marked.Replace("|", ""), 1);

        Assert.Contains(Items(await Completion(client, "start.tale", marked)), HasLabel("true"));
    }

    [Fact]
    public async Task Tag_completion_uses_declarations_across_story_files()
    {
        await using var client = new Client();
        File.WriteAllText(client.PathOf("other.tale"), "=== other\n@tags remote\n-> END");
        await client.Initialize();
        const string marked = "=== start\n@tags local\n-> END\n=== completion\n@hub |";
        await client.Open("start.tale", marked.Replace("|", ""), 1);
        await client.Open("open.tale", "=== open\n@tags opened\n-> END", 1);

        var labels = Items(await Completion(client, "start.tale", marked, ensureAnalyzed: false))
            .Select(item => item.GetProperty("label").GetString()!).ToArray();

        Assert.Equal(["local", "opened", "remote"], labels);

        await client.Change("open.tale", "=== open\n-> END", 2);
        labels = Items(await Completion(client, "start.tale", marked, ensureAnalyzed: false))
            .Select(item => item.GetProperty("label").GetString()!).ToArray();
        Assert.Equal(["local", "remote"], labels);

        const string changed = "=== start\n-> END\n=== completion\n@hub |";
        await client.Change("start.tale", changed.Replace("|", ""), 2);
        labels = Items(await Completion(client, "start.tale", changed))
            .Select(item => item.GetProperty("label").GetString()!).ToArray();
        Assert.Equal(["remote"], labels);
    }

    [Fact]
    public async Task Default_item_name_helpers_are_offered_by_the_stdio_server()
    {
        await using var client = new Client();
        File.AppendAllText(client.PathOf(StorySource.ManifestFileName), "items: {rope: Rope}\n");
        File.WriteAllText(client.PathOf("project.authoring.json"),
            AuthoringProjectMetadata.Export(CompilerOptions.Default).ToJson());
        await client.Initialize(new { metadataPath = "project.authoring.json" });
        await client.Open("start.tale", "=== start\n{item:rope#th}\n-> END", 1);
        var response = await Completion(client, "start.tale", "=== start\n{item:rope#th|}\n-> END");
        Assert.True(response.TryGetProperty("result", out _), response.ToString());
        var items = Items(response)
            .Select(item => item.GetProperty("label").GetString()).ToArray();
        Assert.Contains("the", items);
        Assert.Contains("this", items);
        Assert.Contains("that", items);
    }

    [Fact]
    public async Task Possessive_pronoun_properties_describe_both_forms()
    {
        await using var client = new Client();
        await client.Initialize();
        const string marked = "=== start\n{player:pronoun:possessive-pronoun:|}";
        await client.Open("start.tale", marked.Replace("|", ""), 1);
        var items = Items(await Completion(client, "start.tale", marked)).ToArray();
        Assert.Contains("before a noun", Assert.Single(items, HasLabel("determiner")).GetProperty("detail").GetString());
        Assert.Contains("stands alone", Assert.Single(items, HasLabel("independent")).GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Implicit_text_types_follow_unsaved_assignments_and_report_compiler_conflicts()
    {
        await using var client = new Client();
        await client.Initialize();
        const string marked = "=== start\n{var:wea|ther}\n-> END";
        await client.Open("start.tale", marked.Replace("|", ""), 1);
        await client.Open("other.tale", "=== other\n~ var:weather = \"stormy\"\n-> END", 1);
        var text = Assert.Single(Items(await Completion(client, "start.tale", marked)), HasLabel("weather"));
        Assert.Equal("Variable: text", text.GetProperty("detail").GetString());
        await client.Diagnostics("other.tale", 1);
        Assert.Contains("(text)", Text(await Hover(client, "start.tale", marked)));
        await client.Change("other.tale", "=== other\n~ var:weather = 1\n-> END", 2);
        var number = Assert.Single(Items(await Completion(client, "start.tale", marked)), HasLabel("weather"));
        Assert.Equal("Variable: number", number.GetProperty("detail").GetString());
        await client.Change("other.tale", "=== other\n~ var:weather = 1\n~ var:weather = \"wrong\"\n-> END", 3);
        Assert.Contains(await client.Diagnostics("other.tale", 3),
            diagnostic => diagnostic.GetProperty("code").GetString() == "TW2003");
        await client.Change("other.tale", "=== other\n~ var:weather =", 4);
        var partial = Assert.Single(Items(await Completion(client, "start.tale", marked)), HasLabel("weather"));
        Assert.Equal("Variable: unresolved", partial.GetProperty("detail").GetString());
        await client.Change("other.tale", "=== other\n~ var:weather = \"recovered\"\n-> END", 5);
        await client.Diagnostics("other.tale", 5);
        Assert.Contains("(text)", Text(await Hover(client, "start.tale", marked)));
    }

    [Theory]
    [InlineData("~ player:h|p-=3", "hp", "~ player:hp-=3")]
    [InlineData("{player:pronoun:|}", "object", "{player:pronoun:object}")]
    [InlineData("{item:rope#one-|many}", "one-many", "{item:rope#one-many}")]
    [InlineData("{item:rope#th|at}", "that", "{item:rope#that}")]
    [InlineData("{player:pronoun:possessive-pronoun:de|terminer}", "determiner", "{player:pronoun:possessive-pronoun:determiner}")]
    [InlineData("{if (player:pronoun:ob|ject == \"them\")}yes{/if}", "object", "{if (player:pronoun:object == \"them\")}yes{/if}")]
    [InlineData("~ var:word = (player:pronoun:possessive-pronoun:in|dependent)", "independent", "~ var:word = (player:pronoun:possessive-pronoun:independent)")]
    [InlineData("~ player:hp|-=3", "hp", "~ player:hp-=3")]
    [InlineData("~ player:hp| - 3", "hp", "~ player:hp - 3")]
    [InlineData("~ player:hp -= player:h|p-", "hp", "~ player:hp -= player:hp-")]
    [InlineData("~ faction:guild:sta|nding += 1", "standing", "~ faction:guild:standing += 1")]
    [InlineData("{faction:gu|ild:name}", "guild", "{faction:guild:name}")]
    [InlineData("{faction:gu|ild:tier}", "guild", "{faction:guild:tier}")]
    [InlineData("{faction:gu|ild:standing}", "guild", "{faction:guild:standing}")]
    [InlineData("{faction:guild:na|me}", "name", "{faction:guild:name}")]
    [InlineData("{faction:guild:sta|nding}", "standing", "{faction:guild:standing}")]
    [InlineData("{faction:guild:|}", "name", "{faction:guild:name}")]
    [InlineData("{item:rope:na|me}", "name", "{item:rope:name}")]
    [InlineData("{item:rope:|}", "name", "{item:rope:name}")]
    [InlineData("@requires va|r:coins > 0", "var:", "@requires var:coins > 0")]
    [InlineData("@requires player vis|ited start", "visited", "@requires player visited start")]
    [InlineData("{sce|ne:player:visits}", "scene:", "{scene:player:visits}")]
    [InlineData("{1 + sce|}", "scene:", "{1 + scene:}")]
    [InlineData("{scene:pla|yer:visits}", "player:", "{scene:player:visits}")]
    [InlineData("{scene:player:vis|its}", "visits", "{scene:player:visits}")]
    [InlineData("~ give player rope va|", "var:", "~ give player rope var:")]
    [InlineData("~ take player rope pla|", "player", "~ take player rope player")]
    public async Task Applying_protocol_text_edit_preserves_surrounding_syntax(string line, string label, string expected)
    {
        await using var client = new Client();
        DeclareRpg(client);
        File.AppendAllText(client.PathOf(StorySource.ManifestFileName), "factions: {guild: {name: Guild}}\nitems: {rope: Rope}\n");
        await client.Initialize();
        var marked = "=== start\n" + line;
        await client.Open("start.tale", marked.Replace("|", ""), 1);
        var item = Assert.Single(Items(await Completion(client, "start.tale", marked)), HasLabel(label));
        var edit = item.GetProperty("textEdit");
        var range = edit.GetProperty("range");
        var start = range.GetProperty("start");
        var end = range.GetProperty("end");
        Assert.Equal(1, start.GetProperty("line").GetInt32());
        Assert.Equal(1, end.GetProperty("line").GetInt32());
        var original = line.Replace("|", "");
        Assert.Equal(expected, original[..start.GetProperty("character").GetInt32()] +
            edit.GetProperty("newText").GetString() + original[end.GetProperty("character").GetInt32()..]);
    }

    [Theory]
    [InlineData("inventory: [|]", "rope", "[rope]")]
    [InlineData("inventory: [ | ]", "rope", "[ rope ]")]
    [InlineData("disable: [|]", "hp", "[hp]")]
    [InlineData("disable: [  | ]", "hp", "[  hp ]")]
    public async Task Empty_manifest_lists_return_zero_width_edits_inside_brackets(string list, string label, string expected)
    {
        await using var client = new Client();
        await client.Initialize();
        var marked = list.StartsWith("inventory", StringComparison.Ordinal)
            ? Manifest.Replace("first-name: Ada", "first-name: Ada\n    " + list) + "items: {rope: Rope}\n"
            : Manifest.Replace("  start: start",
                "  start: start\n  ruleset: {base: rpg, " + list.Replace("\n", "\n    ", StringComparison.Ordinal) + "}\n");
        await client.Open(StorySource.ManifestFileName, marked.Replace("|", ""), 1);
        var item = Assert.Single(Items(await Completion(client, StorySource.ManifestFileName, marked)), HasLabel(label));
        var range = item.GetProperty("textEdit").GetProperty("range");
        Assert.Equal(range.GetProperty("start").ToString(), range.GetProperty("end").ToString());
        var prefix = marked[..marked.IndexOf('|')].Split('\n');
        var start = range.GetProperty("start");
        Assert.Equal(prefix.Length - 1, start.GetProperty("line").GetInt32());
        Assert.Equal(prefix[^1].Length, start.GetProperty("character").GetInt32());
        var line = marked.Replace("|", "").Split('\n')[prefix.Length - 1];
        var column = start.GetProperty("character").GetInt32();
        Assert.Contains(expected, line[..column] + item.GetProperty("textEdit").GetProperty("newText").GetString() + line[column..]);
    }

    [Fact]
    public async Task Completion_uses_latest_overlays_and_cross_file_add_change_delete()
    {
        await using var client = new Client();
        await client.Initialize();
        await client.Open("start.tale", "=== start\n-> ", 1);
        const string marked = "=== start\n-> |";
        File.WriteAllText(client.PathOf("other.tale"), "=== second\n-> END");
        await client.Watch("other.tale", 1);
        Assert.Contains(Items(await Completion(client, "start.tale", marked)), HasLabel("second"));
        await client.Open("other.tale", "=== unsaved\n-> END", 1);
        var items = Items(await Completion(client, "start.tale", marked));
        Assert.Contains(items, HasLabel("unsaved"));
        Assert.DoesNotContain(items, HasLabel("second"));
        await client.Change("other.tale", "=== latest\n-> END", 3);
        await client.Change("other.tale", "=== stale\n-> END", 2);
        items = Items(await Completion(client, "start.tale", marked));
        Assert.Contains(items, HasLabel("latest"));
        Assert.DoesNotContain(items, HasLabel("stale"));
        File.WriteAllText(client.PathOf("other.tale"), "=== disk\n-> END");
        await client.Watch("other.tale", 2);
        Assert.Contains(Items(await Completion(client, "start.tale", marked)), HasLabel("latest"));
        await client.Send("textDocument/didClose", new { textDocument = new { uri = client.UriOf("other.tale") } });
        items = Items(await Completion(client, "start.tale", marked));
        Assert.Contains(items, HasLabel("disk"));
        Assert.DoesNotContain(items, HasLabel("latest"));
        File.Delete(client.PathOf("other.tale"));
        await client.Watch("other.tale", 3);
        Assert.DoesNotContain(Items(await Completion(client, "start.tale", marked)), HasLabel("disk"));
    }

    [Fact]
    public async Task Canonical_manifest_overlay_supplies_story_values_and_quoted_text_edits()
    {
        await using var client = new Client();
        await client.Initialize();
        await client.Open("start.tale", "=== start\n-> END", 1);
        var marked = Manifest.Replace("start: start", "start: \"\\u0073ta|le\"");
        await client.Open("story.talewright.yaml", marked.Replace("|", ""), 1);
        var item = Assert.Single(Items(await Completion(client, "story.talewright.yaml", marked)), HasLabel("start"));
        var range = item.GetProperty("textEdit").GetProperty("range");
        Assert.Equal(10, range.GetProperty("start").GetProperty("character").GetInt32());
        Assert.Equal(20, range.GetProperty("end").GetProperty("character").GetInt32());
        await client.Change("story.talewright.yaml", Manifest + "flags: [overlay]\n", 2);
        await client.Change("start.tale", "=== start\n@requires flag:ove", 2);
        Assert.Contains(Items(await Completion(client, "start.tale", "=== start\n@requires flag:ove|")), HasLabel("overlay"));
        Assert.DoesNotContain("overlay", File.ReadAllText(client.PathOf("story.talewright.yaml")));
        await client.Open("story.yaml", "start: sta", 1);
        var legacy = await Completion(client, "story.yaml", "start: sta|");
        Assert.True(legacy.TryGetProperty("error", out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{")]
    public async Task Missing_or_invalid_metadata_makes_completion_explicitly_unavailable_then_recovers(string? json)
    {
        await using var client = new Client();
        if (json is not null) File.WriteAllText(client.PathOf("project.authoring.json"), json);
        await client.Initialize(new { metadataPath = "project.authoring.json", requiresProjectMetadata = true });
        await client.Open("start.tale", "=== start\n-> sta", 1);
        var response = await Completion(client, "start.tale", "=== start\n-> sta|");
        Assert.Equal(-32001, response.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Contains("unavailable", response.GetProperty("error").GetProperty("message").GetString());
        File.WriteAllText(client.PathOf("project.authoring.json"), AuthoringProjectMetadata.Export(CompilerOptions.Default).ToJson());
        await client.Watch("project.authoring.json", 1);
        Assert.Contains(Items(await Completion(client, "start.tale", "=== start\n-> sta|")), HasLabel("start"));
    }

    [Fact]
    public async Task Required_but_unconfigured_metadata_does_not_offer_builtins()
    {
        await using var client = new Client();
        await client.Initialize(new { requiresProjectMetadata = true });
        await client.Open("start.tale", "=== start\n@requires player:h", 1);
        var response = await Completion(client, "start.tale", "=== start\n@requires player:h|");
        Assert.Equal(-32001, response.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Theory]
    [InlineData("Prose sta|")]
    [InlineData("// -> sta|")]
    [InlineData("@title sta|")]
    [InlineData("@requires \"sta|\"")]
    [InlineData("{unknown:h|")]
    public async Task Completion_in_irrelevant_contexts_is_empty(string marked)
    {
        await using var client = new Client();
        await client.Initialize();
        marked = "=== start\n" + marked;
        await client.Open("start.tale", marked.Replace("|", ""), 1);
        Assert.Empty(Items(await Completion(client, "start.tale", marked)));
    }

    [Fact]
    public async Task Completion_replaces_full_token_after_utf16_prose_and_crlf()
    {
        await using var client = new Client();
        await client.Initialize();
        const string marked = "=== start\r\nA 🦑 {player:first-name#cap|italize}";
        await client.Open("start.tale", marked.Replace("|", ""), 1);
        var item = Assert.Single(Items(await Completion(client, "start.tale", marked)), HasLabel("capitalize"));
        var range = item.GetProperty("textEdit").GetProperty("range");
        Assert.Equal(24, range.GetProperty("start").GetProperty("character").GetInt32());
        Assert.Equal(34, range.GetProperty("end").GetProperty("character").GetInt32());
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, -1)]
    [InlineData(50, 0)]
    [InlineData(0, 50)]
    public async Task Completion_rejects_invalid_positions_without_disconnect(int line, int character)
    {
        await using var client = new Client();
        await client.Initialize();
        await client.Open("start.tale", Valid, 1);
        var response = await client.Request("textDocument/completion", new
        {
            textDocument = new { uri = client.UriOf("start.tale") }, position = new { line, character }
        });
        Assert.Equal(-32602, response.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Empty(Items(await Completion(client, "start.tale", "=== start\nHello.|\n-> END\n")));
    }

    private static Predicate<JsonElement> HasLabel(string label) => item => item.GetProperty("label").GetString() == label;
    private static JsonElement[] Items(JsonElement response) => response.GetProperty("result").GetProperty("items").EnumerateArray().ToArray();
    private static async Task<JsonElement> Completion(Client client, string file, string marked,
        bool ensureAnalyzed = true)
    {
        if (ensureAnalyzed) await client.EnsureAnalyzed(file);
        var prefix = marked[..marked.IndexOf('|')].ReplaceLineEndings("\n").Split('\n');
        return await client.Request("textDocument/completion", new
        {
            textDocument = new { uri = client.UriOf(file) },
            position = new { line = prefix.Length - 1, character = prefix[^1].Length }
        });
    }
}
