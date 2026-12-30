using System.Text.Json;
using Talewright.Authoring;
using Talewright.Talemark.Compilation;

namespace Talewright.LanguageServer.Tests;

public sealed partial class ServerTests
{
    [Theory]
    [InlineData("-> sta|rt", "Scene", "start")]
    [InlineData("> pla|yer: Hello", "Character", "player")]
    [InlineData("@requires player:h|p > 0", "Stat", "hp")]
    [InlineData("@requires flag:rea|dy", "Flag", "ready")]
    [InlineData("@hub-effect set flag:rea|dy", "Flag", "ready")]
    [InlineData("@hub-effect var:co|ins", "Variable", "coins")]
    [InlineData("{var:co|ins}", "Variable", "coins")]
    [InlineData("{item:ro|pe}", "Item", "rope")]
    [InlineData("{faction:gu|ild:name}", "Faction", "guild")]
    [InlineData("{item:rope:na|me}", "Character, faction or item display name", "name")]
    [InlineData("{player:inventory:fir|st-name:count}", "Item", "first-name")]
    [InlineData("{player:inv|entory:first-name:count}", "held state", "inventory")]
    [InlineData("{player:inventory:first-name:co|unt}", "numeric quantity", "count")]
    [InlineData("{faction:guild:sta|nding}", "Numeric player standing", "standing")]
    [InlineData("@requires @IsH|ero", "Predicate", "IsHero")]
    [InlineData("{player:first-name#cus|tom}", "Modifier", "custom")]
    [InlineData("@req|uires player:hp > 0", "Boolean condition", "requires")]
    [InlineData("@hub-eff|ect var:coins += 1", "selects the generated hub choice", "hub-effect")]
    [InlineData("@requires player h|as rope", "holds an item", "has")]
    [InlineData("@requires player h|as rope 20", "specified quantity", "has")]
    [InlineData("~ player:hp -|= 1", "Subtracts a numeric", "-=")]
    public async Task Hover_categories_share_the_stdio_contract(string marked, string expected, string token)
    {
        await using var client = new Client();
        DeclareRpg(client);
        var metadata = AuthoringProjectMetadata.Export(CompilerOptions.Default) with { Predicates = ["IsHero"], Modifiers = ["custom"], BuiltInModifiers = [] };
        File.WriteAllText(client.PathOf("project.authoring.json"), metadata.ToJson());
        File.AppendAllText(client.PathOf(StorySource.ManifestFileName),
            "flags: [ready]\nvars: {coins: 1}\nitems: {rope: Rope, first-name: Token}\nfactions: {guild: {name: Guild}}\n");
        var initialized = await client.Initialize(new { metadataPath = "project.authoring.json" });
        Assert.True(initialized.GetProperty("result").GetProperty("capabilities").GetProperty("hoverProvider").GetBoolean());
        marked = "=== start\n" + marked;
        await client.Open("start.tale", marked.Replace("|", ""), 1);
        var response = await Hover(client, "start.tale", marked);
        var result = response.GetProperty("result");
        Assert.Equal("plaintext", result.GetProperty("contents").GetProperty("kind").GetString());
        Assert.Contains(expected, result.GetProperty("contents").GetProperty("value").GetString());
        var range = result.GetProperty("range");
        Assert.Equal(1, range.GetProperty("start").GetProperty("line").GetInt32());
        var line = marked.Replace("|", "").Split('\n')[1];
        Assert.Equal(token, line[range.GetProperty("start").GetProperty("character").GetInt32()..
            range.GetProperty("end").GetProperty("character").GetInt32()]);
    }

    [Fact]
    public async Task Loop_name_hover_in_a_choice_condition_reports_its_source()
    {
        await using var client = new Client();
        File.WriteAllText(client.PathOf(StorySource.ManifestFileName), """
            game: {id: loop-hover, title: Loop hover, start: start, talemark: 2}
            characters: {player: {first-name: Ada}}
            items: {rope: {name: Rope}}
            """);
        await client.Initialize();
        const string marked = """
            === start
            {for gear in player:inventory}
            * [{gear}] (requires player has ge|ar) -> END
            {/for}
            """;
        await client.Open("start.tale", marked.Replace("|", "", StringComparison.Ordinal), 1);

        var hover = Text(await Hover(client, "start.tale", marked));
        Assert.Contains("Loop item: one held group from `player:inventory` (line 2)", hover);
    }

