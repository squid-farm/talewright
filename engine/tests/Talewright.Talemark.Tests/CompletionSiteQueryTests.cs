using Talewright.Talemark.Analysis;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Diagnostics;
using Talewright.Rules.Expressions;
using Talewright.Testing;

namespace Talewright.Talemark.Tests;

public sealed class CompletionSiteQueryTests
{
    private const string Manifest = """
        game:
          id: query
          title: Query
          start: start
        characters:
          hero:
            name: Ada Hart
            pronouns: she
        items:
          lantern: { name: lantern, color: blue, weight: 1.25, fragile: false }
          water: { name: water, divisible: true, purity: 1, clear: true }
        flags: [met]
        vars: { gold: 3 }
        factions:
          guild: { name: Guild }
        triggers:
          - id: rich
            when: "var:gold >= 5 and not flag:met"
            do: set flag:met
        """;

    [Fact]
    public void Query_at_the_start_of_an_expression_returns_its_leading_reference_slot()
    {
        var (analysis, position) = Analyze("=== start\nGold: {|var:gold}\n-> END");

        var site = Assert.Single(analysis.CompletionSitesAt(position), site => site.Text == "var");
        Assert.Equal(position, site.Range.Start);
        Assert.Contains("var:", site.Keywords);
        Assert.Contains(AuthoringSymbolKind.Character, site.Kinds);
    }

    [Fact]
    public void Query_at_the_end_of_an_expression_includes_the_slot_ending_there()
    {
        var (analysis, position) = Analyze("=== start\nGold: {var:gold|}\n-> END");

        var site = Assert.Single(analysis.CompletionSitesAt(position));
        Assert.Equal("gold", site.Text);
        Assert.Equal(position, site.Range.End);
        Assert.Equal([AuthoringSymbolKind.Variable], site.Kinds);
    }

    [Fact]
    public void Query_inside_a_namespaced_reference_returns_the_slot_after_its_prefix()
    {
        var (analysis, position) = Analyze("=== start\n@requires flag:m|et\n-> END");

        var site = Assert.Single(analysis.CompletionSitesAt(position));
        Assert.Equal("met", site.Text);
        Assert.Equal([AuthoringSymbolKind.Flag], site.Kinds);
        Assert.Equal(position.Column - 1, site.Range.Start.Column);
    }

    [Fact]
    public void Held_item_property_completions_include_declared_keys_and_filter_numeric_slots()
    {
        var version2Manifest = Manifest.Replace("start: start", "start: start\n  talemark: 2", StringComparison.Ordinal);
        var (analysis, position) = Analyze("=== start\n{player:inventory:lantern:|}", manifest: version2Manifest);
        var site = Assert.Single(analysis.CompletionSitesAt(position));

        Assert.Contains("count", site.Keywords);
        Assert.Contains("name", site.Keywords);
        Assert.Contains("color", site.Keywords);
        Assert.Contains("weight", site.Keywords);
        Assert.Contains("fragile", site.Keywords);
        Assert.Contains("Held item property (number)", site.KeywordDetails!["weight"]);

        var (numericAnalysis, numericPosition) = Analyze(
            "=== start\n* [Try] skill-check athletics dc player:inventory:lantern:|\n  success: -> END\n  failure: -> END",
            manifest: version2Manifest);
        var numericSites = numericAnalysis.CompletionSitesAt(numericPosition);
        var numericSite = numericSites.First(site => site.Keywords.Contains("weight"));

        Assert.Contains("weight", numericSite.Keywords);
        Assert.DoesNotContain("color", numericSite.Keywords);
        Assert.DoesNotContain("fragile", numericSite.Keywords);
    }

    [Theory]
    [InlineData("""{var:gold#one-many("{var:go|}", "plural")}""")]
    [InlineData("""{var:gold#one-many("{var:go|", "plural")}""")]
    [InlineData("""{var:gold#one-many("singular", "{var:go|}")}""")]
    public void One_many_argument_completions_include_nested_variables(string line)
    {
        var version2Manifest = Manifest.Replace("start: start", "start: start\n  talemark: 2", StringComparison.Ordinal);
        var (analysis, position) = Analyze($"=== start\n{line}\n-> END", manifest: version2Manifest);
        var sites = analysis.CompletionSitesAt(position);
        Assert.Contains(sites, site => site.Text == "go" &&
            site.Kinds.Contains(AuthoringSymbolKind.Variable) && site.Range.Start.Column == position.Column - 2);
    }

