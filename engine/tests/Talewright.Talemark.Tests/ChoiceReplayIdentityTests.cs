using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Talewright.Core;
using Talewright.Core.Identity;
using Talewright.Core.State;
using Talewright.Core.World;
using Talewright.Rules.Storylets;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Model;

namespace Talewright.Talemark.Tests;

public sealed class ChoiceReplayIdentityTests
{
    [Fact]
    public void Loop_choice_identity_uses_static_identity_and_captured_item_reference()
    {
        static ItemReference Group(int sharpness) => ItemReference.ForGroup(
            new EntityId("player"), new ItemId("sword"),
            new HeldItemGroup(ExactNumber.FromInteger(1), new Dictionary<string, ItemPropertyValue>
            {
                ["sharpness"] = new ItemPropertyValue.Number(ExactNumber.FromInteger(sharpness)),
            }));

        var compact = Convert.FromHexString("0102030405060708");
        var firstGroup = ChoiceReplayIdentity.ForLoopPass(compact, Group(5));
        var sameGroupAfterEarlierGroupWasTaken = ChoiceReplayIdentity.ForLoopPass(compact, Group(5));
        var otherGroup = ChoiceReplayIdentity.ForLoopPass(compact, Group(6));
        var full = ChoiceReplayIdentity.ForLoopPass(new byte[ChoiceReplayIdentity.FullLength], Group(5));

        Assert.Equal(ChoiceReplayIdentity.CompactLength, firstGroup.Length);
        Assert.Equal(firstGroup, sameGroupAfterEarlierGroupWasTaken);
        Assert.NotEqual(firstGroup, otherGroup);
        Assert.Equal(ChoiceReplayIdentity.FullLength, full.Length);
    }

