using System.Security.Cryptography;
using System.Text;
using Talewright.Core.Events;
using Talewright.Core.Identity;
using Talewright.Core.State;
using Talewright.Runtime.Saves;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Model;

namespace Talewright.Runtime.Tests;

public sealed class InventoryLoopChoiceTests
{
    private const string ItemManifest = """
        game: {id: loop-choices, title: Loop choices, start: start, talemark: 2, randomness: off}
        characters: {player: {first-name: Ada}}
        items:
          sword: {name: sword, sharpness: 5}
          potion: {name: potion}
        vars: {chosen: item:sword}
        """;

    private static StoryDefinition Compile(string tale, string? manifest = null)
    {
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = manifest ?? ItemManifest,
            ["main.tale"] = tale,
        }));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result.Story!;
    }

    [Fact]
    public void Loop_choices_use_group_keys_and_keep_the_pass_for_effects_preview_and_replay()
    {
        var story = Compile("""
            === start
            ~ give player sword 2; give player potion
            ~ player:inventory:sword:sharpness = 6
            {for held in player:inventory}
            * [Choose {held#a}] {var:chosen = held; take player sword} -> picked
            {/for}
            * [Never mind] -> END
            === picked
            Chosen sharpness: {var:chosen:sharpness}.
            * [Finish] -> END
            """);
        var history = new StoryHistory(story, 42);
        var expectedMenu = new[]
        {
            "c0:sword:0:Choose a sword",
            "c0:sword:1:Choose a sword",
            "c0:potion:0:Choose a potion",
            "c1:Never mind",
        };

        Assert.Equal(expectedMenu, history.Current.Menu.Select(choice => $"{choice.Key}:{choice.Text}"));
        var preview = ScenePreview.Build(story, story.Start, history.State);
        Assert.Equal(expectedMenu, preview.Choices.Select(choice => $"{choice.Key}:{choice.Text}"));

        var expectedItem = history.State.GetHeldItems(EntityId.Player)[1].Encode();
        var offeredRestore = StoryHistory.Restore(story, history.Save());
        Assert.Equal(expectedMenu, offeredRestore.Current.Menu.Select(choice => $"{choice.Key}:{choice.Text}"));
        history.Choose("c0:sword:1");

        Assert.Equal(expectedItem, history.State.GetTextVariable(new VarId("chosen")));
        Assert.Contains("Chosen sharpness: 5.", history.Current.Document.ToPlainText());
        var restored = StoryHistory.Restore(story, history.Save());
        Assert.Equal(history.Events, restored.Events);
        Assert.Equal(history.Current.Document.ToPlainText(), restored.Current.Document.ToPlainText());
        Assert.Equal(history.Save(), restored.Save());

        history.Choose("c0");
        history.Back();
        history.Back();
        var cursorRestore = StoryHistory.Restore(story, history.Save());
        cursorRestore.Choose("c0:sword:1");

        Assert.Equal(expectedItem, cursorRestore.State.GetTextVariable(new VarId("chosen")));
        Assert.Contains("Chosen sharpness: 5.", cursorRestore.Current.Document.ToPlainText());
    }

    [Fact]
    public void Choice_requirements_and_shown_text_bind_to_each_loop_pass()
    {
        var story = Compile("""
            === start
            ~ give player sword 2
            ~ player:inventory:sword:sharpness = 6
            {for held in player:inventory}
            * [Use {held#a}] (requires held:sharpness > 5, shown "Need {held:sharpness}") -> END
            {/for}
            * [Never mind] -> END
            """);
        var frame = new StoryHistory(story, 42).Current;
        var author = AuthorSession.Create(story, story.Start, true, seed: 42);
        var choiceDecisions = author.Decisions
            .Where(decision => decision.Kind == Talewright.Rules.Diagnostics.DecisionKind.Choice
                && decision.Subject.StartsWith("c0:", StringComparison.Ordinal))
            .ToArray();

        Assert.Equal(
            [
                ("c0:sword:0", "Use a sword", true),
                ("c0:sword:1", "Need 5", false),
                ("c1", "Never mind", true),
            ],
            frame.Menu.Select(choice => (choice.Key, choice.Text, choice.IsAvailable)));
        Assert.Equal(["c0:sword:0", "c0:sword:1"], choiceDecisions.Select(decision => decision.Subject));
        Assert.All(choiceDecisions, decision => Assert.NotNull(author.Inspect().SourceFor(decision)));
    }

    [Fact]
    public void A_choice_skill_check_uses_the_selected_loop_pass_and_replays()
    {
        const string manifest = """
            game: {id: loop-choice-check, title: Loop choice check, start: start, talemark: 2,
              randomness: checks-only, ruleset: {
                base: rpg,
                stats: [
                  {id: finesse, name: Finesse, category: skill, governing-attribute: dex}
                ]
              }}
            characters: {player: {first-name: Ada, stats: {dex: 10, finesse: 0}}}
            items: {sword: {name: sword, sharpness: 5}}
            """;
        var story = Compile("""
            === start
            ~ give player sword 2
            ~ player:inventory:sword:sharpness = 6
            {for held in player:inventory}
            * [Try with {held#a}] skill-check player finesse dc 1
              success: -> success
              failure: -> failure
            {/for}
            * [Never mind] -> END
            === success
            Success.
            -> END
            === failure
            Failure.
            -> END
            """, manifest);
        var history = new StoryHistory(story, 42);

        history.Choose("c0:sword:1");

        var check = Assert.Single(history.Events.OfType<SkillCheckResolved>());
        Assert.Equal("[1]", check.LoopPass);
        var restored = StoryHistory.Restore(story, history.Save());
        Assert.Equal(check, Assert.Single(restored.Events.OfType<SkillCheckResolved>()));
        Assert.Equal(history.Current.Document.ToPlainText(), restored.Current.Document.ToPlainText());
    }

    [Fact]
    public void Empty_inventory_offers_only_the_fallback_choice()
    {
        const string manifest = """
            game: {id: loop-empty, title: Empty loop, start: start, talemark: 2}
            characters: {player: {first-name: Ada}}
            items: {sword: {name: sword}}
            """;
        var story = Compile("""
            === start
            {for held in player:inventory}
            * [{held}] -> picked
            {/for}
            * [Never mind] -> END
            === picked
            Picked.
            -> END
            """, manifest);
        var frame = new StoryHistory(story, 42).Current;

        Assert.Equal("c1", Assert.Single(frame.Choices).Key);
        Assert.Equal("Never mind", frame.Choices[0].Text);
    }

    [Fact]
    public void Loop_choice_key_hashes_long_keys_without_exceeding_the_save_limit()
    {
        const string choiceKey = "c3";
        var itemId = new string('s', SaveFormat.MaxChoiceKeyLength);
        var longKey = $"{choiceKey}:{itemId}:12";
        var expectedHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(longKey)).AsSpan(0, 8))
            .ToLowerInvariant();

        var key = LoopChoiceKey.For(choiceKey, itemId, 12);

        Assert.Equal($"{choiceKey}:h{expectedHash}", key);
        Assert.True(key.Length <= SaveFormat.MaxChoiceKeyLength);
        Assert.Equal("c3:sword:1", LoopChoiceKey.For("c3", "sword", 1));
    }
}