    [Fact]
    public void Query_inside_an_interpolated_expression_string_returns_expression_completions()
    {
        var version2Manifest = Manifest.Replace("start: start", "start: start\n  talemark: 2", StringComparison.Ordinal);
        var (analysis, position) = Analyze(
            "=== start\n~ var:label = \"Value: {var:go|}\"\n-> END", manifest: version2Manifest);
        var site = Assert.Single(analysis.CompletionSitesAt(position));

        Assert.Equal("go", site.Text);
        Assert.Equal([AuthoringSymbolKind.Variable], site.Kinds);
        Assert.Equal(position.Column - 2, site.Range.Start.Column);
    }

    [Fact]
    public void Query_inside_one_many_template_arguments_returns_expression_completions()
    {
        var version2Manifest = Manifest.Replace("start: start", "start: start\n  talemark: 2", StringComparison.Ordinal);
        var (analysis, position) = Analyze(
            "=== start\n{var:gold#one-many(\"{var:go|}\", \"plural\")}\n-> END", manifest: version2Manifest);
        var sites = analysis.CompletionSitesAt(position);

        Assert.NotEmpty(sites);
        Assert.All(sites, site =>
        {
            Assert.Equal("go", site.Text);
            Assert.Equal([AuthoringSymbolKind.Variable], site.Kinds);
            Assert.Equal(position.Column - 2, site.Range.Start.Column);
        });
    }

    [Fact]
    public void Divisible_item_property_completions_include_declared_keys()
    {
        var version2Manifest = Manifest.Replace("start: start", "start: start\n  talemark: 2", StringComparison.Ordinal);
        var (analysis, position) = Analyze("=== start\n{player:inventory:water:|}\n-> END",
            manifest: version2Manifest);
        var site = Assert.Single(analysis.CompletionSitesAt(position));

        Assert.Contains("purity", site.Keywords);
        Assert.Contains("clear", site.Keywords);
        Assert.Contains("name", site.Keywords);
    }

    [Theory]
    [InlineData("count", true)]
    [InlineData("weight", true)]
    [InlineData("color", false)]
    [InlineData("fragile", false)]
    public void Held_item_property_modifier_completions_follow_declared_property_type(string property, bool isNumeric)
    {
        var version2Manifest = Manifest.Replace("start: start", "start: start\n  talemark: 2", StringComparison.Ordinal);
        var (analysis, position) = Analyze(
            $"=== start\n{{player:inventory:lantern:{property}#|}}\n-> END",
            manifest: version2Manifest);
        var site = Assert.Single(analysis.CompletionSitesAt(position));

        Assert.Equal(isNumeric, site.Keywords.Contains("round"));
        Assert.Equal(isNumeric, site.Keywords.Contains("round-up"));
        Assert.Equal(isNumeric, site.Keywords.Contains("round-down"));
    }

