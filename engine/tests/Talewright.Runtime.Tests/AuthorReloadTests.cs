using Talewright.Core.Events;
using Talewright.Core.Identity;
using Talewright.Core.State;
using Talewright.Core.World;
using Talewright.Narrative.Rendering;
using Talewright.Narrative.Templates;
using Talewright.Rules.Diagnostics;
using Talewright.Rules.Expressions;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Model;
using Talewright.Testing;

namespace Talewright.Runtime.Tests;

public sealed class AuthorReloadTests
{
    private static readonly string Yaml = BuildManifest().Build();

    private static ManifestFaker BuildManifest(
        bool includeItems = false,
        string playerName = "Tester",
        int initialCount = 0,
        int triggerIncrement = 10,
        bool includeChainFlag = false,
        bool? autosave = null)
    {
        var manifest = new ManifestFaker("reload", "Reload", "start") { Autosave = autosave, BaseRuleset = "rpg" };
        manifest.Flag("ready");
        manifest.Flag("rewarded");
        if (includeChainFlag)
        {
            manifest.Flag("chain-0");
        }
        manifest.Number("count", initialCount);
        manifest.Character("player", playerName);
        manifest.Trigger("reward", "flag:ready", EffectFaker.Increase(new TaleVariableRef("count"), triggerIncrement));
        manifest.Trigger("once", "flag:ready", EffectFaker.Set(new TaleFlagRef("rewarded")), once: true);
        if (includeItems)
        {
            manifest.Item("pants", "pants", nameAgreement: "plural");
            manifest.Item("armor", "armor", uncountable: true);
        }

        return manifest;
    }
    private const string Tale = """
        === start
        ~ set flag:ready
        * [Travel] -> current
        === current
        Old passage.
        ~ var:count += 1
        ::: skill-check athletics dc 10
        success: -> next
        failure: -> next
        :::
        === next
        * [Return] -> current
        """;

