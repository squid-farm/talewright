using System.Text.RegularExpressions;
using Talewright.Core.Identity;
using Talewright.Core.Rulesets;
using Talewright.Core.State;
using Talewright.Narrative.Rendering;
using Talewright.Narrative.Templates;
using Talewright.Talemark.Analysis;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Parsing;
using Talewright.Talemark.Vocabulary;
using Talewright.Testing;

namespace Talewright.Talemark.Tests;

public sealed class CompilerDiagnosticCoverageTests
{
    private const string MainFile = "main.tale";
    private const string MinimalYaml = """
        game: {id: coverage, title: Coverage, start: start}
        characters:
          player: {first-name: Ada}
        """;

    private const string NoChecksYaml = """
        game:
          id: coverage
          title: Coverage
          start: start
          ruleset: {base: freeform}
        characters:
          player: {first-name: Ada}
        """;

    private const string SpeechYaml = """
        game: {id: coverage, title: Coverage, start: start}
        characters:
          player: {first-name: Ada}
          guide: {first-name: Bea}
        """;

    private const string DeclaredNerveYaml = """
        game:
          id: coverage
          title: Coverage
          start: start
          ruleset:
            stats:
              - {id: nerve, name: Nerve}
        characters:
          player: {first-name: Ada}
        """;

    private const string ItemVariableYaml = """
        game:
          id: coverage
          title: Coverage
          start: start
        characters:
          player: {first-name: Ada}
        items:
          coin:
            name: coin
            divisible: true
            weight: 1
        vars: {chosen: item:coin}
        """;

    // A C#-registered ruleset with a stat but no skill-check rule.
    private static readonly CompilerOptions NoChecksOptions = new()
    {
        Rulesets = new Dictionary<string, Func<Ruleset>>(CompilerOptions.DefaultRulesets())
        {
            ["freeform"] = () => new RulesetBuilder("freeform")
                .AddStat(new StatDefinition(new StatId("nerve"), "Nerve", StatCategory.Custom, 0, 10, 0))
                .Build(),
        },
    };

    private static readonly Regex ReferenceRowPattern = new(
        @"(?m)^\|[^\w|]*(?<code>TW[0-9]{4})\s*\|\s*(?<meaning>[^|\r\n]+)\|",
        RegexOptions.CultureInvariant);

    private sealed record DiagnosticCase(
        string Code,
        StorySource Invalid,
        DiagnosticSeverity Severity,
        SourceLocation? Location = null,
        StorySource? Valid = null,
        CompilerOptions? Options = null);

    private static readonly StorySource ValidCheck = Scene(
        "::: skill-check athletics dc 1\nsuccess: -> END\nfailure: -> END\n:::");