    [Fact]
    public void Compact_identities_keep_the_canonical_destination_encoding()
    {
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            ["story.talewright.yaml"] = """
                game: { id: replay, title: Replay, start: start }
                characters:
                  player: { first-name: Ada }
                """,
            ["main.tale"] = """
                === start
                * [Continue] -> finish
                * [End] -> END
                === finish
                -> start
                """,
        }));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var choices = result.Story!.GetScene(new SceneId("start")).Choices;

        Assert.Equal(Convert.FromHexString("D809246E5EEB77EC"), choices[0].ReplayIdentity);
        Assert.Equal(Convert.FromHexString("9A2C35F8A8ED54A7"), choices[1].ReplayIdentity);
        Assert.Equal(Convert.FromHexString("D4CD735E8C83236E"),
            ChoiceReplayIdentity.ForDivert(result.Story.GetScene(new SceneId("finish")),
                new DivertTarget(new SceneId("start"))).ToArray());
    }

    [Fact]
    public void Adding_a_label_to_a_textless_choice_preserves_its_save_identity()
    {
        static CompilationResult CompileChoice(string choice) =>
            StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
            {
                ["story.talewright.yaml"] = """
                    game: { id: replay, title: Replay, start: start }
                    characters:
                      player: { first-name: Ada }
                    """,
                ["main.tale"] = $"=== start\n{choice}\n=== finish\n-> END",
            }));

        var original = CompileChoice("* -> finish");
        var labelled = CompileChoice("* [Continue] -> finish");

        Assert.True(original.Success, string.Join("\n", original.Diagnostics));
        Assert.True(labelled.Success, string.Join("\n", labelled.Diagnostics));
        Assert.Equal(original.Story!.Scenes[0].Choices.Single().ReplayIdentity,
            labelled.Story!.Scenes[0].Choices.Single().ReplayIdentity);
    }

    [Fact]
    public void Authored_choice_identity_ignores_its_destination_hub_effect()
    {
        static StoryDefinition Compile(string effect) =>
            StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
            {
                ["story.talewright.yaml"] = """
                    game: { id: replay, title: Replay, start: start }
                    characters:
                      player: { first-name: Ada }
                    vars: { count: 0 }
                    """,
                ["main.tale"] = $"""
                    === start
                    * [Continue] -> finish
                    === finish
                    @tags room
                    @hub-effect {effect}
                    -> END
                    """,
            })).Story!;

        var first = Compile("var:count += 1");
        var changed = Compile("var:count += 2");

        Assert.Equal(first.GetScene(new SceneId("start")).Choices.Single().ReplayIdentity,
            changed.GetScene(new SceneId("start")).Choices.Single().ReplayIdentity);
    }

    [Fact]
    public void Skill_check_choice_identity_ignores_outcome_destination_hub_effects()
    {
        static StoryDefinition Compile(string effect) =>
            StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
            {
                ["story.talewright.yaml"] = """
                    game: { id: replay, title: Replay, start: start, ruleset: rpg }
                    characters:
                      player: { first-name: Ada }
                    vars: { count: 0 }
                    """,
                ["main.tale"] = $"""
                    === start
                    * [Check] skill-check athletics dc 1
                      success: -> success
                      failure: -> failure
                    === success
                    @tags room
                    @hub-effect {effect}
                    -> END
                    === failure
                    @tags room
                    @hub-effect var:count -= 1
                    -> END
                    """,
            })).Story!;

        var first = Compile("var:count += 1");
        var changed = Compile("var:count += 2");

        Assert.Equal(first.GetScene(new SceneId("start")).Choices.Single().ReplayIdentity,
            changed.GetScene(new SceneId("start")).Choices.Single().ReplayIdentity);
    }

    [Fact]
    public void Visit_count_effects_have_stable_distinct_replay_identities()
    {
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            ["story.talewright.yaml"] = """
                game: { id: replay, title: Replay, start: start }
                characters:
                  player: { first-name: Ada }
                vars: { count: 0 }
                """,
            ["main.tale"] = """
                === start
                * [Current] { var:count += scene:player:visits } -> finish
                * [Same outcome] { var:count += scene:player:visits } -> finish
                * [Start] { var:count += start:player:visits } -> finish
                * [Finish] { var:count += finish:player:visits } -> finish
                === finish
                -> END
                """,
        }));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var choices = result.Story!.GetScene(new SceneId("start")).Choices;

        Assert.Equal(choices[0].ReplayIdentity, choices[1].ReplayIdentity);
        Assert.NotEqual(choices[0].ReplayIdentity, choices[2].ReplayIdentity);
        Assert.NotEqual(choices[2].ReplayIdentity, choices[3].ReplayIdentity);
    }

    [Fact]
    public void Truncated_hash_collision_uses_full_identity_for_every_choice_in_the_scene()
    {
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            ["story.talewright.yaml"] = """
                game: { id: replay, title: Replay, start: start }
                characters:
                  player: { first-name: Ada }
                """,
            ["main.tale"] = """
                === start
                * [First label] -> finish
                * [Different label, same outcome] -> finish
                * [Different outcome] -> other
                === finish
                Finished.
                -> END
                === other
                Other.
                -> END
                """,
        }));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var choices = result.Story!.GetScene(new SceneId("start")).Choices;
        Assert.All(choices, choice => Assert.Equal(ChoiceReplayIdentity.CompactLength, choice.ReplayIdentity!.Length));
        Assert.Equal(choices[0].ReplayIdentity, choices[1].ReplayIdentity);

        ChoiceReplayIdentity.Assign([result.Story.GetScene(new SceneId("start"))], description =>
        {
            var value = SHA256.HashData(description);
            "collisio"u8.CopyTo(value);
            return value;
        });

        Assert.All(choices, choice => Assert.Equal(ChoiceReplayIdentity.FullLength, choice.ReplayIdentity!.Length));
        Assert.Equal(choices[0].ReplayIdentity, choices[1].ReplayIdentity);
        Assert.NotEqual(choices[0].ReplayIdentity, choices[2].ReplayIdentity);
    }

    [Fact]
    public void Hub_collision_detection_includes_destinations_outside_current_tag_eligibility()
    {
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            ["story.talewright.yaml"] = """
                game: { id: hub-replay, title: Hub replay, start: hub }
                characters:
                  player: { first-name: Ada }
                """,
            ["main.tale"] = """
                === hub
                @hub room
                === first
                @tags room
                -> END
                === second
                @tags elsewhere
                -> END
                """,
        }));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var story = result.Story!;
        var hub = story.GetScene(new SceneId("hub"));
        var first = new DivertTarget(new SceneId("first"));
        var second = new DivertTarget(new SceneId("second"));
        var compactIdentity = ChoiceReplayIdentity.ForDivert(hub, first);
        Assert.Equal(ChoiceReplayIdentity.CompactLength, compactIdentity.Length);
        AssertSharedIdentityMemory(compactIdentity, ChoiceReplayIdentity.ForDivert(hub, first));

        ChoiceReplayIdentity.Assign(story.Scenes, description =>
        {
            var value = SHA256.HashData(description);
            "collisio"u8.CopyTo(value);
            return value;
        });

        var fullIdentity = ChoiceReplayIdentity.ForDivert(hub, first);
        Assert.Equal(ChoiceReplayIdentity.FullLength, fullIdentity.Length);
        AssertSharedIdentityMemory(fullIdentity, ChoiceReplayIdentity.ForDivert(hub, first));
        Assert.Equal(ChoiceReplayIdentity.FullLength, ChoiceReplayIdentity.ForDivert(hub, second).Length);
        Assert.NotEqual(fullIdentity.ToArray(), ChoiceReplayIdentity.ForDivert(hub, second).ToArray());
    }

    [Fact]
    public void Effectful_hub_offer_has_a_distinct_identity_and_escalates_with_its_scene()
    {
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            ["story.talewright.yaml"] = """
                game: { id: hub-replay, title: Hub replay, start: hub }
                characters:
                  player: { first-name: Ada }
                """,
            ["main.tale"] = """
                === hub
                @hub room
                * [Leave] -> END
                === witness
                @tags room
                @hub-effect set flag:questioned
                -> END
                === other
                @tags room
                -> END
                """,
        }));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var story = result.Story!;
        var hub = story.GetScene(new SceneId("hub"));
        var witness = story.GetScene(new SceneId("witness"));
        var other = story.GetScene(new SceneId("other"));
        var offerIdentity = ChoiceReplayIdentity.ForHubOffer(hub, witness);
        var divertIdentity = ChoiceReplayIdentity.ForDivert(hub, new DivertTarget(witness.Id));

        Assert.Equal(ChoiceReplayIdentity.CompactLength, offerIdentity.Length);
        Assert.NotEqual(divertIdentity.ToArray(), offerIdentity.ToArray());
        Assert.Equal(ChoiceReplayIdentity.ForDivert(hub, new DivertTarget(other.Id)).ToArray(),
            ChoiceReplayIdentity.ForHubOffer(hub, other).ToArray());

        ChoiceReplayIdentity.Assign(story.Scenes, description =>
        {
            var value = SHA256.HashData(description);
            "collisio"u8.CopyTo(value);
            return value;
        });

        offerIdentity = ChoiceReplayIdentity.ForHubOffer(hub, witness);
        divertIdentity = ChoiceReplayIdentity.ForDivert(hub, new DivertTarget(witness.Id));
        Assert.Equal(ChoiceReplayIdentity.FullLength, offerIdentity.Length);
        Assert.Equal(ChoiceReplayIdentity.FullLength, divertIdentity.Length);
        Assert.NotEqual(divertIdentity.ToArray(), offerIdentity.ToArray());
    }

    [Fact]
    public void Hub_divert_identity_cache_is_bounded_to_the_current_hub()
    {
        const int sceneCount = 96;
        var scenes = Enumerable.Range(0, sceneCount)
            .Select(index => new SceneDefinition
            {
                Id = new SceneId($"scene-{index}"),
                Hub = index < 24 ? new StoryletTags(["shared"]) : null,
            })
            .ToArray();
        var table = ChoiceReplayIdentity.Build(scenes);

        foreach (var hub in scenes.Where(scene => scene.Hub is not null))
        {
            foreach (var storylet in scenes.Where(scene => scene.Id != hub.Id))
                table.ForHubOffer(hub.Id, storylet);

            Assert.InRange(table.CachedIdentityCount, 0, sceneCount - 1);
        }

        Assert.Equal(sceneCount - 1, table.CachedIdentityCount);
    }

    private static void AssertSharedIdentityMemory(ReadOnlyMemory<byte> first, ReadOnlyMemory<byte> second)
    {
        Assert.True(MemoryMarshal.TryGetArray(first, out var firstSegment));
        Assert.True(MemoryMarshal.TryGetArray(second, out var secondSegment));
        Assert.Same(firstSegment.Array, secondSegment.Array);
        Assert.Equal(firstSegment.Offset, secondSegment.Offset);
        Assert.Equal(firstSegment.Count, secondSegment.Count);
    }
}
