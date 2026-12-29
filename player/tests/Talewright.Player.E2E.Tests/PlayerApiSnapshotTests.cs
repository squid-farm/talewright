using System.Text.Json;
using Talewright.Core;
using Talewright.Core.Events;
using Talewright.Core.Identity;
using Talewright.Core.Rulesets;
using Talewright.Core.State;
using Talewright.Core.World;
using Talewright.Narrative.Rendering;
using Talewright.Narrative.Templates;
using Talewright.Player.Api;
using Talewright.Runtime;
using Talewright.Testing;

namespace Talewright.Player.E2E.Tests;

public sealed class PlayerApiSnapshotTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public void Snapshot_contains_exact_state_inventory_character_and_frame_contracts()
    {
        var story = Fixture().Compile();
        var state = new EventLog(story.World, 42);
        var player = EntityId.Player;
        var coin = new ItemId("coin");
        var sword = new ItemId("sword");
        var resource = story.World.Ruleset.Stats.First(stat => stat.Category == StatCategory.Resource).Id;
        state.AppendRange(StateChanges.SetStat(state.State, player, resource, ExactNumber.FromFraction(3, 2)));
        state.AppendRange(StateChanges.GiveItem(state.State, player, coin, ExactNumber.FromFraction(1, 3)));
        state.AppendRange(StateChanges.SetItemDefinitionProperty(state.State, coin, "purity",
            new ItemPropertyValue.Number(ExactNumber.FromFraction(5, 2))));
        state.AppendRange(StateChanges.SetItemProperty(state.State, player, coin, "purity",
            new ItemPropertyValue.Number(ExactNumber.FromFraction(7, 2))));
        state.AppendRange(StateChanges.SetVariable(state.State, new VarId("amount"), ExactNumber.FromFraction(2, 3)));
        state.AppendRange(StateChanges.SetTextVariable(state.State, new VarId("weather"), "cloudy"));
        state.AppendRange(StateChanges.SetStanding(state.State, new FactionId("guild"), 24));
        state.AppendRange(StateChanges.SetFlag(state.State, new FlagId("ready"), true));
        state.Append(new SceneEntered(new SceneId("start")));
        state.Append(new SceneEntered(new SceneId("start")));
        state.Append(new SceneEntered(new SceneId("next")));

        var document = new RenderedDocument([
            new RenderedParagraph([
                new RenderedText("<script>literal</script>", TextStyle.Strong | TextStyle.Emphasis | TextStyle.Code),
                new RenderedLineBreak(),
                new RenderedBlankLineInline(),
                new RenderedMedia("art", "<img onerror=bad>")
                {
                    Style = TextStyle.Emphasis,
                    Accessibility = MediaAccessibility.Decorative,
                },
            ]),
            new RenderedBlankLine(),
            new RenderedSpeech(player, "Ada", new IReadOnlyList<RenderedInline>[]
            {
                [new RenderedText("Spoken text", TextStyle.None)],
                [new RenderedBlankLineInline()],
            }),
            new RenderedNote(NoteKind.Info, "A system note."),
        ]);
        var frame = new StoryFrame(new SceneId("start"), "Beginning", document,
            [new ChoiceView("go", [new RenderedText("Continue", TextStyle.None)])], IsEnded: false)
        {
            ContinuesPrevious = true,
            ClearsPrevious = false,
            Menu =
            [
                new ChoiceMenuEntry(1, "blocked", [new RenderedText("Not yet", TextStyle.None)], IsAvailable: false),
                new ChoiceMenuEntry(2, "go", [new RenderedText("Continue", TextStyle.None)], IsAvailable: true),
            ],
        };

        var snapshot = new PlayerApiSnapshotBuilder().Build(story, state.State, frame, revision: 7);
        var json = JsonSerializer.SerializeToElement(snapshot, JsonOptions);

        Assert.Equal("api-snapshot", json.GetProperty("meta").GetProperty("storyId").GetString());
        Assert.Equal("1.2.3", json.GetProperty("meta").GetProperty("storyVersion").GetString());
        Assert.Equal("next", json.GetProperty("meta").GetProperty("currentScene").GetString());
        Assert.Equal(7, json.GetProperty("meta").GetProperty("revision").GetInt32());
        Assert.False(json.GetProperty("meta").GetProperty("isEnded").GetBoolean());
        Assert.Equal(2, json.GetProperty("characters").GetArrayLength());

        var playerSnapshot = json.GetProperty("characters").EnumerateArray()
            .Single(character => character.GetProperty("id").GetString() == "player");
        var stat = playerSnapshot.GetProperty("stats").GetProperty(resource.Value);
        Assert.Equal("3/2", stat.GetProperty("base").GetProperty("exact").GetString());
        Assert.Equal(1.5, stat.GetProperty("base").GetProperty("number").GetDouble());
        Assert.Equal("Ada", playerSnapshot.GetProperty("firstName").GetString());
        Assert.Equal("she", playerSnapshot.GetProperty("pronouns").GetProperty("subject").GetString());

        var inventory = json.GetProperty("inventories").GetProperty("player");
        Assert.Equal(2, inventory.GetArrayLength());
        var heldCoin = inventory[0];
        Assert.Equal("coin", heldCoin.GetProperty("itemId").GetString());
        Assert.Equal("7/12", heldCoin.GetProperty("count").GetProperty("exact").GetString());
        Assert.Equal("credits", heldCoin.GetProperty("displayName").GetString());
        Assert.Equal("7/2", heldCoin.GetProperty("properties").GetProperty("purity")
            .GetProperty("value").GetProperty("exact").GetString());
        Assert.Equal("3", heldCoin.GetProperty("declaredProperties").GetProperty("purity")
            .GetProperty("value").GetProperty("exact").GetString());
        Assert.Equal("5/2", heldCoin.GetProperty("definitionOverrides").GetProperty("purity")
            .GetProperty("value").GetProperty("exact").GetString());
        Assert.False(heldCoin.GetProperty("metadata").GetProperty("stowable").GetBoolean());
        Assert.True(heldCoin.GetProperty("metadata").GetProperty("divisible").GetBoolean());
        Assert.True(heldCoin.GetProperty("metadata").GetProperty("uncountable").GetBoolean());
        Assert.Empty(json.GetProperty("inventories").GetProperty("guide").EnumerateArray());

        var storyState = json.GetProperty("state");
        Assert.True(storyState.GetProperty("flags").GetProperty("ready").GetBoolean());
        Assert.Equal("2/3", storyState.GetProperty("vars").GetProperty("amount").GetProperty("exact").GetString());
        Assert.Equal("cloudy", storyState.GetProperty("textVars").GetProperty("weather").GetString());
        Assert.False(storyState.GetProperty("textVars").TryGetProperty("chosen", out _));
        Assert.Equal("sword", storyState.GetProperty("itemVars").GetProperty("chosen")
            .GetProperty("item").GetString());
        Assert.Equal(24, storyState.GetProperty("factions").GetProperty("guild")
            .GetProperty("standing").GetInt32());
        Assert.Equal(JsonValueKind.Object,
            storyState.GetProperty("factions").GetProperty("guild").GetProperty("tier").ValueKind);
        Assert.Equal(2, storyState.GetProperty("sceneVisits").GetProperty("start").GetInt32());
        Assert.Equal(1, storyState.GetProperty("sceneVisits").GetProperty("next").GetInt32());

        var frameJson = json.GetProperty("frame");
        Assert.Equal("start", frameJson.GetProperty("scene").GetString());
        Assert.True(frameJson.GetProperty("continuesPrevious").GetBoolean());
        Assert.Equal(2, frameJson.GetProperty("menu").GetArrayLength());
        Assert.False(frameJson.GetProperty("menu")[0].GetProperty("isAvailable").GetBoolean());
        Assert.Equal("Not yet", frameJson.GetProperty("menu")[0].GetProperty("text").GetString());
        Assert.Equal(
            ["paragraph", "blankLine", "speech", "note"],
            frameJson.GetProperty("blocks").EnumerateArray()
                .Select(block => block.GetProperty("kind").GetString()!).ToArray());
        Assert.Equal(
            ["text", "lineBreak", "blankLine", "media"],
            frameJson.GetProperty("blocks")[0].GetProperty("inlines").EnumerateArray()
                .Select(inline => inline.GetProperty("kind").GetString()!).ToArray());
        Assert.Equal("blankLine", frameJson.GetProperty("blocks")[2].GetProperty("paragraphs")[1][0]
            .GetProperty("kind").GetString());
        Assert.Contains(new VarId("chosen"), story.ItemVariables);
    }

    [Fact]
    public void Snapshot_allows_a_null_frame_when_no_story_is_mounted()
    {
        var story = Fixture().Compile();
        var state = new EventLog(story.World, 42);

        var json = JsonSerializer.SerializeToElement(
            new PlayerApiSnapshotBuilder().Build(story, state.State, frame: null, revision: 0), JsonOptions);

        Assert.Equal(JsonValueKind.Null, json.GetProperty("frame").ValueKind);
        Assert.Equal("api-snapshot", json.GetProperty("meta").GetProperty("storyId").GetString());
    }

    private static StoryFixture Fixture() => new("api-snapshot", """
        game: { id: api-snapshot, title: API Snapshot, version: "1.2.3", start: start, talemark: 2, ruleset: rpg }
        characters:
          player: { first-name: Ada, pronouns: she, inventory: { coin: .25, sword: 2 } }
          guide: { first-name: Bea }
        items:
          coin: { name: credits, divisible: true, stowable: false, uncountable: true, purity: 3 }
          sword: { name: sword, sharpness: 5 }
        factions:
          guild: { name: Guild, standing: 0 }
        flags: { ready: false }
        vars: { amount: .5, weather: "clear", chosen: item:sword }
        """, """
        === start
        Beginning.
        * [Restricted] (requires false, shown "Not yet") -> ending
        * [Continue] -> next
        === next
        The next passage.
        * [Finish] -> ending
        === ending
        The end.
        -> END
        """);
}