    private static readonly DiagnosticCase[] Cases =
    [
        Error("TW1001", Scene("* { ~ set flag:left } -> END")),
        Error("TW1002", Scene("@priority 2147483648\n-> END"),
            new(MainFile, 2, 11), Scene("@priority 2147483647\n-> END")),
        Error("TW1003", Scene("~ set var:visits\n-> END"), new(MainFile, 2, 7),
            Scene("~ var:visits += 1\n-> END")),
        Error("TW1004", Scene("A {unclosed\n-> END")),
        Error("TW1005", Scene("{if true}\nx\n-> END")),
        Error("TW1006", Scene("@hub-limit 0\n-> END")),
        Error("TW1006", Scene("@choice-effect set flag:ready\n-> END"),
            new(MainFile, 2, 1), Scene("@tags room\n@hub-effect set flag:ready\n-> END")),
        Error("TW1006", Scene("@hub-effect set flag:first\n@hub-effect set flag:second\n* [End] -> END"),
            new(MainFile, 3, 1), Scene("@hub-effect set flag:first\n* [End] -> END")),
        Error("TW1007", Scene("> player without a colon\n-> END"), new(MainFile, 2, 1),
            Scene("> player: Hello.\n-> END")),
        Error("TW1018", Scene("> player: Hello.\n> guide: Hi.\n-> END", SpeechYaml), new(MainFile, 3, 1),
            Scene("> player: Hello.\n\n> guide: Hi.\n-> END", SpeechYaml)),
        Error("TW1019", Story("=== start\n-> END\n=== shared\n@fragment\n~ set flag:hidden"),
            new(MainFile, 5, 1), Story("=== start\n-> END\n=== shared\n@fragment")),
        Error("TW1020", Story("=== start\n* [{fragment multi}] -> END\n=== multi\n@fragment\nFirst.\n\nSecond."),
            new(MainFile, 2, 4), Story("=== start\n* [{fragment single}] -> END\n=== single\n@fragment\nFirst.")),
        Error("TW1021", Story("=== start\n-> END\n=== loop\n@fragment\n{fragment loop}"),
            new(MainFile, 5, 11), Story("=== start\n-> END\n=== loop\n@fragment\nBody.")),
        Error("TW1022", FragmentChain(65), new(MainFile, 195, 11), FragmentChain(64)),
        Error("TW1023", Story("=== start\nBefore {partial shared} after.\n-> END\n=== shared\n@partial\nShared."),
            new(MainFile, 2, 8), Story("=== start\nBefore\n{partial shared}\n-> END\n=== shared\n@partial\nShared.")),
        Error("TW1024", Scene("{for 2.5}\n{/for}\n-> END"), new(MainFile, 2, 6),
            Scene("{for gear in player:inventory}\nBody.\n{/for}\n-> END")),
        Error("TW1024", Scene("{for 10001}\nBody.\n{/for}\n-> END"), new(MainFile, 2, 6),
            Scene("{for 10000}\nBody.\n{/for}\n-> END")),
        Error("TW1008", Scene("-> bad..id")),
        Error("TW1009", Scene("success: -> END\n-> END"), new(MainFile, 2, 1), ValidCheck),
        Error("TW1010", Scene("* ->")),
        Error("TW1011", Scene("* missing label")),
        Error("TW1012", Scene("::: unknown\n-> END"), new(MainFile, 2, 1), ValidCheck),
        Error("TW1013", Scene("::: skill-check athletics dc\nsuccess:\nfailure:\n:::\n-> END")),
        Error("TW1014", Scene("{image()}\n-> END")),
        Error("TW1015", Scene("![Alt](map)\n-> END")),
        Error("TW1016", Scene($"@requires {new string('(', 257)}true{new string(')', 257)}\n-> END")),
        Error("TW1017", Scene("line\\\nnext\n-> END"), new(MainFile, 2, 5), Scene("line\nnext\n-> END")),

        Error("TW2001", Scene("{player:strenght}\n-> END")),
        Error("TW2002", Scene("-> nowhere")),
        Error("TW2003", Scene("~ var:visits = \"three\"\n-> END")),
        Error("TW2004", Scene("{if flag:never-set}x{/if}\n-> END")),
        Error("TW2005", Scene("{if @Lucky}x{/if}\n-> END")),
        Error("TW2006", Scene("{player:name#shout}\n-> END")),
        Error("TW2007", Scene("~ var:x = var:y\n~ var:y = var:x\n-> END")),
        Error("TW2008", Scene("{player:inventory:var:chosen:weight}\n-> END", ItemVariableYaml),
            new(MainFile, 2, 30), Scene("{var:chosen:weight}\n-> END", ItemVariableYaml)),
        Error("TW2009", Story("=== start\n{fragment ordinary}\n-> END\n=== ordinary\n-> END"),
            new(MainFile, 2, 11),
            Story("=== start\n{fragment ordinary}\n-> END\n=== ordinary\n@fragment\nBody.")),
        Error("TW2017", Story("=== start\n{partial ordinary}\n-> END\n=== ordinary\n-> END"),
            new(MainFile, 2, 10),
            Story("=== start\n{partial ordinary}\n-> END\n=== ordinary\n@partial\nBody.")),
        Error("TW2010", Scene("{image(\"../map.png\", \"Map\")}\n-> END")),
        Error("TW2011", Scene("{image(\"map.bmp\", \"Map\")}\n-> END", imagePaths: ["images/map.bmp"])),
        Error("TW2012", Scene("{image(\"missing.png\", \"Map\")}\n-> END")),
        Warning("TW2013", Scene("{image(\"map\", \"Map\")}\n-> END",
            imagePaths: ["images/map.png", "images/map.jpg"])),
        Warning("TW2014", Scene("{image(\"map\")}\n-> END", imagePaths: ["images/map.png"])),
        Error("TW2015", Scene("""{image("map.png", "A map")#decorative}""" + "\n-> END",
            imagePaths: ["images/map.png"]), new(MainFile, 2, """{image("map.png", "A map")""".Length + 1),
            Scene("""{image("map.png")#decorative}""" + "\n-> END", imagePaths: ["images/map.png"])),
        Error("TW2016", Scene("""* [{image("map.png")#decorative}] -> END""",
            imagePaths: ["images/map.png"]), new(MainFile, 2, 4),
            Scene("""* [Look at the map {image("map.png")#decorative}] -> END""",
                imagePaths: ["images/map.png"])),

        Error("TW3001", Story("Text before a scene.\n=== start\n-> END"), new(MainFile, 1, 1),
            Scene("-> END")),
        Error("TW3002", Scene("Just text.")),
        Error("TW3003", Scene("* [Wait]")),
        Error("TW3005", Scene("::: skill-check nerve dc 1\nsuccess: -> END\nfailure: -> END\n:::",
            NoChecksYaml), null,
            Scene("::: skill-check nerve dc 1\nsuccess: -> END\nfailure: -> END\n:::", DeclaredNerveYaml),
            NoChecksOptions),
        Error("TW3007", Story("=== elsewhere\n-> END")),
        Warning("TW3008", Scene("@hub nonexistent\n-> END")),
        Warning("TW3009", Story("=== start\n-> END\n=== orphan\n-> END")),
        new("TW3015", Story("=== start\n-> END\n=== spare\n@fragment\nUnused."),
            DiagnosticSeverity.Warning, Valid: Story("=== start\n{fragment used}\n-> END\n=== used\n@fragment\nUsed.")),
        new("TW3016", Story("=== start\n-> END\n=== spare\n@partial\nUnused."),
            DiagnosticSeverity.Warning, Valid: Story("=== start\n{partial used}\n-> END\n=== used\n@partial\nUsed.")),
        new("TW3017", Scene("@hub-effect set flag:ready\n-> END"), DiagnosticSeverity.Warning,
            new(MainFile, 2, 1), Scene("@hub-effect set flag:ready\n@tags room\n-> END")),
        Error("TW3010", Story("=== start\n-> END\n=== start\n-> END")),
        Error("TW3011", Scene("* [Leave] -> END\nProse.")),
        Error("TW3011", Scene("{for gear in player:inventory}\n* [Choose] -> END\nProse.\n{/for}\n-> END"),
            valid: Scene("{for gear in player:inventory}\n* [Choose] -> END\n{/for}\n* [Fallback] -> END")),
        Warning("TW3012", Scene("-> END\nAfter.")),
        Error("TW3014", Story("=== start\n-> END\n=== camp\n-> END", """
            game: {id: coverage, title: Coverage, start: start}
            characters:
              player: {first-name: Ada}
              camp: {first-name: Camp}
            """), new(MainFile, 3, 1), Story("=== start\n-> END")),

        Error("TW4001", Story("=== start\n-> END", "game: [")),
        Error("TW4002", new StorySource(new Dictionary<string, string> { [MainFile] = "=== start\n-> END" })),
        Error("TW4003", Story("=== start\n-> END", MinimalYaml + "\nflags: not-a-list")),
        Error("TW4004", Story("=== start\n-> END", """
            game: {id: coverage, title: Coverage, start: start, ruleset: {base: missing}}
            characters: {player: {first-name: Ada}}
            """)),
        Error("TW4005", Story("=== start\n-> END", """
            game: {id: coverage, title: Coverage, start: start}
            characters: {player: {first-name: Ada, stats: {bogus: 1}}}
            """)),
        Error("TW4006", Story("=== start\n-> END", MinimalYaml + "\nunknown: true")),
        Error("TW4003", ThemeStory("theme: []"), new(StorySource.ManifestFileName, 4, 8),
            Story("=== start\n-> END")),
        Error("TW4003", ThemeStory("theme:\n  stylesheets: not-a-list"), new(StorySource.ManifestFileName, 5, 16),
            ThemeStory("theme:\n  stylesheets: []")),
        Error("TW4006", ThemeStory("theme:\n  palette: dusk"), new(StorySource.ManifestFileName, 5, 3),
            ThemeStory("theme:\n  stylesheets: []")),
        Error("TW4003", ScriptStory("scripts: not-a-list"),
            new(StorySource.ManifestFileName, 4, 10), ScriptStory("scripts: []")),
        Error("TW4003", ScriptStory("scripts: null"),
            new(StorySource.ManifestFileName, 4, 10), ScriptStory("scripts: []")),
        Error("TW4010", ScriptStory("scripts:\n  - {path: scripts/worker.js}"),
            new(StorySource.ManifestFileName, 5, 5), ScriptStory("scripts: []")),
        Error("TW4010", ScriptStory("scripts:\n  - \"\""),
            new(StorySource.ManifestFileName, 5, 5), ScriptStory("scripts: []")),
        Error("TW4010", ScriptStory("scripts:\n  - scripts/worker.mjs"),
            new(StorySource.ManifestFileName, 5, 5), ScriptStory("scripts: []")),
        Error("TW4010", ScriptStory("scripts:\n  - ../scripts/worker.js"),
            new(StorySource.ManifestFileName, 5, 5), ScriptStory("scripts: []")),
        Error("TW4010", ScriptStory("scripts:\n  - /scripts/worker.js"),
            new(StorySource.ManifestFileName, 5, 5), ScriptStory("scripts: []")),
        Error("TW4010", ScriptStory("scripts:\n  - C:/scripts/worker.js"),
            new(StorySource.ManifestFileName, 5, 5), ScriptStory("scripts: []")),
        Error("TW4010", ScriptStory("scripts:\n  - https://example.test/worker.js"),
            new(StorySource.ManifestFileName, 5, 5), ScriptStory("scripts: []")),
        Error("TW4010", ScriptStory("scripts:\n  - 'scripts\\worker.js'"),
            new(StorySource.ManifestFileName, 5, 5), ScriptStory("scripts: []")),
        Error("TW4010", ScriptStory("scripts:\n  - scripts/worker.js?version=1"),
            new(StorySource.ManifestFileName, 5, 5), ScriptStory("scripts: []")),
        Error("TW4010", ScriptStory("scripts:\n  - scripts/worker.js#draft"),
            new(StorySource.ManifestFileName, 5, 5), ScriptStory("scripts: []")),
        Error("TW4010", ScriptStory("scripts:\n  - scripts/worker.js\n  - scripts/worker.js", ["scripts/worker.js"]),
            new(StorySource.ManifestFileName, 6, 5),
            ScriptStory("scripts:\n  - scripts/worker.js", ["scripts/worker.js"])),
        Error("TW4010", ScriptStory("scripts:\n  - scripts/missing.js"),
            new(StorySource.ManifestFileName, 5, 5), ScriptStory("scripts: []")),
        Error("TW4008", ThemeStory("theme:\n  stylesheets:\n    - {path: styles/base.css}"),
            new(StorySource.ManifestFileName, 6, 7), ThemeStory("theme:\n  stylesheets: []")),
        Error("TW4008", ThemeStory("theme:\n  stylesheets:\n    - \"\""),
            new(StorySource.ManifestFileName, 6, 7), ThemeStory("theme:\n  stylesheets: []")),
        Error("TW4008", ThemeStory("theme:\n  stylesheets:\n    - styles/theme.scss"),
            new(StorySource.ManifestFileName, 6, 7), ThemeStory("theme:\n  stylesheets: []")),
        Error("TW4008", ThemeStory("theme:\n  stylesheets:\n    - ../styles/base.css"),
            new(StorySource.ManifestFileName, 6, 7), ThemeStory("theme:\n  stylesheets: []")),
        Error("TW4008", ThemeStory("theme:\n  stylesheets:\n    - /styles/base.css"),
            new(StorySource.ManifestFileName, 6, 7), ThemeStory("theme:\n  stylesheets:\n    - styles/base.css",
                ["styles/base.css"])),
        Error("TW4008", ThemeStory("theme:\n  stylesheets:\n    - C:/styles/base.css"),
            new(StorySource.ManifestFileName, 6, 7), ThemeStory("theme:\n  stylesheets: []")),
        Error("TW4008", ThemeStory("theme:\n  stylesheets:\n    - https://example.test/theme.css"),
            new(StorySource.ManifestFileName, 6, 7), ThemeStory("theme:\n  stylesheets: []")),
        Error("TW4008", ThemeStory("theme:\n  stylesheets:\n    - data:text/css,theme.css"),
            new(StorySource.ManifestFileName, 6, 7), ThemeStory("theme:\n  stylesheets: []")),
        Error("TW4008", ThemeStory("theme:\n  stylesheets:\n    - 'styles\\base.css'"),
            new(StorySource.ManifestFileName, 6, 7), ThemeStory("theme:\n  stylesheets: []")),
        Error("TW4008", ThemeStory("theme:\n  stylesheets:\n    - styles/base.css?version=1"),
            new(StorySource.ManifestFileName, 6, 7), ThemeStory("theme:\n  stylesheets: []")),
        Error("TW4008", ThemeStory("theme:\n  stylesheets:\n    - styles/base.css#draft"),
            new(StorySource.ManifestFileName, 6, 7), ThemeStory("theme:\n  stylesheets: []")),
        Error("TW4008", ThemeStory("theme:\n  stylesheets:\n    - styles/missing.css"),
            new(StorySource.ManifestFileName, 6, 7), ThemeStory("theme:\n  stylesheets: []")),
        Error("TW4008", ThemeStory("theme:\n  stylesheets:\n    - styles/base.css\n    - styles/base.css",
                ["styles/base.css"]),
            new(StorySource.ManifestFileName, 7, 7),
            ThemeStory("theme:\n  stylesheets:\n    - styles/base.css", ["styles/base.css"])),
        Error("TW4007", new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = TestStories.DefaultYaml,
            [MainFile] = "=== start\n-> END",
            ["extra/duplicate.talewright.yaml"] = "characters: {player: {first-name: Other}}",
        })),
        new("TW4007", ThemeStory("theme:\n  stylesheets: []", supportingFiles:
            new Dictionary<string, string>
            {
                ["extra/theme.talewright.yaml"] = "theme: {stylesheets: []}",
            }), DiagnosticSeverity.Error, new("extra/theme.talewright.yaml", 1, 8),
            ThemeStory("theme:\n  stylesheets: []")),
        new("TW4007", ScriptStory("scripts: []", supportingFiles:
            new Dictionary<string, string>
            {
                ["extra/scripts.talewright.yaml"] = "scripts: []",
            }), DiagnosticSeverity.Error, new("extra/scripts.talewright.yaml", 1, 10),
            ScriptStory("scripts: []")),
        new("TW4009", Story("=== start\n-> END", """
            game: {id: coverage, title: Coverage, start: start}
            characters: {player: {first-name: Ada}}
            items:
              rope:
                nme: Rope
            """), DiagnosticSeverity.Hint, new(StorySource.ManifestFileName, 5, 5),
            Story("=== start\n-> END", """
                game: {id: coverage, title: Coverage, start: start}
                characters: {player: {first-name: Ada}}
                items:
                  rope:
                    name: Rope
                """)),
    ];

    [Fact]
    public void Compiler_codes_have_documented_meanings_and_passing_behavioral_cases()
    {
        var root = RepositoryRoot();
        var compilerCodes = typeof(CompilerDiagnosticCodes)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static
                | System.Reflection.BindingFlags.DeclaredOnly)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToHashSet(StringComparer.Ordinal);
        var reference = File.ReadAllText(Path.Combine(root, "docs", "reference", "diagnostics.md"));
        var failures = CheckContract(compilerCodes, ExtractDocumentedCodes(reference), Cases);
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Theory]
    [InlineData("TW1003")]
    [InlineData("TW1007")]
    [InlineData("TW1009")]
    [InlineData("TW1012")]
    [InlineData("TW1018")]
    [InlineData("TW2015")]
    [InlineData("TW2016")]
    [InlineData("TW2008")]
    [InlineData("TW1020")]
    [InlineData("TW1021")]
    [InlineData("TW1022")]
    [InlineData("TW2009")]
    [InlineData("TW1023")]
    [InlineData("TW1024")]
    [InlineData("TW2017")]
    [InlineData("TW3001")]
    [InlineData("TW3014")]
    public void Previously_uncovered_codes_have_a_location_and_a_valid_counterpart(string code)
    {
        var fixtures = Cases.Where(item => item.Code == code).ToArray();
        Assert.NotEmpty(fixtures);
        foreach (var fixture in fixtures)
        {
            var result = StoryCompiler.Compile(fixture.Invalid);
            var diagnostic = Assert.Single(result.Diagnostics, item => item.Code == code);
            Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
            Assert.NotNull(fixture.Location);
            Assert.Equal(fixture.Location, diagnostic.Location);

            var validSource = fixture.Valid ?? throw new InvalidOperationException($"{code} needs a valid counterpart.");
            var valid = StoryCompiler.Compile(validSource);
            Assert.True(valid.Success, string.Join("\n", valid.Diagnostics));
            Assert.DoesNotContain(valid.Diagnostics, item => item.Code == code);
        }
    }

    [Fact]
    public void No_tale_files_reports_tw3001_at_the_manifest()
    {
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = TestStories.DefaultYaml,
        }));
        var diagnostic = Assert.Single(result.Diagnostics, item => item.Code == "TW3001");
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(new SourceLocation(StorySource.ManifestFileName, 0, 0), diagnostic.Location);
    }

    [Fact]
    public void Compiled_theme_stylesheets_preserve_order_and_distinguish_omission_from_empty()
    {
        var omitted = StoryCompiler.Compile(Story("=== start\n-> END"));
        var empty = StoryCompiler.Compile(ThemeStory("theme:\n  stylesheets: []"));
        var ordered = StoryCompiler.Compile(ThemeStory(
            "theme:\n  stylesheets:\n    - styles/dark.CSS\n    - vendor/base.css",
            ["vendor/base.css", "styles/dark.CSS"]));

        Assert.True(omitted.Success, string.Join("\n", omitted.Diagnostics));
        Assert.Null(omitted.Story!.Theme.Stylesheets);
        Assert.True(empty.Success, string.Join("\n", empty.Diagnostics));
        Assert.Empty(empty.Story!.Theme.Stylesheets!);
        Assert.True(ordered.Success, string.Join("\n", ordered.Diagnostics));
        Assert.Equal(["styles/dark.CSS", "vendor/base.css"], ordered.Story!.Theme.Stylesheets);
    }

    [Fact]
    public void Compiled_scripts_preserve_order_and_distinguish_omission_from_empty()
    {
        var omitted = StoryCompiler.Compile(Story("=== start\n-> END"));
        var empty = StoryCompiler.Compile(ScriptStory("scripts: []"));
        var ordered = StoryCompiler.Compile(ScriptStory(
            "scripts:\n  - scripts/ambient-audio.js\n  - effects/passage-effects.JS",
            ["effects/passage-effects.JS", "scripts/ambient-audio.js"]));

        Assert.True(omitted.Success, string.Join("\n", omitted.Diagnostics));
        Assert.Null(omitted.Story!.Scripts);
        Assert.True(empty.Success, string.Join("\n", empty.Diagnostics));
        Assert.Empty(empty.Story!.Scripts!);
        Assert.True(ordered.Success, string.Join("\n", ordered.Diagnostics));
        Assert.Equal(["scripts/ambient-audio.js", "effects/passage-effects.JS"], ordered.Story!.Scripts);
    }

    [Fact]
    public void Unclosed_check_block_reports_tw1012_at_its_opening()
    {
        var result = StoryCompiler.Compile(Scene(
            "::: skill-check athletics dc 1\nsuccess: -> END\nfailure: -> END"));
        var diagnostic = Assert.Single(result.Diagnostics, item => item.Code == "TW1012");
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(new SourceLocation(MainFile, 2, 1), diagnostic.Location);
    }

    [Theory]
    [InlineData("@title A\n@fragment", 4)]
    [InlineData("@fragment\n@title A", 5)]
    [InlineData("@fragment\n@tags shared", 5)]
    [InlineData("@tags shared\n@fragment", 4)]
    [InlineData("@fragment\n@fragment", 5)]
    [InlineData("@fragment\n@unknown value", 5)]
    [InlineData("@hub shared\n@partial", 4)]
    [InlineData("@partial\n@hub shared", 5)]
    [InlineData("@partial\n@partial", 5)]
    [InlineData("@fragment\n@partial", 5)]
    [InlineData("@partial\n@fragment", 5)]
    public void Fragments_reject_other_or_duplicate_metadata(string metadata, int line)
    {
        var result = StoryCompiler.Compile(Story($"=== start\n-> END\n=== reusable\n{metadata}\n"));
        Assert.Contains(result.Diagnostics, diagnostic =>
            diagnostic.Code == CompilerDiagnosticCodes.InvalidSceneMetadata &&
            diagnostic.Location == new SourceLocation(MainFile, line, 1));
    }

    [Theory]
    [InlineData("* [Forbidden] -> END")]
    [InlineData("-> END")]
    [InlineData("::: skill-check athletics dc 1")]
    [InlineData("~ set flag:hidden")]
    [InlineData("* [Forbidden] -> END", "partial")]
    [InlineData("-> END", "partial")]
    [InlineData("::: skill-check athletics dc 1", "partial")]
    public void Fragments_reject_disallowed_lines(string body, string kind = "fragment")
    {
        var result = StoryCompiler.Compile(Story($"=== start\n-> END\n=== shared\n@{kind}\n{body}"));
        Assert.Contains(result.Diagnostics, diagnostic =>
            diagnostic.Code == CompilerDiagnosticCodes.InvalidReusableDeclarationContent);
    }

    [Theory]
    [InlineData("{if skill-check athletics dc 1}Text{/if}")]
    [InlineData("{if skill-check athletics dc 1}\nText\n{/if}")]
    [InlineData("{if skill-check athletics dc 1}Text{/if}", "partial")]
    [InlineData("{if skill-check athletics dc 1}\nText\n{/if}", "partial")]
    [InlineData("~ var:roll = skill-check athletics dc 1", "partial")]
    public void Fragments_reject_skill_checks_inside_conditions(string body, string kind = "fragment")
    {
        var result = StoryCompiler.Compile(Story($"=== start\n-> END\n=== shared\n@{kind}\n{body}"));
        Assert.Contains(result.Errors, diagnostic => diagnostic.Code == CompilerDiagnosticCodes.InvalidExpression &&
            diagnostic.Message == $"'{SceneVocabulary.SkillCheck}' is not allowed in this expression.");
    }

    [Fact]
    public void Fragments_keep_tags_and_scene_context_without_becoming_scenes()
    {
        const string text = """
            === start
            @hub shared
            -> END
            === shared.reading
            @fragment shared, city
            {if scene:player:visits > 0}{player:first-name}{/if}
            === empty
            @fragment
            """;
        var syntax = TaleSyntaxParser.Parse(text);
        Assert.Equal(TaleDeclarationKind.Fragment, syntax.Scenes[1].DeclarationKind);
        Assert.Equal(["shared", "city"], syntax.Scenes[1].Tags);
        Assert.Equal(TaleDeclarationKind.Fragment, syntax.Scenes[2].DeclarationKind);
        Assert.Empty(syntax.Scenes[2].Tags);
        Assert.Null(syntax.Scenes[0].Reusable);
        var result = StoryCompiler.Compile(Story(text));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Equal(["start"], result.Story!.Scenes.Select(scene => scene.Id.Value));
        Assert.Equal(["start"], result.SourceMap!.Scenes.Keys.Select(scene => scene.Value));
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == CompilerDiagnosticCodes.EmptyHub);
        Assert.DoesNotContain(result.Diagnostics, diagnostic =>
            diagnostic.Code is CompilerDiagnosticCodes.DeadEndScene or CompilerDiagnosticCodes.UnreachableScene);
    }

    [Fact]
    public void Effects_in_fragments_do_not_declare_flags_or_variables()
    {
        const string text = """
            === start
            -> END
            === shared
            @fragment
            ~ set flag:hidden
            ~ var:hidden = 1
            """;
        var syntax = TaleSyntaxParser.Parse(text);
        var effects = new List<string>();
        TaleDeclarations.Collect(MainFile, syntax, _ => { }, (effect, _) => effects.Add(effect));
        Assert.Empty(effects);
        var analysis = StoryAnalyzer.Analyze(Story(text));
        Assert.DoesNotContain(new FlagId("hidden"), analysis.World!.Flags);
        Assert.DoesNotContain(new VarId("hidden"), analysis.World.Variables.Keys);
    }

    [Fact]
    public void Fragment_names_may_match_characters_without_scene_collisions()
    {
        var result = StoryCompiler.Compile(Story("=== start\n-> END\n=== guide\n@fragment\nHello.", SpeechYaml));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics,
            diagnostic => diagnostic.Code == CompilerDiagnosticCodes.SceneCharacterIdCollision);
    }

    [Fact]
    public void Escaping_fragment_at_the_start_of_a_line_keeps_it_as_prose()
    {
        var result = StoryCompiler.Compile(Story("=== start\n\\@fragment city\n-> END"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var story = result.Story!;
        var document = new TemplateRenderer().Render(CompilerTests.Templates(story.Scenes[0]),
            GameState.CreateInitial(story.World, 1));
        Assert.Equal("@fragment city", document.ToPlainText());
    }

    [Theory]
    [InlineData("=== shared\n@fragment", "=== shared\n-> END")]
    [InlineData("=== shared\n-> END", "=== shared\n@fragment")]
    [InlineData("=== shared\n@fragment", "=== shared\n@partial")]
    [InlineData("=== shared\n@partial", "=== shared\n-> END")]
    public void Scene_and_fragment_names_share_a_cross_file_namespace(string first, string second)
    {
        var source = new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = MinimalYaml,
            ["a.tale"] = "=== start\n-> END\n" + first,
            ["b.tale"] = second,
        });
        var duplicate = Assert.Single(StoryCompiler.Compile(source).Diagnostics,
            diagnostic => diagnostic.Code == CompilerDiagnosticCodes.DuplicateScene);
        Assert.Equal(new SourceLocation("b.tale", 1, 1), duplicate.Location);
        Assert.Contains("first at a.tale:3:1", duplicate.Message);
    }

    [Theory]
    [InlineData("-> shared.reading", 4)]
    [InlineData("* [Go] -> shared.reading", 11)]
    [InlineData("{if player visited shared.reading}Text{/if}\n-> END", 20)]
    [InlineData("{shared.reading:player:visits}\n-> END", 2)]
    [InlineData("{shared.reading:unknown}\n-> END", 2)]
    [InlineData("-> shared.reading", 4, "partial")]
    [InlineData("* [Go] -> shared.reading", 11, "partial")]
    [InlineData("{if player visited shared.reading}Text{/if}\n-> END", 20, "partial")]
    [InlineData("{shared.reading:player:visits}\n-> END", 2, "partial")]
    [InlineData("{shared.reading:unknown}\n-> END", 2, "partial")]
    public void Scene_references_to_fragments_report_the_wrong_kind(string body, int column, string kind = "fragment")
    {
        var result = StoryCompiler.Compile(Story($"=== start\n{body}\n=== shared.reading\n@{kind}"));
        var diagnostic = Assert.Single(result.Diagnostics, item => item.Code == CompilerDiagnosticCodes.UnknownScene);
        Assert.Equal($"'shared.reading' is a {kind}, not a scene.", diagnostic.Message);
        Assert.Equal(new SourceLocation(MainFile, 2, column), diagnostic.Location);
    }

    [Theory]
    [InlineData("fragment")]
    [InlineData("partial")]
    public void Start_and_trigger_diverts_report_fragment_names_as_wrong_kind(string kind)
    {
        var text = $"=== start\n-> END\n=== shared.reading\n@{kind}";
        var startYaml = MinimalYaml.Replace("start: start", "start: shared.reading", StringComparison.Ordinal);
        var start = StoryCompiler.Compile(Story(text, startYaml));
        var startDiagnostic = Assert.Single(start.Diagnostics, item => item.Code == CompilerDiagnosticCodes.UnknownScene);
        Assert.Equal($"'shared.reading' is a {kind}, not a scene.", startDiagnostic.Message);
        Assert.Equal(new SourceLocation(StorySource.ManifestFileName, 1,
            startYaml.IndexOf("shared.reading", StringComparison.Ordinal) + 1), startDiagnostic.Location);
        var triggerYaml = MinimalYaml + """

            triggers:
              - id: enter
                when: true
                do:
                  divert: shared.reading
            """;
        var trigger = StoryCompiler.Compile(Story(text, triggerYaml));
        var triggerDiagnostic = Assert.Single(trigger.Diagnostics, item => item.Code == CompilerDiagnosticCodes.UnknownScene);
        Assert.Equal($"'shared.reading' is a {kind}, not a scene.", triggerDiagnostic.Message);
        var lines = triggerYaml.Split('\n');
        var line = Array.FindIndex(lines, value => value.Contains("divert: shared.reading", StringComparison.Ordinal));
        Assert.Equal(new SourceLocation(StorySource.ManifestFileName, line + 1,
            lines[line].IndexOf("shared.reading", StringComparison.Ordinal) + 1), triggerDiagnostic.Location);
    }

    [Fact]
    public void Partials_keep_tags_and_conditional_effects_without_becoming_scenes()
    {
        const string text = """
            === start
            @hub shared
            -> END
            === shared.effects
            @partial shared, city
            {if scene:player:visits > 0}
            ~ set flag:from-partial
            ~ var:score = 2
            {/if}
            === empty
            @partial
            """;
        var syntax = TaleSyntaxParser.Parse(text);
        Assert.Equal(TaleDeclarationKind.Partial, syntax.Scenes[1].DeclarationKind);
        Assert.Equal(["shared", "city"], syntax.Scenes[1].Tags);
        Assert.Equal(TaleDeclarationKind.Partial, syntax.Scenes[2].DeclarationKind);
        Assert.Empty(syntax.Scenes[2].Tags);
        var result = StoryCompiler.Compile(Story(text));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Contains(new FlagId("from-partial"), result.Story!.World.Flags);
        Assert.Contains(new VarId("score"), result.Story.World.Variables.Keys);
        Assert.Equal(["start"], result.Story.Scenes.Select(scene => scene.Id.Value));
        Assert.Equal(["start"], result.SourceMap!.Scenes.Keys.Select(scene => scene.Value));
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == CompilerDiagnosticCodes.EmptyHub);
        Assert.DoesNotContain(result.Diagnostics, diagnostic =>
            diagnostic.Code is CompilerDiagnosticCodes.DeadEndScene or CompilerDiagnosticCodes.UnreachableScene);
    }

    [Fact]
    public void Partial_discovery_skips_effects_on_forbidden_choices()
    {
        var syntax = TaleSyntaxParser.Parse("""
            === shared
            @partial
            ~ set flag:allowed
            * [Forbidden] { set flag:choice } -> END
            """);
        var effects = new List<string>();
        TaleDeclarations.Collect(MainFile, syntax, _ => { }, (effect, _) => effects.Add(effect.Trim()));
        Assert.Equal(["set flag:allowed"], effects);
    }

    private static IReadOnlyList<string> CheckContract(
        IReadOnlySet<string> compilerCodes,
        IReadOnlySet<string> documentedCodes,
        IEnumerable<DiagnosticCase> cases)
    {
        var failures = new List<string>();
        var covered = new HashSet<string>(StringComparer.Ordinal);
        var emitted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var fixture in cases)
        {
            var result = StoryCompiler.Compile(fixture.Invalid, fixture.Options);
            emitted.UnionWith(result.Diagnostics.Select(diagnostic => diagnostic.Code));
            if (result.Diagnostics.Any(diagnostic => diagnostic.Code == fixture.Code
                && diagnostic.Severity == fixture.Severity
                && (fixture.Location is null || diagnostic.Location == fixture.Location)))
            {
                covered.Add(fixture.Code);
            }
            else
            {
                failures.Add($"{fixture.Code}: fixture did not emit the expected {fixture.Severity} diagnostic"
                    + (fixture.Location is null ? "" : $" at {fixture.Location}")
                    + $". Actual diagnostics: {string.Join("; ", result.Diagnostics)}");
            }

            if (fixture.Valid is { } validSource)
            {
                var valid = StoryCompiler.Compile(validSource, fixture.Options);
                emitted.UnionWith(valid.Diagnostics.Select(diagnostic => diagnostic.Code));
                if (!valid.Success || valid.Diagnostics.Any(diagnostic => diagnostic.Code == fixture.Code))
                {
                    failures.Add($"{fixture.Code}: valid counterpart failed or emitted the diagnostic: "
                        + string.Join("; ", valid.Diagnostics));
                }
            }
        }

        foreach (var code in compilerCodes.Order(StringComparer.Ordinal))
        {
            if (!documentedCodes.Contains(code))
            {
                failures.Add($"{code}: no documented meaning in docs/reference/diagnostics.md.");
            }
            if (!covered.Contains(code))
            {
                failures.Add($"{code}: no passing explicit compiler diagnostic regression case.");
            }
        }
        foreach (var code in emitted.Except(compilerCodes).Order(StringComparer.Ordinal))
        {
            failures.Add($"{code}: emitted by a fixture but absent from the compiler code inventory.");
        }
        return failures;
    }

    private static HashSet<string> ExtractDocumentedCodes(string reference) =>
        ReferenceRowPattern.Matches(reference)
            .Where(match => !string.IsNullOrWhiteSpace(match.Groups["meaning"].Value))
            .Select(match => match.Groups["code"].Value)
            .ToHashSet(StringComparer.Ordinal);

    private static DiagnosticCase Error(string code, StorySource invalid, SourceLocation? location = null,
        StorySource? valid = null, CompilerOptions? options = null) =>
        new(code, invalid, DiagnosticSeverity.Error, location, valid, options);

    private static DiagnosticCase Warning(string code, StorySource invalid) =>
        new(code, invalid, DiagnosticSeverity.Warning);

    private static StorySource Scene(string body, string? yaml = null, params string[] imagePaths) =>
        Story("=== start\n" + body, yaml, imagePaths);

    private static StorySource Story(string tale, string? yaml = null, params string[] imagePaths) =>
        new(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = yaml ?? TestStories.DefaultYaml,
            [MainFile] = tale,
        }, imagePaths);

    private static StorySource ThemeStory(string theme, IEnumerable<string>? stylesheetPaths = null,
        IReadOnlyDictionary<string, string>? supportingFiles = null)
    {
        var files = new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = MinimalYaml + "\n" + theme,
            [MainFile] = "=== start\n-> END",
        };
        if (supportingFiles is not null)
            foreach (var (path, text) in supportingFiles)
                files.Add(path, text);
        return new StorySource(files, stylesheetPaths: stylesheetPaths);
    }

    private static StorySource ScriptStory(string scripts, IEnumerable<string>? scriptPaths = null,
        IReadOnlyDictionary<string, string>? supportingFiles = null)
    {
        var files = new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = MinimalYaml + "\n" + scripts,
            [MainFile] = "=== start\n-> END",
        };
        if (supportingFiles is not null)
            foreach (var (path, text) in supportingFiles)
                files.Add(path, text);
        return new StorySource(files, scriptPaths: scriptPaths);
    }

    private static StorySource FragmentChain(int fragmentCount)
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

        return Story(string.Join('\n', lines));
    }

    private static string RepositoryRoot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Talewright.slnx")))
        {
            root = root.Parent;
        }
        Assert.NotNull(root);
        return root.FullName;
    }
}
