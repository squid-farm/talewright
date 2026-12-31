using System.Diagnostics;
using Talewright.Testing;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace Talewright.Player.E2E.Tests;

[Trait("Host", "Linux")]
[Collection(SerialCollection.Name)]
public sealed class NativeStoryScriptTests(WebHostFixture host, ITestOutputHelper output) : PlayerTest(host, output)
{
    protected override bool AutoStartDesktop => false;

    [Fact]
    public async Task Desktop_runs_story_scripts_and_cleans_them_up_when_stories_are_replaced()
    {
        using var stories = new StoryFolders();
        var first = stories.Create("script-a", "Script A", "A");
        var second = stories.Create("script-b", "Script B", "B");
        var plain = stories.Create("plain", "Plain story", null);

        await Driver.StartAsync(first, second, plain);
        var native = Assert.IsType<NativePlayerDriver>(Driver);
        await Observe(new(null, "Script A."));
        await AssertWidgetsAsync(native, "Script widget A start", "Script widget B");

        await Library();
        await Driver.ClickAsync($"Script B {second}");
        await Observe(new(null, "Script B."));
        await AssertWidgetsAsync(native, "Script widget B start", "Script widget A");

        await Library();
        await Driver.ClickAsync($"Plain story {plain}");
        await Observe(new(null, "Plain story."));
        await AssertWidgetsAsync(native, null, "Script widget");
    }

    [Fact]
    public async Task Failed_candidate_compile_preserves_the_scripted_story_for_resume()
    {
        using var stories = new StoryFolders();
        var active = stories.Create("active", "Active story", "Active", """
            === start
            The story begins.
            * [Set out] -> trail

            === trail
            You reach the trail.
            * [Press on] -> camp

            === camp
            You reach camp.
            -> END
            """);
        var candidate = stories.Create("broken", "Broken story", "Broken", "=== start\n-> missing");

        await Driver.StartAsync(active, candidate);
        var native = Assert.IsType<NativePlayerDriver>(Driver);
        await Observe(new(null, "The story begins."));
        await AssertWidgetsAsync(native, "Script widget Active start", "Script widget");
        await Driver.ChooseAsync("Set out");
        await Observe(new(null, "You reach the trail."));
        await AssertWidgetsAsync(native, "Script widget Active trail", "Script widget");

        await Library();
        await Driver.ClickAsync($"Broken story {candidate}");
        await AssertState(state => Assert.Contains("Unknown scene 'missing'.", state.Library));

        await Driver.ClickAsync("Back to Active story Continue where you left off");
        await Observe(new(null, "You reach the trail."));
        await AssertWidgetsAsync(native, "Script widget Active trail", "Script widget");
        await Driver.ChooseAsync("Press on");
        await Observe(new(null, "You reach camp."));
        await AssertWidgetsAsync(native, "Script widget Active camp", "Script widget");
    }

    private static async Task AssertWidgetsAsync(NativePlayerDriver driver, string? present, string absent)
    {
        // Scripts mount after the passage renders, and AT-SPI exposes the change asynchronously.
        var timer = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                var names = (await driver.SnapshotAsync()).Descendants()
                    .Where(node => node.Role == "push button").Select(node => node.Name).ToArray();
                if (present is not null) Assert.Single(names, name => name == present);
                Assert.DoesNotContain(names, name => name.StartsWith(absent, StringComparison.Ordinal)
                    && name != present);
                return;
            }
            catch (XunitException) when (timer.Elapsed < TimeSpan.FromSeconds(15))
            {
                await Task.Delay(100);
            }
        }
    }

    private sealed class StoryFolders : IDisposable
    {
        private readonly string _root = Path.Combine(
            Path.GetTempPath(), "talewright-story-scripts-" + Guid.NewGuid().ToString("N"));

        public string Create(string id, string title, string? widget, string? tale = null)
        {
            var path = Path.Combine(_root, id);
            Directory.CreateDirectory(path);
            var faker = new ManifestFaker(id, title, "start");
            faker.Character("player", "Tester");
            var manifest = faker.Build();
            if (widget is not null)
            {
                manifest += "\nscripts:\n  - scripts/widget.js\n";
                Directory.CreateDirectory(Path.Combine(path, "scripts"));
                // The widget is the mounted UI; its subscriber writes the current scene into it as the effect.
                File.WriteAllText(Path.Combine(path, "scripts", "widget.js"), $$"""
                    export function mount(api, host) {
                        const button = document.createElement("button");
                        button.type = "button";
                        host.mountPoint.append(button);
                        const unsubscribe = api.subscribe(event => {
                            button.textContent = "Script widget {{widget}} " + (event.frame?.scene ?? "none");
                        });
                        return { dispose: unsubscribe };
                    }
                    """);
            }

            File.WriteAllText(Path.Combine(path, "story.talewright.yaml"), manifest);
            File.WriteAllText(Path.Combine(path, "main.tale"), tale ?? $"=== start\n{title}.\n-> END");
            return path;
        }

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
    }
}