    [Fact]
    public async Task Loop_name_hover_in_an_unclosed_substitution_reports_its_source()
    {
        await using var client = new Client();
        File.WriteAllText(client.PathOf(StorySource.ManifestFileName), """
            game: {id: loop-hover, title: Loop hover, start: start, talemark: 2}
            characters: {player: {first-name: Ada}}
            items: {rope: {name: Rope}}
            """);
        await client.Initialize();
        const string marked = """
            === start
            {for gear in player:inventory}
            {gea|r
            """;
        await client.Open("start.tale", marked.Replace("|", "", StringComparison.Ordinal), 1);

        var hover = Text(await Hover(client, "start.tale", marked));
        Assert.Contains("Loop item: one held group from `player:inventory` (line 2)", hover);
    }

    [Theory]
    [InlineData("{for rou|nd in 3}\n{round}\n{/for}", true)]
    [InlineData("{for round in 3}\n{if rou|nd == 3}Last.{/if}\n{/for}", true)]
    [InlineData("{for round in 3}\n{/for}\n{rou|nd}", false)]
    public async Task Named_counted_loop_hover_describes_the_read_only_number_in_scope(string body, bool present)
    {
        await using var client = new Client();
        File.WriteAllText(client.PathOf(StorySource.ManifestFileName), """
            game: {id: loop-hover, title: Loop hover, start: start}
            characters: {player: {first-name: Ada}}
            """);
        await client.Initialize();
        var marked = $"=== start\n{body}\n-> END";
        await client.Open("start.tale", marked.Replace("|", "", StringComparison.Ordinal), 1);

        var response = await Hover(client, "start.tale", marked);
        if (present)
            Assert.Contains("Loop number: the current pass, starting at 1 (line 2). Read-only.", Text(response));
        else
            Assert.Equal(JsonValueKind.Null, response.GetProperty("result").ValueKind);
    }

    [Fact]
    public async Task Hover_negotiates_markdown_and_keeps_source_inside_code()
    {
        await using var client = new Client();
        File.WriteAllText(client.PathOf(StorySource.ManifestFileName),
            Manifest.Replace("first-name: Ada", "first-name: '[click](https://example.invalid) `x` <b>'"));
        await client.Request("initialize", new
        {
            rootUri = new Uri(client.Root).AbsoluteUri,
            capabilities = new { textDocument = new { hover = new { contentFormat = new[] { "markdown", "plaintext" } } } }
        });
        const string marked = "=== start\n> pla|yer: Hello";
        await client.Open("start.tale", marked.Replace("|", ""), 1);
        var contents = (await Hover(client, "start.tale", marked)).GetProperty("result").GetProperty("contents");
        Assert.Equal("markdown", contents.GetProperty("kind").GetString());
        Assert.Contains("**Character**", contents.GetProperty("value").GetString());
        Assert.Contains("`` ", contents.GetProperty("value").GetString());
    }

    [Fact]
    public async Task Text_variable_hover_tracks_unsaved_manifest_type_changes_across_files()
    {
        await using var client = new Client();
        const string declarations = "vars:\n  weather: \"sunny\"\n";
        File.AppendAllText(client.PathOf(StorySource.ManifestFileName), declarations);
        await client.Initialize();
        const string marked = "=== start\n{var:wea|ther}\n-> END";
        await client.Open("start.tale", marked.Replace("|", ""), 1);
        Assert.Contains("(text)", Text(await Hover(client, "start.tale", marked)));
        await client.Open(StorySource.ManifestFileName, Manifest + declarations.Replace("\"sunny\"", "0"), 1);
        await client.Diagnostics(StorySource.ManifestFileName, 1);
        Assert.Contains("(number)", Text(await Hover(client, "start.tale", marked)));
        await client.Change(StorySource.ManifestFileName, Manifest + declarations, 2);
        await client.Diagnostics(StorySource.ManifestFileName, 2);
        Assert.Contains("(text)", Text(await Hover(client, "start.tale", marked)));
    }

