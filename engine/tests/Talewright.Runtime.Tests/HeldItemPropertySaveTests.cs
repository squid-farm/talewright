using Talewright.Core;
using Talewright.Core.Events;
using Talewright.Core.Identity;
using Talewright.Core.State;
using Talewright.Core.World;
using Talewright.Runtime.Saves;
using Talewright.Talemark.Compilation;

namespace Talewright.Runtime.Tests;

public sealed class HeldItemPropertySaveTests
{
    [Fact]
    public void Definition_overrides_drive_fixtures_and_future_copies_across_save_and_replay()
    {
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = """
                game: {id: fixture-test, title: Fixtures, start: start, talemark: 2}
                characters: {player: {first-name: Ada}}
                items:
                  sword: {name: sword, sharpness: 5}
                  mainframe: {name: mainframe, unlocked: false, status: locked}
                  fire-pit: {name: fire pit, fuel: 0, divisible: true}
                """,
            ["main.tale"] = """
                === start
                ~ give player sword
                ~ item:sword:sharpness = 8
                ~ give player sword
                ~ item:mainframe:unlocked = true
                ~ item:mainframe:status = "ready"
                ~ item:fire-pit:fuel = 1
                ~ item:fire-pit:fuel += 1 / 3
                ~ item:fire-pit:fuel -= 1 / 3
                ~ item:fire-pit:fuel += 1.5
                ~ item:fire-pit:fuel -= 0.5
                ~ var:chosen = item:sword
                {if item:mainframe:unlocked}
                {item:mainframe:status}: {item:fire-pit:fuel}, {item:sword:sharpness}, {var:chosen:sharpness}.
                {/if}
                * [Continue] (requires item:mainframe:unlocked and item:fire-pit:fuel == 2) -> after
                === after
                ~ take player sword 2
                Unheld: {player:inventory:sword:sharpness}.
                -> END
                """,
        }));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var story = result.Story!;
        var original = new StoryHistory(story, 42);
        AssertGroups(original.State, (1, 5), (1, 8));
        Assert.Contains(original.Events, gameEvent => gameEvent is ItemDefinitionPropertyChanged
            { Property: "fuel", NewValue: "4/3" });
        Assert.Contains("ready: 2, 8, 8.", original.Current.Document.ToPlainText());
        var loaded = StoryHistory.Restore(story, original.Save());
        AssertGroups(loaded.State, (1, 5), (1, 8));
        Assert.Contains("ready: 2, 8, 8.", loaded.Current.Document.ToPlainText());
        foreach (var history in new[] { original, loaded })
        {
            history.Choose(history.Current.Choices.Single().Key);
            Assert.Contains("Unheld: 8.", history.Current.Document.ToPlainText());
        }
        var replayed = StoryHistory.Restore(story, loaded.Save());
        Assert.Equal(new ItemPropertyValue.Number(8),
            replayed.State.GetItemDefinitionProperty(new ItemId("sword"), "sharpness"));
        Assert.Equal(new ItemPropertyValue.Number(8),
            replayed.State.GetItemProperty(EntityId.Player, new ItemId("sword"), "sharpness"));
    }

    [Fact]
    public void Divisible_tally_properties_and_fractional_quantity_survive_history_save_load_and_replay()
    {
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = """
                game: {id: divisible-water, title: Water, start: start, talemark: 2}
                characters: {player: {first-name: Ada}}
                items:
                  water: {name: water, divisible: true, contaminated: false, taste: clear}
                """,
            ["main.tale"] = """
                === start
                ~ give player water 1.5
                ~ player:inventory:water:contaminated = true
                ~ player:inventory:water:taste = "murky"
                ~ player:inventory:water:name = "murky water"
                ~ give player water 0.5
                * [Continue] -> next
                === next
                Ready.
                -> END
                """,
        }));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));

        var story = result.Story!;
        var original = new StoryHistory(story, 42);
        var bytes = original.Save();
        var restored = StoryHistory.Restore(story, bytes);
        var replayed = StoryHistory.Restore(story, restored.Save());

        foreach (var history in new[] { original, restored, replayed })
        {
            var group = Assert.Single(history.State.GetItemGroups(EntityId.Player, new ItemId("water")));
            Assert.Equal(ExactNumber.FromInteger(2), group.Quantity);
            Assert.Equal("murky water", group.Name);
            Assert.Equal(new ItemPropertyValue.Boolean(true), group.Properties["contaminated"]);
            Assert.Equal(new ItemPropertyValue.Text("murky"), group.Properties["taste"]);
        }
        Assert.Equal(original.Events, restored.Events);
        Assert.Equal(original.Events, replayed.Events);
    }

    [Fact]
    public void Item_variables_survive_save_load_replay_and_subsequent_crafting()
    {
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = """
                game: {id: crafting, title: Crafting, start: start, talemark: 2}
                characters:
                  player: {first-name: Ada}
                items:
                  iron-ore: {name: iron ore}
                  charcoal: {name: charcoal}
                  steel: {name: steel}
                """,
            ["main.tale"] = """
                === start
                ~ give player iron-ore; give player charcoal
                ~ var:first = item:iron-ore; var:second = item:charcoal
                -> forge
                === forge
                {if var:first == iron-ore}
                The ore glows.
                {/if}
                {if player has var:first and player has var:second}
                * [Combine {var:first} and {var:second}] { take player var:first; take player var:second; give player steel } -> after
                {/if}
                === after
                Your chosen ingredient was {var:first}.
                * [Finish] -> END
                """,
        }));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var story = result.Story!;
        var original = new StoryHistory(story, 42);
        Assert.Equal("The ore glows.", original.Current.Document.ToPlainText());
        var loaded = StoryHistory.Restore(story, original.Save());
        Assert.Equal("iron-ore", loaded.State.GetTextVariable(new VarId("first")));
        foreach (var history in new[] { original, loaded })
        {
            history.Choose(history.Current.Choices.Single().Key);
            Assert.Equal(0, history.State.GetItemCount(EntityId.Player, new ItemId("iron-ore")));
            Assert.Equal(0, history.State.GetItemCount(EntityId.Player, new ItemId("charcoal")));
            Assert.Equal(1, history.State.GetItemCount(EntityId.Player, new ItemId("steel")));
            Assert.Equal("[Lost: iron ore]\n\n[Lost: charcoal]\n\n[Gained: steel]\n\nYour chosen ingredient was iron ore.",
                history.Current.Document.ToPlainText());
        }
        var replayed = StoryHistory.Restore(story, loaded.Save());
        Assert.Equal(original.Current.Document.ToPlainText(), replayed.Current.Document.ToPlainText());
        Assert.Equal(original.Events, replayed.Events);
    }

    [Fact]
    public void Changed_groups_survive_history_replay_and_save_load()
    {
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = """
                game:
                  id: held-item-save
                  title: Held item save
                  start: start
                  talemark: 2
                characters:
                  player: { first-name: Ada }
                items:
                  sword: { name: sword, sharpness: 5 }
                """,
            ["main.tale"] = """
                === start
                ~ give player sword 3
                ~ player:inventory:sword:sharpness += 2
                ~ player:inventory:sword:sharpness += 2
                * [Take the sharpened sword] { take player sword } -> after
                === after
                Done.
                -> END
                """,
        }));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));

        var story = result.Story!;
        var sword = new ItemId("sword");
        var original = new StoryHistory(story, 42);
        AssertGroups(original.State, (1, 9), (2, 5));

        var loaded = StoryHistory.Restore(story, original.Save());
        AssertGroups(loaded.State, (1, 9), (2, 5));

        original.Choose(original.Current.Choices.Single().Key);
        loaded.Choose(loaded.Current.Choices.Single().Key);
        AssertGroups(original.State, (2, 5));
        AssertGroups(loaded.State, (2, 5));

        var replayed = StoryHistory.Restore(story, original.Save());
        AssertGroups(replayed.State, (2, 5));
        Assert.Equal(2, replayed.State.GetExactItemCount(EntityId.Player, sword).ToInt32RoundedAwayFromZero());
    }

    private static void AssertGroups(IGameStateView state, params (int Quantity, int Sharpness)[] expected)
    {
        var groups = state.GetItemGroups(EntityId.Player, new ItemId("sword"));
        Assert.Equal(expected.Length, groups.Count);
        for (var index = 0; index < expected.Length; index++)
        {
            Assert.Equal(ExactNumber.FromInteger(expected[index].Quantity), groups[index].Quantity);
            Assert.Equal(new ItemPropertyValue.Number(ExactNumber.FromInteger(expected[index].Sharpness)),
                groups[index].Properties["sharpness"]);
        }
    }
}
