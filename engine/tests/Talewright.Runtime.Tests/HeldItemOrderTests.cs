using Talewright.Core.Identity;
using Talewright.Core.State;
using Talewright.Talemark.Compilation;

namespace Talewright.Runtime.Tests;

public sealed class HeldItemOrderTests
{
    [Fact]
    public void Player_save_replay_and_checkpoint_preserve_held_item_order()
    {
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = """
                game: {id: order, title: Order, start: start}
                characters: {player: {first-name: Ada}}
                items:
                  rope: {name: rope, quality: 10}
                  apple: Apple
                  water: {name: water, divisible: true}
                """,
            ["main.tale"] = """
                === start
                ~ give player water 0.5
                ~ give player apple
                ~ give player rope 2
                ~ player:inventory:rope:quality = 5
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
        var replay = StoryHistory.Restore(story, bytes);
        var checkpoint = StoryHistory.RestoreFromCheckpoint(story, bytes);

        static string[] Held(IGameStateView state) =>
            state.GetHeldItems(EntityId.Player).Select(reference => reference.Encode()).ToArray();

        Assert.Null(replay.Continuation);
        Assert.NotNull(checkpoint.Continuation);
        Assert.Equal(new[] { "rope", "rope", "apple", "water" },
            original.State.GetHeldItems(EntityId.Player).Select(reference => reference.Item.Value));
        Assert.Equal(Held(original.State), Held(replay.State));
        Assert.Equal(Held(original.State), Held(checkpoint.State));
    }
}