    [Theory]
    [InlineData("item:lantern:weight", true)]
    [InlineData("item:lantern:color", false)]
    [InlineData("item:lantern:fragile", false)]
    [InlineData("item:lantern:missing", false)]
    [InlineData("faction:guild:standing", true)]
    [InlineData("faction:guild:tier", false)]
    [InlineData("flag:met", false)]
    [InlineData("var:gold", true)]
    public void Named_reference_modifier_completions_follow_the_value_type(string reference, bool numeric)
    {
        var (analysis, position) = Analyze($"=== start\n{{{reference}#|}}\n-> END");

        var keywords = analysis.CompletionSitesAt(position).SelectMany(site => site.Keywords);
        Assert.Equal(numeric ? new[] { "round", "round-up", "round-down" } : [],
            keywords.Where(keyword => keyword.StartsWith("round", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("item:sha|red:weight", AuthoringSymbolKind.Item, 14)]
    [InlineData("faction:sha|red:standing", AuthoringSymbolKind.Faction, 17)]
    [InlineData("var:sha|red", AuthoringSymbolKind.Variable, 0)]
    [InlineData("flag:sha|red", AuthoringSymbolKind.Flag, 0)]
    [InlineData("item:sha|red:", AuthoringSymbolKind.Item, 0)]
    public void Same_spelled_names_share_authoring_ranges_without_mixing_identities(string reference,
        AuthoringSymbolKind kind, int memberColumn)
    {
        const string manifest = """
            game: { id: query, title: Query, start: start }
            items: { shared: { name: Item, weight: 2 } }
            factions: { shared: { name: Faction } }
            vars: { shared: 3 }
            flags: [shared]
            """;
        var (analysis, position) = Analyze($"=== start\n{{{reference}}}\n-> END", manifest: manifest);
        var nameStart = position.Offset(-3);
        var nameRange = new SourceRange(nameStart, nameStart.Offset(6));

        var site = Assert.Single(analysis.CompletionSitesAt(position));
        Assert.Equal([kind], site.Kinds);
        Assert.Equal(nameRange, site.Range);
        var occurrence = Assert.IsType<NameOccurrence>(analysis.Names.At(position));
        Assert.Equal(new NameOccurrence(kind, "shared", nameRange, false), occurrence);
        var token = Assert.Single(analysis.Classifications, classification => classification.Range == nameRange);
        Assert.Equal(TalemarkClassificationKind.Identifier, token.Kind);

        if (memberColumn > 0)
        {
            var memberStart = new SourceLocation("main.tale", 2, memberColumn);
            var member = Assert.Single(analysis.Classifications, classification => classification.Range.Start == memberStart);
            Assert.Equal(TalemarkClassificationKind.Property, member.Kind);
            Assert.Equal(memberStart.Offset(reference.Length - reference.LastIndexOf(':') - 1), member.Range.End);
        }
    }

    [Theory]
    [InlineData("var:word")]
    [InlineData("var:word:name")]
    [InlineData("hero:inventory:var:word")]
    [InlineData("hero:inventory:var:word:name")]
    public void Item_variable_references_offer_agreement_selector(string reference)
    {
        var (analysis, position) = Analyze(
            $"=== start\n~ var:word = item:lantern\n{{{reference}#|}}\n-> END");
        var site = Assert.Single(analysis.CompletionSitesAt(position));
        Assert.Contains("one-many", site.Keywords);
    }

    [Fact]
    public void Text_variable_reference_does_not_offer_agreement_selector()
    {
        var (analysis, position) = Analyze(
            "=== start\n~ var:word = \"lantern\"\n{var:word#|}\n-> END");
        var site = Assert.Single(analysis.CompletionSitesAt(position));
        Assert.DoesNotContain("one-many", site.Keywords);
    }

    [Fact]
    public void Item_variable_selector_completion_handles_an_item_named_var()
    {
        var manifest = Manifest.Replace("items:\n", "items:\n  var: token\n", StringComparison.Ordinal);
        var (analysis, position) = Analyze(
            "=== start\n~ var:word = item:lantern\n{hero:inventory:var:word:name#|}\n-> END", manifest: manifest);
        var site = Assert.Single(analysis.CompletionSitesAt(position));
        Assert.Contains("one-many", site.Keywords);
    }

    [Fact]
    public void Item_variable_text_property_does_not_offer_agreement_selector()
    {
        var (analysis, position) = Analyze(
            "=== start\n~ var:word = item:lantern\n{var:word:color#|}\n-> END");
        var site = Assert.Single(analysis.CompletionSitesAt(position));
        Assert.DoesNotContain("one-many", site.Keywords);
    }

    [Fact]
    public void Mapping_flag_declarations_are_exposed_to_authoring_analysis()
    {
        var source = new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = Manifest.Replace("flags: [met]", "flags: { met: true }", StringComparison.Ordinal),
            ["main.tale"] = "=== start\n{if flag:met}Met{/if}\n-> END",
        });

        var analysis = StoryAnalyzer.Analyze(source);

        Assert.Contains(analysis.Symbols, symbol => symbol.Kind == AuthoringSymbolKind.Flag && symbol.Name == "met");
        Assert.True(analysis.World!.InitialFlags[new("met")]);
    }

    [Theory]
    [InlineData("@requires @Can.|", "Can.")]
    [InlineData("@requires @Can.Op|", "Can.Op")]
    [InlineData("@requires @Can.Op|en-door", "Can.Open-door")]
    public void Query_keeps_dotted_predicate_prefixes_in_one_slot(string line, string text)
    {
        var options = new CompilerOptions
        {
            Predicates = new NamedPredicateRegistry().Register("Can.Open-door", _ => true),
        };
        var (analysis, position) = Analyze($"=== start\n{line}\n-> END", options);

        // Analysis can report the same predicate site twice, as before; completion de-duplicates its items.
        var sites = analysis.CompletionSitesAt(position);
        Assert.NotEmpty(sites);
        Assert.All(sites, site =>
        {
            Assert.Equal(text, site.Text);
            Assert.Equal([AuthoringSymbolKind.Predicate], site.Kinds);
        });
    }

    [Fact]
    public void Query_at_the_boundary_of_adjacent_substitutions_returns_only_the_slots_touching_it()
    {
        var (analysis, position) = Analyze("=== start\n{var:gold}|{flag:met}\n-> END");

        Assert.Empty(analysis.CompletionSitesAt(position));
        var endOfFirst = position with { Column = position.Column - 1 };
        Assert.Equal("gold", Assert.Single(analysis.CompletionSitesAt(endOfFirst)).Text);
        var startOfSecond = position with { Column = position.Column + 1 };
        Assert.Equal("flag", Assert.Single(analysis.CompletionSitesAt(startOfSecond)).Text);
    }

    [Fact]
    public void Query_returns_nothing_for_unknown_files_and_positions_outside_any_slot()
    {
        var (analysis, _) = Analyze("=== start\nPlain prose.|\n-> END");

        Assert.Empty(analysis.CompletionSitesAt(new SourceLocation("missing.tale", 2, 1)));
        Assert.Empty(analysis.CompletionSitesAt(new SourceLocation("main.tale", 2, 3)));
    }

    [Fact]
    public void Repeated_queries_return_equal_sites()
    {
        var (analysis, position) = Analyze("=== start\nGold: {var:go|ld}\n-> END");

        Assert.Equal(Describe(analysis.CompletionSitesAt(position)), Describe(analysis.CompletionSitesAt(position)));
    }

    [Fact]
    public void Indexed_query_matches_a_scan_of_every_site_at_every_position()
    {
        var sources = new[]
        {
            RealisticStory.Create(new RealisticStoryProfile { Chapters = 1 }).ToSource(),
            new StorySource(new Dictionary<string, string>
            {
                [StorySource.ManifestFileName] = Manifest.ReplaceLineEndings("\r\n"),
                ["main.tale"] = "=== start\r\n{var:gold}{flag:met} {hero:pronoun#one-many(\"is\", \"are\")}\r\n" +
                    "* [Go {var:gold} (requires flag:met) { set flag:met } -> start\r\n{var:\r\n-> END",
            }),
        };
        foreach (var source in sources)
        {
            var analysis = StoryAnalyzer.Analyze(source);
            var byLine = analysis.AllCompletionSites()
                .SelectMany(site => Enumerable.Range(site.Range.Start.Line, site.Range.End.Line - site.Range.Start.Line + 1)
                    .Select(line => (Key: (site.Range.Start.File, line), Site: site)))
                .ToLookup(entry => entry.Key, entry => entry.Site);
            var positionsWithSites = 0;
            foreach (var (file, text) in source.Files)
            {
                var lines = text.ReplaceLineEndings("\n").Split('\n');
                for (var line = 1; line <= lines.Length; line++)
                    for (var column = 1; column <= lines[line - 1].Length + 2; column++)
                    {
                        var position = new SourceLocation(file, line, column);
                        var expected = Describe(byLine[(file, line)].Where(site =>
                            Compare(site.Range.Start, position) <= 0 && Compare(position, site.Range.End) <= 0));
                        var actual = Describe(analysis.CompletionSitesAt(position));
                        Assert.True(expected.SequenceEqual(actual), $"{position}\nexpected:\n{string.Join("\n", expected)}\nactual:\n{string.Join("\n", actual)}");
                        if (actual.Length > 0) positionsWithSites++;
                    }
            }
            Assert.True(positionsWithSites > 0);
        }
    }

    private static (StoryAnalysis Analysis, SourceLocation Position) Analyze(string marked, CompilerOptions? options = null,
        string? manifest = null)
    {
        var caret = marked.IndexOf('|');
        var lines = marked[..caret].Split('\n');
        var source = new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = manifest ?? Manifest,
            ["main.tale"] = marked.Remove(caret, 1),
        });
        return (StoryAnalyzer.Analyze(source, options), new SourceLocation("main.tale", lines.Length, lines[^1].Length + 1));
    }

    private static string[] Describe(IEnumerable<CompletionSite> sites) => sites.Select(site => string.Join(" | ",
        site.Text, site.Range, string.Join(",", site.Kinds), string.Join(",", site.Keywords),
        string.Join(",", site.Positions), site.FollowingDelimiter, site.Candidates?.Count, site.IsImagePath)).ToArray();

    private static int Compare(SourceLocation left, SourceLocation right) =>
        left.Line != right.Line ? left.Line.CompareTo(right.Line) : left.Column.CompareTo(right.Column);
}
