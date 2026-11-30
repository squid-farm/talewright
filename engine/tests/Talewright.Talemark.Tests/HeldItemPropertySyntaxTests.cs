using Talewright.Core;
using Talewright.Core.Events;
using Talewright.Core.Identity;
using Talewright.Core.State;
using Talewright.Core.World;
using Talewright.Narrative.Rendering;
using Talewright.Rules.Effects;
using Talewright.Rules.Expressions;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Formatting;
using Talewright.Talemark.Model;

namespace Talewright.Talemark.Tests;

public sealed class HeldItemPropertySyntaxTests
{
    private const string Manifest = """
        game:
          id: held-item-properties
          title: Held item properties
          start: start
          talemark: 2
          ruleset: rpg
        characters:
          player: { first-name: Ada }
          npc: { first-name: Bea }
        items:
          sword:
            name: sword
            sharpness: 5
            durability: 100
            material: iron
            magical: false
          bottle: { name: glass bottle }
          coin:
            name: coin
            divisible: true
            weight: 1
          water:
            name: water
            divisible: true
            weight: 1
            material: clear
            contaminated: false
        """;

    [Fact]
    public void Item_variable_changes_plain_definitions_and_the_selected_nonfront_group()
    {
        var result = Compile("""
            === start
            ~ var:chosen = item:sword
            ~ var:chosen:magical = true
            ~ var:chosen:durability -= 10
            ~ var:chosen:name = "chipped sword"
            -> END
            """);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var story = result.Story!;
        var effects = story.Scenes[0].Steps.OfType<EffectStep>().SelectMany(step => step.Effects).ToArray();
        var log = new EventLog(story.World, 1);
        var sword = new ItemId("sword");
        var chosen = new VarId("chosen");
        EffectExecutor.Execute(effects[0], log, story.Predicates);
        EffectExecutor.Execute(effects[1], log, story.Predicates);
        Assert.Equal(new ItemPropertyValue.Boolean(true), log.State.GetItemDefinitionProperty(sword, "magical"));
        Assert.Empty(log.State.GetItemGroups(EntityId.Player, sword));
        EffectExecutor.Execute(effects[3], log, story.Predicates);
        Assert.Equal("sword", story.World.Items[sword].Name);

        log.AppendRange(StateChanges.GiveItem(log.State, EntityId.Player, sword, 3));
        var old = ItemReference.ForGroup(EntityId.Player, sword, log.State.GetItemGroups(EntityId.Player, sword)[0]);
        log.AppendRange(StateChanges.SetItemProperty(log.State, EntityId.Player, sword, "sharpness",
            new ItemPropertyValue.Number(7)));
        log.AppendRange(StateChanges.SetTextVariable(log.State, chosen, old.Encode()));
        EffectExecutor.Execute(effects[2], log, story.Predicates);
        Assert.Collection(log.State.GetItemGroups(EntityId.Player, sword),
            group => { AssertGroup(group, 1, 5); Assert.Equal(new ItemPropertyValue.Number(90), group.Properties["durability"]); },
            group => AssertGroup(group, 1, 7),
            group => AssertGroup(group, 1, 5));
        Assert.NotNull(old.Resolve(log.State));
        EffectExecutor.Execute(effects[3], log, story.Predicates);
        Assert.Equal("chipped sword", log.State.GetItemGroups(EntityId.Player, sword)[0].Name);
        Assert.Null(old.Resolve(log.State));

        var replay = EventLog.Replay(story.World, 1, log.Events);
        Assert.Equal(log.State.GetItemGroups(EntityId.Player, sword).Select(g => (g.Quantity, g.Name, g.Properties["durability"])),
            replay.State.GetItemGroups(EntityId.Player, sword).Select(g => (g.Quantity, g.Name, g.Properties["durability"])));
        Assert.Equal(log.State.GetItemDefinitionProperty(sword, "magical"), replay.State.GetItemDefinitionProperty(sword, "magical"));
    }

