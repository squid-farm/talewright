using System.Security.Cryptography;
using System.Text;
using Talewright.Core.Events;
using Talewright.Core.Identity;
using Talewright.Core.Randomness;
using Talewright.Core.Rulesets;
using Talewright.Core.State;
using Talewright.Core.World;
using Talewright.Rules.Checks;
using Talewright.Rulesets.Generic;
using Talewright.Runtime.Saves;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Model;

namespace Talewright.Runtime.Tests;

/// <summary>
/// Player saves store hashes of these inputs. A failure here means saved evidence would change; keep the old encoding
/// or make an explicit, documented version decision instead of updating the expected value.
/// </summary>
public sealed class ReplayEvidenceEncodingTests
{
    private static readonly EntityId Player = new("player");

    public static TheoryData<string, GameEvent, string> Events => new()
    {
        { "identity", new CharacterIdentityChanged(Player, "Ada", "Burns", Pronouns.They),
            """["CharacterIdentityChanged",{"character":{"value":"player"},"firstName":"Ada","lastName":"Burns","pronouns":{"subject":"they","object":"them","possessive":"their","possessivePronoun":"theirs","reflexive":"themselves","agreement":1}}]""" },
        { "stat", new StatChanged(Player, new StatId("hp"), 10, 7),
            """["StatChanged",{"character":{"value":"player"},"stat":{"value":"hp"},"oldValue":10,"newValue":7}]""" },
        { "exact stat", new ExactStatChanged(Player, new StatId("hp"), "20", "59/4"),
            """["ExactStatChanged",{"character":{"value":"player"},"stat":{"value":"hp"},"oldValue":"20","newValue":"59/4"}]""" },
        { "granted", new ItemsGranted(Player, new ItemId("rope"), 2),
            """["ItemsGranted",{"character":{"value":"player"},"item":{"value":"rope"},"quantity":2}]""" },
        { "removed", new ItemsRemoved(Player, new ItemId("rope"), 1),
            """["ItemsRemoved",{"character":{"value":"player"},"item":{"value":"rope"},"quantity":1}]""" },
        { "exact granted", new ExactItemsGranted(Player, new ItemId("coin"), "1/3"),
            """["ExactItemsGranted",{"character":{"value":"player"},"item":{"value":"coin"},"quantity":"1/3"}]""" },
        { "exact removed", new ExactItemsRemoved(Player, new ItemId("coin"), "1/4"),
            """["ExactItemsRemoved",{"character":{"value":"player"},"item":{"value":"coin"},"quantity":"1/4"}]""" },
        { "item property changed", new ItemPropertyChanged(Player, new ItemId("sword"), "durability",
            ItemPropertyValueKind.Number, "90"),
            """["ItemPropertyChanged",{"character":{"value":"player"},"item":{"value":"sword"},"property":"durability","kind":0,"newValue":"90"}]""" },
        { "item definition property changed", new ItemDefinitionPropertyChanged(new ItemId("sword"), "durability",
            ItemPropertyValueKind.Number, "90"),
            """["ItemDefinitionPropertyChanged",{"item":{"value":"sword"},"property":"durability","kind":0,"newValue":"90"}]""" },
        { "item name changed", new ItemNameChanged(Player, new ItemId("sword"), "worn sword"),
            """["ItemNameChanged",{"character":{"value":"player"},"item":{"value":"sword"},"newName":"worn sword"}]""" },
        { "item groups restored", new ItemGroupsRestored(Player, new ItemId("sword"),
            [new("2", [new("durability", ItemPropertyValueKind.Number, "90")])]),
            """["ItemGroupsRestored",{"character":{"value":"player"},"item":{"value":"sword"},"groups":[{"quantity":"2","properties":[{"key":"durability","kind":0,"value":"90"}]}]}]""" },
        { "standing", new StandingChanged(new FactionId("guild"), 0, 5),
            """["StandingChanged",{"faction":{"value":"guild"},"oldValue":0,"newValue":5}]""" },
        { "flag", new FlagChanged(new FlagId("door-open"), true),
            """["FlagChanged",{"flag":{"value":"door-open"},"value":true}]""" },
        { "variable", new VariableChanged(new VarId("gold"), 10, 8),
            """["VariableChanged",{"variable":{"value":"gold"},"oldValue":10,"newValue":8}]""" },
        { "exact variable", new ExactVariableChanged(new VarId("amount"), "1/4", "1/2"),
            """["ExactVariableChanged",{"variable":{"value":"amount"},"oldValue":"1/4","newValue":"1/2"}]""" },
        { "text variable", new TextVariableChanged(new VarId("nickname"), "", "Joel \"big\" <&>"),
            """["TextVariableChanged",{"variable":{"value":"nickname"},"oldValue":"","newValue":"Joel \u0022big\u0022 \u003C\u0026\u003E"}]""" },
        { "scene", new SceneEntered(new SceneId("cave")),
            """["SceneEntered",{"scene":{"value":"cave"}}]""" },
        { "choice", new ChoiceMade(new SceneId("cave"), "c0"),
            """["ChoiceMade",{"scene":{"value":"cave"},"choiceKey":"c0"}]""" },
        { "dice", new DiceRolled(20, 17),
            """["DiceRolled",{"sides":20,"result":17}]""" },
        { "check", new SkillCheckResolved(Player, new StatId("athletics"),
            new(new SceneId("cave"), Player, new StatId("athletics"), 0), new("cave"), 1, 12, 17, 3, 20, true),
            """["SkillCheckResolved",{"actor":{"value":"player"},"skill":{"value":"athletics"},"identity":{"scene":{"value":"cave"},"actor":{"value":"player"},"skill":{"value":"athletics"},"occurrence":0},"executionScene":{"value":"cave"},"visit":1,"difficulty":12,"roll":17,"modifier":3,"total":20,"success":true}]""" },
        { "check without difficulty", new SkillCheckResolved(Player, new StatId("athletics"),
            new(new SceneId("cave"), Player, new StatId("athletics"), 0), new("cave"), 1, null, 17, 3, 20, null),
            """["SkillCheckResolved",{"actor":{"value":"player"},"skill":{"value":"athletics"},"identity":{"scene":{"value":"cave"},"actor":{"value":"player"},"skill":{"value":"athletics"},"occurrence":0},"executionScene":{"value":"cave"},"visit":1,"roll":17,"modifier":3,"total":20}]""" },
        { "level", new LevelChanged(Player, 1, 2),
            """["LevelChanged",{"character":{"value":"player"},"oldLevel":1,"newLevel":2}]""" },
        { "trigger", new TriggerFired("outcast"),
            """["TriggerFired",{"triggerId":"outcast"}]""" },
        { "trigger divert", new TriggerDiverted(new SceneId("cave"), "rescue", new SceneId("safe")),
            """["TriggerDiverted",{"source":{"value":"cave"},"triggerId":"rescue","target":{"value":"safe"}}]""" },
        { "end", new StoryEnded(),
            """["StoryEnded",{}]""" },
    };

