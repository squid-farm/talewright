using Talewright.Core;
using Talewright.Core.Events;
using Talewright.Core.Identity;
using Talewright.Core.State;
using Talewright.Core.World;
using Talewright.Narrative.Rendering;
using Talewright.Rules.Diagnostics;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Model;

namespace Talewright.Runtime.Tests;

public sealed class LoopStepTests
{
    private const string Manifest = """
        game:
          id: loops
          title: Loops
          start: start
          talemark: 2
          randomness: off
        characters:
          player:
            first-name: Ada
        items:
          rope: {name: rope}
          apple: {name: apple}
          potion: {name: potion}
          sword: {name: sword, sharpness: 5}
          water: {name: water, divisible: true}
        vars:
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

    private static StoryDefinition WrapInLoop(StoryDefinition story, int bodyStart, int bodyLength,
        EntityId? character = null)
    {
        var scene = story.GetScene(story.Start);
        var body = scene.Steps.Skip(bodyStart).Take(bodyLength).ToArray();
        var loop = new LoopStep("loop", body[0].Source, new InventoryLoopSource(character ?? EntityId.Player),
            null, body);
        var steps = scene.Steps.Take(bodyStart).Append(loop)
            .Concat(scene.Steps.Skip(bodyStart + bodyLength)).ToArray();
        var scenes = story.Scenes.Select(candidate => candidate.Id == story.Start
            ? new SceneDefinition
            {
                Id = candidate.Id,
                TalemarkVersion = candidate.TalemarkVersion,
                Title = candidate.Title,
                ChoiceLabel = candidate.ChoiceLabel,
                ContinuesPrevious = candidate.ContinuesPrevious,
                ClearsPrevious = candidate.ClearsPrevious,
                Requires = candidate.Requires,
                Shown = candidate.Shown,
                Tags = candidate.Tags,
                Priority = candidate.Priority,
                Once = candidate.Once,
                Hub = candidate.Hub,
                HubLimit = candidate.HubLimit,
                HubEffects = candidate.HubEffects,
                Steps = steps,
            }
            : candidate).ToArray();
        return new StoryDefinition
        {
            Id = story.Id,
            Title = story.Title,
            Version = story.Version,
            TalemarkVersion = story.TalemarkVersion,
            ContentFingerprint = story.ContentFingerprint,
            ReplayCompatibilityId = story.ReplayCompatibilityId,
            UndoEnabled = story.UndoEnabled,
            AutosaveEnabled = story.AutosaveEnabled,
            CharacterSheet = story.CharacterSheet,
            Creation = story.Creation,
            Start = story.Start,
            Randomness = story.Randomness,
            Seed = story.Seed,
            World = story.World,
            Scenes = scenes,
            Triggers = story.Triggers,
            TriggerSources = story.TriggerSources,
            Predicates = story.Predicates,
            Modifiers = story.Modifiers,
            UsesCustomInterpolatedModifiers = story.UsesCustomInterpolatedModifiers,
        };
    }

    private static string[] LoopBodyText(StoryFrame frame) =>
        frame.Document.Blocks.Select(block => block.ToPlainText()).Where(text => text == "Pass.").ToArray();

    [Fact]
    public void Compiled_inventory_loop_replays_and_restores_the_same_frame()
    {
        const string manifest = """
            game: {id: loops, title: Loops, start: start, talemark: 2, randomness: off}
            characters: {player: {first-name: Ada}}
            items:
              sword: {name: sword, sharpness: 5}
              water: {name: water, divisible: true}
            """;
        var story = Compile("""
            === start
            ~ give player sword 2; give player water 1.5
            ~ player:inventory:sword:sharpness = 6
            {for gear in player:inventory}
            Pass.
            {/for}
            -> END
            """, manifest);

        var loop = Assert.IsType<LoopStep>(Assert.Single(story.GetScene(story.Start).Steps
            .OfType<LoopStep>()));
        Assert.Equal("gear", loop.Name);
        Assert.Equal(new InventoryLoopSource(EntityId.Player), loop.Collection);

        var history = new StoryHistory(story, 42);
        var frame = history.Current;
        Assert.Equal(3, LoopBodyText(frame).Length);

        var restored = StoryHistory.Restore(story, history.Save());
        Assert.Equal(frame.Document.ToPlainText(), restored.Current.Document.ToPlainText());
        Assert.Equal(history.Events, restored.Events);
        Assert.Equal(history.Save(), restored.Save());
    }

    [Fact]
    public void Loop_names_render_with_item_grammar_in_play_and_preview()
    {
        const string manifest = """
            game: {id: camp, title: Camp, start: start}
            characters:
              player: {first-name: Ada, inventory: {rope: 1, socks: 2, armor: 1}}
            items:
              rope: {name: coil of rope}
              socks: {name: socks, name-agreement: plural, wet: true}
              armor: {name: armor, uncountable: true}
            """;
        var story = Compile("""
            === start
            ~ player:inventory:socks:name = "camp gear"
            {for gear in player:inventory}
            You lay out {gear#a}{if gear:wet}, still dripping{/if}. {gear#one-many("{gear:name} is ready", "{gear:name} are ready")}.
            {/for}
            * [Finish] -> END
            """, manifest);
        var history = new StoryHistory(story, 42);
        string[] expected =
        [
            "You lay out a coil of rope. coil of rope is ready.",
            "You lay out some camp gear, still dripping. camp gear are ready.",
            "You lay out some socks, still dripping. socks are ready.",
            "You lay out some armor. armor is ready.",
        ];

        Assert.Equal(expected, history.Current.Document.Blocks.Select(block => block.ToPlainText()));
        var preview = ScenePreview.Build(story, story.Start, history.State);
        Assert.Equal(expected, preview.Document.Blocks.Select(block => block.ToPlainText()));
    }

    [Fact]
    public void Inventory_loop_goes_through_an_npc_inventory_in_play_and_preview()
    {
        const string manifest = """
            game: {id: camp, title: Camp, start: start, talemark: 2}
            characters:
              player: {first-name: Ada, inventory: {rope: 1}}
              guide: {first-name: Robin, inventory: {apple: 1, sword: 1}}
            items: {rope: {name: rope}, apple: {name: apple}, sword: {name: sword}}
            """;
        var story = Compile("""
            === start
            {for gear in guide:inventory}
            Robin hands over {gear#a}.
            ~ give player gear; take guide gear
            {/for}
            * [Finish] -> END
            """, manifest);
        string[] expected = ["Robin hands over an apple.", "Robin hands over a sword."];

        var preview = ScenePreview.Build(story, story.Start, new EventLog(story.World, 42).State);
        var history = new StoryHistory(story, 42);

        Assert.Equal(expected, history.Current.Document.Blocks.OfType<RenderedParagraph>()
            .Select(block => block.ToPlainText()));
        Assert.Equal(expected, preview.Document.Blocks.Select(block => block.ToPlainText()));
        Assert.Empty(((IGameStateView)history.State).GetHeldItems(new EntityId("guide")));
        Assert.Equal(["rope", "apple", "sword"],
            ((IGameStateView)history.State).GetHeldItems(EntityId.Player).Select(item => item.Item.Value));
    }

    [Fact]
    public void Partial_inside_inventory_loop_uses_explicit_item_variable()
    {
        var story = Compile("""
            === start
            ~ give player rope; give player apple
            {for gear in player:inventory}
            ~ var:current = gear
            {partial pack}
            {/for}
            * [Finish] -> END

            === pack
            @partial
            Packed {var:current#a}.
            ~ take player var:current
            """);
        var history = new StoryHistory(story, 42);

        Assert.Equal(["Packed a rope.", "Packed an apple."],
            history.Current.Document.Blocks.OfType<RenderedParagraph>().Select(block => block.ToPlainText()));
        Assert.Empty(history.State.GetItemGroups(EntityId.Player, new ItemId("rope")));
        Assert.Empty(history.State.GetItemGroups(EntityId.Player, new ItemId("apple")));
    }

    [Fact]
    public void Loop_keeps_group_references_by_value_through_effects_redisplay_and_save()
    {
        const string manifest = """
            game: {id: camp, title: Camp, start: start, randomness: off}
            characters:
              player: {first-name: Ada, inventory: {sword: 2, apple: 1, water: 1.5}}
            items:
              sword: {name: sword, uses: 5}
              apple: {name: apple}
              water: {name: water, divisible: true}
            """;
        var story = Compile("""
            === start
            ~ player:inventory:sword:uses = 8
            {for gear in player:inventory}
            {if player has gear}
            {gear}: {player:inventory:gear:count}.
            ~ var:chosen = gear
            {/if}
            {if gear == sword}
            ~ gear:uses -= 1
            Old uses: {gear:uses}.
            {/if}
            {if gear == apple}
            ~ give player gear; take player gear 2
            Still held: {player:inventory:gear:count}.
            {/if}
            {if gear == water}
            ~ take player gear 0.5
            Still held: {player:inventory:gear:count}.
            {/if}
            {/for}
            Last: {var:chosen}.
            * [Finish] -> END
            """, manifest);
        var history = new StoryHistory(story, 42);
        var frame = history.Current.Document.ToPlainText();
        Assert.Equal(
            ["sword: 1.", "Old uses: 0.", "sword: 1.", "Old uses: 0.", "apple: 1.", "Still held: 0.",
                "water: 1.5.", "Still held: 1.", "Last: water."],
            history.Current.Document.Blocks.OfType<RenderedParagraph>().Select(block => block.ToPlainText()));
        var groups = history.State.GetItemGroups(EntityId.Player, new ItemId("sword"));
        Assert.Equal([4, 7], groups.Select(group => Assert.IsType<ItemPropertyValue.Number>(group.Properties["uses"])
            .Value.ToInt32RoundedAwayFromZero()));
        var water = Assert.Single(history.State.GetItemGroups(EntityId.Player, new ItemId("water")));
        Assert.Equal(ExactNumber.One, water.Quantity);
        Assert.Equal(ItemReference.ForGroup(EntityId.Player, new ItemId("water"), water).Encode(),
            history.State.GetTextVariable(new VarId("chosen")));

        var save = history.Save();
        var restored = StoryHistory.Restore(story, save);
        Assert.Equal(frame, restored.Current.Document.ToPlainText());
        Assert.Equal(history.Events.SelectMany(ReplayEvidence.EventInput), restored.Events.SelectMany(ReplayEvidence.EventInput));
        Assert.Equal(frame, StoryHistory.RestoreFromCheckpoint(story, save).Current.Document.ToPlainText());

        var author = AuthorSession.Create(story, story.Start, seed: 42);
        var events = author.Events.SelectMany(ReplayEvidence.EventInput).ToArray();
        author.Edit(new AuthorSetup());
        Assert.Equal(frame, author.Current.Document.ToPlainText());
        Assert.Equal(events, author.Events.SelectMany(ReplayEvidence.EventInput));
    }

    [Fact]
    public void Both_skill_check_forms_read_the_current_loop_item()
    {
        const string manifest = """
            game: {id: camp, title: Camp, start: start, randomness: off, ruleset: rpg}
            characters:
              player: {first-name: Ada, inventory: [rope, apple]}
            items:
              rope: {name: rope, difficulty: 4}
              apple: {name: apple, difficulty: 8}
            """;
        var story = Compile("""
            === start
            {for gear in player:inventory}
            ::: skill-check athletics dc gear:difficulty
            success:
            failure:
            :::
            {if skill-check athletics dc gear:difficulty + 1}
            Ready.
            {/if}
            {/for}
            * [Finish] -> END
            """, manifest);
        var history = new StoryHistory(story, 42);

        Assert.Equal([4, 5, 8, 9], history.Events.OfType<SkillCheckResolved>().Select(check => check.Difficulty));
    }

    [Fact]
    public void Loop_runs_once_per_held_item_and_leaves_outside_step_ids_unchanged()
    {
        const string manifest = """
            game: {id: loops, title: Loops, start: start, talemark: 2, randomness: off}
            characters:
              player: {first-name: Ada, inventory: {rope: 1, apple: 1, sword: 1}}
            items:
              rope: {name: rope}
              apple: {name: apple}
              sword: {name: sword}
            vars: {passes: 0}
            """;
        var compiled = Compile("""
            === start
            Pass.
            ~ var:passes += 1
            After.
            * [Finish] -> END
            """, manifest);
        var story = WrapInLoop(compiled, 0, 2);

        var session = new StorySession(story);
        var frame = session.Start();

        Assert.Equal(3, LoopBodyText(frame).Length);
        Assert.Equal("After.", frame.Document.Blocks[^1].ToPlainText());
        Assert.Equal(3, session.State.GetVariable(new VarId("passes")));
        Assert.Equal("c0", Assert.Single(frame.Choices).Key);
        Assert.True(SceneSteps.CanContinue(Assert.IsType<LoopStep>(story.GetScene(story.Start).Steps[0])));
        Assert.Equal(["loop", "step:2:1", "step:3:1", "step:4:1", "step:5:1"],
            SceneSteps.Walk(story.GetScene(story.Start).Steps).Take(5).Select(step => step.Id));
    }

    [Fact]
    public void Loop_uses_held_groups_and_fractional_divisible_stacks_as_one_pass_each()
    {
        var compiled = Compile("""
            === start
            ~ give player sword 2; give player water 1.5
            ~ player:inventory:sword:sharpness = 6
            Pass.
            ~ var:passes += 1
            After.
            * [Finish] -> END
            """);
        var story = WrapInLoop(compiled, 2, 2);

        var session = new StorySession(story);
        var frame = session.Start();

        Assert.Equal(3, LoopBodyText(frame).Length);
        Assert.Equal(3, session.State.GetVariable(new VarId("passes")));
        Assert.Equal(
            [new ItemId("sword"), new ItemId("sword"), new ItemId("water")],
            session.State.GetHeldItems(EntityId.Player).Select(reference => reference.Item));
        Assert.Equal([ExactNumber.One, ExactNumber.One],
            session.State.GetItemGroups(EntityId.Player, new ItemId("sword"))
                .Select(group => group.Quantity));
    }

    [Fact]
    public void Empty_inventory_skips_body_and_continues_after_loop()
    {
        var story = WrapInLoop(Compile("""
            === start
            Pass.
            ~ var:passes += 1
            After.
            * [Finish] -> END
            """), 0, 2);

        var session = new StorySession(story);
        var frame = session.Start();

        Assert.Empty(LoopBodyText(frame));
        Assert.Equal("After.", frame.Document.Blocks.Single().ToPlainText());
        Assert.Equal(0, session.State.GetVariable(new VarId("passes")));
    }

    [Fact]
    public void Entry_snapshot_survives_taking_items_and_does_not_add_passes_for_granted_items()
    {
        var compiled = Compile("""
            === start
            ~ give player rope 2; give player apple
            Pass.
            ~ take player rope 10; take player apple; give player potion; var:passes += 1
            After.
            * [Finish] -> END
            """);
        var story = WrapInLoop(compiled, 1, 2);

        var session = new StorySession(story);
        var frame = session.Start();

        Assert.Equal(2, LoopBodyText(frame).Length);
        Assert.Equal(2, session.State.GetVariable(new VarId("passes")));
        Assert.Equal(2, session.State.GetItemCount(EntityId.Player, new ItemId("potion")));
        Assert.Equal(0, session.State.GetItemCount(EntityId.Player, new ItemId("rope")));
        Assert.Equal(0, session.State.GetItemCount(EntityId.Player, new ItemId("apple")));
    }

    [Fact]
    public void Branch_results_are_kept_separate_for_each_pass()
    {
        const string manifest = """
            game: {id: loops, title: Loops, start: start, talemark: 2}
            characters: {player: {first-name: Ada, inventory: [rope, apple]}}
            items: {rope: {name: rope}, apple: {name: apple}}
            vars: {passes: 0}
            """;
        var compiled = Compile("""
            === start
            ~ var:passes += 1
            {if var:passes == 1}
            First.
            {else}
            Later.
            {/if}
            * [Finish] -> END
            """, manifest);
        var story = WrapInLoop(compiled, 0, 2);

        var frame = new StorySession(story).Start();

        Assert.Contains("First.", frame.Document.ToPlainText());
        Assert.Contains("Later.", frame.Document.ToPlainText());
    }

    [Fact]
    public void Divert_inside_a_pass_stops_the_body_and_remaining_passes()
    {
        const string manifest = """
            game: {id: loops, title: Loops, start: start, talemark: 2, randomness: off}
            characters: {player: {first-name: Ada, inventory: [rope, apple]}}
            items: {rope: {name: rope}, apple: {name: apple}}
            vars: {passes: 0}
            """;
        var compiled = Compile("""
            === start
            Pass.
            ~ var:passes += 1
            -> target
            This does not run.
            * [Stay] -> start
            === target
            Reached.
            * [Finish] -> END
            """, manifest);
        var story = WrapInLoop(compiled, 0, 3);

        var history = new StoryHistory(story, 42);
        var frame = history.Current;

        Assert.Equal(new SceneId("target"), frame.Scene);
        Assert.Equal(1, history.State.GetVariable(new VarId("passes")));
        Assert.Contains("Reached.", frame.Document.ToPlainText());
        Assert.DoesNotContain("This does not run.", frame.Document.ToPlainText());
    }

    [Fact]
    public void Check_outcome_divert_inside_a_pass_stops_remaining_passes()
    {
        const string manifest = """
            game: {id: loops, title: Loops, start: start, talemark: 2, randomness: off, ruleset: rpg}
            characters:
              player: {first-name: Ada, stats: {athletics: 12}, inventory: [rope, apple]}
            items: {rope: {name: rope}, apple: {name: apple}}
            vars: {passes: 0}
            """;
        var compiled = Compile("""
            === start
            ~ var:passes += 1
            ::: skill-check athletics dc 30
            success: -> target
            failure: -> target
            :::
            This does not run.
            * [Stay] -> start
            === target
            Reached.
            * [Finish] -> END
            """, manifest);
        var story = WrapInLoop(compiled, 0, 2);

        var history = new StoryHistory(story, 42);
        Assert.Equal(1, history.State.GetVariable(new VarId("passes")));
        history.Choose(StorySession.ContinueKey);

        Assert.Equal(new SceneId("target"), history.Current.Scene);
        Assert.Single(history.Events.OfType<SkillCheckResolved>());
        Assert.DoesNotContain("This does not run.", history.Current.Document.ToPlainText());
    }

    [Fact]
    public void Trigger_redirect_inside_a_pass_stops_remaining_passes()
    {
        const string manifest = """
            game: {id: loops, title: Loops, start: start, talemark: 2, randomness: off}
            characters: {player: {first-name: Ada, inventory: [rope, apple]}}
            items: {rope: {name: rope}, apple: {name: apple}}
            vars: {passes: 0}
            triggers:
              - id: redirect
                when: var:passes == 1
                do:
                  divert: target
            """;
        var compiled = Compile("""
            === start
            Pass.
            ~ var:passes += 1
            After.
            * [Stay] -> start
            === target
            Reached.
            * [Finish] -> END
            """, manifest);
        var story = WrapInLoop(compiled, 0, 2);

        var history = new StoryHistory(story, 42);
        var frame = history.Current;

        Assert.Equal(new SceneId("target"), frame.Scene);
        Assert.Equal(1, history.State.GetVariable(new VarId("passes")));
        Assert.DoesNotContain("After.", frame.Document.ToPlainText());
        Assert.Contains(history.Events, gameEvent => gameEvent is TriggerDiverted);
    }

    [Fact]
    public void Observer_subjects_are_scoped_and_source_lookup_strips_pass_paths()
    {
        const string manifest = """
            game: {id: loops, title: Loops, start: start, talemark: 2}
            characters: {player: {first-name: Ada, inventory: [rope, apple]}}
            items: {rope: {name: rope}, apple: {name: apple}}
            vars: {passes: 0}
            """;
        var compiled = Compile("""
            === start
            Pass {1 / 0}.
            ~ var:passes += 1
            After {1 / 0}.
            * [Finish] -> END
            """, manifest);
        var original = compiled.GetScene(compiled.Start);
        var bodyProse = Assert.IsType<ProseStep>(original.Steps[0]);
        var bodyEffect = Assert.IsType<EffectStep>(original.Steps[1]);
        var afterProse = Assert.IsType<ProseStep>(original.Steps[2]);
        var story = WrapInLoop(compiled, 0, 2);

        var inspection = AuthorSession.Create(story, story.Start, captureDecisions: true).Inspect();
        var rendered = inspection.FindDecisions(kind: DecisionKind.RenderedExpression).ToArray();
        var effects = inspection.FindDecisions(kind: DecisionKind.EntryEffect).ToArray();

        Assert.Equal([bodyProse.Id + "[0]", bodyProse.Id + "[1]", afterProse.Id],
            rendered.Select(decision => decision.Subject));
        Assert.Equal([bodyProse.Source, bodyProse.Source, afterProse.Source],
            rendered.Select(inspection.SourceFor));
        Assert.Equal([bodyEffect.Id + "[0]", bodyEffect.Id + "[1]"],
            effects.Select(decision => decision.Subject));
        Assert.Equal([bodyEffect.Source, bodyEffect.Source], effects.Select(inspection.SourceFor));
    }

    [Fact]
    public void Refresh_save_replay_and_continuation_checkpoint_preserve_loop_frame()
    {
        const string manifest = """
            game: {id: loops, title: Loops, start: start, talemark: 2, randomness: off}
            characters: {player: {first-name: Ada, inventory: {rope: 1, apple: 1}}}
            items: {rope: {name: rope}, apple: {name: apple}}
            vars: {passes: 0}
            """;
        var compiled = Compile("""
            === start
            Pass.
            ~ var:passes += 1
            * [Finish] -> END
            """, manifest);
        var story = WrapInLoop(compiled, 0, 2);
        var expected = new StoryHistory(story, 42);
        var saved = expected.Save();
        var loaded = StoryHistory.Restore(story, saved);
        var checkpointed = StoryHistory.RestoreFromCheckpoint(story, saved);

        Assert.Equal(expected.Current.Document.ToPlainText(), loaded.Current.Document.ToPlainText());
        Assert.Equal(expected.Events, loaded.Events);
        Assert.Equal(expected.Current.Document.ToPlainText(), checkpointed.Current.Document.ToPlainText());
        Assert.Equal(expected.State.GetVariable(new VarId("passes")),
            checkpointed.State.GetVariable(new VarId("passes")));
        Assert.Equal(
            ((IGameStateView)expected.State).GetHeldItems(EntityId.Player).Select(item => item.Encode()),
            ((IGameStateView)checkpointed.State).GetHeldItems(EntityId.Player).Select(item => item.Encode()));

        var author = AuthorSession.Create(story, story.Start, captureDecisions: true, seed: 42);
        var before = author.Current.Document.ToPlainText();
        var events = author.Events.ToArray();
        author.Edit(new AuthorSetup());

        Assert.Equal(before, author.Current.Document.ToPlainText());
        Assert.Equal(events, author.Events);
        Assert.Equal(2, author.State.GetVariable(new VarId("passes")));
    }

    [Fact]
    public void Hot_reload_rejects_a_changed_loop_entry_snapshot()
    {
        const string manifest = """
            game: {id: loops, title: Loops, start: start, talemark: 2}
            characters:
              player: {first-name: Ada, inventory: [rope]}
              guide: {first-name: Robin}
            items: {rope: {name: rope}}
            vars: {passes: 0}
            """;
        var compiled = Compile("""
            === start
            Pass.
            * [Go] -> after
            === after
            After.
            * [Finish] -> END
            """, manifest);
        var original = WrapInLoop(compiled, 0, 1);
        var changed = WrapInLoop(compiled, 0, 1, new EntityId("guide"));

        var author = AuthorSession.Create(original, original.Start, seed: 42);
        author.Choose("c0");
        var reloaded = author.Reload(changed, out var historyChanged);

        Assert.True(historyChanged);
        Assert.Equal(new SceneId("after"), reloaded.Current.Scene);
    }

    [Fact]
    public void Preview_repeats_loop_body_without_changing_state()
    {
        const string manifest = """
            game: {id: loops, title: Loops, start: start, talemark: 2}
            characters: {player: {first-name: Ada, inventory: {rope: 1, apple: 1}}}
            items: {rope: {name: rope}, apple: {name: apple}}
            vars: {passes: 0}
            """;
        var compiled = Compile("""
            === start
            Pass.
            ~ var:passes += 1
            After.
            * [Finish] -> END
            """, manifest);
        var story = WrapInLoop(compiled, 0, 2);
        var log = new EventLog(story.World, 42);
        var state = (IGameStateView)log.State;
        var before = state.GetHeldItems(EntityId.Player).Select(item => item.Encode()).ToArray();

        var preview = ScenePreview.Build(story, story.Start, state);

        Assert.Equal(2, LoopBodyText(preview).Length);
        Assert.Equal(0, state.GetVariable(new VarId("passes")));
        Assert.Equal(before, state.GetHeldItems(EntityId.Player).Select(item => item.Encode()));
    }

    [Fact]
    public void Choices_reached_inside_a_loop_are_offered_per_pass()
    {
        var compiled = Compile("""
            === start
            * [Finish] -> END
            """, """
            game: {id: loops, title: Loops, start: start, talemark: 2}
            characters: {player: {first-name: Ada, inventory: {rope: 1}}}
            items: {rope: Rope}
            """);
        var story = WrapInLoop(compiled, 0, 1);
        var frame = new StorySession(story).Start();

        Assert.Equal("c0:rope:0", Assert.Single(frame.Choices).Key);
    }

    [Fact]
    public void Expression_checks_roll_per_pass_and_replay_through_refresh_save_and_checkpoint()
    {
        const string manifest = """
            game: {id: loops, title: Loops, start: start, talemark: 2, randomness: checks-only, ruleset: rpg}
            characters:
              player: {first-name: Ada, stats: {athletics: 0}, inventory: [rope, apple, potion]}
            items:
              rope: {name: rope}
              apple: {name: apple}
              potion: {name: potion}
            """;
        var compiled = Compile("""
            === start
            {if skill-check athletics dc 11}
            Success.
            {else}
            Failure.
            {/if}
            * [Finish] -> END
            """, manifest);
        var story = WrapInLoop(compiled, 0, 1);
        var history = new StoryHistory(story, 1);
        var checks = history.Events.OfType<SkillCheckResolved>().ToArray();
        var text = history.Current.Document.ToPlainText();

        Assert.Equal(["[0]", "[1]", "[2]"], checks.Select(check => check.LoopPass));
        Assert.Equal(3, history.Events.OfType<DiceRolled>().Count());
        Assert.Contains(checks, check => check.Success == true);
        Assert.Contains(checks, check => check.Success == false);

        var saved = history.Save();
        var restored = StoryHistory.Restore(story, saved);
        var checkpointed = StoryHistory.RestoreFromCheckpoint(story, saved);
        Assert.Equal(checks, restored.Events.OfType<SkillCheckResolved>());
        Assert.Equal(text, restored.Current.Document.ToPlainText());
        Assert.Equal(checks, checkpointed.Events.OfType<SkillCheckResolved>());
        Assert.Equal(text, checkpointed.Current.Document.ToPlainText());

        var author = AuthorSession.Create(story, story.Start, seed: 1);
        var authorEvents = author.Events.ToArray();
        var authorText = author.Current.Document.ToPlainText();
        author.Edit(new AuthorSetup());
        Assert.Equal(authorText, author.Current.Document.ToPlainText());
        Assert.Equal(authorEvents, author.Events);
    }

    [Fact]
    public void Check_steps_roll_once_per_loop_pass()
    {
        const string manifest = """
            game: {id: loops, title: Loops, start: start, talemark: 2, randomness: checks-only, ruleset: rpg}
            characters:
              player: {first-name: Ada, stats: {athletics: 0}, inventory: [rope, apple, potion]}
            items:
              rope: {name: rope}
              apple: {name: apple}
              potion: {name: potion}
            """;
        var compiled = Compile("""
            === start
            ::: skill-check athletics dc 11
            success:
            failure:
            :::
            * [Finish] -> END
            """, manifest);
        var story = WrapInLoop(compiled, 0, 1);

        var history = new StoryHistory(story, 1);
        var checks = history.Events.OfType<SkillCheckResolved>().ToArray();

        Assert.Equal(["[0]", "[1]", "[2]"], checks.Select(check => check.LoopPass));
        Assert.Equal(3, history.Events.OfType<DiceRolled>().Count());
    }

    [Fact]
    public void Trigger_effect_checks_roll_once_per_loop_pass()
    {
        const string manifest = """
            game: {id: loops, title: Loops, start: start, talemark: 2, randomness: checks-only, ruleset: rpg}
            characters:
              player: {first-name: Ada, stats: {athletics: 0}, inventory: [rope, apple, potion]}
            items:
              rope: {name: rope}
              apple: {name: apple}
              potion: {name: potion}
            vars: {ready: 0, total: 0}
            triggers:
              - id: capture-roll
                when: var:ready == 1
                do: "var:total += skill-check athletics; var:ready = 0"
            """;
        var compiled = Compile("""
            === start
            ~ var:ready = 1
            * [Finish] -> END
            """, manifest);
        var story = WrapInLoop(compiled, 0, 1);

        var history = new StoryHistory(story, 1);
        var checks = history.Events.OfType<SkillCheckResolved>().ToArray();

        Assert.Equal(["[0]", "[1]", "[2]"], checks.Select(check => check.LoopPass));
        Assert.Equal(3, history.Events.OfType<DiceRolled>().Count());
    }
}