    private static StoryDefinition Compile(string tale = Tale, string? yaml = null, CompilerOptions? options = null)
    {
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            ["story.talewright.yaml"] = yaml ?? Yaml, ["main.tale"] = tale,
        }), options);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result.Story!;
    }

    private static string CompatibilityManifest(bool includeCount = true, bool includeReady = true,
        bool textCount = false, string ruleset = "rpg")
    {
        var manifest = new ManifestFaker("reload", "Reload", "start") { BaseRuleset = ruleset };
        if (includeCount)
        {
            if (textCount) manifest.Text("count", "zero");
            else manifest.Number("count", 0);
        }
        if (includeReady) manifest.Flag("ready");
        manifest.Character("player", "Tester");
        return manifest.Build();
    }

    [Fact]
    public void Pronoun_properties_assign_text_and_preserve_values_across_save_and_replay()
    {
        var story = Compile("""
            === start
            ~ var:word = (player:pronoun:possessive-pronoun:independent)
            {if not (var:word != player:pronoun:possessive-pronoun:independent)}
            For {player:pronoun:object}: {var:word}.
            {/if}
            * [Continue] -> next
            === next
            {var:word}/{player:pronoun:reflexive}
            -> END
            """);
        var history = new StoryHistory(story);
        Assert.Contains("For them: theirs.", history.Current.Document.ToPlainText());
        Assert.Equal("theirs", history.State.GetTextVariable(new("word")));
        history.Choose("c0");
        Assert.Contains("theirs/themselves", history.Current.Document.ToPlainText());
        var restored = StoryHistory.Restore(story, history.Save());
        Assert.Equal(history.Events, restored.Events);
        restored.Back();
        Assert.Contains("For them: theirs.", restored.Current.Document.ToPlainText());
        restored.Forward();
        Assert.Contains("theirs/themselves", restored.Current.Document.ToPlainText());
    }

    [Fact]
    public void Item_name_assignment_copies_only_text_and_survives_history_and_save()
    {
        var yaml = BuildManifest(includeItems: true).Build();
        var story = Compile("""
            === start
            ~ var:word = item:pants
            ~ var:mass = item:armor
            {item:pants#that#capitalize}/{var:word#that}/{item:armor#a}/{var:mass#a}
            * [{item:pants#the#capitalize}] -> next
            === next
            {var:word#possessive}/{item:pants#possessive}/{item:pants#upper#one-many("is", "are")}
            -> END
            """, yaml);
        var history = new StoryHistory(story);
        Assert.Contains("Those pants/that pants/some armor/an armor", history.Current.Document.ToPlainText());
        Assert.Equal("pants", history.State.GetTextVariable(new("word")));
        history.Choose("c0");
        Assert.Contains("pants's/pants'/are", history.Current.Document.ToPlainText());
        var restored = StoryHistory.Restore(story, history.Save());
        Assert.Equal(history.Events, restored.Events);
        restored.Back();
        Assert.Contains("Those pants/that pants/some armor/an armor", restored.Current.Document.ToPlainText());
        restored.Forward();
        Assert.Contains("pants's/pants'/are", restored.Current.Document.ToPlainText());
    }

    [Fact]
    public void Item_helpers_remain_engine_owned_during_author_reload()
    {
        var yaml = BuildManifest(includeItems: true).Build();
        var tale = Tale.Replace("[Travel]", "[{item:pants#the#capitalize}]")
            .Replace("Old passage.", "{item:pants#this#capitalize} {item:pants#one-many(\"is\", \"are\")} old.");
        var original = AuthorSession.Create(Compile(tale, yaml), new("start"), seed: 42);
        original.Choose("c0");
        var candidate = original.Reload(Compile(tale.Replace("old.", "new."), yaml));
        Assert.Contains("These pants are new.", candidate.Current.Document.ToPlainText());
        var changedLabel = original.Reload(Compile(tale.Replace("#the#", "#that#"), yaml));
        Assert.Equal(original.Events, changedLabel.Events);
    }

    [Fact]
    public void One_many_is_engine_owned_in_choice_labels_and_prose_during_reload()
    {
        var tale = Tale.Replace("[Travel]", "[{player:pronoun#one-many(\"Travel\", \"Travel together\")}]")
            .Replace("Old passage.", "{player:pronoun#one-many(\"has\", \"have\")} arrived.");
        var original = AuthorSession.Create(Compile(tale), new("start"), seed: 42);
        original.Choose("c0");
        var candidate = original.Reload(Compile(tale.Replace("arrived.", "returned.")));
        Assert.Contains("have returned.", candidate.Current.Document.ToPlainText());
        var changedLabel = original.Reload(Compile(tale.Replace("\"Travel together\"", "\"Leave together\"")));
        Assert.Equal(original.Events, changedLabel.Events);
    }

    [Fact]
    public void Reload_replaces_current_prose_without_duplicating_entry_visits_dice_or_triggers()
    {
        var original = AuthorSession.Create(Compile(), new("start"), captureDecisions: true, seed: 42);
        original.Choose("c0");
        var candidate = original.Reload(Compile(Tale.Replace("Old passage.", "New passage.")));
        Assert.Contains("New passage.", candidate.Current.Document.ToPlainText());
        Assert.Contains("Old passage.", original.Current.Document.ToPlainText());
        Assert.Equivalent(original.Events, candidate.Events, strict: true);
        Assert.Equal(1, candidate.State.VisitCount(new("current")));
        Assert.Equal(11, candidate.State.GetVariable(new("count")));
        Assert.Single(candidate.Events.OfType<DiceRolled>());
        Assert.Equal(2, candidate.Events.OfType<TriggerFired>().Count());
        Assert.Equivalent(original.Checkpoint!.Events, candidate.Checkpoint!.Events, strict: true);
        Assert.NotSame(original.Decisions, candidate.Decisions);
        candidate.Choose("continue");
        candidate.Choose("c0");
        Assert.Equal(12, candidate.State.GetVariable(new("count")));
        Assert.Equal(2, candidate.State.VisitCount(new("current")));
        Assert.Equal(2, candidate.Events.OfType<DiceRolled>().Count());
        Assert.Equal(2, candidate.Events.OfType<TriggerFired>().Count());
    }

    [Fact]
    public void Changed_current_entry_effects_and_check_are_applied_once_from_pre_entry_state()
    {
        var original = AuthorSession.Create(Compile(), new("start"), seed: 42);
        original.Choose("c0");
        var candidate = original.Reload(Compile(Tale.Replace("count += 1\n", "count += 3\n").Replace("dc 10", "dc 30")));
        Assert.Equal(13, candidate.State.GetVariable(new("count")));
        Assert.Equal(1, candidate.State.RollCount);
        Assert.Equal(10, candidate.Checkpoint!.State.GetVariable(new("count")));
        Assert.Equal(0, candidate.Checkpoint.State.VisitCount(new("current")));
        var again = candidate.Reload(Compile(Tale.Replace("count += 1\n", "count += 3\n").Replace("dc 10", "dc 30")));
        Assert.Equivalent(candidate.Events, again.Events, strict: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reload_continues_after_changed_entry_effects_in_a_consumed_scene(bool autoDivert)
    {
        var tale = autoDivert
            ? """
                === start
                ~ var:count = 0
                -> middle
                === middle
                * [Travel] -> current
                === current
                Current passage.
                * [Finish] -> END
                """
            : """
                === start
                ~ var:count = 0
                * [Travel] -> current
                === current
                Current passage.
                * [Finish] -> END
                """;
        var original = AuthorSession.Create(Compile(tale, BuildManifest(initialCount: 0).Build()),
            new("start"), seed: 42);
        if (autoDivert) original.Choose(StorySession.ContinueKey);
        original.Choose("c0");
        var candidate = Compile(tale.Replace("~ var:count = 0", "~ var:count += 0"),
            BuildManifest(initialCount: 0).Build());
        var equivalentRun = AuthorSession.Create(candidate, new("start"), seed: 42);
        if (autoDivert) equivalentRun.Choose(StorySession.ContinueKey);
        equivalentRun.Choose("c0");

        Assert.Equal(original.Events, equivalentRun.Events);
        var continued = original.Reload(candidate, out var historyChanged);
        Assert.True(historyChanged);
        Assert.Equal(original.Events, continued.Events);
        Assert.Equal(original.State.GetVariable(new("count")), continued.State.GetVariable(new("count")));
        Assert.Equal(new SceneId("current"), continued.Current.Scene);
        Assert.False(continued.CanBack);
    }

    [Theory]
    [InlineData("label", false)]
    [InlineData("effect", true)]
    [InlineData("skill-check", true)]
    [InlineData("condition", false)]
    [InlineData("unavailable", true)]
    [InlineData("target", true)]
    public void Reload_replays_or_continues_when_consumed_choice_meaning_changes(string change, bool continued)
    {
        var original = AuthorSession.Create(Compile(), new("start"), seed: 42);
        original.Choose("c0");
        var tale = change switch
        {
            "label" => Tale.Replace("[Travel]", "[Different label]"),
            "effect" => Tale.Replace("[Travel] -> current", "[Travel] { var:count += 1 } -> current"),
            "skill-check" => Tale.Replace("[Travel] -> current", """
                [Travel] skill-check athletics dc 10
                  success: -> current
                  failure: -> current
                """),
            "condition" => Tale.Replace("[Travel]", "[Travel] (requires flag:ready)"),
            "unavailable" => Tale.Replace("[Travel]", "[Travel] (requires not flag:ready)"),
            _ => Tale.Replace("[Travel] -> current", "[Travel] -> next"),
        };
        var events = original.Events;
        var candidate = original.Reload(Compile(tale), out var historyChanged);
        Assert.Equal(continued, historyChanged);
        Assert.Equal(events, candidate.Events);
        Assert.Equal(11, original.State.GetVariable(new("count")));
        Assert.Equal(11, candidate.State.GetVariable(new("count")));
        Assert.Equal(new SceneId("current"), candidate.Current.Scene);
        Assert.Equal(continued, candidate.Commands.Count == 0);
    }

    [Fact]
    public void Reload_ignores_unconsumed_choice_edits_and_additions()
    {
        const string tale = """
            === start
            ~ set flag:ready
            * [Travel] -> current
            * [Restricted] (requires flag:ready, shown "Not ready") -> next
            === current
            * [Return] -> start
            === next
            * [Return] -> start
            """;
        var original = AuthorSession.Create(Compile(tale), new("start"), seed: 42);
        original.Choose("c0");
        var candidateTale = tale
            .Replace("[Travel]", "[Different label]")
            .Replace("[Restricted] (requires flag:ready, shown \"Not ready\")",
                "[Changed restriction] (requires not flag:ready, shown \"Still restricted\")")
            .Replace("=== current\n* [Return] -> start",
                "=== current\n* [Return] -> start\n* [New choice] -> next");

        var candidate = original.Reload(Compile(candidateTale));

        Assert.Equal(original.Events, candidate.Events);
        Assert.Contains(candidate.Current.Choices, choice => choice.Key == "c0" && choice.Text == "Return");
        Assert.Contains(candidate.Current.Choices, choice => choice.Key == "c1" && choice.Text == "New choice");
        candidate.Choose("c1");
        Assert.Equal(new("next"), candidate.Current.Scene);
    }

    [Theory]
    [InlineData("~ set flag:brandnew", true)]
    [InlineData("~ var:brandnew = 1", false)]
    public void Tale_auto_declarations_can_continue_in_place(string effect, bool flag)
    {
        var original = AuthorSession.Create(Compile(), new("current"), seed: 42);
        var candidate = original.Reload(Compile(Tale.Replace("Old passage.", effect)), out var historyChanged);

        Assert.True(historyChanged);
        Assert.False(candidate.CanBack);
        Assert.Equal(flag, candidate.State.GetFlag(new("brandnew")));
        if (!flag)
        {
            Assert.Equal(1, candidate.State.GetVariable(new("brandnew")));
        }
    }

    [Theory]
    [InlineData("effect")]
    [InlineData("condition")]
    [InlineData("target")]
    public void Divergent_history_continues_at_the_current_scene_with_state_and_timeline_reset(string change)
    {
        var original = AuthorSession.Create(Compile(), new("start"), captureDecisions: true, seed: 42);
        original.Choose("c0");
        original.Edit(new()
        {
            Variables = new Dictionary<VarId, int> { [new("count")] = 50 },
        });
        var tale = change switch
        {
            "effect" => Tale.Replace("~ set flag:ready", "~ set flag:ready\n~ var:count += 100"),
            "condition" => Tale.Replace("[Travel] -> current", "[Travel] (requires not flag:ready) -> current"),
            _ => Tale.Replace("[Travel] -> current", "[Travel] -> next"),
        };
        var candidate = original.Reload(Compile(tale.Replace("Old passage.", "Updated passage.")), out var historyChanged);

        Assert.True(historyChanged);
        Assert.Equal(original.Events, candidate.Events);
        Assert.Equal(original.State.GetVariable(new("count")), candidate.State.GetVariable(new("count")));
        Assert.Equal(original.State.VisitCount(new("start")), candidate.State.VisitCount(new("start")));
        Assert.Equal(original.State.VisitCount(new("current")), candidate.State.VisitCount(new("current")));
        Assert.Equal(original.State.RollCount, candidate.State.RollCount);
        Assert.Equal(2, candidate.Events.OfType<TriggerFired>().Count());
        Assert.Equal(candidate.Events, candidate.Checkpoint!.Reenter().Events);
        Assert.Contains("Updated passage.", candidate.Current.Document.ToPlainText());
        Assert.Empty(candidate.Commands);
        Assert.False(candidate.CanBack);
        Assert.False(candidate.CanForward);

        candidate.Choose("continue");
        candidate.Back();
        Assert.Equal(new SceneId("current"), candidate.Current.Scene);
        Assert.Equal(original.State.GetVariable(new("count")), candidate.State.GetVariable(new("count")));
        Assert.False(candidate.CanBack);
        Assert.Throws<InvalidOperationException>(candidate.Back);

        candidate.JumpFresh(new("next"), seed: 42);
        candidate.Choose("c0");
        candidate.Back();
        Assert.Equal(new SceneId("next"), candidate.Current.Scene);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Deleted_prior_scene_continues_at_current_scene(bool jump)
    {
        var original = AuthorSession.Create(Compile(Tale + "\n=== scratch\n* [Go] -> current"),
            new(jump ? "start" : "scratch"), seed: 42);
        if (jump)
        {
            original.Jump(new("scratch"));
        }
        original.Choose("c0");

        var candidate = original.Reload(Compile(), out var historyChanged);

        Assert.True(historyChanged);
        Assert.Equal(new SceneId("current"), candidate.Current.Scene);
        Assert.Equal(original.Events, candidate.Events);
        Assert.Equal(original.State.GetVariable(new("count")), candidate.State.GetVariable(new("count")));
        Assert.False(candidate.CanBack);
        Assert.False(candidate.CanForward);
    }

    [Fact]
    public void Continued_session_replaces_current_entry_decisions_without_losing_prefix()
    {
        var original = AuthorSession.Create(Compile(), new("start"), captureDecisions: true, seed: 42);
        original.Choose("c0");
        var oldCheck = Assert.Single(original.Decisions,
            decision => decision.Kind == DecisionKind.Check && decision.Scene == new SceneId("current"));
        var tale = Tale.Replace("~ set flag:ready", "~ set flag:ready\n~ var:count += 100")
            .Replace("dc 10", "dc 30");

        var continued = original.Reload(Compile(tale), out var historyChanged);

        Assert.True(historyChanged);
        Assert.Contains(continued.Decisions, decision => decision.Kind == DecisionKind.EntryEffect
            && decision.Scene == new SceneId("start"));
        var newCheck = Assert.Single(continued.Decisions,
            decision => decision.Kind == DecisionKind.Check && decision.Scene == new SceneId("current"));
        Assert.NotEqual(oldCheck, newCheck);
        Assert.Equal(continued.Decisions, continued.Checkpoint!.Reenter().Decisions);
    }

    [Fact]
    public void New_items_are_compatible_with_an_in_place_continuation()
    {
        var original = AuthorSession.Create(Compile(), new("current"), seed: 42);

        var candidate = original.Reload(Compile(yaml: BuildManifest(includeItems: true).Build()),
            out var historyChanged);

        Assert.True(historyChanged);
        Assert.Equal(0, candidate.State.GetItemCount(new("player"), new("pants")));
        Assert.Equal(new SceneId("current"), candidate.Current.Scene);
    }

    [Fact]
    public void In_place_continuation_preserves_the_created_character_and_applied_setup()
    {
        const string tale = """
            === start
            ~ set flag:ready
            * [Travel] -> current
            === current
            Old passage.
            ~ var:count += 1
            * [Finish] -> END
            """;
        var manifest = new ManifestFaker("reload", "Reload", "start")
        {
            BaseRuleset = "rpg",
            CreationName = true,
        };
        manifest.Flag("ready");
        manifest.Number("count", 0);
        manifest.Character("player", "Tester");
        manifest.CreationPronouns("she", "they");
        manifest.CreationStat("str", 8, 12, 16);
        var yaml = manifest.Build();
        var story = Compile(tale, yaml);
        var selection = story.Creation!.Default(story.World.Characters[EntityId.Player]) with
        {
            FirstName = "Alex",
        };
        var original = AuthorSession.Create(story, new("start"), seed: 42, character: selection,
            setup: new() { Variables = new Dictionary<VarId, int> { [new("count")] = 10 } });
        original.Choose("c0");

        var candidate = original.Reload(
            Compile(tale.Replace("~ set flag:ready", "~ set flag:ready\n~ var:count += 5"), yaml),
            out var historyChanged);

        Assert.True(historyChanged);
        Assert.Equal("Alex", candidate.State.GetCharacterDefinition(EntityId.Player).FirstName);
        Assert.Equal("Alex", candidate.Character!.FirstName);
        Assert.Equal(11, candidate.State.GetVariable(new("count")));
        Assert.Equal(new SceneId("current"), candidate.Current.Scene);
        Assert.Equal(candidate.Events, candidate.Checkpoint!.Reenter().Events);
    }

    [Theory]
    [InlineData("deleted-scene")]
    [InlineData("changed-ruleset")]
    public void Incompatible_continuations_are_rejected_with_author_reload_exception(string change)
    {
        const string tale = """
            === start
            * [Go] -> current
            === current
            Current passage.
            * [Finish] -> END
            """;
        var original = AuthorSession.Create(Compile(tale, CompatibilityManifest()), new("current"), seed: 42);
        var candidateTale = tale;
        var candidateManifest = CompatibilityManifest();
        switch (change)
        {
            case "deleted-scene":
                candidateTale = "=== start\n* [Finish] -> END";
                break;
            case "removed-variable":
                candidateManifest = CompatibilityManifest(includeCount: false);
                break;
            case "variable-type":
                candidateManifest = CompatibilityManifest(textCount: true);
                break;
            case "removed-flag":
                candidateManifest = CompatibilityManifest(includeReady: false);
                break;
            case "changed-ruleset":
                candidateManifest = CompatibilityManifest(ruleset: "none");
                break;
        }

        var candidate = Compile(candidateTale, candidateManifest);

        Assert.Throws<AuthorReloadException>(() => original.Reload(candidate));
    }

    [Theory]
    [InlineData("removed-variable")]
    [InlineData("variable-type")]
    [InlineData("removed-flag")]
    [InlineData("removed-item")]
    public void Removed_or_retyped_setup_declarations_are_pruned_on_continuation(string change)
    {
        const string tale = """
            === start
            * [Go] -> current
            === current
            Current passage.
            * [Finish] -> END
            """;
        string Manifest(bool includeCount, bool includeReady, bool includeItem, bool textCount = false)
        {
            var manifest = new ManifestFaker("reload", "Reload", "start") { BaseRuleset = "rpg" };
            if (includeCount)
            {
                if (textCount) manifest.Text("count", "zero");
                else manifest.Number("count", 0);
            }
            if (includeReady) manifest.Flag("ready");
            if (includeItem) manifest.Item("rope", "Rope");
            manifest.Character("player", "Tester");
            return manifest.Build();
        }

        var original = AuthorSession.Create(Compile(tale, Manifest(true, true, true)), new("start"),
            setup: new AuthorSetup
            {
                Variables = new Dictionary<VarId, int> { [new("count")] = 7 },
                Flags = new Dictionary<FlagId, bool> { [new("ready")] = true },
                Inventory = [new(new("player"), new("rope"), 2)],
            }, seed: 42);
        original.Choose("c0");

        var (includeCount, includeReady, includeItem, textCount) = change switch
        {
            "removed-variable" => (false, true, true, false),
            "variable-type" => (true, true, true, true),
            "removed-flag" => (true, false, true, false),
            _ => (true, true, false, false),
        };
        var candidate = original.Reload(Compile(tale,
            Manifest(includeCount, includeReady, includeItem, textCount)), out var historyChanged);

        Assert.True(historyChanged);
        Assert.Equal(new SceneId("current"), candidate.Current.Scene);
        Assert.False(candidate.CanBack);
        if (change is "removed-variable" or "variable-type")
            Assert.DoesNotContain(new VarId("count"), candidate.Setup.Variables.Keys);
        else
            Assert.Equal(7, candidate.Setup.Variables[new("count")]);
        if (change == "removed-flag")
            Assert.DoesNotContain(new FlagId("ready"), candidate.Setup.Flags.Keys);
        else
            Assert.True(candidate.Setup.Flags[new("ready")]);
        if (change == "removed-item")
            Assert.DoesNotContain(candidate.Setup.Inventory, value => value.Item == new ItemId("rope"));
        else
            Assert.Equal(2, candidate.Setup.Inventory.Single(value => value.Item == new ItemId("rope")).Quantity);
        if (change is "removed-variable" or "variable-type")
        {
            Assert.DoesNotContain(candidate.Events, gameEvent => gameEvent is VariableChanged changed
                && changed.Variable == new VarId("count"));
            Assert.Contains(candidate.Events, gameEvent => gameEvent is FlagChanged changed
                && changed.Flag == new FlagId("ready"));
        }
        if (change == "removed-flag")
        {
            Assert.DoesNotContain(candidate.Events, gameEvent => gameEvent is FlagChanged changed
                && changed.Flag == new FlagId("ready"));
            Assert.Contains(candidate.Events, gameEvent => gameEvent is VariableChanged changed
                && changed.Variable == new VarId("count"));
        }
        if (change == "removed-item")
        {
            Assert.DoesNotContain(candidate.Events, gameEvent => gameEvent is ItemsGranted changed
                && changed.Item == new ItemId("rope"));
        }
        Assert.Equal(candidate.Events, candidate.Checkpoint!.Reenter().Events);
        if (change == "variable-type")
        {
            Assert.Empty(candidate.Setup.TextVariables);
            Assert.Contains(new VarId("count"), candidate.Story.World.TextVariables.Keys);
        }
    }

    [Fact]
    public void Removed_definition_override_is_retained_until_property_returns()
    {
        const string tale = """
            === start
            ~ give player sword
            ~ player:inventory:sword:sharpness = 7
            ~ item:sword:sharpness = 8
            * [Go] -> current
            === current
            * [Finish] -> END
            """;
        const string manifest = """
            game: {id: reload, title: Reload, start: start, talemark: 2}
            characters: {player: {first-name: Tester}}
            items: {sword: {sharpness: 5}}
            """;
        var original = AuthorSession.Create(Compile(tale, manifest), new("start"), seed: 42);
        original.Choose("c0");
        var withoutProperty = Compile(tale.Replace("~ item:sword:sharpness = 8\n", "")
                .Replace("~ player:inventory:sword:sharpness = 7\n", ""),
            manifest.Replace("sharpness: 5", "material: iron"));
        var removed = original.Reload(withoutProperty, out _);
        Assert.Equal(new ItemPropertyValue.Number(7),
            Assert.Single(removed.State.GetItemGroups(EntityId.Player, new ItemId("sword"))).Properties["sharpness"]);
        var restored = removed.Reload(Compile(tale, manifest), out _);
        Assert.Equal(new ItemPropertyValue.Number(8),
            restored.State.GetItemDefinitionProperty(new ItemId("sword"), "sharpness"));
        Assert.Equal(new ItemPropertyValue.Number(7),
            restored.State.GetItemProperty(EntityId.Player, new ItemId("sword"), "sharpness"));
    }

    [Fact]
    public void Definition_override_survives_in_place_reload_and_new_properties_use_defaults()
    {
        const string tale = """
            === start
            ~ item:sword:sharpness = 8
            * [Go] -> current
            === current
            Current passage.
            * [Finish] -> END
            """;
        const string manifest = """
            game: {id: reload, title: Reload, start: start, talemark: 2}
            characters: {player: {first-name: Tester}}
            items: {sword: {sharpness: 5}}
            """;
        var original = AuthorSession.Create(Compile(tale, manifest), new("start"), seed: 42);
        original.Choose("c0");
        var updated = manifest.Replace("sharpness: 5", "sharpness: 5, material: iron");
        var candidate = original.Reload(Compile(tale, updated), out _);
        var sword = new ItemId("sword");
        Assert.Equal(new ItemPropertyValue.Number(8), candidate.State.GetItemDefinitionProperty(sword, "sharpness"));
        Assert.Equal(new ItemPropertyValue.Text("iron"), candidate.State.GetItemDefinitionProperty(sword, "material"));
        Assert.Equal(new ItemPropertyValue.Number(8),
            candidate.Checkpoint!.Reenter().State.GetItemDefinitionProperty(sword, "sharpness"));
        Assert.Contains(candidate.Inspect().ItemDefinitionProperties,
            property => property.Item == sword && property.Property.Key == "sharpness" && property.Property.Value == "8");
    }

    [Fact]
    public void Removed_grouped_item_setup_is_pruned_on_in_place_reload()
    {
        const string tale = """
            === start
            * [Go] -> current
            === current
            Current passage.
            * [Finish] -> END
            """;
        const string originalManifest = """
            game: {id: reload, title: Reload, start: start, talemark: 2}
            characters: {player: {first-name: Tester}}
            items: {sword: {sharpness: 5}, shield: {durability: 10}}
            """;
        const string candidateManifest = """
            game: {id: reload, title: Reload, start: start, talemark: 2}
            characters: {player: {first-name: Tester}}
            items: {shield: {durability: 10}}
            """;
        var original = AuthorSession.Create(Compile(tale, originalManifest), new("start"), seed: 42, setup: new()
        {
            ItemGroups =
            [
                new(EntityId.Player, new("sword"), [new("2", [new("sharpness", ItemPropertyValueKind.Number, "7")])]),
                new(EntityId.Player, new("shield"),
                    [new("3", [new("durability", ItemPropertyValueKind.Number, "8")], "guarded shield")]),
            ],
        });
        original.Choose("c0");

        var candidate = original.Reload(Compile(tale, candidateManifest), out var historyChanged);

        Assert.True(historyChanged);
        Assert.Equal(new SceneId("current"), candidate.Current.Scene);
        Assert.False(candidate.CanBack);
        Assert.Equal(new ItemId("shield"), Assert.Single(candidate.Setup.ItemGroups).Item);
        Assert.Equal("guarded shield", Assert.Single(candidate.Setup.ItemGroups).Groups.Single().Name);
        Assert.DoesNotContain(candidate.Events, e => e is ItemGroupsRestored restored && restored.Item == new ItemId("sword"));
        Assert.Equal(3, candidate.State.GetItemCount(EntityId.Player, new("shield")));
        var shield = Assert.Single(candidate.State.GetItemGroups(EntityId.Player, new("shield")));
        Assert.Equal("guarded shield", shield.Name);
        Assert.Equal(new ItemPropertyValue.Number(8), shield.Properties["durability"]);
        Assert.Equal(candidate.Events, candidate.Checkpoint!.Reenter().Events);
        Assert.Equal(2, original.State.GetItemCount(EntityId.Player, new("sword")));
    }

    [Theory]
    [InlineData("removed-character")]
    [InlineData("removed-item")]
    [InlineData("divisible")]
    [InlineData("version-1")]
    [InlineData("removed-property")]
    [InlineData("retyped-property")]
    [InlineData("unchanged")]
    public void Continuation_filters_group_setup_against_candidate_compatibility(string change)
    {
        const string tale = "=== start\n* [Wait] -> start";
        const string originalManifest = """
            game: {id: reload, title: Reload, start: start, talemark: 2}
            characters: {player: {first-name: Tester}, guide: {first-name: Guide}}
            items: {sword: {sharpness: 5}, shield: {durability: 10}}
            """;
        var version = change == "version-1" ? 1 : 2;
        var guide = change == "removed-character" ? "" : "guide: {first-name: Guide}";
        var sword = change switch
        {
            "removed-item" => "",
            "divisible" => "sword: {divisible: true, sharpness: 5}",
            "removed-property" => "sword: {}",
            "retyped-property" => "sword: {sharpness: keen}",
            _ => "sword: {sharpness: 5}",
        };
        var candidateManifest = $$"""
            game: {id: reload, title: Reload, start: start, talemark: {{version}}}
            characters:
              player: {first-name: Tester}
              {{guide}}
            items:
              {{sword}}
              shield: {durability: 10}
            """;
        var original = AuthorSession.Create(Compile(tale, originalManifest), new("start"), seed: 42, setup: new()
        {
            ItemGroups =
            [
                new(new("guide"), new("sword"), [new("2", [new("sharpness", ItemPropertyValueKind.Number, "7")])]),
                new(EntityId.Player, new("shield"), []),
            ],
        });

        var candidate = Compile(tale, candidateManifest);
        var setup = original.Checkpoint!.ContinueInPlace(candidate).Setup;

        setup.Validate(candidate);
        Assert.Equal(change is "unchanged" or "divisible",
            setup.ItemGroups.Any(value => value.Item == new ItemId("sword")));
        Assert.Equal(version == 2, setup.ItemGroups.Any(value => value.Item == new ItemId("shield")));
    }

    [Fact]
    public void Removed_character_stat_is_ignored_by_setup_and_continuation_compatibility()
    {
        const string tale = """
            === start
            * [Go] -> current
            === current
            Current passage.
            * [Finish] -> END
            """;
        const string originalManifest = """
            game: {id: reload, title: Reload, start: start, ruleset: rpg}
            characters: {player: {first-name: Tester, stats: {hp: 10}}}
            """;
        const string candidateManifest = """
            game:
              id: reload
              title: Reload
              start: start
              ruleset: {base: rpg, disable: [hp]}
            characters: {player: {first-name: Tester}}
            """;
        var originalStory = Compile(tale, originalManifest);
        var candidateStory = Compile(tale, candidateManifest);

        AuthorSession.ValidateSetupReloadSchema(originalStory, candidateStory);
        var original = AuthorSession.Create(originalStory, new("start"),
            setup: new AuthorSetup
            {
                Stats = [new(new("player"), new("hp"), 20)],
            }, seed: 42);
        original.Choose("c0");

        var candidate = original.Reload(candidateStory, out var historyChanged);

        Assert.True(historyChanged);
        Assert.Equal(new SceneId("current"), candidate.Current.Scene);
        Assert.DoesNotContain(candidate.Setup.Stats, stat => stat.Stat == new StatId("hp"));
        Assert.DoesNotContain(candidate.Events, gameEvent => gameEvent is StatChanged changed
            && changed.Stat == new StatId("hp"));
        Assert.Equal(candidate.Events, candidate.Checkpoint!.Reenter().Events);
    }

    [Fact]
    public void Changed_schema_or_trigger_definitions_are_rejected()
    {
        var original = AuthorSession.Create(Compile(), new("current"), seed: 42);
        foreach (var yaml in new[]
        {
            BuildManifest(playerName: "Someone").Build(),
            BuildManifest(initialCount: 1).Build(),
            BuildManifest(triggerIncrement: 9).Build(),
        })
        {
            Assert.Throws<AuthorReloadException>(() => original.Reload(Compile(yaml: yaml)));
        }
    }

    [Fact]
    public void Autosave_setting_changes_require_restart()
    {
        var original = AuthorSession.Create(Compile(), new("start"), seed: 42);

        Assert.Throws<AuthorReloadException>(() =>
            original.Reload(Compile(yaml: BuildManifest(autosave: false).Build())));
    }

    [Fact]
    public void Deleted_target_and_missing_boundary_preserve_the_original_run()
    {
        var original = AuthorSession.Create(Compile(), new("current"), seed: 42);
        Assert.Throws<AuthorReloadException>(() => original.Reload(Compile("=== start\n-> END")));
        var ended = AuthorSession.Create(Compile("=== start\n* [End] -> END"), new("start"), seed: 42);
        ended.Choose("c0");
        Assert.Null(ended.Checkpoint);
        Assert.Throws<AuthorReloadException>(() => ended.Reload(ended.Story));
        Assert.True(ended.Current.IsEnded);
    }

    [Fact]
    public void Runtime_failure_in_new_entry_keeps_last_good_run_and_trace()
    {
        var triggers = string.Join("\n", Enumerable.Range(0, 40).Reverse().Select(i => $"""
              - id: chain-{i}
                when: flag:chain-{i}
                do: set flag:chain-{i + 1}
                once: true
            """));
        var yaml = BuildManifest(includeChainFlag: true).Build();
        yaml = yaml[..yaml.IndexOf("triggers:", StringComparison.Ordinal)] + "triggers:\n" + triggers;
        var original = AuthorSession.Create(Compile(yaml: yaml), new("current"), captureDecisions: true, seed: 42);
        var events = original.Events;
        var decisions = original.Decisions;
        var broken = Compile(Tale.Replace("~ var:count += 1", "~ set flag:chain-0"), yaml);
        Assert.Contains("cascade", Assert.Throws<InvalidOperationException>(() => original.Reload(broken)).Message);
        Assert.Same(events, original.Events);
        Assert.Same(decisions, original.Decisions);
    }

    [Fact]
    public void Custom_extensions_are_explicitly_rejected_even_with_a_shared_predicate_registry()
    {
        var registry = new NamedPredicateRegistry().Register("Trusted", _ => true);
        var story = Compile(options: new() { Predicates = registry });
        var session = AuthorSession.Create(story, new("current"), seed: 42);
        Assert.Contains("trusted rebuild", Assert.Throws<AuthorReloadException>(() => session.Reload(story)).Message);
    }

    [Theory]
    [InlineData("custom", false)]
    [InlineData("upper", false)]
    [InlineData("custom", true)]
    [InlineData("upper", true)]
    public void Custom_text_modifiers_are_rejected_before_replaying_callbacks(string name, bool replaceCallback)
    {
        var originalCalls = 0;
        var replacementCalls = 0;
        var modifiers = TextModifierRegistry.CreateDefault().Register(new DelegateTextModifier(name, (text, _) =>
        {
            originalCalls++;
            return text;
        }));
        var tale = Tale.Replace("~ set flag:ready", $"~ set flag:ready\n{{player:first-name#{name}}}");
        var story = Compile(tale, options: new() { Modifiers = modifiers });
        var session = AuthorSession.Create(story, new("start"), seed: 42);
        session.Choose("c0");
        var callsBeforeReload = originalCalls;
        Assert.True(callsBeforeReload > 0);
        if (replaceCallback)
        {
            modifiers = TextModifierRegistry.CreateDefault().Register(new DelegateTextModifier(name, (text, _) =>
            {
                replacementCalls++;
                return text;
            }));
        }
        var candidate = Compile(tale.Replace("Old passage.", "Updated."), options: new() { Modifiers = modifiers });
        var events = session.Events;
        var ex = Assert.Throws<AuthorReloadException>(() => session.Reload(candidate));
        Assert.Contains("custom text modifiers", ex.Message);
        Assert.Equal(callsBeforeReload, originalCalls);
        Assert.Equal(0, replacementCalls);
        Assert.Same(events, session.Events);
    }

    [Theory]
    [InlineData("{if flag:ready}**{player:first-name#custom}**{/if}")]
    [InlineData("* [Hidden {player:first-name#custom}] (requires flag:ready) -> END")]
    [InlineData("> player: {player:first-name#custom}")]
    public void Candidate_only_custom_modifiers_are_rejected_even_in_unexecuted_templates(string content)
    {
        var calls = 0;
        var modifiers = TextModifierRegistry.CreateDefault().Register(new DelegateTextModifier("custom", (text, _) =>
        {
            calls++;
            return text;
        }));
        const string tale = "=== start\n* [Next] -> current\n=== current\nOriginal.\n* [Finish] -> END";
        var session = AuthorSession.Create(Compile(tale), new("start"), seed: 42);
        var candidate = Compile(tale.Replace("Original.", content), options: new() { Modifiers = modifiers });
        Assert.Throws<AuthorReloadException>(() => session.Reload(candidate));
        Assert.Equal(0, calls);
    }

    [Fact]
    public void Custom_modifiers_inside_expression_strings_are_rejected_before_author_reload()
    {
        var calls = 0;
        var modifiers = TextModifierRegistry.CreateDefault().Register(new DelegateTextModifier("upper", (text, _) =>
        {
            calls++;
            return text;
        }));
        var options = new CompilerOptions { Modifiers = modifiers };
        var yaml = Yaml.Replace("talemark: 1", "talemark: 2", StringComparison.Ordinal);
        var original = Compile(Tale, yaml, options);
        var session = AuthorSession.Create(original, new("start"), seed: 42);
        session.Reload(original);
        var candidate = Compile(Tale.Replace("Old passage.",
            """~ var:label = "{player:first-name#upper}" """), yaml, options);
        var error = Assert.Throws<AuthorReloadException>(() => session.Reload(candidate));
        Assert.Contains("custom text modifiers", error.Message);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void Interpolated_expression_reloads_preserve_replayed_state()
    {
        var yaml = Yaml.Replace("talemark: 1", "talemark: 2", StringComparison.Ordinal);
        var tale = Tale.Replace("~ set flag:ready",
            "~ set flag:ready\n~ var:label = \"Count: {var:count}\"");
        var session = AuthorSession.Create(Compile(tale, yaml), new("start"), seed: 42);
        session.Choose("c0");
        var before = session.State.GetTextVariable(new("label"));
        var updated = session.Reload(Compile(tale.Replace("Old passage.", "Updated."), yaml));
        Assert.Equal(before, updated.State.GetTextVariable(new("label")));
        Assert.Contains("Updated.", updated.Current.Document.ToPlainText());
    }

    [Fact]
    public void Engine_owned_builtin_modifiers_from_separate_registries_remain_reloadable()
    {
        var tale = Tale.Replace("~ set flag:ready", "~ set flag:ready\n{player:first-name#upper}");
        var session = AuthorSession.Create(Compile(tale), new("start"), seed: 42);
        session.Choose("c0");
        var candidate = session.Reload(Compile(tale.Replace("Old passage.", "Updated {player:first-name#lower}.")));
        Assert.Contains("Updated tester.", candidate.Current.Document.ToPlainText());
        Assert.Equivalent(session.Events, candidate.Events, strict: true);
    }

    [Theory]
    [InlineData("title", false)]
    [InlineData("priority", false)]
    [InlineData("available-requires", false)]
    [InlineData("unavailable", true)]
    [InlineData("once", false)]
    public void Reload_replays_or_continues_when_selected_storylet_availability_changes(string change, bool continued)
    {
        const string tale = """
            === start
            @hub camp
            Choose.
            === current
            @tags camp
            @title Selected title
            Old passage.
            * [Finish] -> END
            """;
        var session = AuthorSession.Create(Compile(tale), new("start"), seed: 42);
        session.Choose("storylet:current");
        var candidateTale = change switch
        {
            "title" => tale.Replace("Selected title", "Different title"),
            "priority" => tale.Replace("@tags camp", "@tags camp\n@priority 1"),
            "available-requires" => tale.Replace("@tags camp", "@tags camp\n@requires not flag:ready"),
            "unavailable" => tale.Replace("@tags camp", "@tags camp\n@requires flag:ready"),
            _ => tale.Replace("@tags camp", "@tags camp\n@once"),
        };
        var events = session.Events;
        var candidate = session.Reload(Compile(candidateTale), out var historyChanged);
        Assert.Equal(continued, historyChanged);
        Assert.Equal(events, candidate.Events);
        if (change == "title")
        {
            Assert.Equal("Different title", candidate.Current.Title);
        }
        var updated = session.Reload(Compile(tale.Replace("Old passage.", "Updated body.")));
        Assert.Contains("Updated body.", updated.Current.Document.ToPlainText());
        Assert.Equivalent(events, updated.Events, strict: true);
    }

    [Fact]
    public void Synthetic_fresh_jump_recipe_is_reconstructed_instead_of_normal_start_history()
    {
        var session = AuthorSession.Create(Compile(), new("start"), seed: 42);
        session.JumpFresh(new("current"), new AuthorSetup
        {
            Variables = new Dictionary<Talewright.Core.Identity.VarId, int> { [new("count")] = 7 },
        }, seed: 123);
        var candidate = session.Reload(Compile(Tale.Replace("Old passage.", "Updated.")));
        Assert.Equal(8, candidate.State.GetVariable(new("count")));
        Assert.Equal(0, candidate.State.VisitCount(new("start")));
        Assert.Equal(123UL, candidate.Seed);
    }
}