    [Fact]
    public void Item_variable_noops_and_divisible_group_mutation_follow_reference_resolution()
    {
        var result = Compile("""
            === start
            ~ var:chosen = item:sword
            ~ var:chosen:weight += 2
            ~ var:chosen:name = "murky water"
            ~ var:chosen:magical = true
            -> END
            """);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var story = result.Story!;
        var effects = story.Scenes[0].Steps.OfType<EffectStep>().SelectMany(step => step.Effects).ToArray();
        var log = new EventLog(story.World, 1);
        var chosen = new VarId("chosen");
        EffectExecutor.Execute(effects[1], log, story.Predicates);
        EffectExecutor.Execute(effects[0], log, story.Predicates);
        EffectExecutor.Execute(effects[1], log, story.Predicates);
        EffectExecutor.Execute(effects[2], log, story.Predicates);
        Assert.Single(log.Events);
        var water = new ItemId("water");
        log.AppendRange(StateChanges.GiveItem(log.State, EntityId.Player, water, ExactNumber.FromFraction(3, 2)));
        var reference = ItemReference.ForGroup(EntityId.Player, water, log.State.GetItemGroups(EntityId.Player, water)[0]);
        log.AppendRange(StateChanges.SetTextVariable(log.State, chosen, reference.Encode()));
        var before = log.Events.Count;
        EffectExecutor.Execute(effects[3], log, story.Predicates);
        Assert.Equal(before, log.Events.Count);
        EffectExecutor.Execute(effects[1], log, story.Predicates);
        var tally = Assert.Single(log.State.GetItemGroups(EntityId.Player, water));
        Assert.Equal(ExactNumber.FromFraction(3, 2), tally.Quantity);
        Assert.Equal(new ItemPropertyValue.Number(3), tally.Properties["weight"]);
        Assert.Null(reference.Resolve(log.State));
        before = log.Events.Count;
        EffectExecutor.Execute(effects[2], log, story.Predicates);
        Assert.Equal(before, log.Events.Count);
        log.AppendRange(StateChanges.SetTextVariable(log.State, chosen,
            ItemReference.ForGroup(EntityId.Player, water, tally).Encode()));
        EffectExecutor.Execute(effects[2], log, story.Predicates);
        Assert.Equal("murky water", Assert.Single(log.State.GetItemGroups(EntityId.Player, water)).Name);
        Assert.Equal(new ItemPropertyValue.Number(1), log.State.GetItemDefinitionProperty(water, "weight"));
    }

    [Theory]
    [InlineData("var:chosen:missing = 1", CompilerDiagnosticCodes.UnknownNameOrProperty)]
    [InlineData("var:ordinary:sharpness = 1", CompilerDiagnosticCodes.UnknownNameOrProperty)]
    [InlineData("var:chosen:material += \"silver\"", CompilerDiagnosticCodes.TypeMismatch)]
    [InlineData("var:chosen:name -= \"silver\"", CompilerDiagnosticCodes.TypeMismatch)]
    [InlineData("var:chosen:sharpness = \"silver\"", CompilerDiagnosticCodes.TypeMismatch)]
    [InlineData("player:inventory:var:chosen:sharpness = 1", CompilerDiagnosticCodes.UnsupportedHeldItemPropertyAccess)]
    public void Item_variable_property_assignments_reject_invalid_targets_and_types(string effect, string code)
    {
        var result = Compile($"=== start\n~ var:chosen = item:sword; var:ordinary = 1; {effect}\n-> END");
        Assert.Equal(code, Assert.Single(result.Errors).Code);
    }

    [Fact]
    public void Item_variable_property_assignment_rejects_conflicting_item_types()
    {
        var manifest = Manifest.Replace("weight: 1", "sharpness: true", StringComparison.Ordinal);
        var result = Compile("=== start\n~ var:chosen = item:sword; var:chosen:sharpness = 1\n-> END", manifest);
        Assert.Equal(CompilerDiagnosticCodes.TypeMismatch, Assert.Single(result.Errors).Code);
    }

    [Fact]
    public void Item_variable_property_assignment_requires_talemark_2()
    {
        var result = Compile("=== start\n~ var:chosen = item:sword; var:chosen:sharpness = 1\n-> END",
            Manifest.Replace("talemark: 2", "talemark: 1", StringComparison.Ordinal));
        var diagnostic = Assert.Single(result.Errors);
        Assert.Equal(CompilerDiagnosticCodes.UnsupportedHeldItemPropertyAccess, diagnostic.Code);
        Assert.Contains("game.talemark: 2", diagnostic.Message);
    }