    [Theory]
    [MemberData(nameof(Events))]
    public void Event_inputs_are_frozen(string name, GameEvent gameEvent, string expected)
    {
        Assert.NotEmpty(name);
        Assert.Equal($"[{expected}]", Encoding.UTF8.GetString(ReplayEvidence.EventInput(gameEvent)));
    }

    [Fact]
    public void Every_game_event_kind_has_a_frozen_input()
    {
        var kinds = typeof(GameEvent).Assembly.GetTypes()
            .Where(type => type is { IsAbstract: false } && typeof(GameEvent).IsAssignableFrom(type))
            .Select(type => type.FullName!)
            .ToHashSet();
        Assert.Equal(kinds, Events.Select(row => row[1].GetType().FullName!).ToHashSet());
    }

    [Fact]
    public void Initial_state_and_rule_configuration_input_is_frozen()
    {
        var story = RichStory();
        var state = new StorySession(story, 42).State;
        var input = ReplayEvidence.InitialStateInput(story, state);

        Assert.Equal("""
            ["initial-state-v1","ChecksOnly","rpg",[["acrobatics",0,10,0,"dex","skill","0","10","0"],
            ["animal-handling",0,10,0,"wis","skill","0","10","0"],["arcana",0,10,0,"int","skill","0","10","0"],
            ["athletics",0,10,0,"str","skill","0","10","0"],["cha",1,30,10,null,"attribute","1","30","10"],
            ["con",1,30,10,null,"attribute","1","30","10"],["deception",0,10,0,"cha","skill","0","10","0"],
            ["dex",1,30,10,null,"attribute","1","30","10"],["history",0,10,0,"int","skill","0","10","0"],
            ["hp",0,999,10,null,"resource","0","999","10"],["insight",0,10,0,"wis","skill","0","10","0"],
            ["int",1,30,10,null,"attribute","1","30","10"],["intimidation",0,10,0,"cha","skill","0","10","0"],
            ["investigation",0,10,0,"int","skill","0","10","0"],
            ["level",1,20,1,null,"progression","1","20","1"],["medicine",0,10,0,"wis","skill","0","10","0"],
            ["nature",0,10,0,"int","skill","0","10","0"],["perception",0,10,0,"wis","skill","0","10","0"],
            ["performance",0,10,0,"cha","skill","0","10","0"],["persuasion",0,10,0,"cha","skill","0","10","0"],
            ["religion",0,10,0,"int","skill","0","10","0"],
            ["sleight-of-hand",0,10,0,"dex","skill","0","10","0"],
            ["stealth",0,10,0,"dex","skill","0","10","0"],["str",1,30,10,null,"attribute","1","30","10"],
            ["survival",0,10,0,"wis","skill","0","10","0"],["wis",1,30,10,null,"attribute","1","30","10"],
            ["xp",0,2147483647,0,null,"progression","0","2147483647","0"]],[["hostile",-2147483648],
            ["unfriendly",-30],["neutral",-9],["friendly",10],
            ["allied",50]],"Talewright.Rulesets.Generic.D20SkillCheckRule",20,"Talewright.Rulesets.Generic.Exper
            ienceLevelingRule","level",[],[["player",["acrobatics","0","0"],["animal-handling","0","0"],
            ["arcana","0","0"],["athletics","2","2"],["cha","10","10"],["con","10","10"],["deception","0","0"],
            ["dex","14","14"],["history","0","0"],["hp","10","10"],["insight","0","0"],["int","10","10"],
            ["intimidation","0","0"],["investigation","0","0"],["level","1","1"],["medicine","0","0"],
            ["nature","0","0"],["perception","0","0"],["performance","0","0"],["persuasion","0","0"],
            ["religion","0","0"],["sleight-of-hand","0","0"],["stealth","0","0"],["str","10","10"],
            ["survival","0","0"],["wis","10","10"],["xp","0","0"],[["relic","0"],["rope","1"]]]],
            [["relic",false,["wis",2,"2"]],["rope",false]],[["guild",3]],[["ready",false]],[["gold","10"]],
            [["nickname",""]]]
            """.ReplaceLineEndings(""), Encoding.UTF8.GetString(input));
        Assert.Equal(SHA256.HashData(input), ReplayEvidence.InitialState(story, state));
    }

