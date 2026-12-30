using Talewright.Core;
using Talewright.Core.Events;
using Talewright.Core.Identity;
using Talewright.Core.Randomness;
using Talewright.Core.Rulesets;
using Talewright.Core.World;
using Talewright.Rules.Checks;
using Talewright.Rules.Expressions;
using Talewright.Rules.Triggers;
using Talewright.Runtime;
using Talewright.Talemark.Analysis;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Model;

namespace Talewright.Runtime.Tests;

public sealed class StorySessionTargetValidationTests
{
    private static readonly SourceRange Source = new(SourceLocation.None, SourceLocation.None);
    private static readonly WorldDefinition World = new(
        new RulesetBuilder("test").Build(),
        [
            new CharacterDefinition(EntityId.Player, "Player", string.Empty, Pronouns.They,
                new Dictionary<StatId, int>(), new Dictionary<ItemId, int>()),
        ],
        [], [], [], new Dictionary<VarId, int>());

    [Fact]
    public void Missing_start_scene_is_rejected_at_construction()
    {
        AssertRejected(CreateStory(new SceneId("missing-start"), Scene("start")), "missing-start", "Start scene");
    }

    [Fact]
    public void Missing_scene_divert_target_is_rejected_at_construction()
    {
        AssertRejected(CreateStory(StartScene(new DivertStep("route", Source, Target("missing-scene")))),
            "missing-scene", "step 'route'");
    }

    [Fact]
    public void Missing_trigger_divert_target_is_rejected_at_construction()
    {
        var trigger = new TriggerDefinition("redirect", new BoolLiteral(true), [], Once: true)
        {
            Divert = new TriggerDestination(new SceneId("missing-trigger-target")),
        };

        AssertRejected(CreateStory(Start, [StartScene()], [trigger]),
            "missing-trigger-target", "trigger 'redirect'");
    }

    [Fact]
    public void Trigger_end_target_is_valid()
    {
        var trigger = new TriggerDefinition("end", new BoolLiteral(true), [], Once: true)
        {
            Divert = TriggerDestination.End,
        };
        var story = CreateStory(Start, [StartScene()], [trigger]);

        _ = new StorySession(story);
    }

    [Fact]
    public void Missing_choice_target_is_rejected_at_construction()
    {
        var choice = new ChoiceStep("offer", Source, new ChoiceDefinition
        {
            Key = "finish",
            Label = null,
            Divert = Target("missing-choice-target"),
        });

        AssertRejected(CreateStory(StartScene(choice)), "missing-choice-target", "choice 'finish'");
    }

    [Theory]
    [InlineData(SkillCheckOutcome.Success, "success")]
    [InlineData(SkillCheckOutcome.Failure, "failure")]
    public void Missing_skill_check_outcome_target_is_rejected_at_construction(
        SkillCheckOutcome outcome, string outcomeName)
    {
        var branch = CheckBranch(outcome, Target("missing-outcome-target"));

        AssertRejected(CreateStory(StartScene(new CheckStep("check", Source, branch))),
            "missing-outcome-target", $"{outcomeName} outcome");
    }

    [Theory]
    [InlineData(SkillCheckOutcome.Success, "success")]
    [InlineData(SkillCheckOutcome.Failure, "failure")]
    public void Missing_choice_skill_check_outcome_target_is_rejected_at_construction(
        SkillCheckOutcome outcome, string outcomeName)
    {
        var choice = new ChoiceStep("offer", Source, new ChoiceDefinition
        {
            Key = "climb",
            Label = null,
            Check = CheckBranch(outcome, Target("missing-choice-outcome-target")),
        });

        AssertRejected(CreateStory(StartScene(choice)),
            "missing-choice-outcome-target", $"{outcomeName} outcome of choice 'climb'");
    }

    [Fact]
    public void Hand_built_story_with_end_target_runs()
    {
        var story = CreateStory(StartScene(new DivertStep("finish", Source, DivertTarget.End)));
        var session = new StorySession(story);

        Assert.True(session.Start().IsEnded);
        Assert.IsType<StoryEnded>(session.Events[^1]);
    }

    private static void AssertRejected(StoryDefinition story, string target, string reference)
    {
        var observedDecisions = 0;
        var exception = Assert.Throws<ArgumentException>(() =>
            new StorySession(story, null, null, null, _ => observedDecisions++));

        Assert.Contains(target, exception.Message);
        Assert.Contains(reference, exception.Message);
        Assert.Equal(0, observedDecisions);
    }

    private static StoryDefinition CreateStory(params SceneDefinition[] scenes) => CreateStory(Start, scenes, []);

    private static StoryDefinition CreateStory(SceneId start, params SceneDefinition[] scenes) =>
        CreateStory(start, scenes, []);

    private static StoryDefinition CreateStory(SceneId start, IReadOnlyList<SceneDefinition> scenes,
        IReadOnlyList<TriggerDefinition> triggers) => new()
    {
        Id = "programmatic-story",
        Title = "Programmatic story",
        Version = "1",
        Start = start,
        Randomness = RandomnessMode.Off,
        World = World,
        Scenes = scenes,
        Triggers = triggers,
        Predicates = NamedPredicateRegistry.Empty,
    };

    private static SceneDefinition StartScene(params SceneStep[] steps) => Scene("start", steps);

    private static SceneDefinition Scene(string id, params SceneStep[] steps) => new()
    {
        Id = new SceneId(id),
        Steps = steps,
    };

    private static DivertTarget Target(string id) => new(new SceneId(id));

    private static CheckBranch CheckBranch(SkillCheckOutcome missingOutcome, DivertTarget target) => new(
        new SkillCheck(EntityId.Player, new StatId("skill"), null),
        new CheckOutcome([], missingOutcome == SkillCheckOutcome.Success ? target : null),
        new CheckOutcome([], missingOutcome == SkillCheckOutcome.Failure ? target : null),
        new SkillCheckIdentity(Start, EntityId.Player, new StatId("skill"), 0));

    private static readonly SceneId Start = new("start");
}