    [Fact]
    public void Repeated_changes_hit_the_front_copy_and_the_next_take_removes_it()
    {
        var result = Compile("""
            === start
            ~ give player sword 3
            ~ player:inventory:sword:sharpness += 2
            ~ player:inventory:sword:sharpness += 2
            Sharpness: {player:inventory:sword:sharpness}.
            ~ take player sword
            -> END
            """);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));

        var story = result.Story!;
        var scene = story.GetScene(new SceneId("start"));
        var effects = scene.Steps.OfType<EffectStep>().SelectMany(step => step.Effects).ToArray();
        var log = new EventLog(story.World, 1);
        foreach (var effect in effects.Take(3))
            EffectExecutor.Execute(effect, log, story.Predicates);

        Assert.Collection(log.State.GetItemGroups(EntityId.Player, new ItemId("sword")),
            group => AssertGroup(group, 1, 9),
            group => AssertGroup(group, 2, 5));
        Assert.Equal("Sharpness: 9.", new TemplateRenderer()
            .Render(CompilerTests.Templates(scene), log.State).ToPlainText());

        EffectExecutor.Execute(effects[3], log, story.Predicates);

        Assert.Collection(log.State.GetItemGroups(EntityId.Player, new ItemId("sword")),
            group => AssertGroup(group, 2, 5));
        Assert.Collection(EventLog.Replay(story.World, 1, log.Events).State
            .GetItemGroups(EntityId.Player, new ItemId("sword")),
            group => AssertGroup(group, 2, 5));
    }

    [Fact]
    public void Unheld_property_reads_its_declaration_and_a_change_emits_no_event()
    {
        var result = Compile("""
            === start
            Sharpness: {player:inventory:sword:sharpness}.
            ~ player:inventory:sword:sharpness += 2
            -> END
            """);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));

        var story = result.Story!;
        var scene = story.GetScene(new SceneId("start"));
        var log = new EventLog(story.World, 1);
        var effect = Assert.Single(scene.Steps.OfType<EffectStep>()).Effects.Single();
        EffectExecutor.Execute(effect, log, story.Predicates);

        Assert.Empty(log.Events);
        Assert.Empty(log.State.GetItemGroups(EntityId.Player, new ItemId("sword")));
        Assert.Equal("Sharpness: 5.", new TemplateRenderer()
            .Render(CompilerTests.Templates(scene), log.State).ToPlainText());
    }

    [Fact]
    public void Number_text_and_boolean_properties_accept_only_compatible_changes()
    {
        var result = Compile("""
            === start
            ~ give player sword
            ~ player:inventory:sword:sharpness = 7
            ~ player:inventory:sword:material = "silver"
            ~ player:inventory:sword:magical = true
            -> END
            """);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));

        var story = result.Story!;
        var log = new EventLog(story.World, 1);
        foreach (var effect in story.GetScene(new SceneId("start")).Steps.OfType<EffectStep>()
                     .SelectMany(step => step.Effects))
            EffectExecutor.Execute(effect, log, story.Predicates);

        var group = Assert.Single(log.State.GetItemGroups(EntityId.Player, new ItemId("sword")));
        Assert.Equal(new ItemPropertyValue.Number(ExactNumber.FromInteger(7)), group.Properties["sharpness"]);
        Assert.Equal(new ItemPropertyValue.Text("silver"), group.Properties["material"]);
        Assert.Equal(new ItemPropertyValue.Boolean(true), group.Properties["magical"]);
    }

    [Fact]
    public void Held_name_changes_only_the_front_copy_and_remains_distinct_from_the_item_name()
    {
        var result = Compile("""
            === start
            ~ give player bottle 3
            ~ player:inventory:bottle:name = "first label"
            ~ player:inventory:bottle:name = "glass bottle (75% full)"
            Name: {player:inventory:bottle} / {player:inventory:bottle:name} / {item:bottle} / {item:bottle:name}.
            ~ take player bottle
            -> END
            """);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));

        var story = result.Story!;
        var scene = story.GetScene(new SceneId("start"));
        var effects = scene.Steps.OfType<EffectStep>().SelectMany(step => step.Effects).ToArray();
        var log = new EventLog(story.World, 1);
        foreach (var effect in effects.Take(3))
            EffectExecutor.Execute(effect, log, story.Predicates);

        Assert.Collection(log.State.GetItemGroups(EntityId.Player, new ItemId("bottle")),
            group =>
            {
                Assert.Equal(ExactNumber.One, group.Quantity);
                Assert.Equal("glass bottle (75% full)", group.Name);
            },
            group =>
            {
                Assert.Equal(ExactNumber.FromInteger(2), group.Quantity);
                Assert.Equal("glass bottle", group.Name);
            });
        Assert.Equal(2, log.Events.OfType<ItemNameChanged>().Count());
        Assert.Equal("Name: glass bottle (75% full) / glass bottle (75% full) / glass bottle / glass bottle.",
            new TemplateRenderer().Render(CompilerTests.Templates(scene), log.State).ToPlainText());

        EffectExecutor.Execute(effects[3], log, story.Predicates);
        Assert.Collection(log.State.GetItemGroups(EntityId.Player, new ItemId("bottle")),
            group => Assert.Equal("glass bottle", group.Name));
        var replayed = EventLog.Replay(story.World, 1, log.Events).State.GetItemGroups(
            EntityId.Player, new ItemId("bottle"));
        Assert.Equal(
            log.State.GetItemGroups(EntityId.Player, new ItemId("bottle"))
                .Select(group => (group.Quantity, group.Name)),
            replayed.Select(group => (group.Quantity, group.Name)));

        var unheld = new EventLog(story.World, 1);
        Assert.Equal("glass bottle", ExpressionEvaluator.Evaluate(
            new InventoryItemNameRef(EntityId.Player, new FixedItemOperand(new ItemId("bottle"))),
            EvaluationContext.For(unheld.State)).Text);
    }

    [Fact]
    public void Held_display_names_keep_the_item_definitions_grammar()
    {
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = """
                game: {id: item-name-grammar, title: Item name grammar, start: start, talemark: 2}
                characters: {player: {first-name: Ada}}
                items:
                  pants: {name: pants, name-agreement: plural}
                  water: {name: water, uncountable: true}
                """,
            ["main.tale"] = """
                === start
                ~ give player pants; give player water
                ~ player:inventory:pants:name = "comfortable pants"
                ~ player:inventory:water:name = "cold water"
                {player:inventory:pants#that} / {player:inventory:pants:name#that} / {player:inventory:water#a}.
                -> END
                """,
        }));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));

        var story = result.Story!;
        var log = new EventLog(story.World, 1);
        foreach (var effect in story.Scenes[0].Steps.OfType<EffectStep>().SelectMany(step => step.Effects))
            EffectExecutor.Execute(effect, log, story.Predicates);

        Assert.Equal("those comfortable pants / those comfortable pants / some cold water.", new TemplateRenderer()
            .Render(CompilerTests.Templates(story.Scenes[0]), log.State).ToPlainText());
    }

    [Theory]
    [InlineData("~ item:sword = 3", CompilerDiagnosticCodes.UnknownNameOrProperty)]
    [InlineData("~ item:sword:name = \"bright\"", CompilerDiagnosticCodes.UnknownNameOrProperty)]
    [InlineData("~ item:sword:missing = 1", CompilerDiagnosticCodes.UnknownNameOrProperty)]
    [InlineData("~ item:sword:sharpness = \"bright\"", CompilerDiagnosticCodes.TypeMismatch)]
    [InlineData("~ item:sword:material += \"silver\"", CompilerDiagnosticCodes.TypeMismatch)]
    [InlineData("~ item:sword:magical -= true", CompilerDiagnosticCodes.TypeMismatch)]
    public void Definition_assignments_reject_invalid_targets_and_types(string source, string code)
    {
        var result = Compile($"=== start\n{source}\n-> END");
        Assert.Equal(code, Assert.Single(result.Errors).Code);
    }

    [Fact]
    public void Definition_assignment_requires_talemark_2()
    {
        var manifest = Manifest.Replace("talemark: 2", "talemark: 1", StringComparison.Ordinal);
        var result = Compile("=== start\n~ item:sword:sharpness = 8\n-> END", manifest);
        var diagnostic = Assert.Single(result.Errors);
        Assert.Contains("game.talemark: 2", diagnostic.Message);
        Assert.Equal(CompilerDiagnosticCodes.UnsupportedHeldItemPropertyAccess, diagnostic.Code);
    }

    [Theory]
    [InlineData("{player:inventory:sword:missing}", CompilerDiagnosticCodes.UnknownNameOrProperty)]
    [InlineData("~ player:inventory:sword:sharpness = \"bright\"", CompilerDiagnosticCodes.TypeMismatch)]
    [InlineData("~ player:inventory:sword:material += \"silver\"", CompilerDiagnosticCodes.TypeMismatch)]
    [InlineData("~ player:inventory:sword:magical -= true", CompilerDiagnosticCodes.TypeMismatch)]
    [InlineData("~ player:inventory:sword:name += \"bright\"", CompilerDiagnosticCodes.TypeMismatch)]
    [InlineData("~ player:inventory:sword:name -= \"bright\"", CompilerDiagnosticCodes.TypeMismatch)]
    [InlineData("~ player:inventory:sword:name = 3", CompilerDiagnosticCodes.TypeMismatch)]
    [InlineData("~ item:sword:name = \"bright\"", CompilerDiagnosticCodes.UnknownNameOrProperty)]
    public void Undeclared_and_incompatible_properties_report_compile_errors(string source, string code)
    {
        var result = Compile($"=== start\n{source}\n-> END");

        var diagnostic = Assert.Single(result.Errors);
        Assert.Equal(code, diagnostic.Code);
    }

    [Fact]
    public void Divisible_item_properties_mutate_one_tally_and_future_grants_preserve_it()
    {
        var result = Compile("""
            === start
            ~ give npc water 1.5
            ~ give player water 1.5
            ~ player:inventory:water:weight = 2
            ~ player:inventory:water:weight += 1
            ~ player:inventory:water:weight -= 0.5
            ~ player:inventory:water:material = "murky"
            ~ player:inventory:water:contaminated = true
            ~ player:inventory:water:name = "murky water"
            ~ give player water 0.5
            ~ item:water:weight = 7
            ~ item:water:material = "fresh"
            ~ take player water 2
            ~ give player water 1
            Values: {player:inventory:water} {player:inventory:water:weight} {player:inventory:water:material}.
            -> END
            """);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));

        var story = result.Story!;
        var scene = story.GetScene(new SceneId("start"));
        var effects = scene.Steps.OfType<EffectStep>().SelectMany(step => step.Effects).ToArray();
        var log = new EventLog(story.World, 1);
        foreach (var effect in effects.Take(9))
            EffectExecutor.Execute(effect, log, story.Predicates);

        var held = Assert.Single(log.State.GetItemGroups(EntityId.Player, new ItemId("water")));
        Assert.Equal(ExactNumber.FromInteger(2), held.Quantity);
        Assert.Equal("murky water", held.Name);
        Assert.Equal(new ItemPropertyValue.Number(ExactNumber.FromFraction(5, 2)), held.Properties["weight"]);
        Assert.Equal(new ItemPropertyValue.Text("murky"), held.Properties["material"]);
        Assert.Equal(new ItemPropertyValue.Boolean(true), held.Properties["contaminated"]);
        Assert.Equal(ExactNumber.FromFraction(3, 2),
            Assert.Single(log.State.GetItemGroups(new EntityId("npc"), new ItemId("water"))).Quantity);
        Assert.Equal(new ItemPropertyValue.Number(ExactNumber.One),
            log.State.GetItemDefinitionProperty(new ItemId("water"), "weight"));
        Assert.Equal(new ItemPropertyValue.Boolean(false),
            log.State.GetItemProperty(new EntityId("npc"), new ItemId("water"), "contaminated"));

        foreach (var effect in effects.Skip(9).Take(3))
            EffectExecutor.Execute(effect, log, story.Predicates);

        Assert.Empty(log.State.GetItemGroups(EntityId.Player, new ItemId("water")));
        foreach (var effect in effects.Skip(12))
            EffectExecutor.Execute(effect, log, story.Predicates);

        var fresh = Assert.Single(log.State.GetItemGroups(EntityId.Player, new ItemId("water")));
        Assert.Equal(ExactNumber.One, fresh.Quantity);
        Assert.Equal("water", fresh.Name);
        Assert.Equal(new ItemPropertyValue.Number(ExactNumber.FromInteger(7)), fresh.Properties["weight"]);
        Assert.Equal(new ItemPropertyValue.Text("fresh"), fresh.Properties["material"]);
        Assert.Equal(new ItemPropertyValue.Boolean(false), fresh.Properties["contaminated"]);
        Assert.Equal(new ItemPropertyValue.Text("fresh"),
            log.State.GetItemDefinitionProperty(new ItemId("water"), "material"));
        Assert.Contains("Values: water 7 fresh.", new TemplateRenderer()
            .Render(CompilerTests.Templates(scene), log.State).ToPlainText());
        Assert.Equal(log.State.GetItemGroups(EntityId.Player, new ItemId("water")).Select(group =>
                (group.Quantity, group.Name, Properties: group.Properties.OrderBy(property => property.Key)
                    .Select(property => property.Value).ToArray())),
            EventLog.Replay(story.World, 1, log.Events).State
                .GetItemGroups(EntityId.Player, new ItemId("water")).Select(group =>
                    (group.Quantity, group.Name, Properties: group.Properties.OrderBy(property => property.Key)
                        .Select(property => property.Value).ToArray())));
    }

    [Theory]
    [InlineData("{player:inventory:coin:weight}")]
    [InlineData("~ player:inventory:coin:weight = 2")]
    [InlineData("~ player:inventory:coin:name = \"Coin\"")]
    public void Divisible_item_properties_remain_unsupported_in_talemark_1(string source)
    {
        var manifest = Manifest.Replace("talemark: 2", "talemark: 1", StringComparison.Ordinal);
        var result = Compile($"=== start\n{source}\n-> END", manifest);
        Assert.Equal(CompilerDiagnosticCodes.UnsupportedHeldItemPropertyAccess, Assert.Single(result.Errors).Code);
    }

    [Fact]
    public void Held_item_properties_require_talemark_2_with_an_actionable_message()
    {
        var manifest = Manifest.Replace("talemark: 2", "talemark: 1", StringComparison.Ordinal);
        var result = Compile("=== start\n{player:inventory:sword:sharpness}\n-> END", manifest);
        var diagnostic = Assert.Single(result.Errors);

        Assert.Equal(CompilerDiagnosticCodes.UnsupportedHeldItemPropertyAccess, diagnostic.Code);
        Assert.Contains("game.talemark: 2", diagnostic.Message);
        Assert.Equal(new SourceLocation("main.tale", 2, 25), diagnostic.Location);
    }

    [Fact]
    public void Held_name_assignment_requires_talemark_2()
    {
        var manifest = Manifest.Replace("talemark: 2", "talemark: 1", StringComparison.Ordinal);
        var result = Compile("=== start\n~ player:inventory:sword:name = \"sharp sword\"\n-> END", manifest);
        var diagnostic = Assert.Single(result.Errors);

        Assert.Equal(CompilerDiagnosticCodes.UnsupportedHeldItemPropertyAccess, diagnostic.Code);
        Assert.Contains("game.talemark: 2", diagnostic.Message);
    }

    [Fact]
    public void Held_property_formatting_and_condition_reads_use_the_inventory_property_reference()
    {
        var property = new InventoryItemPropertyRef(EntityId.Player, new ItemId("sword"), "sharpness",
            new ItemPropertyValue.Number(ExactNumber.FromInteger(5)));

        Assert.Equal("player:inventory:sword:sharpness", ExpressionFormatter.Format(property));
        Assert.Equal(
            [(StoryStateReadKind.InventoryItemProperty, "player:inventory:sword:sharpness")],
            StoryCondition.FromExpressions([new BinaryExpr(BinaryOp.Greater, property, new NumberLiteral(1))])
                .Reads.Select(read => (read.Kind, read.Reference)));
    }

    private static CompilationResult Compile(string tale, string? manifest = null) =>
        StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = manifest ?? Manifest,
            ["main.tale"] = tale,
        }));

    private static void AssertGroup(HeldItemGroup group, int quantity, int sharpness)
    {
        Assert.Equal(ExactNumber.FromInteger(quantity), group.Quantity);
        Assert.Equal(new ItemPropertyValue.Number(ExactNumber.FromInteger(sharpness)), group.Properties["sharpness"]);
    }
}
