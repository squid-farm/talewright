using Talewright.Debugger;
using Talewright.Core;
using Talewright.Core.Identity;
using Talewright.Core.Events;
using Talewright.Core.State;
using Talewright.Narrative.Rendering;
using Talewright.Talemark.Compilation;
using Talewright.Testing;

namespace Talewright.Cli.Tests;

public sealed class DebuggerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"talewright-debug-test-{Guid.NewGuid():N}");

    public DebuggerTests()
    {
        Directory.CreateDirectory(_root);
        var manifest = new ManifestFaker("debug", "Debug", "scene1") { BaseRuleset = "rpg" };
        manifest.Flag("ready");
        manifest.Number("count", 0);
        manifest.Item("rope", "Rope");
        manifest.Faction("guild", "Guild");
        manifest.Character("player", "Mara");
        manifest.Character("guide", "Robin");
        File.WriteAllText(Path.Combine(_root, "story.talewright.yaml"), manifest.Build());
        var ready = new TaleFlagRef("ready");
        var tale = Enumerable.Range(1, 1000).SelectMany(index => new[]
        {
            SceneFaker.Header($"scene{index}"),
            SceneFaker.Title($"Chapter {index}"),
            ChoiceFaker.Create("END", "Prepared", ready.ToString()),
            ChoiceFaker.Create("END", "Wait"),
        });
        File.WriteAllText(Path.Combine(_root, "main.tale"), string.Join('\n', tale));
    }

    [Fact]
    public void Governing_attribute_checks_match_compiler_and_debugger_with_and_without_link()
    {
        foreach (var linked in new[] { false, true })
        {
            File.WriteAllText(Path.Combine(_root, "story.talewright.yaml"), $$"""
                game:
                  id: governing-debug
                  title: Governing debug
                  start: start
                  randomness: off
                  ruleset:
                    base: rpg
                    stats:
                      - {id: tracking, category: skill, default: 3{{(linked ? ", governing-attribute: grit" : "")}}}
                      - {id: grit, category: attribute, min: 1, max: 30, default: 15}
                characters:
                  player: {first-name: Ada}
                """);
            File.WriteAllText(Path.Combine(_root, "main.tale"), """
                === start
                ::: skill-check tracking dc 14
                success: -> END
                failure: -> END
                :::
                """);
            var compiled = SourceCompilation.Load(_root);
            Assert.NotNull(compiled.Compilation);
            Assert.True(compiled.Compilation.Success, string.Join("\n", compiled.Compilation.Diagnostics));
            var story = compiled.Compilation.Story!;
            var expectedState = GameState.CreateInitial(story.World, 42);
            var expectedRule = story.World.Ruleset.SkillCheckRule!;
            var expected = expectedRule.CalculateTotal(expectedState,
                new(EntityId.Player, new("tracking"), null));
            var expectedSuccess = expectedRule.IsSuccess(expectedState, expected, 14);
            Assert.Equal(linked ? 5 : 3, expected.Modifier);
            Assert.Equal(linked ? 15 : 13, expected.Total);
            var model = new WorkbenchModel(_root);
            model.Reload();
            model.Start();
            Assert.Null(model.Error);
            var actual = Assert.Single(model.Inspection!.Events.OfType<SkillCheckResolved>());
            Assert.Equal(expected.Modifier, actual.Modifier);
            Assert.Equal(expected.Total, actual.Total);
            Assert.Equal(expectedSuccess, actual.Success);
        }
    }

    [Fact]
    public void Resource_defaults_setup_and_edits_remain_exact()
    {
        File.WriteAllText(Path.Combine(_root, "story.talewright.yaml"), """
            game:
              id: resource-debug
              title: Resource debug
              talemark: 2
              start: start
              ruleset:
                stats:
                  - { id: mana, category: resource, max: 30, default: 10.25 }
            characters: { player: { first-name: Ada } }
            """);
        File.WriteAllText(Path.Combine(_root, "main.tale"), "=== start\n* [Stay] -> start");
        using var model = new WorkbenchModel(_root);
        model.Reload();
        var field = Assert.Single(model.Numbers, value => value.Label == "player:mana");
        Assert.Equal("41/4", field.Value);
        field.Enabled = true;
        field.Value = "14.75";
        model.Start();
        Assert.Null(model.Error);
        Assert.Equal(ExactNumber.Parse("14.75"), model.Session!.State.GetExactBaseStat(EntityId.Player, new("mana")));
        var edit = Assert.Single(model.EditNumbers, value => value.Label == "player:mana");
        edit.Enabled = true;
        edit.Value = "1/3";
        model.ApplyEdits();
        Assert.Null(model.Error);
        Assert.Equal(ExactNumber.FromFraction(1, 3), model.Session.State.GetExactBaseStat(EntityId.Player, new("mana")));
        Assert.Equal("1/3", Assert.Single(model.Inspection!.Characters.Single().Stats).ExactBaseValue);
    }

    [Fact]
    public void Scene_search_setup_and_inspection_work_without_playing_the_prefix()
    {
        var model = new WorkbenchModel(_root);
        model.Reload();
        Assert.Null(model.Error);
        Assert.Equal("scene1000", Assert.Single(model.FindScenes("Chapter 1000")).Id.Value);
        model.Target = "scene1000";
        model.Seed = "42";
        var flag = Assert.Single(model.Flags);
        flag.Enabled = true;
        flag.Value = true;
        foreach (var field in model.Numbers)
        {
            if (field.Label is "guide:str" or "guide inventory:rope" or "var:count" or "faction:guild")
            {
                field.Enabled = true;
                field.Value = field.Kind == SetupNumberKind.Inventory ? "3" : "15";
            }
        }
        model.Start();
        Assert.Null(model.Error);
        Assert.Equal("scene1000", model.Session!.Current.Scene?.Value);
        Assert.Equal(0, model.Session.State.VisitCount(new("scene1")));
        Assert.Equal(15, model.Session.State.GetBaseStat(new("guide"), new("str")));
        Assert.Equal(3, model.Session.State.GetItemCount(new("guide"), new("rope")));
        Assert.Equal(15, model.Session.State.GetVariable(new("count")));
        Assert.Equal(15, model.Session.State.GetStanding(new("guild")));
        Assert.Equal(2, model.Session.Current.Choices.Count);
        Assert.True(model.Inspection!.DecisionsCaptured);
        model.Choose("c0");
        Assert.True(model.Session.Current.IsEnded);
    }

    [Fact]
    public void Requested_scene_is_preselected_without_starting_the_workbench()
    {
        using var model = new WorkbenchModel(_root, "scene1000");

        model.Reload();

        Assert.Null(model.Error);
        Assert.Null(model.Session);
        Assert.Equal("scene1000", model.Target);
        Assert.Null(model.RequestedSceneNotice);

        model.Start();

        Assert.Equal("scene1000", model.Session!.Current.Scene?.Value);
        Assert.Equal(0, model.Session.State.VisitCount(new("scene1")));
    }

    [Fact]
    public void Requested_scene_is_reported_when_compilation_fails_then_selected_after_repair()
    {
        File.WriteAllText(Path.Combine(_root, "main.tale"), "=== start\n-> missing\n");
        using var model = new WorkbenchModel(_root, "scene1000");

        model.Reload();

        Assert.Null(model.Session);
        Assert.Contains("could not be verified", model.RequestedSceneNotice);
        Assert.NotEmpty(model.Diagnostics);

        File.WriteAllText(Path.Combine(_root, "main.tale"), string.Join('\n',
            SceneFaker.Header("scene1"), DivertFaker.To("scene1000"),
            SceneFaker.Header("scene1000"), SceneFaker.Title("Requested scene"), DivertFaker.To("END")));
        model.Reload();

        Assert.Null(model.Error);
        Assert.Null(model.RequestedSceneNotice);
        Assert.Equal("scene1000", model.Target);
        Assert.Null(model.Session);
        model.Start();
        Assert.Equal("scene1000", model.Session!.Current.Scene?.Value);
    }

    [Fact]
    public void Missing_requested_scene_falls_back_to_start_with_visible_notice()
    {
        using var model = new WorkbenchModel(_root, "not-found");

        model.Reload();

        Assert.Null(model.Error);
        Assert.Null(model.Session);
        Assert.Equal("scene1", model.Target);
        Assert.Contains("was not found", model.RequestedSceneNotice);
    }

    [Fact]
    public void Map_preview_uses_pending_setup_when_no_run_exists_and_current_state_after_start()
    {
        using var model = new WorkbenchModel(_root);
        model.Reload();
        var story = model.Story!;
        var scene = new SceneId("scene1");

        var defaultPreview = MapScenePreviewBuilder.Build(story, scene, model.PreviewState, usesCurrentRunState: false);
        Assert.Equal(["Wait"], defaultPreview.Frame.Menu.Select(choice => choice.Text));

        var ready = Assert.Single(model.Flags);
        ready.Enabled = true;
        ready.Value = true;
        var setupPreview = MapScenePreviewBuilder.Build(story, scene, model.PreviewState, usesCurrentRunState: false);
        Assert.Equal(["Prepared", "Wait"], setupPreview.Frame.Menu.Select(choice => choice.Text));

        model.Start();
        var currentPreview = MapScenePreviewBuilder.Build(story, scene, model.PreviewState, usesCurrentRunState: true);
        Assert.Equal(["Prepared", "Wait"], currentPreview.Frame.Menu.Select(choice => choice.Text));
        Assert.True(currentPreview.UsesCurrentRunState);
    }

    [Fact]
    public void Live_fields_apply_atomically_navigate_jump_and_retain_commands_across_reload()
    {
        var path = Path.Combine(_root, "main.tale");
        const string tale = """
            === scene1
            Count {var:count}.
            * [Prepared] (requires flag:ready) -> target
            * [Wait] -> scene1
            === target
            ~ var:count += 1
            Target {var:count}.
            * [Return] -> scene1
            """;
        File.WriteAllText(path, tale);
        var model = new WorkbenchModel(_root);
        model.Reload();
        model.Start();
        Assert.Equal("0", model.EditNumbers.Single(field => field.Label == "var:count").Value);
        var flag = Assert.Single(model.EditFlags);
        flag.Enabled = flag.Value = true;
        var field = model.EditNumbers.Single(field => field.Label == "var:count");
        field.Enabled = true;
        field.Value = "7";
        model.ApplyEdits();
        Assert.Null(model.Error);
        Assert.Equal(7, model.Session!.State.GetVariable(new("count")));
        Assert.Contains("Count 7.", model.Session.Current.Document.ToPlainText());
        Assert.Equal(2, model.Session.Current.Choices.Count);
        Assert.All(model.EditNumbers, field => Assert.False(field.Enabled));
        Assert.False(Assert.Single(model.EditFlags).Enabled);
        Assert.True(Assert.Single(model.EditFlags).Value);
        model.Target = "target";
        model.JumpPreservingState();
        Assert.Equal(8, model.Session.State.GetVariable(new("count")));
        model.Back();
        Assert.Equal(7, model.Session.State.GetVariable(new("count")));
        Assert.Equal("7", model.EditNumbers.Single(field => field.Label == "var:count").Value);
        File.WriteAllText(path, tale.Replace("Target {var:count}.", "Revised {var:count}."));
        Assert.True(model.ApplySource(SourceCompilation.Load(_root)));
        Assert.Null(model.Error);
        Assert.False(model.RestartRequired);
        Assert.False(model.Session!.CanForward);
        Assert.Single(model.Session.Commands);
        Assert.Equal(7, model.Session.State.GetVariable(new("count")));
        model.JumpPreservingState();
        Assert.Equal(2, model.Session.Commands.Count);
        Assert.Contains("Revised 8.", model.Session.Current.Document.ToPlainText());
        Assert.Equal("8", model.EditNumbers.Single(field => field.Label == "var:count").Value);
        model.Reload();
        Assert.Null(model.Session);
        Assert.Empty(model.EditNumbers);
    }

    [Fact]
    public void Failed_live_inputs_keep_draft_and_active_timeline_while_fresh_start_is_distinct()
    {
        var model = new WorkbenchModel(_root);
        model.Reload();
        model.Start();
        var session = model.Session!;
        var frame = session.Current;
        var field = model.EditNumbers.Single(value => value.Label == "var:count");
        field.Enabled = true;
        field.Value = "not an integer";
        model.ApplyEdits();
        Assert.Contains("var:count requires a decimal number", model.Error);
        Assert.Same(frame, session.Current);
        Assert.Empty(session.Commands);
        Assert.True(field.Enabled);
        Assert.Equal("not an integer", field.Value);
        field.Value = "7";
        model.ApplyEdits();
        Assert.Null(model.Error);
        model.Target = "missing";
        model.JumpPreservingState();
        Assert.Contains("missing", model.Error);
        Assert.Single(session.Commands);
        model.Target = "scene1000";
        model.Start();
        Assert.Null(model.Error);
        Assert.Empty(model.Session!.Commands);
        Assert.Equal(0, model.Session.State.GetVariable(new("count")));
        Assert.Equal(0, model.Session.State.VisitCount(new("scene1")));
    }

    [Fact]
    public void Failed_setup_or_reload_preserves_the_last_good_playtest_and_recovery_is_explicit()
    {
        var model = new WorkbenchModel(_root);
        model.Reload();
        model.Start();
        var original = model.Session;
        model.Seed = "-1";
        model.Start();
        Assert.Contains("Seed", model.Error);
        Assert.Same(original, model.Session);
        model.Seed = "7";
        var number = model.Numbers.Single(field => field.Label == "faction:guild");
        number.Enabled = true;
        number.Value = "999999999999";
        model.Start();
        Assert.Contains("32-bit", model.Error);
        Assert.Same(original, model.Session);
        number.Value = "1";
        model.Target = "missing";
        model.Start();
        Assert.Contains("missing", model.Error);
        Assert.Same(original, model.Session);
        File.WriteAllText(Path.Combine(_root, "main.tale"), "=== scene1\n-> missing");
        model.Reload();
        Assert.True(model.SourceRejected);
        Assert.Same(original, model.Session);
        Assert.NotEmpty(model.Diagnostics);
        File.WriteAllText(Path.Combine(_root, "main.tale"), "=== scene1\nRecovered.\n-> END");
        model.Target = "scene1";
        model.Reload();
        Assert.Null(model.Session);
        Assert.False(model.SourceRejected);
        Assert.Null(model.Error);
        model.Start();
        Assert.True(model.Session!.Current.IsEnded);
    }

    [Fact]
    public void Creation_selection_is_required_and_setup_overrides_only_enabled_fields()
    {
        var manifestPath = Path.Combine(_root, "story.talewright.yaml");
        var manifest = File.ReadAllText(manifestPath).Replace("  start: scene1",
            "  start: scene1\n  creation:\n    name: true\n    stats:\n      str: [8, 12, 16]");
        File.WriteAllText(manifestPath, manifest);
        var model = new WorkbenchModel(_root);
        model.Reload();
        model.Start();
        Assert.Contains("Create a character", model.Error);
        var story = model.Story!;
        model.SelectCharacter(story.Creation!.Default(story.World.Characters[EntityId.Player]) with
        {
            FirstName = "Alex", Stats = new Dictionary<string, int> { ["str"] = 16 },
        });
        model.Start();
        Assert.Null(model.Error);
        Assert.Equal(16, model.Session!.State.GetBaseStat(EntityId.Player, new("str")));
        Assert.Equal("Alex", model.Session.State.GetCharacterDefinition(EntityId.Player).FirstName);
        var stat = model.Numbers.Single(v => v.Label == "player:str");
        stat.Enabled = true;
        stat.Value = "12";
        model.Start();
        Assert.Equal(12, model.Session.State.GetBaseStat(EntityId.Player, new("str")));
    }

    [Theory]
    [InlineData("debug")]
    [InlineData("debug", "folder", "--unknown")]
    [InlineData("debug", "folder", "--runtime", "linux-x64")]
    public void Invalid_invocations_use_spectre_error_handling(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(2, CommandLine.Run(args, output, error));
        Assert.NotEmpty(output.ToString() + error.ToString());
    }

    [Fact]
    public void Debug_help_and_missing_directory_do_not_launch_native_host()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(0, CommandLine.Run(["debug", "--help"], output, error));
        Assert.Contains("story-root", output.ToString());
        Assert.Contains("--scene", output.ToString());
        Assert.Equal(2, CommandLine.Run(["debug", Path.Combine(_root, "missing")], output, error));
        Assert.Contains("TWCLI002", error.ToString());
    }

    [Fact]
    public void Debug_scene_option_is_passed_to_host_without_starting_the_debugger()
    {
        NativeHostMode? mode = null;
        string? launchedRoot = null;
        string? scene = null;
        var result = CommandLine.Run(["debug", _root, "--scene", "scene1000"],
            new StringWriter(), new StringWriter(),
            new CliInput(TextReader.Null, true, true, true),
            nativeLaunch: new NativeHostLauncher.Operations((actualMode, root, requestedScene, _, _, _) =>
            {
                mode = actualMode;
                launchedRoot = root;
                scene = requestedScene;
                return 0;
            }));

        Assert.Equal(0, result);
        Assert.Equal(NativeHostMode.Debugger, mode);
        Assert.Equal(Path.GetFullPath(_root), launchedRoot);
        Assert.Equal("scene1000", scene);
    }

    [Fact]
    public void Unknown_scene_is_rejected_before_launch_when_story_compiles()
    {
        var launched = false;
        using var output = new StringWriter();
        using var error = new StringWriter();

        var result = CommandLine.Run(["debug", _root, "--scene", "missing"], output, error,
            new CliInput(TextReader.Null, true, true, true),
            nativeLaunch: new NativeHostLauncher.Operations((_, _, _, _, _, _) =>
            {
                launched = true;
                return 0;
            }));

        Assert.Equal(2, result);
        Assert.Contains("TWCLI001", error.ToString());
        Assert.Contains("Scene 'missing' was not found", error.ToString());
        Assert.False(launched);
    }

    [Fact]
    public void Compiler_errors_still_open_debugger_with_requested_scene()
    {
        File.WriteAllText(Path.Combine(_root, "main.tale"), "=== scene1\n-> missing");
        string? scene = null;

        var result = CommandLine.Run(["debug", _root, "--scene", "future-scene"],
            new StringWriter(), new StringWriter(),
            new CliInput(TextReader.Null, true, true, true),
            nativeLaunch: new NativeHostLauncher.Operations((_, _, requestedScene, _, _, _) =>
            {
                scene = requestedScene;
                return 0;
            }));

        Assert.Equal(0, result);
        Assert.Equal("future-scene", scene);
    }

    [Theory]
    [InlineData(":0", null, true)]
    [InlineData(null, "wayland-0", true)]
    [InlineData(":0", "wayland-0", true)]
    [InlineData(null, null, false)]
    [InlineData("", "", false)]
    public void Graphical_desktop_detection_accepts_x11_or_wayland(string? display, string? wayland, bool expected)
    {
        var environment = new Dictionary<string, string?> { ["DISPLAY"] = display, ["WAYLAND_DISPLAY"] = wayland };
        Assert.Equal(expected, NativeHostLauncher.HasGraphicalDisplay(name => environment.GetValueOrDefault(name)));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
