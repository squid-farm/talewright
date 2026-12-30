using System.Text.Json;
using System.Text.RegularExpressions;
using Talewright.Core.Identity;
using Talewright.Core.Rulesets;
using Talewright.Core.World;
using Talewright.Rules.Checks;
using Talewright.Rulesets.Generic;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Model;
using Talewright.Talemark.Vocabulary;

namespace Talewright.Talemark.Tests;

public class EditorManifestSchemaTests
{
    [Fact]
    public void Editor_schema_reserves_the_compiler_held_state_names()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Talewright.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        using var document = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(root.FullName, "tooling", "vscode-talewright", "schemas", "story.schema.json")));
        var names = document.RootElement.GetProperty("definitions").GetProperty("item")
            .GetProperty("propertyNames").GetProperty("allOf")[1].GetProperty("not").GetProperty("anyOf")
            .EnumerateArray().Select(value => value.GetProperty("const").GetString()).Order().ToArray();
        Assert.Equal(ManifestVocabulary.ItemHeldStateNames.Order(), names);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("'false'", false)]
    [InlineData("\"true\"", true)]
    [InlineData("false", false)]
    public void Stowable_is_an_engine_boolean(string value, bool expected)
    {
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            ["story.talewright.yaml"] = $$"""
                game: { id: stowable, title: Stowable, start: beginning }
                characters: { player: { first-name: Ada } }
                items: { ship: { stowable: {{value}} } }
                """,
            ["main.tale"] = "=== beginning\n-> END",
        }));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var ship = result.Story!.World.Items[new ItemId("ship")];
        Assert.Equal(expected, ship.Stowable);
        Assert.DoesNotContain("stowable", ship.CustomProperties.Keys);
    }

    [Fact]
    public void Editor_schema_accepts_supported_talemark_versions()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Talewright.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        using var document = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(root.FullName, "tooling", "vscode-talewright", "schemas", "story.schema.json")));
        var talemark = document.RootElement.GetProperty("properties").GetProperty("game")
            .GetProperty("properties").GetProperty("talemark");
        Assert.Equal("integer", talemark.GetProperty("type").GetString());
        Assert.Equal(2, Assert.Single(talemark.GetProperty("enum").EnumerateArray()).GetInt32());
        Assert.Equal(2, talemark.GetProperty("default").GetInt32());
    }

    [Theory]
    [InlineData("")]
    [InlineData("  talemark: 2")]
    public void Omitted_and_explicit_version_two_compile_exact_decimals_without_diagnostics(string version)
    {
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            ["story.talewright.yaml"] = $$"""
                game:
                  id: language
                  title: Language
                  start: beginning
                {{version}}
                characters: { player: { first-name: Ada } }
                vars: { amount: .25 }
                """,
            ["main.tale"] = "=== beginning\n~ var:amount += .5\n-> END\n",
        }));

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Empty(result.Diagnostics);
        Assert.Equal(2, result.Story!.TalemarkVersion);
        Assert.Equal(Talewright.Core.ExactNumber.Parse(".25"), result.Story.World.ExactVariables[new VarId("amount")]);
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("1e0")]
    [InlineData("+1")]
    [InlineData("0x01")]
    [InlineData("0o01")]
    [InlineData("2.0")]
    [InlineData("2e0")]
    [InlineData("+2")]
    [InlineData("02")]
    [InlineData("0x02")]
    public void Talemark_rejects_non_integer_spellings(string value)
    {
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            ["story.talewright.yaml"] = $$"""
                game:
                  id: language
                  title: Language
                  talemark: {{value}}
                  start: beginning
                characters: { player: { first-name: Ada } }
                """,
            ["main.tale"] = "=== beginning\nHello.\n-> END\n",
        }));

        Assert.False(result.Success);
        Assert.Null(result.Story);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("TW4003", diagnostic.Code);
        Assert.Contains("game.talemark", diagnostic.Message);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("3")]
    [InlineData("1")]
    [InlineData("\"1\"")]
    [InlineData("\"2\"")]
    [InlineData("'1'")]
    [InlineData("null")]
    [InlineData("[1]")]
    [InlineData("one")]
    public void Talemark_rejects_malformed_unsupported_and_future_values(string value)
    {
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            ["story.talewright.yaml"] = $$"""
                game:
                  id: language
                  title: Language
                  talemark: {{value}}
                  start: beginning
                characters: { player: { first-name: Ada } }
                """,
            ["main.tale"] = "=== beginning\nHello.\n-> END\n",
        }));

        Assert.False(result.Success);
        Assert.Null(result.Story);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("TW4003", diagnostic.Code);
        Assert.Equal(new SourceLocation("story.talewright.yaml", 4, 13), diagnostic.Location);
        if (value == "1")
        {
            Assert.Contains("Talemark 1 is retired", diagnostic.Message);
            Assert.Contains("Talemark 2", diagnostic.Message);
            Assert.Contains("compatible Talewright v0 player", diagnostic.Message);
            Assert.Contains("language-versions.md", diagnostic.Message);
        }
        else
        {
            Assert.Contains("game.talemark", diagnostic.Message);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Organization_guide_layouts_compile_with_the_same_characters_items_and_trigger_order(bool withTriggers)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Talewright.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var guide = File.ReadAllText(Path.Combine(root.FullName, "docs", "guide", "organizing-your-story.md"));
        var yaml = Regex.Matches(guide, @"```yaml\r?\n([\s\S]*?)\r?\n```")
            .Select(match => match.Groups[1].Value).ToArray();
        Assert.Equal(7, yaml.Length);
        var tale = Assert.Single(Regex.Matches(guide, @"```tale\r?\n([\s\S]*?)\r?\n```")).Groups[1].Value;
        var triggers = withTriggers ? "\n" + yaml[4] : "";
        var small = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = yaml[0] + triggers,
            ["story.tale"] = tale,
        }));
        var split = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = yaml[1] + triggers,
            ["characters/player.talewright.yaml"] = yaml[2],
            ["harbour/ferry.talewright.yaml"] = yaml[3],
            ["chapters/story.tale"] = tale,
        }));
        foreach (var result in new[] { small, split })
        {
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            Assert.Empty(result.Diagnostics);
            var story = result.Story!;
            Assert.Equal("dock", story.Start.Value);
            Assert.Equal("Ada", story.World.Characters[EntityId.Player].FirstName);
            Assert.Equal(1, story.World.Characters[EntityId.Player].Inventory[new ItemId("coin")]);
            Assert.Equal("Wick", story.World.Characters[new EntityId("ferryman")].FirstName);
            Assert.Equal("silver coin", story.World.Items[new ItemId("coin")].Name);
            Assert.Equal(withTriggers ? ["notice-payment", "count-payment"] : Array.Empty<string>(),
                story.Triggers.Select(trigger => trigger.Id));
        }
        Assert.Equal(small.Story!.Scenes.Select(scene => scene.Id), split.Story!.Scenes.Select(scene => scene.Id));
    }

    [Fact]
    public void First_story_guide_starter_compiles_with_its_finished_story()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Talewright.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var guide = File.ReadAllText(Path.Combine(root.FullName, "docs", "guide", "first-story.md"));
        var yaml = Assert.Single(Regex.Matches(guide, @"```yaml\r?\n([\s\S]*?)\r?\n```")).Groups[1].Value;
        var tale = Regex.Matches(guide, @"```tale\r?\n([\s\S]*?)\r?\n```").Last().Groups[1].Value;
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = yaml,
            ["story.tale"] = tale,
        }));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void Shared_identifier_fixture_matches_compiler_rule()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Talewright.slnx")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        using var fixture = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(root.FullName, "tooling", "vscode-talewright", "tests", "fixtures", "identifiers.json")));
        foreach (var (group, valid) in new[] { ("valid", true), ("invalid", false) })
        {
            foreach (var id in fixture.RootElement.GetProperty(group).EnumerateArray().Select(value => value.GetString()!))
            {
                // A JSON string is a valid YAML double-quoted scalar, so the key reaches the compiler unchanged.
                var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
                {
                    ["story.talewright.yaml"] = $$"""
                        game:
                          id: identifiers
                          title: Identifiers
                          start: beginning
                        characters: { player: { first-name: Ada } }
                        factions: { {{JsonSerializer.Serialize(id)}}: { name: Test } }
                        """,
                    ["main.tale"] = "=== beginning\nHello.\n-> END\n",
                }));
                var details = $"{JsonSerializer.Serialize(id)} should be {group}: "
                    + string.Join("; ", result.Diagnostics.Select(d => $"{d.Code} {d.Message}"));
                if (valid)
                {
                    Assert.True(result.Success, details);
                }
                else
                {
                    Assert.True(result.Diagnostics.Any(d => d.Code == "TW4003"
                        && d.Message.StartsWith("Invalid faction id", StringComparison.Ordinal)), details);
                }
            }
        }
    }

    [Fact]
    public void Shared_schema_fixtures_preserve_compiler_diagnostics_and_materialized_values()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Talewright.slnx")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        var directory = Path.Combine(root.FullName, "tooling", "vscode-talewright", "tests", "fixtures", "manifests");
        using var cases = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "cases.json")));
        var files = new List<string>();
        foreach (var fixture in cases.RootElement.EnumerateArray())
        {
            var file = fixture.GetProperty("file").GetString()!;
            files.Add(file);
            var manifestText = File.ReadAllText(Path.Combine(directory, file));
            var expectedCodes = fixture.GetProperty("compilerCodes").EnumerateArray()
                .Select(code => code.GetString()!).Order().ToArray();
            var stylesheetPaths = fixture.TryGetProperty("stylesheetPaths", out var paths)
                ? paths.EnumerateArray().Select(path => path.GetString()!).ToArray()
                : [];
            var scriptPaths = fixture.TryGetProperty("scriptPaths", out var scriptPathValues)
                ? scriptPathValues.EnumerateArray().Select(path => path.GetString()!).ToArray()
                : [];
            var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
            {
                ["story.talewright.yaml"] = manifestText,
                ["main.tale"] = "=== beginning\nHello.\n-> END\n",
            }, stylesheetPaths: stylesheetPaths, scriptPaths: scriptPaths));
            Assert.Equal(expectedCodes, result.Diagnostics.Select(diagnostic => diagnostic.Code).Order().ToArray());
            Assert.Equal(!expectedCodes.Any(code => code is "TW4003" or "TW4006" or "TW4008" or "TW4010"), result.Success);
            if (file == "character-sheet-yes.yaml")
            {
                Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "TW4003" && diagnostic.Message ==
                    "character-sheet must be true, false, or a mapping of stats, inventory and standing to true or false.");
            }
            if (file == "character-sheet-invalid-sections.yaml")
            {
                Assert.Contains(result.Diagnostics, diagnostic =>
                    diagnostic.Code == "TW4003" && diagnostic.Message == "character-sheet.inventory must be true or false.");
                Assert.Contains(result.Diagnostics, diagnostic =>
                    diagnostic.Code == "TW4006" && diagnostic.Message.StartsWith("Unknown key 'badges'", StringComparison.Ordinal)
                    && diagnostic.Message.EndsWith("Expected one of: stats, inventory, standing.", StringComparison.Ordinal));
            }
            if (file == "autosave-yes.yaml")
            {
                Assert.Contains(result.Diagnostics, diagnostic =>
                    diagnostic.Code == "TW4003" && diagnostic.Message == "autosave must be true or false.");
            }
            if (file == "item-stowable.yaml")
            {
                Assert.False(result.Story!.World.Items[new("charm")].Stowable);
            }
            Assert.All(result.Diagnostics.Where(diagnostic => diagnostic.Code == "TW4006" &&
                !diagnostic.Message.Contains("This engine setting is not supported yet.", StringComparison.Ordinal)), diagnostic =>
            {
                Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
                Assert.StartsWith("Unknown key '", diagnostic.Message);
                Assert.Contains("Expected one of:", diagnostic.Message);
            });
            if (fixture.TryGetProperty("diagnosticLocations", out var locations))
            {
                var expectedLocations = locations.EnumerateArray()
                    .Select(location => (Line: location.GetProperty("line").GetInt32(),
                        Column: location.GetProperty("column").GetInt32()))
                    .OrderBy(location => location.Line)
                    .ThenBy(location => location.Column)
                    .ToArray();
                var actualLocations = result.Diagnostics.Where(diagnostic => diagnostic.Code == "TW4003")
                    .Select(diagnostic => (Line: diagnostic.Location.Line, Column: diagnostic.Location.Column))
                    .OrderBy(location => location.Line)
                    .ThenBy(location => location.Column)
                    .ToArray();
                Assert.Equal(expectedLocations, actualLocations);
            }
            if (fixture.TryGetProperty("unknownKeyLocations", out var unknownKeyLocations))
            {
                var expectedLocations = unknownKeyLocations.EnumerateArray()
                    .Select(location => (Line: location.GetProperty("line").GetInt32(),
                        Column: location.GetProperty("column").GetInt32()))
                    .OrderBy(location => location.Line)
                    .ThenBy(location => location.Column)
                    .ToArray();
                var actualLocations = result.Diagnostics.Where(diagnostic => diagnostic.Code == "TW4006")
                    .Select(diagnostic => (Line: diagnostic.Location.Line, Column: diagnostic.Location.Column))
                    .OrderBy(location => location.Line)
                    .ThenBy(location => location.Column)
                    .ToArray();
                Assert.Equal(expectedLocations, actualLocations);
            }

            if (!result.Success)
            {
                Assert.Null(result.Story);
                continue;
            }

            var story = result.Story!;
            if (fixture.TryGetProperty("booleanValue", out var booleanValue))
            {
                var expected = booleanValue.GetBoolean();
                Assert.Equal(expected, story.UndoEnabled);
                Assert.Equal(expected, story.Creation!.EditName);
                Assert.Equal(expected, story.World.Items[new ItemId("coin")].Uncountable);
                Assert.Equal(expected, Assert.Single(story.Triggers).Once);
            }
            if (fixture.TryGetProperty("autosaveValue", out var autosaveValue))
            {
                Assert.Equal(autosaveValue.GetBoolean(), story.AutosaveEnabled);
            }

            var player = story.World.Characters[EntityId.Player];
            switch (file)
            {
                case "text-variables.yaml":
                    Assert.Equal("stormy", story.World.TextVariables[new("weather")]);
                    Assert.Equal("", story.World.TextVariables[new("empty")]);
                    Assert.Equal("12", story.World.TextVariables[new("numeric-label")]);
                    Assert.Equal("\u96ea", story.World.TextVariables[new("unicode")]);
                    Assert.Equal(1, story.World.Variables[new("count")]);
                    break;
                case "defaults.yaml":
                    Assert.Equal("0.0.0", story.Version);
                    Assert.Equal(RandomnessMode.ChecksOnly, story.Randomness);
                    Assert.Null(story.Seed);
                    Assert.True(story.UndoEnabled);
                    Assert.Equal(CharacterSheetVisibility.Shown, story.CharacterSheet);
                    Assert.Equal(string.Empty, player.LastName);
                    Assert.Equal(Pronouns.They, player.Pronouns);
                    Assert.Empty(player.Inventory);
                    Assert.Empty(player.Stats);
                    Assert.Equal("coin", story.World.Items[new ItemId("coin")].Name);
                    Assert.True(story.World.Items[new ItemId("coin")].Stowable);
                    Assert.Equal("guild", story.World.Factions[new FactionId("guild")].Name);
                    Assert.Equal(0, story.World.Factions[new FactionId("guild")].InitialStanding);
                    Assert.False(story.Creation!.EditName);
                    Assert.Empty(story.Creation.Pronouns);
                    var defaultPreset = Assert.Single(story.Creation.Presets);
                    Assert.Equal("explorer", defaultPreset.Label);
                    Assert.Empty(defaultPreset.Stats);
                    AssertNoRpgMechanics(story.World.Ruleset);
                    Assert.Equal("neutral", story.World.Ruleset.TierFor(0)!.Id);
                    break;
                case "empty-optional-containers.yaml":
                    AssertNoRpgMechanics(story.World.Ruleset);
                    break;
                case "flag-mapping.yaml":
                    Assert.False(story.World.InitialFlags[new FlagId("door-open")]);
                    Assert.True(story.World.InitialFlags[new FlagId("guide-trusts-you")]);
                    break;
                case "ruleset-none-shorthand.yaml":
                    AssertNoRpgMechanics(story.World.Ruleset);
                    Assert.Equal("neutral", story.World.Ruleset.TierFor(0)!.Id);
                    break;
                case "ruleset-rpg-shorthand.yaml":
                    Assert.Equal("rpg", story.World.Ruleset.Id);
                    Assert.True(story.World.Ruleset.HasStat(new StatId("hp")));
                    Assert.NotNull(story.World.Ruleset.SkillCheckRule);
                    Assert.NotNull(story.World.Ruleset.LevelingRule);
                    Assert.Equal(14, player.Stats[new StatId("cha")]);
                    Assert.Equal(2, player.Stats[new StatId("persuasion")]);
                    break;
                case "supported-forms.yaml":
                    Assert.Equal("1.2.3", story.Version);
                    Assert.Equal(RandomnessMode.Off, story.Randomness);
                    Assert.Equal(42UL, story.Seed);
                    Assert.False(story.UndoEnabled);
                    Assert.Equal(Pronouns.They, player.Pronouns);
                    Assert.Equal(4, player.Stats[new StatId("focus")]);
                    Assert.Equal(1, player.Inventory[new ItemId("coin")]);
                    var guide = story.World.Characters[new EntityId("guide")];
                    Assert.Equal(new Pronouns("xe", "xem", "xyr", "xyrs", "xemself", GrammaticalNumber.Plural), guide.Pronouns);
                    Assert.Equal(GrammaticalNumber.Singular, guide.NameAgreement);
                    Assert.Equal(2, guide.Inventory[new ItemId("coin")]);
                    Assert.Equal("Silver coin", story.World.Items[new ItemId("coin")].Name);
                    Assert.Equal("Jade charm", story.World.Items[new ItemId("charm")].Name);
                    Assert.Equal(2, story.World.Items[new ItemId("charm")].Modifiers[new StatId("focus")]);
                    Assert.Equal("Guild", story.World.Factions[new FactionId("guild")].Name);
                    Assert.Equal(0, story.World.Factions[new FactionId("guild")].InitialStanding);
                    Assert.Equal("Ferry Guild", story.World.Factions[new FactionId("ferrymen")].Name);
                    Assert.Equal(2, story.World.Factions[new FactionId("ferrymen")].InitialStanding);
                    var stat = story.World.Ruleset.StatsById[new StatId("focus")];
                    Assert.Equal("focus", stat.Name);
                    Assert.Equal(StatCategory.Custom, stat.Category);
                    Assert.Equal(0, stat.Default);
                    Assert.Equal(8, stat.Max);
                    Assert.Equal(new StatId("grit"), story.World.Ruleset.StatsById[new("tracking")].GoverningAttribute);
                    Assert.Contains(new FlagId("ready"), story.World.Flags);
                    Assert.Contains(new FlagId("done"), story.World.Flags);
                    Assert.False(story.World.InitialFlags[new FlagId("ready")]);
                    Assert.False(story.World.InitialFlags[new FlagId("done")]);
                    Assert.Equal(0, story.World.Variables[new VarId("attempts")]);
                    Assert.True(Assert.Single(story.Triggers).Once);
                    Assert.True(story.Creation!.EditName);
                    Assert.Equal(new[] { "they", "she" }, story.Creation.Pronouns);
                    Assert.Equal(new[] { 4, 8 }, story.Creation.Stats[new StatId("focus")]);
                    var preset = Assert.Single(story.Creation.Presets);
                    Assert.Equal("explorer", preset.Label);
                    Assert.Equal(8, preset.Stats[new StatId("focus")]);
                    break;
                case "character-sheet-off.yaml":
                    Assert.Equal(CharacterSheetVisibility.Hidden, story.CharacterSheet);
                    Assert.Equal("coin", story.World.Items[new ItemId("coin")].Name);
                    break;
                case "character-sheet-sections.yaml":
                    Assert.Equal(new CharacterSheetVisibility(Stats: true, Inventory: false, Standing: false),
                        story.CharacterSheet);
                    break;
                case "faction-shorthand.yaml":
                    Assert.Equal("guild", story.World.Factions[new FactionId("guild")].Name);
                    break;
            }
        }

        Assert.Equal(Directory.GetFiles(directory, "*.yaml").Select(Path.GetFileName).Order(), files.Order());
    }

    private static void AssertNoRpgMechanics(Ruleset ruleset)
    {
        Assert.Equal("none", ruleset.Id);
        Assert.Empty(ruleset.Stats);
        Assert.IsType<D20SkillCheckRule>(ruleset.SkillCheckRule);
        Assert.Null(ruleset.LevelingRule);
        Assert.Equal(5, ruleset.Tiers.Count);
    }
}
