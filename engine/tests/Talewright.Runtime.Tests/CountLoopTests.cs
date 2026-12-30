using Talewright.Core.Events;
using Talewright.Core.Identity;
using Talewright.Core.State;
using Talewright.Rules.Diagnostics;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Model;

namespace Talewright.Runtime.Tests;

public sealed class CountLoopTests
{
    private const string Manifest = """
        game:
          id: counted-loops
          title: Counted loops
          start: start
          talemark: 2
          randomness: off
        characters:
          player: {first-name: Ada}
        vars:
          count: 3
          passes: 0
        """;

    private static StoryDefinition Compile(string tale, string? manifest = null)
    {
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = manifest ?? Manifest,
            ["main.tale"] = tale,
        }));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result.Story!;
    }

    private static string Loop(string count, string body) =>
        $"=== start\n{{for {count}}}\n{body}\n{{/for}}\nAfter.\n-> END";

    [Theory]
    [InlineData("3", 3)]
    [InlineData("0", 0)]
    [InlineData("-1", 0)]
    [InlineData("10000", 10000)]
    public void Counted_loop_runs_the_expected_number_of_passes(string count, int expected)
    {
        var story = Compile(Loop(count, "Pass.\n~ var:passes += 1"));
        var history = new StoryHistory(story, 42);

        Assert.Equal(expected, history.State.GetVariable(new VarId("passes")));
        Assert.Equal(expected, history.Current.Document.Blocks.Count(block => block.ToPlainText() == "Pass."));
        Assert.Equal("After.", history.Current.Document.Blocks[^1].ToPlainText());
    }

    [Fact]
    public void Count_is_evaluated_once_even_when_the_body_changes_it()
    {
        var story = Compile(Loop("var:count", "Pass.\n~ var:count -= 1; var:passes += 1"));
        var history = new StoryHistory(story, 42);

        Assert.Equal(3, history.State.GetVariable(new VarId("passes")));
        Assert.Equal(0, history.State.GetVariable(new VarId("count")));
        Assert.Equal(3, history.Current.Document.Blocks.Count(block => block.ToPlainText() == "Pass."));
    }

    [Fact]
    public void Named_passes_are_numbers_and_preview_walks_the_first_pass()
    {
        var story = Compile(Loop("round in 3", """
            Round {round}.
            {if round == 3}
            The bell rings.
            {/if}
            """));
        var history = new StoryHistory(story, 42);
        Assert.Equal(["Round 1.", "Round 2.", "Round 3.", "The bell rings.", "After."],
            history.Current.Document.Blocks.Select(block => block.ToPlainText()));

        var preview = ScenePreview.Build(story, story.Start, history.State);
        Assert.Equal(["Repeats 3 times.", "Round 1.", "After."],
            preview.Document.Blocks.Select(block => block.ToPlainText()));
    }

    [Fact]
    public void Named_count_is_snapshotted_and_each_loop_restarts_at_one()
    {
        var story = Compile("""
            === start
            {for round in var:count + 1}
            ~ var:last-round = round; var:count -= round * 2
            {/for}
            {for round in 0}
            ~ var:passes += round
            {/for}
            {for round in 10}
            ~ var:passes += round
            {if round == 2}
            -> next
            {/if}
            {/for}
            Unreachable.
            -> END

            === next
            Previous final pass: {var:last-round}.
            -> END
            """);
        var history = new StoryHistory(story, 42);
        Assert.Equal(4, history.State.GetVariable(new VarId("last-round")));
        Assert.Equal(-17, history.State.GetVariable(new VarId("count")));
        Assert.Equal(3, history.State.GetVariable(new VarId("passes")));
        Assert.Equal("Previous final pass: 4.", history.Current.Document.Blocks.Single().ToPlainText());
    }

    [Fact]
    public void Counted_loop_can_run_five_thousand_passes()
    {
        var story = Compile(Loop("5000", "Pass."));
        var history = new StoryHistory(story, 42);

        Assert.Equal(5000, history.Current.Document.Blocks.Count(block => block.ToPlainText() == "Pass."));
    }

    [Fact]
    public void Preview_shows_count_expression_and_walks_the_body_once()
    {
        var story = Compile(Loop("var:count + 1", "Pass."));
        var history = new StoryHistory(story, 42);
        var preview = ScenePreview.Build(story, story.Start, history.State);

        Assert.Contains("Repeats var:count + 1 times.",
            preview.Document.Blocks.Select(block => block.ToPlainText()));
        Assert.Equal(1, preview.Document.Blocks.Count(block => block.ToPlainText() == "Pass."));
    }

    [Fact]
    public void Divert_stops_a_counted_loop_and_the_following_passes()
    {
        var story = Compile("""
            === start
            {for 10}
            ~ var:passes += 1
            {if var:passes == 2}
            -> next
            {/if}
            {/for}
            -> END

            === next
            Arrived.
            -> END
            """);
        var history = new StoryHistory(story, 42);

        Assert.Equal(2, history.State.GetVariable(new VarId("passes")));
        Assert.Equal("Arrived.", history.Current.Document.Blocks.Single().ToPlainText());
    }

    [Theory]
    [InlineData("var:count / 2")]
    [InlineData("var:count * 10000 + 0.5")]
    public void Invalid_computed_count_skips_body_and_is_recorded_for_author_inspection(string count)
    {
        var story = Compile(Loop(count, "Pass."));
        var author = AuthorSession.Create(story, story.Start, true, seed: 42);
        var decision = Assert.Single(author.Inspect().FindDecisions(kind: DecisionKind.Loop));

        Assert.Equal(DecisionOutcome.NotEvaluated, decision.Outcome);
        Assert.Equal(DecisionReason.InvalidLoopCount, decision.Reason);
        Assert.NotNull(author.Inspect().SourceFor(decision));
        Assert.DoesNotContain(author.Current.Document.Blocks, block => block.ToPlainText() == "Pass.");
        Assert.Equal("After.", author.Current.Document.Blocks.Single().ToPlainText());
    }

    [Theory]
    [InlineData("var:count + 9998")]
    [InlineData("var:count * 1000000000")]
    [InlineData("round in var:count * 1000000000")]
    public void Oversized_whole_count_caps_passes_and_records_the_limit(string count)
    {
        var story = Compile(Loop(count, "Pass.\n~ var:passes += 1"));
        var author = AuthorSession.Create(story, story.Start, true, seed: 42);
        var inspection = author.Inspect();
        var decision = Assert.Single(inspection.FindDecisions(kind: DecisionKind.Loop));

        Assert.Equal(DecisionOutcome.Evaluated, decision.Outcome);
        Assert.Equal(DecisionReason.LoopPassLimit, decision.Reason);
        Assert.Equal(10000, decision.Limit);
        Assert.NotNull(inspection.SourceFor(decision));
        Assert.Equal(10000, author.State.GetVariable(new VarId("passes")));
        Assert.Equal(10000, author.Current.Document.Blocks.Count(block => block.ToPlainText() == "Pass."));
        Assert.Equal("After.", author.Current.Document.Blocks[^1].ToPlainText());
    }

    [Fact]
    public void Capped_loop_replays_the_same_passes_and_events()
    {
        var story = Compile("""
            === start
            Start.
            * [Repeat] -> repeat

            === repeat
            {for var:count * 1000000000}
            ~ var:passes += 1
            {/for}
            Passes: {var:passes}.
            * [Finish] -> END
            """);
        var history = new StoryHistory(story, 42);
        history.Choose(history.Current.Choices.Single().Key);
        var save = history.Save();
        var restored = StoryHistory.Restore(story, save);

        Assert.Equal(10000, restored.State.GetVariable(new VarId("passes")));
        Assert.Equal(history.Current.Document.ToPlainText(), restored.Current.Document.ToPlainText());
        Assert.Equal(history.Events, restored.Events);
        Assert.Equal(save, restored.Save());
    }

    [Fact]
    public void Counted_loop_save_load_and_author_redisplay_are_stable()
    {
        var tale = Loop("var:count", "Pass.\n~ var:passes += 1")
            .Replace("\n-> END", "\n* [Finish] -> END", StringComparison.Ordinal);
        var story = Compile(tale);
        var history = new StoryHistory(story, 42);
        var save = history.Save();
        var restored = StoryHistory.Restore(story, save);

        Assert.Equal(history.Current.Document.ToPlainText(), restored.Current.Document.ToPlainText());
        Assert.Equal(history.Events, restored.Events);
        Assert.Equal(history.Save(), restored.Save());

        var author = AuthorSession.Create(story, story.Start, true, seed: 42);
        var authorText = author.Current.Document.ToPlainText();
        var authorEvents = author.Events.ToArray();
        author.Edit(new AuthorSetup());

        Assert.Equal(authorText, author.Current.Document.ToPlainText());
        Assert.Equal(authorEvents, author.Events);
    }

    [Fact]
    public void Named_pass_numbers_reproduce_on_load_and_redisplay()
    {
        var story = Compile(Loop("round in var:count", "Round {round}.\n~ var:passes += round")
            .Replace("-> END", "* [Finish] -> END", StringComparison.Ordinal));
        var history = new StoryHistory(story, 42);
        var save = history.Save();
        var restored = StoryHistory.Restore(story, save);

        Assert.Equal(["Round 1.", "Round 2.", "Round 3.", "After."],
            restored.Current.Document.Blocks.Select(block => block.ToPlainText()));
        Assert.Equal(6, restored.State.GetVariable(new VarId("passes")));
        Assert.Equal(history.Events, restored.Events);
        Assert.Equal(save, restored.Save());

        var author = AuthorSession.Create(story, story.Start, true, seed: 42);
        var before = author.Events.ToArray();
        author.Edit(new AuthorSetup());
        Assert.Equal(history.Current.Document.ToPlainText(), author.Current.Document.ToPlainText());
        Assert.Equal(before, author.Events);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Each_counted_loop_pass_resolves_its_own_skill_check_and_replays_identically(bool named)
    {
        const string manifest = """
            game: {id: counted-checks, title: Counted checks, start: start, talemark: 2,
              randomness: checks-only, ruleset: {
                base: rpg,
                stats: [
                  {id: finesse, name: Finesse, category: skill, governing-attribute: dex},
                  {id: defense, name: Defense, category: skill, governing-attribute: dex},
                  {id: attack, name: Attack, category: custom, min: 0, max: 10, default: 5}
                ]
              }}
            characters:
              player: {first-name: Ada, stats: {dex: 10, finesse: 0, attack: 5}}
              enemy: {first-name: Goblin, stats: {dex: 10, defense: 0, hp: 20}}
            vars: {attack-roll: 0}
            """;
        const string tale = """
            === start
            ~ var:attack-roll = skill-check player finesse
            {for 10}
              {if not skill-check enemy defense dc var:attack-roll, hidden}
                ~ enemy:hp -= player:attack - (player:attack * enemy:defense)
              {/if}
            {/for}
            -> END
            """;
        var story = Compile(named ? tale
            .Replace("{for 10}", "{for round in 10}", StringComparison.Ordinal)
            .Replace("dc var:attack-roll", "dc var:attack-roll + round", StringComparison.Ordinal)
            : tale, manifest);
        var history = new StoryHistory(story, 42);
        var checks = history.Events.OfType<SkillCheckResolved>()
            .Where(check => check.Skill == new StatId("defense")).ToArray();

        Assert.Equal(10, checks.Length);
        Assert.Equal(Enumerable.Range(0, 10).Select(pass => $"[{pass}]"), checks.Select(check => check.LoopPass));
        if (named)
        {
            var unnamed = new StoryHistory(Compile(tale, manifest), 42);
            Assert.Equal(unnamed.Events.OfType<DiceRolled>(), history.Events.OfType<DiceRolled>());
            var attackRoll = history.Events.OfType<SkillCheckResolved>().First().Total;
            Assert.Equal(Enumerable.Range(1, 10).Select(pass => (int?)(attackRoll + pass)),
                checks.Select(check => check.Difficulty));
        }
        Assert.Equal(11, history.Events.OfType<DiceRolled>().Count());
        var restored = StoryHistory.Restore(story, history.Save());
        Assert.Equal(checks, restored.Events.OfType<SkillCheckResolved>()
            .Where(check => check.Skill == new StatId("defense")));
        Assert.Equal(11, restored.Events.OfType<DiceRolled>().Count());
        Assert.Equal(history.Current.Document.ToPlainText(), restored.Current.Document.ToPlainText());
    }
}
