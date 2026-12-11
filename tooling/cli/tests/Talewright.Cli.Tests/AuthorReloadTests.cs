using Talewright.Debugger;
using Talewright.Narrative.Rendering;
using Talewright.Talemark.Compilation;
using Talewright.Testing;

namespace Talewright.Cli.Tests;

public sealed class AuthorReloadTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "talewright-reload-" + Guid.NewGuid().ToString("N"));
    private static readonly string Yaml = BuildManifest();
    private static readonly string Tale = BuildTale();

    private static string BuildManifest(bool includeReady = true, bool includeCount = true, bool includeChainFlag = false)
    {
        var manifest = new ManifestFaker("watched", "Watched", "start") { BaseRuleset = "rpg" };
        if (includeReady)
        {
            manifest.Flag("ready");
        }
        if (includeChainFlag)
        {
            manifest.Flag("chain-0");
        }
        if (includeCount)
        {
            manifest.Number("count", 0);
        }
        manifest.Character("player", "Tester");
        return manifest.Build();
    }

    private static string BuildTale()
    {
        var count = new TaleVariableRef("count");
        return string.Join('\n',
            SceneFaker.Header("start"),
            ChoiceFaker.Create("current", "Go"),
            SceneFaker.Header("current"),
            "Old passage.",
            EffectFaker.Line(EffectFaker.Increase(count, 1)),
            ChoiceFaker.Create("END", "Finish"));
    }

    public AuthorReloadTests()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "story.talewright.yaml"), Yaml);
        Write(Tale);
    }

    private void Write(string text) => File.WriteAllText(Path.Combine(_root, "main.tale"), text);
    private SourceCompilation Load() => SourceCompilation.Load(_root);
    private static SourceCompilation Source(string tale, string? yaml = null)
    {
        var source = new StorySource(new Dictionary<string, string> { ["story.talewright.yaml"] = yaml ?? Yaml, ["main.tale"] = tale });
        return new(source, StoryCompiler.Compile(source), null);
    }

    [Theory]
    [InlineData("add")]
    [InlineData("edit")]
    [InlineData("rename")]
    [InlineData("delete")]
    public void Supporting_configuration_changes_require_restart_and_rejected_candidates_preserve_the_run(string change)
    {
        var directory = Path.Combine(_root, "characters");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "guide.talewright.yaml");
        const string fragment = "characters: { guide: {first-name: Guide} }\n";
        if (change != "add") File.WriteAllText(path, fragment);
        using var model = new WorkbenchModel(_root);
        model.Reload();
        model.Start();
        var original = model.Session;
        switch (change)
        {
            case "add": File.WriteAllText(path, fragment); break;
            case "edit": File.AppendAllText(path, "# Edited\n"); break;
            case "rename": File.Move(path, Path.Combine(directory, "renamed.talewright.yaml")); break;
            case "delete": File.Delete(path); break;
        }
        Write("=== start\n-> missing");
        Assert.False(model.ApplySource(Load()));
        Assert.Same(original, model.Session);
        Assert.True(model.RestartRequired);
        Assert.True(model.SourceRejected);
        Write(Tale);
        Assert.False(model.ApplySource(Load()));
        Assert.Same(original, model.Session);
        model.Reload();
        Assert.Null(model.Error);
        Assert.False(model.RestartRequired);
        Assert.False(model.SourceRejected);
        Assert.Null(model.Session);
        Assert.Equal(change != "delete", model.Story!.World.Characters.ContainsKey(new("guide")));
    }

    [Fact]
    public async Task Watcher_observes_supporting_configuration_add_edit_rename_delete_and_recovery()
    {
        using var model = new WorkbenchModel(_root);
        using var ui = new SemaphoreSlim(1);
        async Task Dispatch(Action action)
        {
            await ui.WaitAsync();
            try { action(); } finally { ui.Release(); }
        }
        await using var watcher = new StoryReloadWatcher(model, Dispatch, () => { });
        await watcher.RescanAsync(restart: true);
        Directory.CreateDirectory(Path.Combine(_root, "people"));
        var path = Path.Combine(_root, "people", "guide.talewright.yaml");
        await File.WriteAllTextAsync(path, "characters: { guide: {first-name: Guide} }");
        await Until(Dispatch, () => model.RestartRequired && !model.SourcePending);
        await watcher.RescanAsync(restart: true);
        Assert.True(model.Story!.World.Characters.ContainsKey(new("guide")));
        await File.WriteAllTextAsync(path, "characters: { guide: {first-name: Revised} }");
        await Until(Dispatch, () => model.RestartRequired && !model.SourcePending);
        await watcher.RescanAsync(restart: true);
        Assert.Equal("Revised", model.Story!.World.Characters[new("guide")].FirstName);
        var renamed = Path.Combine(_root, "people", "renamed.talewright.yaml");
        File.Move(path, renamed);
        await Until(Dispatch, () => model.RestartRequired && !model.SourcePending);
        await watcher.RescanAsync(restart: true);
        await File.WriteAllTextAsync(renamed, "characters: [");
        await Until(Dispatch, () => model.SourceRejected && model.Diagnostics.Any(d => d.Location.File == "people/renamed.talewright.yaml"));
        Assert.True(model.Story!.World.Characters.ContainsKey(new("guide")));
        File.Delete(renamed);
        await watcher.RescanAsync(restart: true);
        Assert.False(model.SourceRejected);
        Assert.False(model.Story!.World.Characters.ContainsKey(new("guide")));
    }

    [Fact]
    public async Task Accepted_image_refresh_replaces_capability_but_rejected_source_preserves_it()
    {
        Directory.CreateDirectory(Path.Combine(_root, "images"));
        var path = Path.Combine(_root, "images", "map.jpeg");
        await File.WriteAllBytesAsync(path, [1, 2, 3]);
        Write(Tale.Replace("Old passage.", """{image("map", "Map")}"""));
        using var model = new WorkbenchModel(_root);
        model.Reload();
        model.Start();
        model.Choose("c0");
        var first = Assert.IsType<Talewright.Player.Library.StoryImages>(model.Images);
        Assert.False(first.Lifetime.IsCancellationRequested);
        var session = model.Session;
        await File.WriteAllBytesAsync(path, [4, 5]);
        Assert.True(model.ApplySource(Load()));
        var second = Assert.IsType<Talewright.Player.Library.StoryImages>(model.Images);
        Assert.NotSame(first, second);
        Assert.True(first.Lifetime.IsCancellationRequested);
        Assert.Same(session, model.Session);
        await using (var stream = await second.OpenAsync("images/map.jpeg"))
            Assert.Equal(2, stream.Length);
        Write("=== start\n-> missing");
        Assert.False(model.ApplySource(Load()));
        Assert.Same(second, model.Images);
        Assert.False(second.Lifetime.IsCancellationRequested);
        Write(Tale.Replace("Old passage.", """{image("map", "Map")}"""));
        await File.WriteAllBytesAsync(Path.Combine(_root, "images", "map.png"), [6]);
        Assert.True(model.ApplySource(Load()));
        Assert.True(second.Lifetime.IsCancellationRequested);
        var media = Assert.IsType<RenderedMedia>(
            Assert.IsType<RenderedParagraph>(model.Session!.Current.Document.Blocks[0]).Inlines[0]);
        Assert.Equal("images/map.png", media.MediaId);
        var last = model.Images!;
        model.Dispose();
        Assert.True(last.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void Tale_adoption_preserves_current_entry_and_invalid_source_is_repairable()
    {
        var model = new WorkbenchModel(_root);
        model.Reload();
        model.Start();
        model.Choose("c0");
        Write(Tale.Replace("Old passage.", "New passage."));
        Assert.True(model.ApplySource(Load()));
        Assert.Contains("New passage.", model.Session!.Current.Document.ToPlainText());
        Assert.Equal(1, model.Session.State.GetVariable(new("count")));
        Assert.Contains("Reload boundary: current", model.ReloadStatus);
        var good = model.Session;
        Write("=== start\n-> missing");
        Assert.False(model.ApplySource(Load()));
        Assert.Same(good, model.Session);
        Assert.True(model.SourceRejected);
        Write(Tale.Replace("Old passage.", "Repaired passage."));
        Assert.True(model.ApplySource(Load()));
        Assert.False(model.SourceRejected);
    }

    [Fact]
    public void Yaml_change_is_latched_across_invalid_and_subsequent_tale_saves_until_explicit_restart()
    {
        var model = new WorkbenchModel(_root);
        model.Reload();
        model.Start();
        var original = model.Session;
        var flag = Assert.Single(model.Flags);
        flag.Enabled = true;
        flag.Value = true;
        File.WriteAllText(Path.Combine(_root, "story.talewright.yaml"), Yaml + "\n# Edited YAML");
        Write("=== start\n-> missing");
        Assert.False(model.ApplySource(Load()));
        Assert.True(model.RestartRequired);
        Write(Tale.Replace("Old passage.", "After YAML."));
        Assert.False(model.ApplySource(Load()));
        Assert.Same(original, model.Session);
        File.WriteAllText(Path.Combine(_root, "story.talewright.yaml"), Yaml);
        Assert.False(model.ApplySource(Load()));
        model.Reload();
        Assert.Null(model.Error);
        Assert.False(model.RestartRequired);
        Assert.Null(model.Session);
        Assert.True(Assert.Single(model.Flags).Enabled);
        Assert.True(Assert.Single(model.Flags).Value);
    }

    [Fact]
    public void Removed_setup_ids_are_disabled_and_named_on_restart()
    {
        var model = new WorkbenchModel(_root);
        model.Reload();
        model.Start();
        Assert.Single(model.Flags).Enabled = true;
        var field = model.Numbers.Single(field => field.Label == "var:count");
        field.Enabled = true;
        field.Value = "7";
        File.WriteAllText(Path.Combine(_root, "story.talewright.yaml"), BuildManifest(includeReady: false, includeCount: false));
        Write(Tale.Replace("~ var:count += 1", ""));
        model.Reload();
        Assert.Null(model.Error);
        Assert.Null(model.Session);
        Assert.Empty(model.Flags);
        Assert.DoesNotContain(model.Numbers, number => number.Label == "var:count");
        Assert.Contains("var:count", model.ReloadStatus);
        Assert.Contains("flag:ready", model.ReloadStatus);
    }

    [Fact]
    public void In_place_reload_synchronizes_setup_and_live_edits_with_additive_declarations()
    {
        static string Manifest(bool addItem)
        {
            var manifest = new ManifestFaker("watched", "Watched", "start") { BaseRuleset = "rpg" };
            manifest.Flag("ready");
            manifest.Number("count", 0);
            manifest.Text("weather", "sunny");
            manifest.Character("player", "Tester");
            manifest.Item("rope", "Rope");
            if (addItem) manifest.Item("artifact", "Artifact");
            return manifest.Build();
        }

        using var model = new WorkbenchModel(_root);
        Assert.True(model.ApplySource(Source(Tale, Manifest(false)), restart: true));
        model.Seed = "42";
        model.Target = "current";
        model.Start();
        Assert.Null(model.Error);
        var count = model.Numbers.Single(field => field.Label == "var:count");
        count.Enabled = true;
        count.Value = "21";
        var rope = model.Numbers.Single(field => field.Label == "player inventory:rope");
        rope.Enabled = true;
        rope.Value = "3";
        var stat = model.Numbers.First(field => field.Kind == SetupNumberKind.Stat);
        stat.Enabled = true;
        stat.Value = "12";
        var flag = model.Flags.Single(field => field.Id.Value == "ready");
        flag.Enabled = true;
        flag.Value = true;
        var text = model.Texts.Single(field => field.Id.Value == "weather");
        text.Enabled = true;
        text.Value = "rain";

        var changed = Tale.Replace("Old passage.",
            "New passage.\n~ var:newcount = 5\n~ set flag:newflag\n~ var:newtext = \"new\"");
        Assert.True(model.ApplySource(Source(changed, Manifest(true)), yamlChanged: true));
        Assert.False(model.RestartRequired);
        Assert.Null(model.Error);
        Assert.Equal("42", model.Seed);
        Assert.Equal("current", model.Target);
        Assert.Equal("21", model.Numbers.Single(field => field.Label == "var:count").Value);
        Assert.True(model.Numbers.Single(field => field.Label == "var:count").Enabled);
        Assert.Equal("3", model.Numbers.Single(field => field.Label == "player inventory:rope").Value);
        Assert.True(model.Numbers.Single(field => field.Label == "player inventory:rope").Enabled);
        Assert.True(model.Numbers.Single(field => field.Label == stat.Label).Enabled);
        Assert.Equal("12", model.Numbers.Single(field => field.Label == stat.Label).Value);
        Assert.True(model.Flags.Single(field => field.Id.Value == "ready").Enabled);
        Assert.True(model.Flags.Single(field => field.Id.Value == "ready").Value);
        Assert.True(model.Texts.Single(field => field.Id.Value == "weather").Enabled);
        Assert.Equal("rain", model.Texts.Single(field => field.Id.Value == "weather").Value);
        Assert.False(model.Numbers.Single(field => field.Label == "var:newcount").Enabled);
        Assert.Equal("0", model.Numbers.Single(field => field.Label == "var:newcount").Value);
        Assert.False(model.Numbers.Single(field => field.Label == "player inventory:artifact").Enabled);
        Assert.False(model.Flags.Single(field => field.Id.Value == "newflag").Enabled);
        Assert.False(model.Texts.Single(field => field.Id.Value == "newtext").Enabled);
        Assert.Equal("1", model.EditNumbers.Single(field => field.Label == "var:count").Value);
        Assert.Equal("5", model.EditNumbers.Single(field => field.Label == "var:newcount").Value);
        Assert.Equal("0", model.EditNumbers.Single(field => field.Label == "player inventory:artifact").Value);
        Assert.True(model.EditFlags.Single(field => field.Id.Value == "newflag").Value);
        Assert.Equal("new", model.EditTexts.Single(field => field.Id.Value == "newtext").Value);
        Assert.Equal("sunny", model.EditTexts.Single(field => field.Id.Value == "weather").Value);
    }

    [Fact]
    public void In_place_reload_prunes_removed_overrides_and_their_stale_live_state()
    {
        const string tale = """
            === start
            * [Go] -> current
            === current
            Old passage.
            * [Finish] -> END
            """;
        var oldManifest = BuildManifest() + "\nitems:\n  rope: {name: Rope}\n";
        var newManifest = BuildManifest(includeReady: false, includeCount: false);
        using var model = new WorkbenchModel(_root);
        Assert.True(model.ApplySource(Source(tale, oldManifest), restart: true));
        model.Target = "current";
        model.Seed = "42";
        var count = model.Numbers.Single(field => field.Label == "var:count");
        count.Enabled = true;
        count.Value = "7";
        model.Flags.Single(field => field.Id.Value == "ready").Enabled = true;
        model.Flags.Single(field => field.Id.Value == "ready").Value = true;
        var rope = model.Numbers.Single(field => field.Label == "player inventory:rope");
        rope.Enabled = true;
        rope.Value = "2";
        model.Start();
        Assert.Null(model.Error);

        Assert.True(model.ApplySource(Source(tale.Replace("Old passage.", "Updated passage."), newManifest),
            yamlChanged: true));

        Assert.Null(model.Error);
        Assert.False(model.RestartRequired);
        Assert.Equal("current", model.Target);
        Assert.Equal("42", model.Seed);
        Assert.DoesNotContain(model.Numbers, field => field.Label is "var:count" or "player inventory:rope");
        Assert.Empty(model.Flags);
        Assert.DoesNotContain(model.EditNumbers, field => field.Label is "var:count" or "player inventory:rope");
        Assert.Empty(model.EditFlags);
        Assert.DoesNotContain("count", model.Session!.State.World.Variables.Keys.Select(id => id.Value));
        Assert.DoesNotContain("ready", model.Session.State.World.Flags.Select(id => id.Value));
        Assert.Contains("Updated passage.", model.Session.Current.Document.ToPlainText());
        Assert.Contains("var:count", model.ReloadStatus);
        Assert.Contains("flag:ready", model.ReloadStatus);
        Assert.Contains("player inventory:rope", model.ReloadStatus);
    }

    [Fact]
    public void Reload_before_start_prunes_removed_and_retyped_setup_overrides()
    {
        var original = Tale + """

            === scratch
            ~ var:oldnumber = 1
            ~ set flag:oldflag
            ~ var:changed = "text"
            -> END
            """;
        var candidate = Tale + """

            === scratch
            ~ var:changed = 3
            -> END
            """;
        using var model = new WorkbenchModel(_root);
        Assert.True(model.ApplySource(Source(original), restart: true));
        model.Numbers.Single(field => field.Label == "var:oldnumber").Enabled = true;
        model.Flags.Single(field => field.Id.Value == "oldflag").Enabled = true;
        model.Texts.Single(field => field.Id.Value == "changed").Enabled = true;

        Assert.True(model.ApplySource(Source(candidate)));
        Assert.Null(model.Error);
        Assert.Null(model.Session);
        Assert.DoesNotContain(model.Numbers, field => field.Label == "var:oldnumber");
        Assert.DoesNotContain(model.Flags, field => field.Id.Value == "oldflag");
        Assert.Empty(model.Texts);
        Assert.False(model.Numbers.Single(field => field.Label == "var:changed").Enabled);
        Assert.Contains("var:oldnumber", model.ReloadStatus);
        Assert.Contains("flag:oldflag", model.ReloadStatus);
        Assert.Contains("var:changed", model.ReloadStatus);
    }

    [Fact]
    public void In_place_reload_revalidates_a_removed_target_scene()
    {
        var withTarget = Tale + "\n=== scratch\n* [Go] -> current";
        using var model = new WorkbenchModel(_root);
        Assert.True(model.ApplySource(Source(withTarget), restart: true), model.Error ?? model.ReloadStatus);
        model.Target = "scratch";

        Assert.True(model.ApplySource(Source(Tale.Replace("Old passage.", "Updated passage."))),
            model.Error ?? model.ReloadStatus);

        Assert.Equal(model.Story!.Start.Value, model.Target);
        Assert.Contains("Selected scene 'scratch' was not found", model.RequestedSceneNotice);
    }

    [Fact]
    public void In_place_yaml_declaration_changes_before_start_reconcile_setup_fields()
    {
        const string tale = """
            === start
            Ready.
            * [Finish] -> END
            """;
        static string Manifest(bool textCount, bool includeReady)
        {
            var manifest = new ManifestFaker("watched", "Watched", "start") { BaseRuleset = "rpg" };
            if (textCount) manifest.Text("count", "zero");
            else manifest.Number("count", 0);
            if (includeReady) manifest.Flag("ready");
            manifest.Character("player", "Tester");
            return manifest.Build();
        }

        using var model = new WorkbenchModel(_root);
        Assert.True(model.ApplySource(Source(tale, Manifest(false, true)), restart: true));
        model.Numbers.Single(field => field.Label == "var:count").Enabled = true;
        model.Numbers.Single(field => field.Label == "var:count").Value = "7";
        model.Flags.Single(field => field.Id.Value == "ready").Enabled = true;
        model.Flags.Single(field => field.Id.Value == "ready").Value = true;

        Assert.True(model.ApplySource(Source(tale, Manifest(true, false)), yamlChanged: true),
            model.Error ?? model.ReloadStatus);

        Assert.False(model.RestartRequired);
        Assert.Null(model.Error);
        Assert.DoesNotContain(model.Numbers, field => field.Label == "var:count");
        Assert.False(model.Texts.Single(field => field.Id.Value == "count").Enabled);
        Assert.Empty(model.Flags);
        Assert.Contains("var:count", model.ReloadStatus);
        Assert.Contains("flag:ready", model.ReloadStatus);
    }

    [Fact]
    public void In_place_reload_discovers_new_ruleset_stats_and_factions()
    {
        const string tale = """
            === start
            * [Go] -> current
            === current
            Passage.
            * [Finish] -> END
            """;
        const string originalManifest = """
            game: {id: watched, title: Watched, start: start, ruleset: rpg}
            characters: {player: {first-name: Tester}}
            """;
        const string candidateManifest = """
            game:
              id: watched
              title: Watched
              start: start
              ruleset:
                base: rpg
                stats:
                  - {id: luck, name: Luck, category: attribute, min: 0, max: 20, default: 10}
            characters: {player: {first-name: Tester}}
            factions: {guild: {name: Guild, standing: 2}}
            """;
        using var model = new WorkbenchModel(_root);
        Assert.True(model.ApplySource(Source(tale, originalManifest), restart: true));
        model.Target = "current";
        model.Start();
        Assert.Null(model.Error);

        Assert.True(model.ApplySource(Source(tale, candidateManifest), yamlChanged: true));

        Assert.False(model.RestartRequired);
        Assert.Null(model.Error);
        Assert.False(model.Numbers.Single(field => field.Label == "player:luck").Enabled);
        Assert.Equal("10", model.Numbers.Single(field => field.Label == "player:luck").Value);
        Assert.False(model.Numbers.Single(field => field.Label == "faction:guild").Enabled);
        Assert.Equal("2", model.Numbers.Single(field => field.Label == "faction:guild").Value);
        Assert.Equal("10", model.EditNumbers.Single(field => field.Label == "player:luck").Value);
        Assert.Equal("2", model.EditNumbers.Single(field => field.Label == "faction:guild").Value);
    }

    [Fact]
    public void Restart_prunes_removed_inventory_override()
    {
        using var model = new WorkbenchModel(_root);
        Assert.True(model.ApplySource(Source(Tale, Yaml + "\nitems:\n  rope: {name: Rope}\n"), restart: true));
        model.Numbers.Single(field => field.Label == "player inventory:rope").Enabled = true;
        model.Start();

        Assert.True(model.ApplySource(Source(Tale), restart: true));

        Assert.Null(model.Error);
        Assert.Null(model.Session);
        Assert.DoesNotContain(model.Numbers, field => field.Label == "player inventory:rope");
        Assert.Contains("player inventory:rope", model.ReloadStatus);
    }

    [Fact]
    public void Superseded_reload_does_not_prune_setup_fields_or_publish_a_notice()
    {
        var original = Tale + "\n=== scratch\n~ set flag:temporary\n-> END";
        using var model = new WorkbenchModel(_root);
        Assert.True(model.ApplySource(Source(original), restart: true));
        var field = model.Flags.Single(flag => flag.Id.Value == "temporary");
        field.Enabled = true;
        var status = model.ReloadStatus;
        var firstPublish = true;

        Assert.False(model.ApplySource(Source(Tale), commit: action =>
        {
            if (!firstPublish) return false;
            firstPublish = false;
            action();
            return true;
        }));

        Assert.Same(field, model.Flags.Single(flag => flag.Id.Value == "temporary"));
        Assert.True(field.Enabled);
        Assert.Equal(status, model.ReloadStatus);
    }

    [Fact]
    public void Rejected_restart_leaves_removed_overrides_and_active_run_unchanged()
    {
        using var model = new WorkbenchModel(_root);
        model.Reload();
        model.Start();
        var session = model.Session;
        var flag = Assert.Single(model.Flags);
        flag.Enabled = true;
        var count = model.Numbers.Single(field => field.Label == "var:count");
        count.Enabled = true;
        count.Value = "not a number";
        var candidate = BuildManifest(includeReady: false);

        Assert.False(model.ApplySource(Source(Tale, candidate), restart: true));

        Assert.Same(session, model.Session);
        Assert.Same(flag, Assert.Single(model.Flags));
        Assert.True(flag.Enabled);
        Assert.Contains("var:count requires a decimal number", model.Error);
    }

    [Fact]
    public void Setup_fields_use_new_initial_values_when_overrides_are_disabled()
    {
        var initial = Yaml.Replace("flags:\n- ready", "flags: { ready: true }");
        using var model = new WorkbenchModel(_root);
        Assert.True(model.ApplySource(Source(Tale, initial), restart: true));
        Assert.True(Assert.Single(model.Flags).Value);
        var count = model.Numbers.Single(field => field.Label == "var:count");
        count.Value = "uncommitted";
        Assert.False(count.Enabled);
        Assert.Single(model.Flags).Value = false;

        Assert.True(model.ApplySource(Source(Tale + "\n// updated", initial)));

        Assert.Equal("0", model.Numbers.Single(field => field.Label == "var:count").Value);
        Assert.True(Assert.Single(model.Flags).Value);
        Assert.False(Assert.Single(model.Flags).Enabled);
    }

    [Fact]
    public void New_tale_declarations_continue_and_candidate_runtime_errors_preserve_the_run()
    {
        var model = new WorkbenchModel(_root);
        model.Reload();
        model.Start();
        model.Choose("c0");
        Write(Tale.Replace("Old passage.", "~ set flag:newflag"));
        Assert.True(model.ApplySource(Load()));
        Assert.False(model.RestartRequired);
        Assert.True(model.Session!.State.GetFlag(new("newflag")));
        Write(Tale);
        var triggers = string.Join("\n", Enumerable.Range(0, 40).Reverse().Select(i => $"""
              - id: chain-{i}
                when: flag:chain-{i}
                do: set flag:chain-{i + 1}
                once: true
            """));
        var chainManifest = BuildManifest(includeChainFlag: true);
        File.WriteAllText(Path.Combine(_root, "story.talewright.yaml"), chainManifest + "\ntriggers:\n" + triggers);
        model.Reload();
        model.Start();
        model.Choose("c0");
        var original = model.Session;
        Write(Tale.Replace("~ var:count += 1", "~ set flag:chain-0"));
        Assert.False(model.ApplySource(Load()));
        Assert.Same(original, model.Session);
        Assert.Contains("cascade", model.Error, StringComparison.OrdinalIgnoreCase);
        Assert.False(model.RestartRequired);
        Write(Tale);
        Assert.True(model.ApplySource(Load()));
        Assert.False(model.SourceRejected);
    }

    [Fact]
    public void Deleted_consumed_jump_target_continues_without_restart()
    {
        Write(Tale + "\n=== scratch\n* [Go] -> current");
        using var model = new WorkbenchModel(_root);
        model.Reload();
        model.Start();
        model.Target = "scratch";
        model.JumpPreservingState();
        model.Choose("c0");
        var events = model.Session!.Events;

        Write(Tale);
        Assert.True(model.ApplySource(Load()));
        Assert.False(model.RestartRequired);
        Assert.Equal("History changed; continuing from here with current state.", model.ReloadStatus);
        Assert.Equal(events, model.Session!.Events);
        Assert.Equal("current", model.Session.Current.Scene!.Value.Value);
        Assert.False(model.Session.CanBack);
    }

    [Fact]
    public void Additive_item_configuration_continues_an_active_run_without_restart()
    {
        var model = new WorkbenchModel(_root);
        model.Reload();
        model.Start();
        model.Choose("c0");
        var manifestPath = Path.Combine(_root, "story.talewright.yaml");
        File.WriteAllText(manifestPath, BuildManifest() + "\nitems:\n  artifact: {name: Artifact}\n");

        Assert.True(model.ApplySource(Load(), yamlChanged: true));

        Assert.False(model.RestartRequired);
        Assert.False(model.SourceRejected);
        Assert.Equal(1, model.Session!.State.GetVariable(new("count")));
        Assert.Equal(0, model.Session.State.GetItemCount(new("player"), new("artifact")));
        Assert.Equal("History changed; continuing from here with current state.", model.ReloadStatus);
    }

    [Fact]
    public void Superseded_commit_cannot_replace_story_session_or_diagnostics()
    {
        var model = new WorkbenchModel(_root);
        model.Reload();
        model.Start();
        var original = model.Session;
        Assert.False(model.ApplySource(Source(Tale.Replace("Old passage.", "Stale.")), commit: _ => false));
        Assert.Same(original, model.Session);
        Assert.Null(model.Error);
        Assert.False(model.ApplySource(Source(Tale, Yaml + "\n# stale YAML"), commit: _ => false));
        Assert.False(model.RestartRequired);
    }

    [Fact]
    public void Creation_is_retained_for_prose_reload_and_incompatible_options_are_named_on_restart()
    {
        var yaml = Yaml.Replace("  start: start",
            "  start: start\n  creation:\n    name: true\n    stats:\n      str: [12, 16]");
        File.WriteAllText(Path.Combine(_root, "story.talewright.yaml"), yaml);
        var model = new WorkbenchModel(_root);
        model.Reload();
        var selection = model.Story!.Creation!.Default(model.Story.World.Characters[new("player")]) with
        {
            FirstName = "Alex", Stats = new Dictionary<string, int> { ["str"] = 16 },
        };
        model.SelectCharacter(selection);
        model.Start();
        var revision = model.CreationRevision;
        Assert.True(model.ApplySource(Source(Tale.Replace("Old passage.", "Revised."), yaml)));
        Assert.Equal(revision, model.CreationRevision);
        Assert.Equal("Alex", model.Character!.FirstName);
        File.WriteAllText(Path.Combine(_root, "story.talewright.yaml"), yaml.Replace("[12, 16]", "[12]"));
        model.Reload();
        Assert.Contains("creation stat:str=16", model.Error);
        Assert.NotNull(model.Session);
        model.ClearCharacter();
        model.Reload();
        Assert.Null(model.Error);
        Assert.Null(model.Character);
        Assert.Null(model.Session);
        model.Start();
        Assert.Contains("Create a character", model.Error);
    }

    [Fact]
    public async Task Watcher_repairs_initial_errors_and_handles_atomic_rename_delete_and_rapid_saves()
    {
        Write("=== start\n-> missing");
        var model = new WorkbenchModel(_root);
        using var ui = new SemaphoreSlim(1);
        async Task Dispatch(Action action)
        {
            await ui.WaitAsync();
            try { action(); } finally { ui.Release(); }
        }
        await using var watcher = new StoryReloadWatcher(model, Dispatch, () => { });
        await watcher.RescanAsync(restart: true);
        Assert.Null(model.Story);
        var temp = Path.Combine(_root, "editor.tmp");
        File.WriteAllText(temp, Tale);
        File.Move(temp, Path.Combine(_root, "main.tale"), overwrite: true);
        await Until(Dispatch, () => model.Story is not null);
        await Dispatch(() => { model.Start(); model.Choose("c0"); });
        for (var i = 0; i < 8; i++)
        {
            Write(Tale.Replace("Old passage.", $"Save {i}."));
        }
        await Until(Dispatch, () => model.Session!.Current.Document.ToPlainText().Contains("Save 7."));
        await Dispatch(() => Assert.Equal(1, model.Session!.State.GetVariable(new("count"))));
        File.Move(Path.Combine(_root, "main.tale"), Path.Combine(_root, "renamed.tale"));
        await Task.Delay(400);
        File.Delete(Path.Combine(_root, "renamed.tale"));
        await Until(Dispatch, () => model.SourceRejected);
        File.WriteAllText(Path.Combine(_root, "renamed.tale"), Tale.Replace("Old passage.", "Recovered."));
        await Until(Dispatch, () => !model.SourceRejected && model.Session!.Current.Document.ToPlainText().Contains("Recovered."));
    }

    [Fact]
    public async Task Pending_status_dispatch_does_not_hold_the_watcher_gate()
    {
        var model = new WorkbenchModel(_root);
        Task Dispatch(Action action)
        {
            var dispatched = Task.Run(action);
            Assert.True(dispatched.Wait(TimeSpan.FromSeconds(5)), "UI dispatch was blocked by the watcher gate.");
            return dispatched;
        }
        await using var watcher = new StoryReloadWatcher(model, Dispatch, () => { });
        await watcher.RescanAsync(restart: true).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(model.AcceptedSourceMap);
        Assert.False(model.SourcePending);
    }

    [Fact]
    public async Task Late_compile_cannot_overwrite_newer_generation_and_play_during_compile_is_not_rolled_back()
    {
        var model = new WorkbenchModel(_root);
        model.Reload();
        model.Start();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var calls = 0;
        var slow = Source(Tale.Replace("Old passage.", "Slow stale."));
        var fast = Source(Tale.Replace("Old passage.", "Latest."));
        SourceCompilation Compile(string _)
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                entered.Set();
                Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
                return slow;
            }
            return fast;
        }
        using var ui = new SemaphoreSlim(1);
        async Task Dispatch(Action action)
        {
            await ui.WaitAsync();
            try { action(); } finally { ui.Release(); }
        }
        await using var watcher = new StoryReloadWatcher(model, Dispatch, () => { }, Compile);
        var first = watcher.RescanAsync();
        Task second = Task.CompletedTask;
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            await Dispatch(() =>
            {
                Assert.True(model.SourcePending);
                Assert.DoesNotContain("Slow stale.", model.CurrentSource!.Text);
            });
            await Dispatch(() => model.Choose("c0"));
            second = watcher.RescanAsync();
        }
        finally
        {
            release.Set();
        }
        await Task.WhenAll(first, second);
        Assert.Contains("Latest.", model.Session!.Current.Document.ToPlainText());
        Assert.Equal("current", model.Session.Current.Scene!.Value.Value);
        Assert.Equal(1, model.Session.State.GetVariable(new("count")));
        Assert.False(model.SourcePending);
        Assert.Contains("Latest.", model.CurrentSource!.Text);
        Assert.DoesNotContain("Slow stale.", model.CurrentSource.Text);
    }

    [Fact]
    public async Task Watcher_failure_is_visible_and_retry_rearms_it()
    {
        var model = new WorkbenchModel(_root);
        await using var watcher = new StoryReloadWatcher(model, action => { action(); return Task.CompletedTask; }, () => { });
        await watcher.RescanAsync(restart: true);
        Directory.Delete(_root, recursive: true);
        await watcher.RescanAsync();
        Assert.Contains("watcher failed", model.Error);
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "story.talewright.yaml"), Yaml);
        Write(Tale);
        await watcher.RescanAsync();
        Assert.True(model.RestartRequired);
        await watcher.RescanAsync(restart: true);
        Assert.Null(model.Error);
    }

    [Fact]
    public async Task Closing_cancels_pending_generations_and_prevents_adoption()
    {
        var model = new WorkbenchModel(_root);
        model.Reload();
        var original = model.Story;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var watcher = new StoryReloadWatcher(model, action => { action(); return Task.CompletedTask; }, () => { }, _ =>
        {
            entered.Set();
            Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
            return Source(Tale.Replace("Old passage.", "After close."));
        });
        var pending = watcher.RescanAsync();
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        var closing = watcher.DisposeAsync().AsTask();
        release.Set();
        await closing;
        await pending;
        Assert.Same(original, model.Story);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => watcher.RescanAsync());
    }

    private static async Task Until(Func<Action, Task> dispatch, Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var done = false;
            await dispatch(() => done = condition());
            if (done) { return; }
            await Task.Delay(25);
        }
        Assert.Fail("Watcher did not reach the expected state.");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
