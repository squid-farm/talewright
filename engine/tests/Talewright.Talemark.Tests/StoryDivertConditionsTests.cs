using Talewright.Core.Identity;
using Talewright.Rules.Expressions;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Model;
using Talewright.Testing;

namespace Talewright.Talemark.Tests;

public sealed class StoryDivertConditionsTests
{
    private static readonly string Manifest = TestStories.ExpressionManifest("conditions", "Conditions", "start").Build();

    private static readonly CompilerOptions Options = new()
    {
        Predicates = new NamedPredicateRegistry().Register("CanGo", _ => true),
    };

    private static CompilationResult Compile(string tale)
        => Compile(tale, Manifest);

    private static CompilationResult Compile(string tale, string manifest)
    {
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            ["story.talewright.yaml"] = manifest,
            ["main.tale"] = tale,
        }), Options);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result;
    }

    private static Expr ParseCondition(string text, string? manifest = null)
    {
        var result = Compile($"""
            === start
            @requires {text}
            -> END
            === destination
            -> END
            """, manifest ?? Manifest);
        return result.Story!.Scenes[0].Requires!;
    }

    [Theory]
    [InlineData("\"\\{literal\" == \"\\{literal\"")]
    [InlineData("\"\\{literal\\}\" == \"\\{literal\\}\"")]
    public void Published_conditions_round_trip_literal_braces(string comparison)
    {
        const string manifest = """
            game: { id: conditions, title: Conditions, start: start }
            characters: { player: { first-name: Ada } }
            """;
        var story = Compile($$"""
            === start
            @hub offer
            {if {{comparison}}}
            The comparison holds.
            * [Choose] (requires {{comparison}}) -> destination
            {/if}
            * -> END
            === destination
            @tags offer
            @requires {{comparison}}
            -> END
            """, manifest).Story!;
        var map = StoryMap.Build(story);
        var offer = Assert.Single(map.HubOffers);
        var divert = Assert.Single(map.Diverts, item => item.Target.Scene?.Value == "destination");
        var destination = StoryMap.SceneDetails(story.GetScene(new SceneId("destination")));
        var start = StoryMap.SceneDetails(story.GetScene(new SceneId("start")));
        var choice = Assert.Single(start.Choices, item => item.Label is not null);
        var expected = ParseCondition(comparison, manifest);
        var combined = new BinaryExpr(BinaryOp.And, expected, expected);

        Assert.Equal(comparison, offer.Condition.Text);
        Assert.Equal(comparison, Assert.Single(offer.Condition.Parts));
        Assert.Equal(comparison, destination.Requires.Text);
        Assert.Equal([comparison, comparison], divert.Condition.Parts);
        Assert.Equal($"{comparison} and {comparison}", divert.Condition.Text);
        Assert.Equal(divert.Condition.Text, choice.Condition.Text);
        Assert.Equal(comparison, Assert.Single(start.Prose).Condition.Text);
        Assert.Equal(expected, ParseCondition(offer.Condition.Text, manifest));
        Assert.Equal(combined, ParseCondition(divert.Condition.Text, manifest));

        var sourceStart = story.GetScene(new SceneId("start"));
        var sourceDestination = story.GetScene(new SceneId("destination"));
        var copy = new StoryDefinition
        {
            Id = story.Id, Title = story.Title, Version = story.Version, TalemarkVersion = story.TalemarkVersion,
            Start = story.Start, Randomness = story.Randomness, World = story.World,
            Scenes = [
                new SceneDefinition { Id = sourceStart.Id, Hub = sourceStart.Hub, Steps = sourceStart.Steps },
                new SceneDefinition { Id = sourceDestination.Id, Tags = sourceDestination.Tags,
                    Requires = sourceDestination.Requires, Steps = sourceDestination.Steps },
            ],
            Triggers = story.Triggers, Predicates = story.Predicates,
        };
        var copiedMap = StoryMap.Build(copy);
        Assert.Equal(comparison, Assert.Single(copiedMap.HubOffers).Condition.Text);
        Assert.Equal(divert.Condition.Text,
            Assert.Single(copiedMap.Diverts, item => item.Target.Scene?.Value == "destination").Condition.Text);
        Assert.Equal(comparison, Assert.Single(StoryDiverts.From(story.Scenes).HubOffers).Condition.Text);
        Assert.Equal(divert.Condition.Text,
            Assert.Single(SceneSteps.Diverts(story.GetScene(new SceneId("start"))),
                item => item.Target.Scene?.Value == "destination").Condition.Text);
    }

    [Fact]
    public void State_read_references_use_the_condition_version()
    {
        var expression = new HasItem(EntityId.Player, new ResolvedItemOperand(new TextLiteral("{literal}")));
        var condition = StoryCondition.FromExpressions([expression], talemarkVersion: 2);

        Assert.Equal("player has \"\\{literal\\}\"", Assert.Single(condition.Reads).Reference);
    }

    [Fact]
    public void Divert_conditions_keep_nested_parts_negate_else_and_append_choice_requires()
    {
        var result = Compile("""
            === start
            {if flag:ready}
            {if var:coins > 1}
            ::: skill-check athletics dc 5
            success: -> destination
            failure: { set flag:ready }
            :::
            {else}
            -> elsewhere
            {/if}
            {else}
            -> elsewhere
            {/if}
            === choose
            {if flag:ready or var:coins > 1}
            * [Climb] (requires player:dex >= 10) skill-check athletics dc 10
            success: -> destination
            failure: -> elsewhere
            {/if}
            === destination
            -> END
            === elsewhere
            -> END
            """);

        var diverts = StoryDiverts.From(result.Story!).Diverts;
        var entryOutcome = Assert.Single(diverts, divert => divert.Kind == DivertKind.EntryCheck);
        Assert.Equal(["flag:ready", "var:coins > 1"], entryOutcome.Condition.Parts);
        Assert.Equal("flag:ready and var:coins > 1", entryOutcome.Condition.Text);
        Assert.Equal(["flag:ready", "var:coins"], entryOutcome.Condition.Reads.Select(read => read.Reference));

        var nestedElse = Assert.Single(diverts, divert =>
            divert.From.Value == "start" && divert.Target.Scene?.Value == "elsewhere" &&
            divert.BlockConditions.Count == 2);
        Assert.Equal(["flag:ready", "not var:coins > 1"], nestedElse.Condition.Parts);
        Assert.Equal("flag:ready and not var:coins > 1", nestedElse.Condition.Text);

        var outerElse = Assert.Single(diverts, divert =>
            divert.From.Value == "start" && divert.Target.Scene?.Value == "elsewhere" &&
            divert.BlockConditions.Count == 1);
        Assert.Equal(["not flag:ready"], outerElse.Condition.Parts);

        var choiceOutcomes = diverts.Where(divert => divert.Kind == DivertKind.ChoiceSkillCheck).ToArray();
        Assert.Equal(2, choiceOutcomes.Length);
        Assert.All(choiceOutcomes, divert =>
        {
            Assert.Equal(["flag:ready or var:coins > 1", "player:dex >= 10"], divert.Condition.Parts);
            Assert.Equal("(flag:ready or var:coins > 1) and player:dex >= 10", divert.Condition.Text);
        });

        foreach (var divert in diverts.Where(divert => divert.Condition.Parts.Count > 0))
        {
            var expectedParts = divert.BlockConditions.Select(block => block.InElse
                    ? new UnaryExpr(UnaryOp.Not, block.Condition)
                    : block.Condition)
                .Concat(divert.ChoiceRequires is { } requires ? [requires] : []);
            Assert.Equal(expectedParts, divert.Condition.Parts.Select(expression => ParseCondition(expression)));

            var combined = expectedParts.Skip(1).Aggregate(expectedParts.First(),
                (left, right) => (Expr)new BinaryExpr(BinaryOp.And, left, right));
            Assert.Equal(combined, ParseCondition(divert.Condition.Text));
        }
    }

    [Fact]
    public void Hub_offers_expose_the_offered_scenes_requirement_once_flag_and_reads()
    {
        var result = Compile("""
            === start
            @hub offer
            * -> END
            === second-hub
            @tags offer
            @hub offer
            * -> END
            === destination
            @tags offer
            @requires flag:ready and @CanGo
            @once
            -> END
            """);

        var offers = StoryDiverts.From(result.Story!).HubOffers;
        var destinationOffers = offers.Where(offer => offer.Scene.Value == "destination").ToArray();
        var secondHubOffer = Assert.Single(offers, offer => offer.Scene.Value == "second-hub");

        Assert.Equal(2, destinationOffers.Length);
        Assert.All(destinationOffers, offer =>
        {
            Assert.Equal(["flag:ready and @CanGo"], offer.Condition.Parts);
            Assert.Equal("flag:ready and @CanGo", offer.Condition.Text);
            Assert.True(offer.Once);
            Assert.Equal(["flag:ready", "@CanGo"], offer.Condition.Reads.Select(read => read.Reference));
            Assert.Equal(result.Story!.GetScene(offer.Scene).Requires, ParseCondition(offer.Condition.Parts[0]));
        });
        Assert.Empty(secondHubOffer.Condition.Parts);
        Assert.False(secondHubOffer.Once);
        Assert.Same(destinationOffers[0].Condition, destinationOffers[1].Condition);
        Assert.Equal(StoryStateReadKind.NamedPredicate,
            Assert.Single(destinationOffers[0].Condition.Reads, read => read.IsOpaque).Kind);
    }

    [Theory]
    [InlineData(
        "\"{var:first} {var:second}\" == \"1 2\"",
        new[] { "var:first", "var:second" })]
    [InlineData(
        "\"{var:first} {var:second#one-many(\"{var:third} {var:fourth}\", \"{var:fifth#one-many(\"{var:sixth}\", \"{var:seventh}\")} {var:first}\")} {var:eighth}\" == \"{var:ninth} {var:second}\"",
        new[] { "var:first", "var:second", "var:third", "var:fourth", "var:fifth", "var:sixth", "var:seventh", "var:eighth", "var:ninth" })]
    public void Interpolated_condition_reads_are_distinct_and_in_source_order(string requirement, string[] expected)
    {
        const string manifest = """
            game: { id: conditions, title: Conditions, start: start, talemark: 2 }
            characters: { player: { first-name: Ada } }
            vars: { first: 1, second: 2, third: 3, fourth: 4, fifth: 5, sixth: 6, seventh: 7, eighth: 8, ninth: 9 }
            """;
        var story = Compile($$"""
            === start
            @hub offer
            * -> END
            === destination
            @tags offer
            @requires {{requirement}}
            -> END
            """, manifest).Story!;

        var condition = Assert.Single(StoryDiverts.From(story).HubOffers).Condition;
        Assert.Equal(expected, condition.Reads.Select(read => read.Reference));
    }

    [Fact]
    public void Every_expression_read_kind_is_reported_once_in_first_occurrence_order()
    {
        var manifest = TestStories.ExpressionManifest("conditions", "Conditions", "start");
        manifest.Character("guide", "Tomas", pronouns: "he");
        manifest.Item("invitation", "Invitation");
        var result = Compile("""
            === start
            @hub offer
            * -> END
            === destination
            @tags offer
            @requires player:dex >= 10 and faction:river:standing >= 1 and faction:river:tier == faction:river:tier and flag:ready and var:coins > 0 and var:weather == "rain" and player:first-name == "Mara" and player:pronoun:object == "her" and faction:river == "River Guild" and faction:river:name == "River Guild" and item:lantern == "Lantern" and item:lantern:name == "Lantern" and player has lantern and guide:inventory:invitation:count >= 2 and player visited destination and @CanGo and flag:ready
            @once
            -> END
            """, manifest.Build());

        var offer = Assert.Single(StoryDiverts.From(result.Story!).HubOffers);
        Assert.Equal(result.Story!.GetScene(offer.Scene).Requires,
            ParseCondition(Assert.Single(offer.Condition.Parts), manifest.Build()));
        Assert.Equal(
            [
                (StoryStateReadKind.Stat, "player:dex"),
                (StoryStateReadKind.Standing, "faction:river:standing"),
                (StoryStateReadKind.StandingTier, "faction:river:tier"),
                (StoryStateReadKind.Flag, "flag:ready"),
                (StoryStateReadKind.NumberVariable, "var:coins"),
                (StoryStateReadKind.TextVariable, "var:weather"),
                (StoryStateReadKind.CharacterName, "player:first-name"),
                (StoryStateReadKind.CharacterPronoun, "player:pronoun:object"),
                (StoryStateReadKind.FactionName, "faction:river"),
                (StoryStateReadKind.ItemName, "item:lantern"),
                (StoryStateReadKind.ItemsHeld, "player has lantern"),
                (StoryStateReadKind.InventoryCount, "guide:inventory:invitation:count"),
                (StoryStateReadKind.VisitedScene, "player visited destination"),
                (StoryStateReadKind.NamedPredicate, "@CanGo"),
            ],
            offer.Condition.Reads.Select(read => (read.Kind, read.Reference)));
        Assert.Equal(1, offer.Condition.Reads.Count(read => read.Reference == "flag:ready"));
        Assert.All(offer.Condition.Reads.Where(read => read.Kind != StoryStateReadKind.NamedPredicate),
            read => Assert.False(read.IsOpaque));
        Assert.All(offer.Condition.Reads.Where(read => read.Kind == StoryStateReadKind.NamedPredicate),
            read => Assert.True(read.IsOpaque));
    }

    [Fact]
    public void Resolved_item_operands_report_the_source_expression_and_item_read()
    {
        var condition = StoryCondition.FromExpressions([
            new BinaryExpr(BinaryOp.And,
                new HasItem(EntityId.Player, new TextVarRef(new("picked-item"))),
                new BinaryExpr(BinaryOp.Greater,
                    new InventoryCountRef(EntityId.Player, new TextVarRef(new("picked-item"))),
                    new NumberLiteral(0))),
        ]);

        Assert.Equal(
            [
                (StoryStateReadKind.ItemsHeld, "player has var:picked-item"),
                (StoryStateReadKind.TextVariable, "var:picked-item"),
                (StoryStateReadKind.InventoryCount, "player:inventory:var:picked-item:count"),
            ],
            condition.Reads.Select(read => (read.Kind, read.Reference)));
    }

    [Fact]
    public void Item_quantity_dependencies_are_reported()
    {
        var condition = StoryCondition.FromExpressions([
            new HasItem(EntityId.Player, new ItemId("lantern"), new VarRef(new("coins"))),
        ]);
        Assert.Equal(
            [
                (StoryStateReadKind.ItemsHeld, "player has lantern var:coins"),
                (StoryStateReadKind.NumberVariable, "var:coins"),
            ],
            condition.Reads.Select(read => (read.Kind, read.Reference)));
    }

    [Fact]
    public void Custom_item_property_reads_are_reported_as_static_definition_reads()
    {
        const string manifest = """
            game: { id: conditions, title: Conditions, start: start, talemark: 2, ruleset: rpg }
            characters: { player: { first-name: Ada } }
            items: { lantern: { name: Lantern, color: blue } }
            """;
        var result = Compile("""
            === start
            @requires item:lantern:color == "blue"
            -> END
            """, manifest);
        var condition = StoryCondition.FromExpressions([result.Story!.GetScene(new SceneId("start")).Requires!]);

        Assert.Equal([(StoryStateReadKind.ItemProperty, "item:lantern:color")],
            condition.Reads.Select(read => (read.Kind, read.Reference)));
    }
}