    [Fact]
    public async Task Held_item_property_hover_reports_its_default_and_front_group_scope()
    {
        await using var client = new Client();
        File.WriteAllText(client.PathOf(StorySource.ManifestFileName), """
            game: { id: held-item-hover, title: Held item hover, start: start, talemark: 2 }
            characters:
              player: { first-name: Ada }
            items:
              sword: { name: Sword, sharpness: 5, cursed: false, material: iron }
            """);
        await client.Initialize();
        const string source = """
            === start
            {player:inventory:sword:sharpness}
            {player:inventory:sword:cursed}
            {player:inventory:sword:material}
            -> END
            """;
        await client.Open("start.tale", source, 1);

        var number = Text(await Hover(client, "start.tale",
            source.Replace("sharpness}", "sharp|ness}", StringComparison.Ordinal)));
        var boolean = Text(await Hover(client, "start.tale",
            source.Replace("cursed}", "cur|sed}", StringComparison.Ordinal)));
        var text = Text(await Hover(client, "start.tale",
            source.Replace("material}", "mate|rial}", StringComparison.Ordinal)));

        Assert.Contains("Held item property (number), default: 5", number);
        Assert.Contains("Held item property (boolean), default: false", boolean);
        Assert.Contains("Held item property (text), default: iron", text);
        foreach (var hover in new[] { number, boolean, text })
        {
            Assert.Contains("per held copy", hover, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("front group", hover, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Item_variable_hover_reports_item_and_known_item_instead_of_text()
    {
        await using var client = new Client();
        File.WriteAllText(client.PathOf(StorySource.ManifestFileName), """
            game: { id: item-variable-hover, title: Item variable hover, start: start, talemark: 2 }
            characters:
              player: { first-name: Ada }
            items:
              sword: { name: Sword }
              shield: { name: Shield }
            """);
        await client.Initialize();
        const string source = """
            === start
            ~ var:chosen = item:sword
            ~ var:choice = item:sword
            ~ var:choice = item:shield
            {var:chosen}
            {var:choice}
            -> END
            """;
        await client.Open("start.tale", source, 1);

        var known = Text(await Hover(client, "start.tale",
            source.Replace("{var:chosen}", "{var:cho|sen}", StringComparison.Ordinal)));
        var changing = Text(await Hover(client, "start.tale",
            source.Replace("{var:choice}", "{var:cho|ice}", StringComparison.Ordinal)));

        Assert.Contains("Item variable (item)", known);
        Assert.Contains("sword", known);
        Assert.Contains("Sword", known);
        Assert.DoesNotContain("(text)", known);
        Assert.Contains("Item variable (item)", changing);
        Assert.DoesNotContain("sword", changing);
        Assert.DoesNotContain("shield", changing);
        Assert.DoesNotContain("(text)", changing);
    }

    [Fact]
    public async Task Manifest_initialized_item_variable_hover_reports_known_item()
    {
        await using var client = new Client();
        File.WriteAllText(client.PathOf(StorySource.ManifestFileName), """
            game: { id: item-variable-hover, title: Item variable hover, start: start, talemark: 2 }
            characters: { player: { first-name: Ada } }
            items: { sword: Sword }
            vars: { chosen: item:sword }
            """);
        const string marked = "=== start\n{var:cho|sen}\n-> END";
        File.WriteAllText(client.PathOf("start.tale"), marked.Replace("|", "", StringComparison.Ordinal));
        await client.Initialize();
        await client.Open("start.tale", marked.Replace("|", "", StringComparison.Ordinal), 1);
        var hover = Text(await Hover(client, "start.tale", marked));
        Assert.Contains("Item variable (item)", hover);
        Assert.Contains("sword", hover);
        Assert.Contains("Sword", hover);
        Assert.DoesNotContain("(text)", hover);
    }

    [Fact]
    public async Task Hover_prefers_the_first_supported_client_format()
    {
        await using var client = new Client();
        await client.Request("initialize", new
        {
            rootUri = new Uri(client.Root).AbsoluteUri,
            capabilities = new { textDocument = new { hover = new { contentFormat = new[] { "plaintext", "markdown" } } } }
        });
        const string marked = "=== start\n> pla|yer: Hello";
        await client.Open("start.tale", marked.Replace("|", ""), 1);
        var contents = (await Hover(client, "start.tale", marked)).GetProperty("result").GetProperty("contents");
        Assert.Equal("plaintext", contents.GetProperty("kind").GetString());
    }

    [Theory]
    [InlineData("Prose sta|rt")]
    [InlineData("// -> sta|rt")]
    [InlineData("-> ab|sent")]
    [InlineData("-> sta|")]
    [InlineData("@requires \"pla|yer\" == \"player\"")]
    [InlineData("{unknown:h|p}")]
    public async Task Hover_returns_null_for_unknown_and_irrelevant_input(string marked)
    {
        await using var client = new Client();
        await client.Initialize();
        marked = "=== start\n" + marked;
        await client.Open("start.tale", marked.Replace("|", ""), 1);
        Assert.Equal(JsonValueKind.Null, (await Hover(client, "start.tale", marked)).GetProperty("result").ValueKind);
    }

    [Fact]
    public async Task Hover_tracks_cross_file_overlays_versions_watched_changes_and_deletion()
    {
        await using var client = new Client();
        await client.Initialize();
        const string marked = "=== start\n-> sec|ond";
        await client.Open("start.tale", marked.Replace("|", ""), 1);
        Assert.Equal(JsonValueKind.Null, (await Hover(client, "start.tale", marked)).GetProperty("result").ValueKind);
        await client.Diagnostics("start.tale", 1);
        File.WriteAllText(client.PathOf("other.tale"), "=== second\n-> END");
        await client.Watch("other.tale", 1);
        await client.Diagnostics("start.tale", 1);
        Assert.Contains("other.tale:1:5", Text(await Hover(client, "start.tale", marked)));
        await client.Open("other.tale", "// unsaved\n=== second\n-> END", 3);
        await client.Diagnostics("other.tale", 3);
        await client.Diagnostics("start.tale", 1);
        Assert.Contains("other.tale:2:5", Text(await Hover(client, "start.tale", marked)));
        await client.Change("other.tale", "=== stale\n-> END", 2);
        Assert.Contains("other.tale:2:5", Text(await Hover(client, "start.tale", marked)));
        await client.Change("other.tale", "=== renamed\n-> END", 4);
        await client.Diagnostics("other.tale", 4);
        await client.Diagnostics("start.tale", 1);
        Assert.Equal(JsonValueKind.Null, (await Hover(client, "start.tale", marked)).GetProperty("result").ValueKind);
        File.WriteAllText(client.PathOf("other.tale"), "// disk\n// next\n=== second\n-> END");
        await client.Watch("other.tale", 2);
        await client.Diagnostics("other.tale", 4);
        await client.Diagnostics("start.tale", 1);
        await client.Send("textDocument/didClose", new { textDocument = new { uri = client.UriOf("other.tale") } });
        await client.Diagnostics("start.tale", 1);
        Assert.Contains("other.tale:3:5", Text(await Hover(client, "start.tale", marked)));
        File.Delete(client.PathOf("other.tale"));
        await client.Watch("other.tale", 3);
        await client.Diagnostics("start.tale", 1);
        Assert.Equal(JsonValueKind.Null, (await Hover(client, "start.tale", marked)).GetProperty("result").ValueKind);
    }

    [Fact]
    public async Task Hover_handles_unsaved_manifest_schema_and_escaped_reference_ranges()
    {
        await using var client = new Client();
        await client.Initialize();
        var marked = Manifest.Replace("start: start", "sta|rt: \"start\"");
        await client.Open(StorySource.ManifestFileName, marked.Replace("|", ""), 1);
        Assert.Contains("scene where play begins", Text(await Hover(client, StorySource.ManifestFileName, marked)));
        marked = Manifest.Replace("start: start", "start: \"\\u0073ta|rt\"");
        await client.Change(StorySource.ManifestFileName, marked.Replace("|", ""), 2);
        var result = (await Hover(client, StorySource.ManifestFileName, marked)).GetProperty("result");
        Assert.Contains("Scene", result.GetProperty("contents").GetProperty("value").GetString());
        Assert.Equal(10, result.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
        Assert.Equal(20, result.GetProperty("range").GetProperty("end").GetProperty("character").GetInt32());
        await client.Change(StorySource.ManifestFileName, Manifest + "flags: [overlay]\n", 3);
        const string tale = "=== start\n@requires flag:over|lay";
        await client.Open("start.tale", tale.Replace("|", ""), 1);
        Assert.Contains("Flag", Text(await Hover(client, "start.tale", tale)));
        await client.Change(StorySource.ManifestFileName, Manifest, 4);
        await client.Diagnostics(StorySource.ManifestFileName, 4);
        Assert.Equal(JsonValueKind.Null, (await Hover(client, "start.tale", tale)).GetProperty("result").ValueKind);
    }

    [Fact]
    public async Task Hover_uses_utf16_in_an_incomplete_crlf_substitution()
    {
        await using var client = new Client();
        DeclareRpg(client);
        await client.Initialize();
        const string marked = "=== start\r\nA 🦑 {player:h|p";
        await client.Open("start.tale", marked.Replace("|", ""), 1);
        var result = (await Hover(client, "start.tale", marked)).GetProperty("result");
        Assert.Equal(13, result.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
        Assert.Equal(15, result.GetProperty("range").GetProperty("end").GetProperty("character").GetInt32());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{")]
    public async Task Hover_metadata_unavailability_is_explicit_and_recovers(string? json)
    {
        await using var client = new Client();
        if (json is not null) File.WriteAllText(client.PathOf("project.authoring.json"), json);
        await client.Initialize(new { requiresProjectMetadata = true, metadataPath = "project.authoring.json" });
        const string marked = "=== start\n-> sta|rt";
        await client.Open("start.tale", marked.Replace("|", ""), 1);
        var response = await Hover(client, "start.tale", marked);
        Assert.Equal(-32001, response.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Contains("unavailable", response.GetProperty("error").GetProperty("message").GetString());
        File.WriteAllText(client.PathOf("project.authoring.json"), AuthoringProjectMetadata.Export(CompilerOptions.Default).ToJson());
        await client.Watch("project.authoring.json", 1);
        Assert.Contains("Scene", Text(await Hover(client, "start.tale", marked)));
    }

    [Fact]
    public async Task Hover_rejects_invalid_positions_without_disconnecting()
    {
        await using var client = new Client();
        await client.Initialize();
        await client.Open("start.tale", Valid, 1);
        var response = await client.Request("textDocument/hover", new
        {
            textDocument = new { uri = client.UriOf("start.tale") }, position = new { line = -1, character = 0 }
        });
        Assert.Equal(-32602, response.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Contains("Scene", Text(await Hover(client, "start.tale", "=== sta|rt\nHello.\n-> END\n")));
    }

    private static string Text(JsonElement response) => response.GetProperty("result").GetProperty("contents").GetProperty("value").GetString()!;
    private static async Task<JsonElement> Hover(Client client, string file, string marked)
    {
        await client.EnsureAnalyzed(file);
        var lines = marked[..marked.IndexOf('|')].ReplaceLineEndings("\n").Split('\n');
        return await client.Request("textDocument/hover", new
        {
            textDocument = new { uri = client.UriOf(file) },
            position = new { line = lines.Length - 1, character = lines[^1].Length }
        });
    }
}