    [Fact]
    public void Version_two_initial_evidence_distinguishes_fractional_resource_values()
    {
        static StoryDefinition Story(string hp)
        {
            var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
            {
                ["story.talewright.yaml"] = $$"""
                    game: { id: exact-evidence, title: Evidence, talemark: 2, start: a, ruleset: rpg }
                    characters: { player: { first-name: Tester, stats: { hp: {{hp}} } } }
                    """,
                ["main.tale"] = "=== a\n* [Next] -> END",
            }));
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            return result.Story!;
        }
        var first = Story("14.6");
        var second = Story("14.7");
        Assert.NotEqual(ReplayEvidence.InitialState(first, GameState.CreateInitial(first.World, 42)),
            ReplayEvidence.InitialState(second, GameState.CreateInitial(second.World, 42)));
    }

    [Fact]
    public void Version_two_initial_evidence_distinguishes_stat_categories()
    {
        static StoryDefinition Story(string category)
        {
            var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
            {
                ["story.talewright.yaml"] = $$"""
                    game:
                      id: category-evidence
                      title: Evidence
                      talemark: 2
                      start: a
                      ruleset:
                        stats: [{ id: mana, category: {{category}}, default: 10 }]
                    characters: { player: { first-name: Tester } }
                    """,
                ["main.tale"] = "=== a\n* [Next] -> END",
            }));
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            return result.Story!;
        }
        var resource = Story("resource");
        var custom = Story("custom");
        Assert.NotEqual(ReplayEvidence.InitialState(resource, GameState.CreateInitial(resource.World, 42)),
            ReplayEvidence.InitialState(custom, GameState.CreateInitial(custom.World, 42)));
    }

    [Fact]
    public void Randomness_and_rule_tokens_are_frozen()
    {
        Assert.Equal(["Off", "ChecksOnly"], Enum.GetValues<RandomnessMode>().Select(ReplayEvidence.Token));
        Assert.Equal("Talewright.Rulesets.Generic.D20SkillCheckRule", ReplayEvidence.RuleToken(new D20SkillCheckRule()));
        Assert.Equal("Talewright.Rulesets.Generic.ExperienceLevelingRule",
            ReplayEvidence.RuleToken(new ExperienceLevelingRule()));
        Assert.Null(ReplayEvidence.RuleToken(null));
        Assert.Equal(typeof(ExtensionModifier).FullName, ReplayEvidence.RuleToken(new ExtensionModifier()));
    }

    [Fact]
    public void Complete_timeline_with_checks_triggers_and_redo_has_frozen_evidence()
    {
        var history = RichTimeline(RichStory());

        Assert.Equal(1, history.Cursor);
        Assert.Contains(history.Events, gameEvent => gameEvent is SkillCheckResolved);
        Assert.Contains(history.Events, gameEvent => gameEvent is TriggerFired);
        var evidence = Convert.ToHexString(SaveFormat.Read(history.Save()).ReplayEvidence!);
        Assert.Equal("047AECE24A5AAF7F880D12B5E326BE7DC58F754B79DF278537DD2E40BD3340AB92", evidence);
    }

    private static StoryDefinition RichStory()
    {
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            ["story.talewright.yaml"] = """
                game: { id: evidence, title: Evidence, start: start, seed: 42, ruleset: rpg }
                characters:
                  player:
                    first-name: Mara
                    last-name: Burns
                    pronouns: she
                    stats: { dex: 14, athletics: 2 }
                    inventory: [rope]
                factions:
                  guild: { name: Guild, standing: 3 }
                items:
                  rope: { name: rope }
                  relic: { name: relic, modifiers: { wis: 2 } }
                vars: { gold: 10 }
                flags: [ready]
                triggers:
                  - id: rich
                    when: var:gold >= 12
                    do: set flag:ready
                    once: true
                """,
            ["main.tale"] = """
                === start
                ~ var:nickname = "Ace"
                * [Climb] skill-check athletics dc 12
                  success: { var:gold += 5; give player relic } -> top
                  failure: { player:hp -= 2; faction:guild:standing -= 1 } -> top
                * [Wait] -> top
                === top
                * [Rest] -> END
                """,
        }));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result.Story!;
    }

    private static StoryHistory RichTimeline(StoryDefinition story)
    {
        var history = new StoryHistory(story, 42);
        history.Choose(history.Current.Choices[0].Key);
        history.Choose(history.Current.Choices[0].Key);
        history.Back();
        history.Back();
        history.Forward();
        return history;
    }

    private sealed class ExtensionModifier : IStatModifier
    {
        public int GetModifier(IGameStateView state, EntityId character, StatId stat) => 0;
    }
}
